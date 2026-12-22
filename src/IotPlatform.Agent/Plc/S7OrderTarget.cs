using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using IotPlatform.Contracts;
using S7.Net;

namespace IotPlatform.Agent.Plc;

/// <summary>İş emri DB'lerine ham bayt erişimi (testte taklit edilir).</summary>
public interface IS7DbAccess : IAsyncDisposable
{
    Task<byte[]> ReadAsync(int db, int offset, int count, CancellationToken ct);
    Task WriteAsync(int db, int offset, byte[] data, CancellationToken ct);
}

/// <summary>
/// CPU 1508T boru lazer iş emri el sıkışması (DijitalFabrika\Plc\DB_YAPISI.md).
/// DB101 IoT_Emir'e yalnızca biz yazarız, DB102 IoT_Durum'u yalnızca okuruz. Başka hiçbir DB'ye erişilmez.
/// </summary>
public sealed class S7OrderTarget(IS7DbAccess plc) : IWorkOrderTarget
{
    public const int OrderDb = 101, OrderSize = 58, StatusDb = 102, StatusHeadSize = 26, LifeOffset = 74;
    private const int FileNameMax = 32;

    public async Task<int> GetNextSequenceAsync(CancellationToken ct)
    {
        // PLC STOP'tayken durum DB'si eski ya da sıfır görünür; yaşam sayacı (100 ms) ilerlemiyorsa yazma.
        var life = await plc.ReadAsync(StatusDb, LifeOffset, 4, ct);
        await Task.Delay(400, ct);
        var later = await plc.ReadAsync(StatusDb, LifeOffset, 4, ct);
        if (life.SequenceEqual(later))
            throw new InvalidOperationException("PLC programı çalışmıyor (yaşam sayacı ilerlemiyor).");

        // Her seferinde canlı okunur: PLC belleği sıfırlanırsa numara baştan başlar.
        var answered = BinaryPrimitives.ReadInt32BigEndian(await plc.ReadAsync(StatusDb, 0, 4, ct));
        var written = BinaryPrimitives.ReadInt32BigEndian(await plc.ReadAsync(OrderDb, 0, 4, ct));
        if (written != 0 && written != answered)
            throw new InvalidOperationException("makinede cevaplanmamış bir emir var.");
        return answered == int.MaxValue ? 1 : answered + 1;
    }

    public async Task WriteAsync(WorkOrderDto order, int sequence, CancellationToken ct)
    {
        var data = Encode(order, sequence);
        // Önce içerik, en son sıra numarası: PLC yarım emri görmez.
        await plc.WriteAsync(OrderDb, 4, data[4..], ct);
        await plc.WriteAsync(OrderDb, 0, data[..4], ct);
    }

    /// <summary>PLC kuralı: aynı EmirNo, Adet = 0 ve yeni sıra numarası iptal demektir.</summary>
    public Task WriteCancelAsync(WorkOrderDto order, int sequence, CancellationToken ct) => WriteAsync(order with { Quantity = 0 }, sequence, ct);

    public async Task<MachineReply> ReadCancelReplyAsync(int sequence, CancellationToken ct)
    {
        var s = await plc.ReadAsync(StatusDb, 0, 8, ct);
        var code = BinaryPrimitives.ReadInt16BigEndian(s.AsSpan(6));
        return (BinaryPrimitives.ReadInt32BigEndian(s) == sequence, BinaryPrimitives.ReadInt16BigEndian(s.AsSpan(4))) switch
        {
            (true, 1) => new(MachineReplyKind.Completed, 0, null, 0),
            (true, 2) => new(MachineReplyKind.Rejected, code, RejectText(code), 0),
            _ => new(MachineReplyKind.None, null, null, 0)
        };
    }

    public async Task<MachineReply> ReadReplyAsync(WorkOrderDto order, int sequence, CancellationToken ct) =>
        Decode(await plc.ReadAsync(StatusDb, 0, StatusHeadSize, ct), OrderNo(order), sequence);

    public static byte[] Encode(WorkOrderDto o, int sequence)
    {
        var b = new byte[OrderSize];
        BinaryPrimitives.WriteInt32BigEndian(b, sequence);
        BinaryPrimitives.WriteInt32BigEndian(b.AsSpan(4), OrderNo(o));
        BinaryPrimitives.WriteInt32BigEndian(b.AsSpan(8), o.FileName is null ? 0 : o.Sequence); // DosyaNo: paneldeki sıra no
        BinaryPrimitives.WriteInt16BigEndian(b.AsSpan(12), (short)o.Material);
        BinaryPrimitives.WriteSingleBigEndian(b.AsSpan(16), (float)o.PartLengthMm);
        BinaryPrimitives.WriteInt32BigEndian(b.AsSpan(20), o.Quantity);
        var name = Encoding.ASCII.GetBytes(o.FileName ?? "");
        var length = Math.Min(name.Length, FileNameMax);
        b[24] = FileNameMax; // S7 String başlığı: azami ve gerçek uzunluk
        b[25] = (byte)length;
        name.AsSpan(0, length).CopyTo(b.AsSpan(26));
        return b;
    }

    /// <summary>
    /// Ret, sıra numarasıyla; ilerleme ve bitiş, emir numarasıyla izlenir. Çünkü çalışırken gelen başka bir emrin
    /// reddi CevapSira'yı değiştirir ama süren emrin EmirDurumu alanını değiştirmez.
    /// </summary>
    public static MachineReply Decode(byte[] s, int orderNo, int sequence)
    {
        var none = new MachineReply(MachineReplyKind.None, null, null, 0);
        var answered = BinaryPrimitives.ReadInt32BigEndian(s);
        var answer = BinaryPrimitives.ReadInt16BigEndian(s.AsSpan(4));
        var code = BinaryPrimitives.ReadInt16BigEndian(s.AsSpan(6));
        if (answered < sequence || (answered == sequence && answer == 0)) return none;
        if (answered == sequence && answer == 2) return new(MachineReplyKind.Rejected, code, RejectText(code), 0);

        if (BinaryPrimitives.ReadInt32BigEndian(s.AsSpan(8)) != orderNo) return none;
        var produced = BinaryPrimitives.ReadInt32BigEndian(s.AsSpan(20));
        return BinaryPrimitives.ReadInt16BigEndian(s.AsSpan(24)) switch
        {
            1 => new(MachineReplyKind.Accepted, 0, "Operatörün başlatması bekleniyor.", produced),
            2 => new(MachineReplyKind.Accepted, 0, "Çalışıyor.", produced),
            3 => new(MachineReplyKind.Completed, 0, null, produced),
            _ => none
        };
    }

    private static string RejectText(int code) => code switch
    {
        1 => "Makine çalışıyor.",
        2 => "Malzeme tipi uygun değil.",
        3 => "Parça boyu makinenin sınırları dışında.",
        4 => "Adet makinenin sınırları dışında.",
        5 => "Emir no geçersiz.",
        6 => "Makinede başlatılmayı bekleyen başka bir emir var. Önce onu iptal edin ya da bitirin.",
        _ => $"Makine reddetti (kod {code})."
    };

    private static int OrderNo(WorkOrderDto o) =>
        int.TryParse(o.OrderNo, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n > 0 ? n
            : throw new InvalidOperationException("emir no bu makinede pozitif bir sayı olmalı.");

    public ValueTask DisposeAsync() => plc.DisposeAsync();
}

public sealed class S7DbAccess(MachineConfig m) : IS7DbAccess
{
    private S7.Net.Plc? _plc;

    private async Task<S7.Net.Plc> OpenAsync(CancellationToken ct)
    {
        if (_plc?.IsConnected == true) return _plc;
        _plc?.Close();
        _plc = new S7.Net.Plc((CpuType)(int)m.CpuType, m.Address, m.Port, (short)m.Rack, (short)m.Slot) { ReadTimeout = 3000, WriteTimeout = 3000 };
        await _plc.OpenAsync(ct);
        return _plc;
    }

    public async Task<byte[]> ReadAsync(int db, int offset, int count, CancellationToken ct) => await RunAsync(p => p.ReadBytesAsync(DataType.DataBlock, db, offset, count, ct), ct);

    public Task WriteAsync(int db, int offset, byte[] data, CancellationToken ct) =>
        RunAsync(async p => { await p.WriteBytesAsync(DataType.DataBlock, db, offset, data, ct); return true; }, ct);

    private async Task<T> RunAsync<T>(Func<S7.Net.Plc, Task<T>> action, CancellationToken ct)
    {
        var plc = await OpenAsync(ct);
        try { return await action(plc); }
        catch { plc.Close(); _plc = null; throw; } // yarım kalan bağlantı sonraki denemede yeniden kurulsun
    }

    public ValueTask DisposeAsync() { _plc?.Close(); return ValueTask.CompletedTask; }
}

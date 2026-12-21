using IotPlatform.Contracts;
using S7.Net;

namespace IotPlatform.Agent.Plc;

/// <summary>
/// Siemens S7-300/400/1200/1500 okuyucu (S7netplus, ISO-on-TCP port 102).
/// S7-1200/1500'de: CPU'da "PUT/GET erişimine izin ver" açık, okunan DB'lerde "optimize blok erişimi" kapalı olmalı.
/// </summary>
public sealed class S7PlcReader(MachineConfig machine) : IPlcReader
{
    private S7.Net.Plc? _plc;

    public bool IsConnected => _plc?.IsConnected == true;

    public async Task ConnectAsync(CancellationToken ct)
    {
        _plc?.Close();
        _plc = new S7.Net.Plc((CpuType)(int)machine.CpuType, machine.Address, machine.Port, (short)machine.Rack, (short)machine.Slot)
        {
            ReadTimeout = 3000,
            WriteTimeout = 3000
        };
        await _plc.OpenAsync(ct);
    }

    public async Task<Dictionary<string, object?>> ReadAsync(IReadOnlyList<TagConfig> tags, CancellationToken ct)
    {
        if (_plc is null) throw new InvalidOperationException("PLC bağlı değil.");
        var result = new Dictionary<string, object?>(tags.Count);
        foreach (var tag in tags)
        {
            var raw = await _plc.ReadAsync(tag.Address, ct);
            result[tag.Name] = Convert(raw, tag.DataType);
        }
        return result;
    }

    /// <summary>S7netplus ham değerlerini tag tipine çevirir (DBD → uint, DBW → ushort, DBB → byte, DBX → bool).</summary>
    public static object? Convert(object? raw, TagDataType type) => (type, raw) switch
    {
        (_, null) => null,
        (TagDataType.Bool, bool b) => b,
        (TagDataType.Real, uint u) => Math.Round(BitConverter.Int32BitsToSingle(unchecked((int)u)), 4),
        (TagDataType.DInt, uint u) => unchecked((int)u),
        (TagDataType.DWord, uint u) => u,
        (TagDataType.Int, ushort w) => unchecked((short)w),
        (TagDataType.Word, ushort w) => w,
        (TagDataType.Byte, byte b) => b,
        _ => raw
    };

    public ValueTask DisposeAsync()
    {
        _plc?.Close();
        return ValueTask.CompletedTask;
    }
}

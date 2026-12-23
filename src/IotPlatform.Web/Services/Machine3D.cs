using System.Collections.Concurrent;

namespace IotPlatform.Web.Services;

/// <summary>
/// 3D modelin kullandığı bir sinyal. Tag adındaki sıra numarası ve açıklama önemsizdir:
/// "R90", "23 R90 Adim" ve "r90" aynı sinyaldir.
/// </summary>
public sealed record ModelSignal(string Key, string Title, bool Required, string Tag);

/// <summary>Panelde gösterilebilen 3D makine modeli. Dosya: Models3D/{Id}.glb, hareket kodu: wwwroot/js/{Id}.js.</summary>
public sealed record MachineModel(string Id, string Title, IReadOnlyList<ModelSignal> Signals);

public static class MachineModels
{
    public static readonly IReadOnlyList<MachineModel> All =
    [
        new("boru-lazer", "Boru lazer (MVD iTube TB+)",
        [
            new("x", "X1 ayna sürme", true, "X_Pos"),
            new("y", "Y1 kafa yana", true, "Y_Pos"),
            new("z", "Z1 kafa yukarı", true, "Z_Pos"),
            new("a", "A1 ayna dönüşü", true, "A_Pos"),
            new("axisValid", "X/Y/Z geçerli", false, "AxisValid"),
            new("aValid", "A geçerli", false, "A_Valid"),
            new("tValid", "R90-R99 geçerli", false, "T_Valid"),
            new("counter", "PLC okuma sayacı", false, "ReadCount"),
            new("step", "Adım", true, "R90"),
            new("material", "Malzeme", true, "R91"),
            new("cut", "Kesilen parça", true, "R92"),
            new("total", "Çıkacak parça", true, "R93"),
            new("partLength", "Parça boyu", true, "R94"),
            new("remaining", "Kalan boy", true, "R95"),
            new("laser", "Lazer açık", true, "R96"),
            new("clamped", "Ayna sıkılı", false, "R97"),
            new("count", "Toplam kesilen", true, "R98"),
            new("chan", "Kanal durumu", false, "ChanState")
        ])
    ];

    public static MachineModel? Find(string? id) => All.FirstOrDefault(m => m.Id == id);

    /// <summary>Sinyal anahtarı → tag adı. Şablonda karşılığı olmayan sinyaller sonuçta yer almaz.</summary>
    public static Dictionary<string, string> Resolve(MachineModel model, IEnumerable<string> tagNames)
    {
        var byKey = tagNames.Order().GroupBy(SignalName, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        return model.Signals.Where(s => byKey.ContainsKey(s.Tag)).ToDictionary(s => s.Key, s => byKey[s.Tag]);
    }

    public static IReadOnlyList<ModelSignal> Missing(MachineModel model, IEnumerable<string> tagNames)
    {
        var map = Resolve(model, tagNames);
        return [.. model.Signals.Where(s => s.Required && !map.ContainsKey(s.Key))];
    }

    /// <summary>"23 R90 Adim" → "R90": baştaki sıra numarası atlanır, ilk sözcük alınır.</summary>
    private static string SignalName(string tagName)
    {
        var words = tagName.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var i = words.Length > 1 && words[0].All(char.IsDigit) ? 1 : 0;
        return words.Length == 0 ? "" : words[i];
    }
}

/// <summary>Bir makinenin bellekteki son paketi. Ts: cihazın okuma anı, ReceivedAt: sunucuya varış.</summary>
public sealed record LiveSample(long Ts, DateTimeOffset ReceivedAt, IReadOnlyDictionary<string, double> Values);

/// <summary>
/// Canlı 3D için veritabanından bağımsız akış: gelen paket bellekten doğrudan açık ekranlara gider.
/// Okuma sıklaştığında geçmiş kaydı büyümez (geçmiş aralığı HistoryIntervalSeconds ile sınırlıdır).
/// </summary>
public sealed class LiveTelemetry(ILogger<LiveTelemetry> log)
{
    private readonly ConcurrentDictionary<Guid, LiveSample> _last = new();
    private readonly ConcurrentDictionary<Guid, ConcurrentDictionary<Guid, Action<LiveSample>>> _listeners = new();

    public LiveSample? Last(Guid machineId) => _last.GetValueOrDefault(machineId);

    public IDisposable Subscribe(Guid machineId, Action<LiveSample> handler)
    {
        var id = Guid.NewGuid();
        var group = _listeners.GetOrAdd(machineId, _ => new());
        group[id] = handler;
        return new Subscription(() => group.TryRemove(id, out _));
    }

    public void Publish(Guid machineId, long ts, IReadOnlyDictionary<string, object?> values, DateTimeOffset receivedAt)
    {
        var numbers = new Dictionary<string, double>(values.Count);
        foreach (var (name, raw) in values)
            if (TelemetryStore.TryNumber(raw, out var n) && double.IsFinite(n)) numbers[name] = n;

        // Bağlantı kesintisinden sonra gelen eski paketler canlı görüntüyü geri sarmasın.
        var sample = new LiveSample(ts, receivedAt, numbers);
        var current = _last.AddOrUpdate(machineId, sample, (_, old) => old.Ts > ts ? old : sample);
        if (!ReferenceEquals(current, sample) || !_listeners.TryGetValue(machineId, out var group)) return;
        foreach (var handler in group.Values)
            try { handler(sample); }
            catch (Exception ex) { log.LogDebug(ex, "Canlı görüntü dinleyicisi hata verdi."); }
    }

    private sealed class Subscription(Action dispose) : IDisposable
    {
        public void Dispose() => dispose();
    }
}

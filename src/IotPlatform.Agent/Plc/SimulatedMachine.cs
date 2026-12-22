using System.Collections.Concurrent;
using IotPlatform.Contracts;

namespace IotPlatform.Agent.Plc;

/// <summary>Gerçek makine yokken PLC gibi davranır: emri kabul eder ya da reddeder, parça parça üretir.</summary>
public sealed class SimulatedMachine
{
    private static readonly ConcurrentDictionary<Guid, SimulatedMachine> All = new();
    public static SimulatedMachine For(Guid machineId) => All.GetOrAdd(machineId, _ => new());

    public static TimeSpan PartTime { get; set; } = TimeSpan.FromSeconds(2);
    private readonly Lock _lock = new();
    private WorkOrderDto? _order;
    private DateTime _started;

    private int Produced => _order is null ? 0 : (int)Math.Min(_order.Quantity, (DateTime.UtcNow - _started) / PartTime);
    private bool Running => _order is not null && Produced < _order.Quantity;

    public MachineReply Submit(WorkOrderDto order)
    {
        lock (_lock)
        {
            if (Running) return new(MachineReplyKind.Rejected, 1, "Makine çalışıyor.", 0);
            _order = order;
            _started = DateTime.UtcNow;
            return new(MachineReplyKind.Accepted, 0, null, 0);
        }
    }

    public MachineReply Reply(int sequence)
    {
        lock (_lock)
        {
            if (_order?.Sequence != sequence) return new(MachineReplyKind.None, null, null, 0);
            return new(Running ? MachineReplyKind.Accepted : MachineReplyKind.Completed, 0, null, Produced);
        }
    }

    public object? Value(string name)
    {
        lock (_lock)
            return name.ToLowerInvariant() switch
            {
                "durum" => Running ? "Çalışıyor" : "Bekliyor",
                "uretilen" => Produced,
                "adet" => _order?.Quantity ?? 0,
                "emir" => _order?.OrderNo,
                "sayac" => Environment.TickCount64 / 1000,
                _ => throw new InvalidOperationException($"Sanal makinede '{name}' yok. Kullanılabilir: durum, uretilen, adet, emir, sayac")
            };
    }
}

public sealed class SimulatedPlcReader(MachineConfig machine) : IPlcReader
{
    public bool IsConnected { get; private set; }
    public Task ConnectAsync(CancellationToken ct) { IsConnected = true; return Task.CompletedTask; }
    public Task<Dictionary<string, object?>> ReadAsync(IReadOnlyList<TagConfig> tags, CancellationToken ct)
        => Task.FromResult(tags.ToDictionary(t => t.Name, t => SimulatedMachine.For(machine.MachineId).Value(t.Address)));
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

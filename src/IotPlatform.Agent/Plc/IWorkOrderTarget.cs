using IotPlatform.Contracts;

namespace IotPlatform.Agent.Plc;

public enum MachineReplyKind { None, Accepted, Completed, Rejected }

/// <summary>Makinenin emre cevabı. None: bu sıra numarasına henüz cevap yok.</summary>
public sealed record MachineReply(MachineReplyKind Kind, int? Code, string? Message, int Produced);

/// <summary>
/// İş emrinin makineye yazılması. Bilerek dar: genel tag yazma yoktur, makine buradan başlatılamaz.
/// Sıra: GetNextSequenceAsync → numara diske kaydedilir → WriteAsync → ReadReplyAsync.
/// </summary>
public interface IWorkOrderTarget : IAsyncDisposable
{
    /// <summary>Makinenin bekleyeceği sıra numarası. Cevaplanmamış emir varsa hata verir.</summary>
    Task<int> GetNextSequenceAsync(CancellationToken ct);
    Task WriteAsync(WorkOrderDto order, int sequence, CancellationToken ct);
    /// <summary>Başlatılmamış emri iptal ister. Numara GetNextSequenceAsync'ten alınır.</summary>
    Task WriteCancelAsync(WorkOrderDto order, int sequence, CancellationToken ct);
    /// <summary>Completed: iptal edildi, Rejected: makine bırakmadı, None: cevap yok.</summary>
    Task<MachineReply> ReadCancelReplyAsync(int sequence, CancellationToken ct);
    /// <summary>Sadece okur; agent yeniden başladığında da güvenle çağrılır.</summary>
    Task<MachineReply> ReadReplyAsync(WorkOrderDto order, int sequence, CancellationToken ct);
}

public static class WorkOrderTargetFactory
{
    /// <summary>Gerçek makineye yazma ancak cihazın yerel ayarında (Agent:OrderWriteMachines) izin varsa açıktır.</summary>
    public static bool CanWrite(MachineConfig m, AgentOptions options) =>
        m.Protocol == PlcProtocol.Simulated || (m.Protocol == PlcProtocol.S7 && options.OrderWriteMachines.Contains(m.MachineId));

    public static IWorkOrderTarget? Create(MachineConfig m, AgentOptions options) => !CanWrite(m, options) ? null
        : m.Protocol == PlcProtocol.S7 ? new S7OrderTarget(new S7DbAccess(m)) : new SimulatedOrderTarget(m.MachineId);
}

public sealed class SimulatedOrderTarget(Guid machineId) : IWorkOrderTarget
{
    private readonly SimulatedMachine _m = SimulatedMachine.For(machineId);
    public Task<int> GetNextSequenceAsync(CancellationToken ct) => Task.FromResult(_m.NextSequence);
    public Task WriteAsync(WorkOrderDto order, int sequence, CancellationToken ct) { _m.Submit(order, sequence); return Task.CompletedTask; }
    public Task<MachineReply> ReadReplyAsync(WorkOrderDto order, int sequence, CancellationToken ct) => Task.FromResult(_m.Reply(sequence));
    public Task WriteCancelAsync(WorkOrderDto order, int sequence, CancellationToken ct) => WriteAsync(order with { Quantity = 0 }, sequence, ct);
    public Task<MachineReply> ReadCancelReplyAsync(int sequence, CancellationToken ct) => Task.FromResult(_m.Reply(sequence));
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

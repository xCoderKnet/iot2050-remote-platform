using IotPlatform.Contracts;

namespace IotPlatform.Agent.Plc;

public enum MachineReplyKind { None, Accepted, Completed, Rejected }

/// <summary>Makinenin emre cevabı. None: bu sıra numarasına henüz cevap yok.</summary>
public sealed record MachineReply(MachineReplyKind Kind, int? Code, string? Message, int Produced);

/// <summary>
/// İş emrinin makineye yazılması. Bilerek dar: genel tag yazma yoktur, makine buradan başlatılamaz.
/// </summary>
public interface IWorkOrderTarget
{
    Task WriteAsync(WorkOrderDto order, string? filePath, CancellationToken ct);
    /// <summary>Sadece okur; agent yeniden başladığında da güvenle çağrılır.</summary>
    Task<MachineReply> ReadReplyAsync(int sequence, CancellationToken ct);
}

public static class WorkOrderTargetFactory
{
    /// <summary>null: bu makineye iş emri yazma yolu yok. S7 ve OPC UA yazma, gerçek makinede onaydan sonra eklenecek.</summary>
    public static IWorkOrderTarget? Create(MachineConfig m) => m.Protocol switch
    {
        PlcProtocol.Simulated => new SimulatedOrderTarget(m.MachineId),
        _ => null
    };
}

public sealed class SimulatedOrderTarget(Guid machineId) : IWorkOrderTarget
{
    private MachineReply? _rejected;

    public Task WriteAsync(WorkOrderDto order, string? filePath, CancellationToken ct)
    {
        var r = SimulatedMachine.For(machineId).Submit(order);
        _rejected = r.Kind == MachineReplyKind.Rejected ? r : null;
        return Task.CompletedTask;
    }

    public Task<MachineReply> ReadReplyAsync(int sequence, CancellationToken ct) =>
        Task.FromResult(_rejected ?? SimulatedMachine.For(machineId).Reply(sequence));
}

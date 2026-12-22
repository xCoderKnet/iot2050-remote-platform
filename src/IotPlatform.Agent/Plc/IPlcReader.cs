using IotPlatform.Contracts;

namespace IotPlatform.Agent.Plc;

/// <summary>PLC okuyucu soyutlaması. S7 ve OPC UA hazır; Modbus TCP sonraki fazda.</summary>
public interface IPlcReader : IAsyncDisposable
{
    bool IsConnected { get; }
    Task ConnectAsync(CancellationToken ct);
    Task<Dictionary<string, object?>> ReadAsync(IReadOnlyList<TagConfig> tags, CancellationToken ct);
}

public static class PlcReaderFactory
{
    public static IPlcReader Create(MachineConfig m, AgentOptions options, ILoggerFactory loggers) => m.Protocol switch
    {
        PlcProtocol.S7 => new S7PlcReader(m),
        PlcProtocol.OpcUa => new OpcUaPlcReader(m, options, loggers),
        PlcProtocol.Simulated => new SimulatedPlcReader(m),
        _ => throw new NotSupportedException($"{m.Protocol} protokolü henüz desteklenmiyor.")
    };
}

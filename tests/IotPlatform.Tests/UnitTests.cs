using IotPlatform.Agent.Plc;
using IotPlatform.Agent.Services;
using IotPlatform.Contracts;
using IotPlatform.Web.Endpoints;
using IotPlatform.Web.Services;

namespace IotPlatform.Tests;

public class SecretsTests
{
    [Fact]
    public void Hash_verifies_only_same_value()
    {
        var token = Secrets.NewToken();
        var hash = Secrets.Hash(token);
        Assert.True(Secrets.Verify(token, hash));
        Assert.False(Secrets.Verify(token + "x", hash));
        Assert.False(Secrets.Verify(token, null));
    }

    [Fact]
    public void Tokens_are_unique_and_url_safe()
    {
        var a = Secrets.NewToken();
        Assert.NotEqual(a, Secrets.NewToken());
        Assert.DoesNotContain('+', a);
        Assert.DoesNotContain('/', a);
    }
}

public class S7ConversionTests
{
    [Fact]
    public void Real_is_decoded_from_dword()
    {
        var bits = (uint)BitConverter.SingleToInt32Bits(23.5f);
        Assert.Equal(23.5, (double)(S7PlcReader.Convert(bits, TagDataType.Real) as double? ?? 0));
    }

    [Theory]
    [InlineData(TagDataType.DInt, 0xFFFFFFFFu, -1)]
    [InlineData(TagDataType.DInt, 1000u, 1000)]
    public void DInt_is_signed(TagDataType type, uint raw, int expected) =>
        Assert.Equal(expected, S7PlcReader.Convert(raw, type));

    [Fact]
    public void Int_is_signed_word() => Assert.Equal((short)-2, S7PlcReader.Convert((ushort)0xFFFE, TagDataType.Int));
}

public class MqttAclTests
{
    private static readonly Guid Device = Guid.NewGuid();
    private static string User => DeviceService.MqttUsername(Device);

    [Fact]
    public void Device_can_publish_only_own_topic()
    {
        Assert.True(MqttAuthEndpoints.IsAllowed(new(User, $"iot/{Device:N}/{Guid.NewGuid():N}", "publish"), "platform"));
        Assert.False(MqttAuthEndpoints.IsAllowed(new(User, $"iot/{Guid.NewGuid():N}/{Guid.NewGuid():N}", "publish"), "platform"));
        Assert.False(MqttAuthEndpoints.IsAllowed(new(User, $"iot/{Device:N}/#", "publish"), "platform"));
        Assert.False(MqttAuthEndpoints.IsAllowed(new(User, "iot/#", "subscribe"), "platform"));
    }

    [Fact]
    public void Platform_can_subscribe_telemetry()
    {
        Assert.True(MqttAuthEndpoints.IsAllowed(new("platform", "iot/+/+", "subscribe"), "platform"));
        Assert.False(MqttAuthEndpoints.IsAllowed(new("platform", "iot/x/y", "publish"), "platform"));
    }
}

public class TopicTests
{
    [Fact]
    public void Telemetry_topic_round_trips()
    {
        var d = Guid.NewGuid();
        var m = Guid.NewGuid();
        Assert.True(TelemetryStore.TryParseTopic(AgentApi.TelemetryTopic(d, m), out var d2, out var m2));
        Assert.Equal(d, d2);
        Assert.Equal(m, m2);
        Assert.False(TelemetryStore.TryParseTopic("iot/bad/topic", out _, out _));
    }
}

public class OutboxTests
{
    [Fact]
    public void Messages_survive_until_removed_and_capacity_is_enforced()
    {
        var path = Path.Combine(Path.GetTempPath(), $"outbox-{Guid.NewGuid():N}.db");
        using (var box = new Outbox(path, 100))
        {
            for (var i = 0; i < 150; i++) box.Enqueue("t", $"{{\"i\":{i}}}");
            Assert.True(box.Count() <= 100);
            var first = box.Peek(1).Single();
            box.Remove(first.Id);
        }
        using (var reopened = new Outbox(path, 100))
            Assert.True(reopened.Count() > 0); // yeniden başlatmada veri kaybolmaz
    }

    [Theory]
    [InlineData("DB1.DBB4", 1, 4)]
    [InlineData("db12.dbd108", 12, 108)]
    [InlineData("DB1.DBX128.0", 1, 128)]
    public void LReal_address_is_parsed(string address, int db, int offset)
        => Assert.Equal((db, offset), S7PlcReader.ParseDbByteAddress(address));

    [Fact]
    public void LReal_is_big_endian_double()
    {
        var bytes = new byte[8];
        System.Buffers.Binary.BinaryPrimitives.WriteDoubleBigEndian(bytes, -123.456);
        Assert.Equal(-123.456, S7PlcReader.LRealFromBigEndian(bytes));
    }
}

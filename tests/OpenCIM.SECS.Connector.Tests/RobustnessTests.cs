using OpenCim.Secs.Connector;
using OpenCim.Secs.Connector.Tests.TestSupport;
using OpenCim.Secs.Contracts;

namespace OpenCim.Secs.Connector.Tests;

/// <summary>
/// M3 协议健壮性测试（需求 §4/§5、验收用例 9/9a/10/11/11a/12/13/16）。
/// </summary>
public sealed class RobustnessTests
{
    [Fact]
    public async Task 用例9_消息长度小于10断链()
    {
        var clock = new ManualTimeProvider();
        await using var context = new ConnectorTestContext(clock, linktestIdle: TimeSpan.FromMinutes(10));
        await context.StartPassiveAsync();
        var (raw, passiveId) = await context.ConnectRawAsync();
        await using var peer = raw;

        // 长度前缀声明 9：小于报文头长度，必须断链。
        await raw.WriteAsync(new byte[] { 0, 0, 0, 9, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, CancellationToken.None);

        var disconnected = await context.WaitForDisconnectAsync(passiveId);
        Assert.Equal(DisconnectReason.ProtocolError, disconnected.Reason);
        Assert.Equal(1, context.Engine.Metrics.ProtocolErrors);
    }

    [Fact]
    public async Task 用例9_消息长度超过上限断链()
    {
        var clock = new ManualTimeProvider();
        await using var context = new ConnectorTestContext(
            clock,
            linktestIdle: TimeSpan.FromMinutes(10),
            maxMessageSize: 1024);
        await context.StartPassiveAsync();
        var (raw, passiveId) = await context.ConnectRawAsync();
        await using var peer = raw;

        // 长度前缀声明 1025：超过 max_message_size，必须断链。
        await raw.WriteAsync(new byte[] { 0, 0, 0x04, 0x01, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 }, CancellationToken.None);

        var disconnected = await context.WaitForDisconnectAsync(passiveId);
        Assert.Equal(DisconnectReason.ProtocolError, disconnected.Reason);
        Assert.Equal(1, context.Engine.Metrics.ProtocolErrors);
    }

    [Fact]
    public async Task 用例9a_控制消息长度不是10断链()
    {
        var clock = new ManualTimeProvider();
        await using var context = new ConnectorTestContext(clock, linktestIdle: TimeSpan.FromMinutes(10));
        await context.StartPassiveAsync();
        var (raw, passiveId) = await context.ConnectRawAsync();
        await using var peer = raw;

        // SType=1（Select.req）却声明 length=11：控制消息不得带正文。
        var bytes = new byte[4 + 11];
        bytes[0] = 0;
        bytes[1] = 0;
        bytes[2] = 0;
        bytes[3] = 11;
        bytes[4] = 0;    // SessionID 高字节
        bytes[5] = 42;   // SessionID 低字节
        bytes[6] = 0;    // W-Bit=0、Stream=0
        bytes[7] = 0;    // Function=0
        bytes[8] = 0;    // PType=0
        bytes[9] = 1;    // SType=Select.req
        bytes[10] = 0;   // SystemBytes 高字节
        bytes[11] = 0;
        bytes[12] = 0;
        bytes[13] = 7;   // SystemBytes 低字节
        bytes[14] = 0xEE; // 多余正文

        await raw.WriteAsync(bytes, CancellationToken.None);

        var disconnected = await context.WaitForDisconnectAsync(passiveId);
        Assert.Equal(DisconnectReason.ProtocolError, disconnected.Reason);
        Assert.Equal(1, context.Engine.Metrics.ProtocolErrors);
    }

    [Fact]
    public async Task 用例10_未选中收到数据帧回Reject4并回抄字段()
    {
        var clock = new ManualTimeProvider();
        await using var context = new ConnectorTestContext(clock, linktestIdle: TimeSpan.FromMinutes(10));
        await context.StartPassiveAsync();
        var (raw, passiveId) = await context.ConnectRawAsync();
        await using var peer = raw;

        // 连接仍是 NOT_SELECTED，直接发数据消息。
        await raw.WriteFrameAsync(
            new HsmsHeader(42, true, 1, 1, 0, 0, 0x0BADF00D),
            new byte[] { 0x01, 0x02, 0x03 });

        var reject = await raw.ReadFrameAsync();
        Assert.Equal((byte)HsmsControlKind.RejectRequest, reject.Header.SType);
        Assert.Equal(42, reject.Header.SessionId);
        Assert.Equal(0x0BADF00Du, reject.Header.SystemBytes);
        Assert.Equal(4, reject.Header.Function); // Entity Not Selected
        Assert.Equal(0, reject.Header.Stream);    // HB2 = 被拒消息的 SType（数据消息为 0）
        Assert.Equal(0, reject.Header.PType);
        Assert.Empty(reject.Body);

        // 连接保持，未断链。
        Assert.True(context.Engine.TryGetConnectionSnapshot(passiveId, out var snapshot));
        Assert.Equal(HsmsState.NotSelected, snapshot.State);
        Assert.DoesNotContain(
            context.Events.Events,
            e => e.EventType == ConnectorEventType.TcpDisconnected && e.ConnId == passiveId);
        Assert.Equal(1, context.Engine.Metrics.RejectedDataFrames);
    }

    [Theory]
    [InlineData(8)]
    [InlineData(10)]
    public async Task 用例11_未定义SType回Reject1(byte undefinedSType)
    {
        var clock = new ManualTimeProvider();
        await using var context = new ConnectorTestContext(clock, linktestIdle: TimeSpan.FromMinutes(10));
        await context.StartPassiveAsync();
        var (raw, passiveId) = await context.ConnectRawAsync();
        await using var peer = raw;

        await raw.WriteFrameAsync(new HsmsHeader(42, false, 0, 0, 0, undefinedSType, 0x33));

        var reject = await raw.ReadFrameAsync();
        Assert.Equal((byte)HsmsControlKind.RejectRequest, reject.Header.SType);
        Assert.Equal(1, reject.Header.Function);          // SType Not Supported
        Assert.Equal(undefinedSType, reject.Header.Stream); // HB2 = 被拒消息的 SType
        Assert.Equal(0x33u, reject.Header.SystemBytes);

        Assert.True(context.Engine.TryGetConnectionSnapshot(passiveId, out var snapshot));
        Assert.Equal(HsmsState.NotSelected, snapshot.State);
    }

    [Fact]
    public async Task 用例11_非零PType回Reject2()
    {
        var clock = new ManualTimeProvider();
        await using var context = new ConnectorTestContext(clock, linktestIdle: TimeSpan.FromMinutes(10));
        await context.StartPassiveAsync();
        var (raw, passiveId) = await context.ConnectRawAsync();
        await using var peer = raw;

        await raw.WriteFrameAsync(new HsmsHeader(42, false, 0, 0, 1, (byte)HsmsControlKind.SelectRequest, 0x44));

        var reject = await raw.ReadFrameAsync();
        Assert.Equal((byte)HsmsControlKind.RejectRequest, reject.Header.SType);
        Assert.Equal(2, reject.Header.Function); // PType Not Supported
        Assert.Equal((byte)HsmsControlKind.SelectRequest, reject.Header.Stream);
        Assert.Equal(0x44u, reject.Header.SystemBytes);

        Assert.True(context.Engine.TryGetConnectionSnapshot(passiveId, out var snapshot));
        Assert.Equal(HsmsState.NotSelected, snapshot.State);
    }

    [Fact]
    public async Task 用例11a_未发Linktest却收LinktestRsp回Reject3()
    {
        var clock = new ManualTimeProvider();
        await using var context = new ConnectorTestContext(clock, linktestIdle: TimeSpan.FromMinutes(10));
        context.Resolver.Devices[ConnectorTestContext.ActiveEndPoint.Address] = context.DeviceId;
        await context.StartPassiveAsync();
        var (raw, passiveId) = await context.ConnectRawAsync();
        await using var peer = raw;
        await SelectRawAsync(context, raw);

        // 没有未决的 Linktest.req，收到 Linktest.rsp 属于「事务未打开」。
        await raw.WriteFrameAsync(
            new HsmsHeader(context.DeviceId, false, 0, 0, 0, (byte)HsmsControlKind.LinktestResponse, 0x55));

        var reject = await raw.ReadFrameAsync();
        Assert.Equal((byte)HsmsControlKind.RejectRequest, reject.Header.SType);
        Assert.Equal(3, reject.Header.Function); // Transaction Not Open
        Assert.Equal((byte)HsmsControlKind.LinktestResponse, reject.Header.Stream);
        Assert.Equal(0x55u, reject.Header.SystemBytes);

        Assert.True(context.Engine.TryGetConnectionSnapshot(passiveId, out var snapshot));
        Assert.Equal(HsmsState.Selected, snapshot.State);
    }

    [Fact]
    public async Task 用例12_SELECTED收到SeparateReq断链并先发HsmsDeselected()
    {
        var clock = new ManualTimeProvider();
        await using var context = new ConnectorTestContext(clock, linktestIdle: TimeSpan.FromMinutes(10));
        context.Resolver.Devices[ConnectorTestContext.ActiveEndPoint.Address] = context.DeviceId;
        await context.StartPassiveAsync();
        var (raw, passiveId) = await context.ConnectRawAsync();
        await using var peer = raw;
        await SelectRawAsync(context, raw);

        await raw.WriteFrameAsync(
            new HsmsHeader(context.DeviceId, false, 0, 0, 0, (byte)HsmsControlKind.SeparateRequest, 0x66));

        var disconnected = await context.WaitForDisconnectAsync(passiveId);
        Assert.Equal(DisconnectReason.PeerClosed, disconnected.Reason);
        var deselected = await context.Events.WaitForEventAsync(ConnectorEventType.HsmsDeselected, passiveId);
        Assert.Equal(DisconnectReason.SeparateReceived, deselected.Reason);

        var events = context.Events.Events.Where(e => e.ConnId == passiveId).ToList();
        Assert.True(
            events.FindIndex(e => e.EventType == ConnectorEventType.TcpDisconnected) >
            events.FindIndex(e => e.EventType == ConnectorEventType.HsmsDeselected),
            "TcpDisconnected 必须是该连接的最后一条事件。");
    }

    [Fact]
    public async Task 用例13_NOT_SELECTED收到SeparateReq忽略连接保持()
    {
        var clock = new ManualTimeProvider();
        await using var context = new ConnectorTestContext(clock, linktestIdle: TimeSpan.FromMinutes(10));
        context.Resolver.Devices[ConnectorTestContext.ActiveEndPoint.Address] = context.DeviceId;
        await context.StartPassiveAsync();
        var (raw, passiveId) = await context.ConnectRawAsync();
        await using var peer = raw;

        await raw.WriteFrameAsync(
            new HsmsHeader(context.DeviceId, false, 0, 0, 0, (byte)HsmsControlKind.SeparateRequest, 0x67));
        await Task.Delay(100);

        Assert.True(context.Engine.TryGetConnectionSnapshot(passiveId, out var snapshot));
        Assert.Equal(HsmsState.NotSelected, snapshot.State);
        Assert.DoesNotContain(
            context.Events.Events,
            e => e.EventType == ConnectorEventType.TcpDisconnected && e.ConnId == passiveId);

        // 连接仍然可用：随后发 Select.req 能正常建立选中。
        await SelectRawAsync(context, raw);
        await context.WaitForStateAsync(passiveId, HsmsState.Selected);
    }

    [Fact]
    public async Task 用例16_同SessionID第二连接按策略回AlreadyActive并断链()
    {
        var clock = new ManualTimeProvider();
        await using var context = new ConnectorTestContext(clock, linktestIdle: TimeSpan.FromMinutes(10));
        context.Resolver.Devices[ConnectorTestContext.ActiveEndPoint.Address] = context.DeviceId;
        await context.StartPassiveAsync();

        var (first, firstConnId) = await context.ConnectRawAsync();
        await using var firstPeer = first;
        await SelectRawAsync(context, first);
        await context.WaitForStateAsync(firstConnId, HsmsState.Selected);

        // 第二条连接自称同一个设备号；策略判定为 Already Active。
        context.Policy.NextSelectStatus = SelectStatus.AlreadyActive;
        var (second, secondConnId) = await context.ConnectRawAsync();
        await using var secondPeer = second;
        await second.WriteFrameAsync(
            new HsmsHeader(context.DeviceId, false, 0, 0, 0, (byte)HsmsControlKind.SelectRequest, 0x21));

        var response = await second.ReadFrameAsync();
        Assert.Equal((byte)HsmsControlKind.SelectResponse, response.Header.SType);
        Assert.Equal((byte)SelectStatus.AlreadyActive, response.Header.Function);

        var disconnected = await context.WaitForDisconnectAsync(secondConnId);
        Assert.Equal(DisconnectReason.SelectRejected, disconnected.Reason);

        // 第一条连接不受影响。
        Assert.True(context.Engine.TryGetConnectionSnapshot(firstConnId, out var snapshot));
        Assert.Equal(HsmsState.Selected, snapshot.State);
    }

    private static async Task SelectRawAsync(ConnectorTestContext context, ITransportConnection raw)
    {
        await raw.WriteFrameAsync(
            new HsmsHeader(context.DeviceId, false, 0, 0, 0, (byte)HsmsControlKind.SelectRequest, 11));
        var response = await raw.ReadFrameAsync();
        Assert.Equal((byte)SelectStatus.Established, response.Header.Function);
    }
}

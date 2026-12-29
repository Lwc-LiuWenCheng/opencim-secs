using System.Net;
using OpenCim.Secs.Contracts;
using OpenCim.Secs.Connector;
using OpenCim.Secs.Connector.Tests.TestSupport;

namespace OpenCim.Secs.Connector.Tests;

/// <summary>控制消息处理（需求 §4、SM-3/SM-4）：Linktest 回显、未定义 SType、未选中数据帧、Separate。</summary>
public sealed class ControlMessageTests
{
    [Fact]
    public async Task LinktestRequest_IsEchoedWithSameSystemBytes()
    {
        await using var context = new ConnectorTestContext();
        context.Resolver.Devices[IPAddress.Loopback] = 42;
        await context.StartPassiveAsync();

        var (raw, _) = await ConnectAndSelectAsync(context);
        await raw.WriteFrameAsync(new HsmsHeader(0xFFFF, false, 0, 0, 0, (byte)HsmsControlKind.LinktestRequest, 0x77));

        var response = await raw.ReadFrameAsync();
        Assert.Equal((byte)HsmsControlKind.LinktestResponse, response.Header.SType);
        Assert.Equal(0xFFFF, response.Header.SessionId);
        Assert.Equal(0x77u, response.Header.SystemBytes);
        await raw.DisposeAsync();
    }

    [Fact]
    public async Task UndefinedSType_IsRejectedWithSTypeNotSupported()
    {
        await using var context = new ConnectorTestContext();
        context.Resolver.Devices[IPAddress.Loopback] = 42;
        await context.StartPassiveAsync();

        var (raw, _) = await ConnectAndSelectAsync(context);
        // SType=8 未定义（§4 控制消息只有 1–7 与 9）。
        await raw.WriteFrameAsync(new HsmsHeader(42, false, 0, 0, 0, 8, 0x88));

        var response = await raw.ReadFrameAsync();
        Assert.Equal((byte)HsmsControlKind.RejectRequest, response.Header.SType);
        Assert.Equal(1, (int)response.Header.Function);
        // Reject 的 HB2 固定为被拒消息的 SType。
        Assert.Equal(8, (int)response.Header.Stream);
        Assert.Equal(0x88u, response.Header.SystemBytes);
        await raw.DisposeAsync();
    }

    [Fact]
    public async Task DataBeforeSelected_IsRejectedWithEntityNotSelected()
    {
        await using var context = new ConnectorTestContext();
        context.Resolver.Devices[IPAddress.Loopback] = 42;
        await context.StartPassiveAsync();

        await using var raw = await context.Network.ConnectAsync(
            ConnectorTestContext.PassiveEndPoint,
            localEndPoint: null,
            CancellationToken.None);
        await context.Events.WaitForEventAsync(ConnectorEventType.TcpConnected);

        // 尚未 Select 就发数据帧（SM-3）。
        await raw.WriteFrameAsync(new HsmsHeader(42, true, 1, 1, 0, 0, 0x99), new byte[] { 0x01 });

        var response = await raw.ReadFrameAsync();
        Assert.Equal((byte)HsmsControlKind.RejectRequest, response.Header.SType);
        Assert.Equal(4, (int)response.Header.Function);
        Assert.Equal(0, (int)response.Header.Stream);
        Assert.Equal(0x99u, response.Header.SystemBytes);
        Assert.Equal(1, context.Engine.Metrics.RejectedDataFrames);

        // 拒绝后连接保持，仍可完成 Select。
        await raw.WriteFrameAsync(new HsmsHeader(42, false, 0, 0, 0, (byte)HsmsControlKind.SelectRequest, 0x9A));
        var selectResponse = await raw.ReadFrameAsync();
        Assert.Equal(0, (int)selectResponse.Header.Function);
        await raw.DisposeAsync();
    }

    [Fact]
    public async Task SeparateRequest_NotifiesDeselectedThenDisconnects()
    {
        await using var context = new ConnectorTestContext();
        context.Resolver.Devices[IPAddress.Loopback] = 42;
        await context.StartPassiveAsync();

        var (raw, passiveId) = await ConnectAndSelectAsync(context);
        await raw.WriteFrameAsync(new HsmsHeader(42, false, 0, 0, 0, (byte)HsmsControlKind.SeparateRequest, 0xA1));

        var deselected = await context.Events.WaitForEventAsync(ConnectorEventType.HsmsDeselected, passiveId);
        Assert.Equal(DisconnectReason.SeparateReceived, deselected.Reason);
        var disconnected = await context.Events.WaitForEventAsync(ConnectorEventType.TcpDisconnected, passiveId);
        Assert.Equal(DisconnectReason.PeerClosed, disconnected.Reason);
        // TcpDisconnected 必须是该连接最后一条事件，且连接已从引擎索引移除（CD-8）。
        var events = context.Events.Events.Where(e => e.ConnId == passiveId).ToList();
        Assert.Equal(ConnectorEventType.TcpDisconnected, events[^1].EventType);
        Assert.False(context.Engine.TryGetConnectionSnapshot(passiveId, out _));
        await raw.DisposeAsync();
    }

    [Fact]
    public async Task ActiveRole_ReceivesSelectRequest_TreatedAsConfigurationError()
    {
        await using var context = new ConnectorTestContext();
        await using var rawListener = await context.Network.ListenAsync(
            ConnectorTestContext.PassiveEndPoint,
            CancellationToken.None);
        var activeId = await context.ConnectActiveAsync();
        await using var server = await rawListener.AcceptAsync(CancellationToken.None);

        var selectRequest = await server.ReadFrameAsync();
        Assert.Equal((byte)HsmsControlKind.SelectRequest, selectRequest.Header.SType);

        // ACTIVE 侧收到 Select.req 属配置错误（B2），回 Reject(SType Not Supported) 且不断链。
        await server.WriteFrameAsync(new HsmsHeader(42, false, 0, 0, 0, (byte)HsmsControlKind.SelectRequest, 0xB1));
        var response = await server.ReadFrameAsync();
        Assert.Equal((byte)HsmsControlKind.RejectRequest, response.Header.SType);
        Assert.Equal(1, (int)response.Header.Function);
        Assert.Equal(1, (int)response.Header.Stream);

        Assert.True(context.Engine.TryGetConnectionSnapshot(activeId, out var snapshot));
        Assert.Equal(HsmsState.NotSelected, snapshot.State);
        Assert.False(snapshot.CloseRequested);
    }

    private static async Task<(ITransportConnection Raw, long PassiveId)> ConnectAndSelectAsync(ConnectorTestContext context)
    {
        var raw = await context.Network.ConnectAsync(
            ConnectorTestContext.PassiveEndPoint,
            localEndPoint: null,
            CancellationToken.None);
        var connected = await context.Events.WaitForEventAsync(ConnectorEventType.TcpConnected);
        await raw.WriteFrameAsync(new HsmsHeader(42, false, 0, 0, 0, (byte)HsmsControlKind.SelectRequest, 0x10));
        var response = await raw.ReadFrameAsync();
        Assert.Equal(0, (int)response.Header.Function);
        await context.Events.WaitForEventAsync(ConnectorEventType.HsmsSelected, connected.ConnId);
        return (raw, connected.ConnId);
    }
}

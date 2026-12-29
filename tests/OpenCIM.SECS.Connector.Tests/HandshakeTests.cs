using System.Net;
using OpenCim.Secs.Contracts;
using OpenCim.Secs.Connector;
using OpenCim.Secs.Connector.Tests.TestSupport;

namespace OpenCim.Secs.Connector.Tests;

public sealed class HandshakeTests
{
    [Fact]
    public async Task Case1_ConnectSelectSendReceiveAndSeparateClose()
    {
        await using var context = new ConnectorTestContext();
        var (activeId, passiveId) = await context.StartPairAsync();

        // 双向数据收发：SType=0，正文原样交付。
        var activeSend = await context.Engine.SendAsync(activeId, stream: 1, function: 1, wBit: true, body: new byte[] { 0x01, 0x02 });
        Assert.Equal(SendStatus.Queued, activeSend.Status);
        var atPassive = await context.Frames.WaitForFrameAsync(f => f.ConnId == passiveId && f.Header.Stream == 1);
        Assert.Equal(new byte[] { 0x01, 0x02 }, atPassive.Body);
        Assert.Equal(activeSend.SystemBytes, atPassive.Header.SystemBytes);
        Assert.True(atPassive.Header.WBit);

        var passiveSend = await context.Engine.SendAsync(
            passiveId,
            stream: 3,
            function: 2,
            wBit: false,
            body: new byte[] { 0x09 },
            systemBytes: 0x1234);
        Assert.Equal(SendStatus.Queued, passiveSend.Status);
        var atActive = await context.Frames.WaitForFrameAsync(f => f.ConnId == activeId && f.Header.Stream == 3);
        Assert.Equal(new byte[] { 0x09 }, atActive.Body);
        Assert.Equal(0x1234u, atActive.Header.SystemBytes);
        Assert.False(atActive.Header.WBit);

        // 主动断开：ACTIVE 发 Separate.req 后关 TCP，事件最后是 TcpDisconnected(ClosedByRequest)。
        Assert.Equal(CloseResult.Accepted, context.Engine.CloseAsync(activeId));
        var activeDisconnected = await context.Events.WaitForEventAsync(ConnectorEventType.TcpDisconnected, activeId);
        Assert.Equal(DisconnectReason.ClosedByRequest, activeDisconnected.Reason);
        var passiveDisconnected = await context.Events.WaitForEventAsync(ConnectorEventType.TcpDisconnected, passiveId);
        Assert.Equal(DisconnectReason.PeerClosed, passiveDisconnected.Reason);

        // LC-2：ACTIVE 侧关闭必须发 Separate.req，PASSIVE 侧据此报 HsmsDeselected(SeparateReceived)。
        var passiveDeselected = context.Events.Events.Single(
            e => e.ConnId == passiveId && e.EventType == ConnectorEventType.HsmsDeselected);
        Assert.Equal(DisconnectReason.SeparateReceived, passiveDeselected.Reason);
    }

    [Fact]
    public async Task Case45_LifecycleEventOrderPerConnection()
    {
        await using var context = new ConnectorTestContext();
        var (activeId, passiveId) = await context.StartPairAsync();

        Assert.Equal(CloseResult.Accepted, context.Engine.CloseAsync(activeId));
        await context.Events.WaitForEventAsync(ConnectorEventType.TcpDisconnected, activeId);
        await context.Events.WaitForEventAsync(ConnectorEventType.TcpDisconnected, passiveId);

        var expected = new[]
        {
            ConnectorEventType.TcpConnected,
            ConnectorEventType.HsmsSelected,
            ConnectorEventType.HsmsDeselected,
            ConnectorEventType.TcpDisconnected,
        };
        Assert.Equal(expected, TypesOf(context, activeId));
        Assert.Equal(expected, TypesOf(context, passiveId));

        var activeDeselected = context.Events.Events.Single(
            e => e.ConnId == activeId && e.EventType == ConnectorEventType.HsmsDeselected);
        Assert.Equal(DisconnectReason.ClosedByRequest, activeDeselected.Reason);

        // TcpDisconnected 必须是最后一条（EV-12/H8）。
        foreach (var connId in new[] { activeId, passiveId })
        {
            var events = context.Events.Events.Where(e => e.ConnId == connId).ToArray();
            Assert.Equal(ConnectorEventType.TcpDisconnected, events[^1].EventType);
        }
    }

    [Fact]
    public async Task Case46_RepeatedSelectDeselectRoundsOnRawActive()
    {
        await using var context = new ConnectorTestContext();
        context.Resolver.Devices[IPAddress.Loopback] = 42;
        await context.StartPassiveAsync();

        await using var raw = await context.Network.ConnectAsync(
            ConnectorTestContext.PassiveEndPoint,
            localEndPoint: null,
            CancellationToken.None);
        var connected = await context.Events.WaitForEventAsync(ConnectorEventType.TcpConnected);
        var passiveId = connected.ConnId;

        for (var round = 0; round < 5; round++)
        {
            var selectSystemBytes = (uint)(0x100 + round);
            await raw.WriteFrameAsync(new HsmsHeader(
                42,
                false,
                0,
                0,
                0,
                (byte)HsmsControlKind.SelectRequest,
                selectSystemBytes));

            var selectResponse = await raw.ReadFrameAsync();
            Assert.Equal((byte)HsmsControlKind.SelectResponse, selectResponse.Header.SType);
            Assert.Equal(0, (int)selectResponse.Header.Function);
            Assert.Equal(selectSystemBytes, selectResponse.Header.SystemBytes);
            Assert.Equal(42, selectResponse.Header.SessionId);
            await context.Events.WaitForEventCountAsync(passiveId, ConnectorEventType.HsmsSelected, round + 1);

            var deselectSystemBytes = (uint)(0x200 + round);
            await raw.WriteFrameAsync(new HsmsHeader(
                42,
                false,
                0,
                0,
                0,
                (byte)HsmsControlKind.DeselectRequest,
                deselectSystemBytes));

            var deselectResponse = await raw.ReadFrameAsync();
            Assert.Equal((byte)HsmsControlKind.DeselectResponse, deselectResponse.Header.SType);
            Assert.Equal(0, (int)deselectResponse.Header.Function);
            Assert.Equal(deselectSystemBytes, deselectResponse.Header.SystemBytes);
            await context.Events.WaitForEventCountAsync(passiveId, ConnectorEventType.HsmsDeselected, round + 1);
        }

        // IDR-6：设备号解析结果缓存到连接，多轮 Select 只查一次。
        Assert.Equal(1, context.Resolver.CallCount);

        await raw.CloseAsync(CancellationToken.None);
        var disconnected = await context.Events.WaitForEventAsync(ConnectorEventType.TcpDisconnected, passiveId);
        Assert.Equal(DisconnectReason.PeerClosed, disconnected.Reason);
    }

    [Fact]
    public async Task Case47_PeerClosesBeforeSelect_OnlyConnectAndDisconnectEvents()
    {
        await using var context = new ConnectorTestContext();
        context.Resolver.Devices[IPAddress.Loopback] = 42;
        await context.StartPassiveAsync();

        await using var raw = await context.Network.ConnectAsync(
            ConnectorTestContext.PassiveEndPoint,
            localEndPoint: null,
            CancellationToken.None);
        var connected = await context.Events.WaitForEventAsync(ConnectorEventType.TcpConnected);

        await raw.CloseAsync(CancellationToken.None);
        var disconnected = await context.Events.WaitForEventAsync(ConnectorEventType.TcpDisconnected, connected.ConnId);
        Assert.Equal(DisconnectReason.PeerClosed, disconnected.Reason);

        Assert.Equal(
            new[] { ConnectorEventType.TcpConnected, ConnectorEventType.TcpDisconnected },
            TypesOf(context, connected.ConnId));
    }

    private static ConnectorEventType[] TypesOf(ConnectorTestContext context, long connId) =>
        [.. context.Events.Events.Where(e => e.ConnId == connId).Select(e => e.EventType)];
}

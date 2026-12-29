using System.Net;
using OpenCim.Secs.Connector;
using OpenCim.Secs.Connector.Tests.TestSupport;

namespace OpenCim.Secs.Connector.Tests;

public sealed class SendTests
{
    [Fact]
    public async Task PrimaryMessage_GetsMonotonicSystemBytes()
    {
        await using var context = new ConnectorTestContext();
        var (activeId, _) = await context.StartPairAsync();

        var first = await context.Engine.SendAsync(activeId, stream: 1, function: 1, wBit: true, body: new byte[] { 0x01 });
        var second = await context.Engine.SendAsync(activeId, stream: 1, function: 1, wBit: true, body: new byte[] { 0x02 });

        Assert.Equal(SendStatus.Queued, first.Status);
        Assert.Equal(SendStatus.Queued, second.Status);
        Assert.NotEqual(first.SystemBytes, second.SystemBytes);
        Assert.True(second.SystemBytes > first.SystemBytes);
    }

    [Fact]
    public async Task ReplyWithoutSystemBytes_IsRejected()
    {
        await using var context = new ConnectorTestContext();
        var (activeId, _) = await context.StartPairAsync();

        var result = await context.Engine.SendAsync(activeId, stream: 1, function: 2, wBit: false, body: ReadOnlyMemory<byte>.Empty);

        Assert.Equal(SendStatus.SystemBytesRequired, result.Status);
        Assert.False(result.IsQueued);
    }

    [Fact]
    public async Task ReplyWithSystemBytes_WritesThemVerbatim()
    {
        await using var context = new ConnectorTestContext();
        var (activeId, passiveId) = await context.StartPairAsync();

        var result = await context.Engine.SendAsync(
            passiveId,
            stream: 1,
            function: 2,
            wBit: false,
            body: new byte[] { 0x55 },
            systemBytes: 42);

        Assert.Equal(SendStatus.Queued, result.Status);
        Assert.Equal(42u, result.SystemBytes);

        var received = await context.Frames.WaitForFrameAsync(f => f.ConnId == activeId && f.Header.Stream == 1);
        Assert.Equal(42u, received.Header.SystemBytes);
        Assert.False(received.Header.WBit);
        Assert.Equal(2, (int)received.Header.Function);
    }

    [Fact]
    public async Task SendBeforeSelected_ReturnsNotSelected()
    {
        await using var context = new ConnectorTestContext();
        context.Resolver.Devices[IPAddress.Loopback] = 42;
        await context.StartPassiveAsync();

        await using var raw = await context.Network.ConnectAsync(
            ConnectorTestContext.PassiveEndPoint,
            localEndPoint: null,
            CancellationToken.None);
        var connected = await context.Events.WaitForEventAsync(ConnectorEventType.TcpConnected);

        var result = await context.Engine.SendAsync(connected.ConnId, stream: 1, function: 1, wBit: true, body: new byte[] { 0x01 });

        Assert.Equal(SendStatus.NotSelected, result.Status);
    }

    [Fact]
    public async Task SendAfterClose_ReturnsClosed()
    {
        await using var context = new ConnectorTestContext();
        var (activeId, _) = await context.StartPairAsync();

        Assert.Equal(CloseResult.Accepted, context.Engine.CloseAsync(activeId));
        await context.Events.WaitForEventAsync(ConnectorEventType.TcpDisconnected, activeId);

        var result = await context.Engine.SendAsync(activeId, stream: 1, function: 1, wBit: true, body: new byte[] { 0x01 });
        Assert.NotEqual(SendStatus.Queued, result.Status);
    }
}

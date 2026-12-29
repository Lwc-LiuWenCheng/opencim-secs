using OpenCim.Secs.Connector;
using OpenCim.Secs.Connector.Tests.TestSupport;

namespace OpenCim.Secs.Connector.Tests;

public sealed class EventSinkIsolationTests
{
    [Fact]
    public async Task ThrowingEventSink_DoesNotBreakConnection()
    {
        await using var context = new ConnectorTestContext();
        context.Events.Inner = new ThrowingEventSink();

        var (activeId, _) = await context.StartPairAsync();
        await ConnectorTestContext.WaitUntilAsync(
            () => context.Engine.Metrics.SinkErrors > 0,
            "等待事件 Sink 异常被计数超时");

        // 连接仍然可用：数据帧照常双向交付。
        var send = await context.Engine.SendAsync(activeId, stream: 1, function: 1, wBit: true, body: new byte[] { 0x42 });
        Assert.Equal(SendStatus.Queued, send.Status);
        await context.Frames.WaitForFrameAsync(f => f.Header.Stream == 1 && f.Body.Length == 1 && f.Body[0] == 0x42);

        Assert.True(context.Engine.TryGetConnectionSnapshot(activeId, out var snapshot));
        Assert.Equal(HsmsState.Selected, snapshot.State);
    }

    [Fact]
    public async Task NullSinks_KeepFullFunctionality()
    {
        var network = new InMemoryTransportNetwork();
        var resolver = new StubDeviceResolver();
        resolver.Devices[ConnectorTestContext.ActiveEndPoint.Address] = 42;

        await using var engine = new HsmsConnectorEngine(new ConnectorEngineOptions
        {
            Transport = network,
            DeviceResolver = resolver,
            EventSink = NullConnectorEventSink.Instance,
            FrameSink = NullConnectorFrameSink.Instance,
        });

        await using var listener = await engine.ListenAsync(new ConnectorOptions
        {
            Role = ConnectorRole.Passive,
            LocalEndPoint = ConnectorTestContext.PassiveEndPoint,
        });
        var activeId = await engine.ConnectAsync(new ConnectorOptions
        {
            Role = ConnectorRole.Active,
            RemoteEndPoint = ConnectorTestContext.PassiveEndPoint,
            LocalEndPoint = ConnectorTestContext.ActiveEndPoint,
            DeviceId = 42,
        });

        await ConnectorTestContext.WaitUntilAsync(
            () => engine.GetConnectionSnapshots().Count == 2
                && engine.GetConnectionSnapshots().All(s => s.State == HsmsState.Selected),
            "等待双端进入 SELECTED 超时");

        var send = await engine.SendAsync(activeId, stream: 1, function: 1, wBit: true, body: new byte[] { 0x01 });
        Assert.Equal(SendStatus.Queued, send.Status);
    }
}

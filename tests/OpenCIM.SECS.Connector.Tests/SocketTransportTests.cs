using System.Net;
using OpenCim.Secs.Connector;
using OpenCim.Secs.Connector.Tests.TestSupport;

namespace OpenCim.Secs.Connector.Tests;

/// <summary>Socket 传输冒烟测试（需求 §2.2 / §8.11：生产传输必须与内存传输同契约可用）。</summary>
public sealed class SocketTransportTests
{
    [Fact]
    public async Task LoopbackPair_SelectsSendsAndCloses()
    {
        var resolver = new StubDeviceResolver();
        var passiveFrames = new RecordingFrameSink();
        resolver.Devices[IPAddress.Loopback] = 42;

        await using var passiveEngine = new HsmsConnectorEngine(new ConnectorEngineOptions
        {
            Transport = new SocketConnectorTransport(),
            DeviceResolver = resolver,
            EventSink = new RecordingEventSink(),
            FrameSink = passiveFrames,
        });
        await using var activeEngine = new HsmsConnectorEngine(new ConnectorEngineOptions
        {
            Transport = new SocketConnectorTransport(),
            EventSink = new RecordingEventSink(),
            FrameSink = new RecordingFrameSink(),
        });

        await using var listener = await passiveEngine.ListenAsync(new ConnectorOptions
        {
            Role = ConnectorRole.Passive,
            LocalEndPoint = new IPEndPoint(IPAddress.Loopback, 0),
        });
        var port = ((IPEndPoint)listener.LocalEndPoint).Port;
        Assert.NotEqual(0, port);

        var activeId = await activeEngine.ConnectAsync(new ConnectorOptions
        {
            Role = ConnectorRole.Active,
            RemoteEndPoint = new IPEndPoint(IPAddress.Loopback, port),
            DeviceId = 42,
        });

        await ConnectorTestContext.WaitUntilAsync(
            () => activeEngine.TryGetConnectionSnapshot(activeId, out var s) && s.State == HsmsState.Selected,
            "等待 ACTIVE 侧经 Socket 传输进入 SELECTED 超时");
        await ConnectorTestContext.WaitUntilAsync(
            () => passiveEngine.GetConnectionSnapshots().Any(s => s.State == HsmsState.Selected),
            "等待 PASSIVE 侧经 Socket 传输进入 SELECTED 超时");

        var send = await activeEngine.SendAsync(activeId, stream: 1, function: 1, wBit: true, body: new byte[] { 0xAB, 0xCD });
        Assert.Equal(SendStatus.Queued, send.Status);

        var received = await passiveFrames.WaitForFrameAsync(f => f.Header.Stream == 1);
        Assert.Equal(new byte[] { 0xAB, 0xCD }, received.Body);
        Assert.Equal(send.SystemBytes, received.Header.SystemBytes);

        Assert.Equal(CloseResult.Accepted, activeEngine.CloseAsync(activeId));
        await ConnectorTestContext.WaitUntilAsync(
            () => passiveEngine.GetConnectionSnapshots().Count == 0,
            "等待 PASSIVE 侧连接因对端关闭而回收超时");
    }
}

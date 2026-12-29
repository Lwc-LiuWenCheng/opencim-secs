using System.Net;
using OpenCim.Secs.Connector;
using OpenCim.Secs.Connector.Tests.TestSupport;

namespace OpenCim.Secs.Connector.Tests;

/// <summary>
/// t5 finding F3（TST-4 / G4）：单连接零配置门面。
/// 只提供角色与端点，其余注入点走默认实现；用内存传输替代 Socket 以便测试。
/// </summary>
public sealed class StandaloneTests
{
    [Fact]
    public async Task ZeroConfigPassiveAndActiveReachSelectedAndExchangeFrame()
    {
        var network = new InMemoryTransportNetwork();
        var passiveEvents = new RecordingEventSink();
        var activeEvents = new RecordingEventSink();
        var frames = new RecordingFrameSink();

        await using var passive = new HsmsStandaloneConnector(new StandaloneConnectorOptions
        {
            Role = ConnectorRole.Passive,
            LocalEndPoint = ConnectorTestContext.PassiveEndPoint,
            Transport = network,
            EventSink = passiveEvents,
            FrameSink = frames,
        });
        await using var active = new HsmsStandaloneConnector(new StandaloneConnectorOptions
        {
            Role = ConnectorRole.Active,
            RemoteEndPoint = ConnectorTestContext.PassiveEndPoint,
            LocalEndPoint = ConnectorTestContext.ActiveEndPoint,
            DeviceId = 42,
            Transport = network,
            EventSink = activeEvents,
        });

        await passive.StartAsync();
        await active.StartAsync();

        var passiveId = await passive.WaitForConnectionAsync();
        var activeId = active.ConnId;
        Assert.True(activeId >= 0);

        var activeSelected = await activeEvents.WaitForEventAsync(ConnectorEventType.HsmsSelected, activeId);
        var passiveSelected = await passiveEvents.WaitForEventAsync(ConnectorEventType.HsmsSelected, passiveId);
        Assert.Equal(42, activeSelected.SessionId);
        Assert.Equal(42, passiveSelected.SessionId);

        var sent = await active.SendAsync(1, 1, wBit: true, new byte[] { 0xAA, 0xBB });
        Assert.True(sent.IsQueued);

        var received = await frames.WaitForFrameAsync(f => f.ConnId == passiveId);
        Assert.Equal((byte)1, received.Header.Stream);
        Assert.Equal((byte)1, received.Header.Function);
        Assert.Equal(new byte[] { 0xAA, 0xBB }, received.Body);

        // 主动断开走统一关闭路径。
        Assert.True(active.Close().IsSuccess());
        await passiveEvents.WaitForEventAsync(ConnectorEventType.TcpDisconnected, passiveId);
        Assert.Equal(HsmsState.NotConnected, passive.State);
    }

    [Fact]
    public async Task PassiveWithoutResolverAcceptsReportedDeviceId()
    {
        var network = new InMemoryTransportNetwork();
        var frames = new RecordingFrameSink();
        await using var passive = new HsmsStandaloneConnector(new StandaloneConnectorOptions
        {
            Role = ConnectorRole.Passive,
            LocalEndPoint = ConnectorTestContext.PassiveEndPoint,
            Transport = network,
            FrameSink = frames,
        });
        await passive.StartAsync();

        await using var peer = await network.ConnectAsync(
            ConnectorTestContext.PassiveEndPoint,
            ConnectorTestContext.ActiveEndPoint,
            CancellationToken.None);
        await peer.SelectAsync(deviceId: 7);

        var passiveId = await passive.WaitForConnectionAsync();
        await ConnectorTestContext.WaitUntilAsync(
            () => passive.Engine.TryGetConnectionSnapshot(passiveId, out var snapshot)
                && snapshot.State == HsmsState.Selected,
            "零配置 PASSIVE 未进入 SELECTED");
        Assert.Equal(7, passive.Engine.TryGetConnectionSnapshot(passiveId, out var final) ? (int)final.SessionId : 0);
    }

    [Fact]
    public async Task ActiveRequiresDeviceIdAndPassiveRequiresLocalEndPoint()
    {
        await Task.CompletedTask;
        Assert.Throws<ArgumentException>(() => new HsmsStandaloneConnector(new StandaloneConnectorOptions
        {
            Role = ConnectorRole.Active,
            RemoteEndPoint = new IPEndPoint(IPAddress.Loopback, 5000),
        }));
        Assert.Throws<ArgumentException>(() => new HsmsStandaloneConnector(new StandaloneConnectorOptions
        {
            Role = ConnectorRole.Active,
            DeviceId = 1,
        }));
        Assert.Throws<ArgumentException>(() => new HsmsStandaloneConnector(new StandaloneConnectorOptions
        {
            Role = ConnectorRole.Passive,
        }));
    }
}

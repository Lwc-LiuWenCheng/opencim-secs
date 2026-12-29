using System.Net;
using OpenCim.Secs.Contracts;
using OpenCim.Secs.Connector;
using OpenCim.Secs.Connector.Tests.TestSupport;

namespace OpenCim.Secs.Connector.Tests;

/// <summary>
/// t5 finding F4：§12 必验用例 42/43/44（SystemBytes 回抄、回绕、Host/设备独立编号空间）。
/// </summary>
public sealed class SystemBytesTests
{
    [Fact]
    public async Task Case42_ReplySystemBytesIsWrittenVerbatimAndNotRenumbered()
    {
        await using var context = new ConnectorTestContext();
        context.Resolver.Devices[ConnectorTestContext.ActiveEndPoint.Address] = context.DeviceId;
        await context.StartPassiveAsync();
        var (peer, passiveId) = await context.ConnectRawAsync();
        await using (peer)
        {
            await peer.SelectAsync();

            // 应答（Function 偶数）必须原样写入上层给出的 SystemBytes。
            var reply = await context.Engine.SendAsync(
                passiveId, 1, 2, wBit: false, new byte[] { 0x01 }, systemBytes: 0x12345678);
            Assert.True(reply.IsQueued);
            Assert.Equal(0x12345678u, reply.SystemBytes);

            var received = await peer.ReadFrameAsync();
            Assert.Equal(0x12345678u, received.Header.SystemBytes);
            Assert.Equal((byte)2, received.Header.Function);

            // 主消息（Function 奇数）仍由组件分配，且不会与回抄值冲突。
            var primary = await context.Engine.SendAsync(passiveId, 1, 1, wBit: true, new byte[] { 0x02 });
            Assert.True(primary.IsQueued);
            Assert.Equal(1u, primary.SystemBytes);
            var primaryFrame = await peer.ReadFrameAsync();
            Assert.Equal(1u, primaryFrame.Header.SystemBytes);
        }
    }

    [Fact]
    public async Task Case43_SystemBytesWrapsFromMaxTo1AndNeverUsesZero()
    {
        await using var context = new ConnectorTestContext(initialSystemBytes: 0xFFFFFFFE);
        context.Resolver.Devices[ConnectorTestContext.ActiveEndPoint.Address] = context.DeviceId;
        await context.StartPassiveAsync();
        var (peer, passiveId) = await context.ConnectRawAsync();
        await using (peer)
        {
            await peer.SelectAsync();

            var first = await context.Engine.SendAsync(passiveId, 1, 1, wBit: true, new byte[] { 0x01 });
            Assert.Equal(0xFFFFFFFFu, first.SystemBytes);
            var firstFrame = await peer.ReadFrameAsync();
            Assert.Equal(0xFFFFFFFFu, firstFrame.Header.SystemBytes);

            // SB-6：0xFFFFFFFF 之后回绕到 1，0 永不使用。
            var second = await context.Engine.SendAsync(passiveId, 1, 1, wBit: true, new byte[] { 0x02 });
            Assert.Equal(1u, second.SystemBytes);
            var secondFrame = await peer.ReadFrameAsync();
            Assert.Equal(1u, secondFrame.Header.SystemBytes);
        }
    }

    [Fact]
    public async Task Case44_HostAndDeviceNumberingSpacesAreIndependent()
    {
        var network = new InMemoryTransportNetwork();
        await using var engine = new HsmsConnectorEngine(new ConnectorEngineOptions
        {
            Transport = network,
            T5ConnectSeparation = TimeSpan.Zero,
        });
        var listenerA = await network.ListenAsync(new IPEndPoint(IPAddress.Loopback, 5101), CancellationToken.None);
        var listenerB = await network.ListenAsync(new IPEndPoint(IPAddress.Loopback, 5102), CancellationToken.None);

        var connA = await engine.ConnectAsync(new ConnectorOptions
        {
            Role = ConnectorRole.Active,
            RemoteEndPoint = new IPEndPoint(IPAddress.Loopback, 5101),
            LocalEndPoint = new IPEndPoint(IPAddress.Parse("10.1.1.5"), 40001),
            DeviceId = 42,
        });
        var connB = await engine.ConnectAsync(new ConnectorOptions
        {
            Role = ConnectorRole.Active,
            RemoteEndPoint = new IPEndPoint(IPAddress.Loopback, 5102),
            LocalEndPoint = new IPEndPoint(IPAddress.Parse("10.1.1.5"), 40002),
            DeviceId = 43,
        });
        Assert.NotEqual(connA, connB);

        var peerA = await listenerA.AcceptAsync(CancellationToken.None);
        var peerB = await listenerB.AcceptAsync(CancellationToken.None);
        await using (peerA)
        await using (peerB)
        {
            // 两条连接各自从 1 开始编号（SB-1：跨连接不共享计数器）。
            var selectA = await peerA.ReadFrameAsync();
            var selectB = await peerB.ReadFrameAsync();
            Assert.Equal((byte)HsmsControlKind.SelectRequest, selectA.Header.SType);
            Assert.Equal((byte)HsmsControlKind.SelectRequest, selectB.Header.SType);
            Assert.Equal(1u, selectA.Header.SystemBytes);
            Assert.Equal(1u, selectB.Header.SystemBytes);
        }
    }
}

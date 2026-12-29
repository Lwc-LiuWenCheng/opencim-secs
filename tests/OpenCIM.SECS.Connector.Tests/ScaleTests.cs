using System.Diagnostics;
using System.Net;
using OpenCim.Secs.Contracts;
using OpenCim.Secs.Connector;
using OpenCim.Secs.Connector.Tests.TestSupport;

namespace OpenCim.Secs.Connector.Tests;

/// <summary>M5 批量运行时与多连接规模（需求 §10/§11；验收用例 20/30/31/54/57）。</summary>
public sealed class ScaleTests
{
    [Fact]
    public async Task Case20_ManyInMemoryConnectionsAllSelectAndExchangeFrames()
    {
        const int count = 200;
        await using var context = new ConnectorTestContext(t5: TimeSpan.Zero);
        context.Resolver.Devices[ConnectorTestContext.ActiveEndPoint.Address] = context.DeviceId;
        await context.StartPassiveAsync();

        var activeIds = new List<long>(count);
        for (var i = 0; i < count; i++)
        {
            activeIds.Add(await context.ConnectActiveAsync());
        }

        await ConnectorTestContext.WaitUntilAsync(
            () => context.Engine.GetConnectionSnapshots().Count(s => s.State == HsmsState.Selected) >= count * 2,
            $"等待 {count * 2} 条连接全部进入 SELECTED 超时",
            TimeSpan.FromSeconds(60));

        for (var i = 0; i < count; i++)
        {
            var result = await context.Engine.SendAsync(
                activeIds[i],
                stream: 1,
                function: 1,
                wBit: true,
                body: new byte[] { (byte)i });
            Assert.Equal(SendStatus.Queued, result.Status);
        }

        await ConnectorTestContext.WaitUntilAsync(
            () => context.Frames.Frames.Count(f => f.Header.Stream == 1) >= count,
            $"等待 {count} 条数据帧全部送达超时",
            TimeSpan.FromSeconds(30));

        Assert.Equal(count, context.Engine.GetConnectionSnapshots().Count(s => s.Role == ConnectorRole.Passive));
        Assert.True(context.Engine.Metrics.ConnectionsOpened >= count * 2);
        Assert.Equal(0, context.Engine.Metrics.FramesDropped);
    }

    [Fact]
    public async Task Case30_MassTimeoutExpiryIsCheapAndComplete()
    {
        const int count = 100;
        var clock = new ManualTimeProvider();
        await using var context = new ConnectorTestContext(clock: clock, t5: TimeSpan.Zero);
        await context.StartPassiveAsync();

        var peers = new List<ITransportConnection>(count);
        var connIds = new List<long>(count);
        for (var i = 0; i < count; i++)
        {
            var (peer, connId) = await context.ConnectRawAsync();
            peers.Add(peer);
            connIds.Add(connId);
        }

        await ConnectorTestContext.WaitUntilAsync(
            () => connIds.All(id => context.Engine.TryGetConnectionSnapshot(id, out var s)
                && (s.ArmedTimeoutMask & (1 << (int)ConnectorTimeoutKind.NotSelected)) != 0),
            "等待全部 PASSIVE 连接登记 T7 超时",
            TimeSpan.FromSeconds(10));

        // 定时器回调只做标记与入队（A6）：100 条连接同时到期应远低于秒级。
        var stopwatch = Stopwatch.StartNew();
        clock.AdvanceSeconds(10);
        stopwatch.Stop();
        Assert.True(
            stopwatch.Elapsed < TimeSpan.FromSeconds(2),
            $"定时器到期回调耗时过长：{stopwatch.Elapsed}");

        await ConnectorTestContext.WaitUntilAsync(
            () => connIds.All(id => context.Events.Events.Any(
                e => e.ConnId == id && e.EventType == ConnectorEventType.TcpDisconnected)),
            "等待全部连接因 T7 到期断链超时",
            TimeSpan.FromSeconds(10));

        Assert.Equal(count, context.Engine.Metrics.Timeouts);
        Assert.All(connIds, id => Assert.Contains(
            context.Events.Events,
            e => e.ConnId == id && e.EventType == ConnectorEventType.TcpDisconnected && e.Reason == DisconnectReason.Timeout));

        foreach (var peer in peers)
        {
            await peer.DisposeAsync();
        }
    }

    [Fact]
    public async Task Case31_HighVolumeOnOneConnectionDoesNotStarveIdleConnection()
    {
        await using var context = new ConnectorTestContext(t5: TimeSpan.Zero);
        var (active1, passive1) = await context.StartPairAsync();

        var active2 = await context.ConnectActiveAsync();
        await context.Events.WaitForEventAsync(ConnectorEventType.HsmsSelected, active2);
        var passive2 = 0L;
        await ConnectorTestContext.WaitUntilAsync(
            () =>
            {
                foreach (var snapshot in context.Engine.GetConnectionSnapshots())
                {
                    if (snapshot.Role == ConnectorRole.Passive
                        && snapshot.ConnId != passive1
                        && snapshot.State == HsmsState.Selected)
                    {
                        passive2 = snapshot.ConnId;
                        return true;
                    }
                }

                return false;
            },
            "等待第二条 PASSIVE 连接进入 SELECTED 超时");

        // 第一条连接高速灌入；第二条连接保持空闲。
        var flood = Task.Run(async () =>
        {
            for (var i = 0; i < 2000; i++)
            {
                var payload = new byte[] { (byte)(i & 0xFF) };
                var result = await context.Engine.SendAsync(
                    active1,
                    stream: 1,
                    function: 1,
                    wBit: true,
                    body: payload);

                // 发送队列有界：满时按背压语义重试，而不是丢帧（BP-4）。
                while (result.Status == SendStatus.QueueFull)
                {
                    await Task.Delay(1);
                    result = await context.Engine.SendAsync(
                        active1,
                        stream: 1,
                        function: 1,
                        wBit: true,
                        body: payload);
                }

                Assert.Equal(SendStatus.Queued, result.Status);
            }
        });

        await Task.Delay(50);

        var stopwatch = Stopwatch.StartNew();
        await context.Engine.SendAsync(active2, stream: 3, function: 3, wBit: true, body: new byte[] { 0x7F });
        var delivered = await context.Frames.WaitForFrameAsync(
            f => f.ConnId == passive2 && f.Header.Stream == 3,
            TimeSpan.FromSeconds(2));
        stopwatch.Stop();

        Assert.Equal(new byte[] { 0x7F }, delivered.Body);
        Assert.True(
            stopwatch.Elapsed < TimeSpan.FromSeconds(1),
            $"空闲连接延迟过长：{stopwatch.Elapsed}");
        Assert.True(context.Engine.TryGetConnectionSnapshot(active2, out var snapshot));
        Assert.Equal(HsmsState.Selected, snapshot.State);

        await flood;
        Assert.Equal(0, context.Engine.Metrics.FramesDropped);
    }

    [Fact]
    public async Task Case54_ResolverFailureDoesNotStopAcceptLoop()
    {
        await using var context = new ConnectorTestContext();
        await context.StartPassiveAsync();

        // 第一条连接：解析器抛异常 → 拒绝并断链，accept 循环不受影响。
        context.Resolver.Throw = true;
        var (first, firstId) = await context.ConnectRawAsync();
        await first.WriteFrameAsync(new HsmsHeader(
            42, false, 0, 0, 0, (byte)HsmsControlKind.SelectRequest, 11));
        var firstResponse = await first.ReadFrameAsync();
        Assert.Equal(SelectStatusCodes.IpUnregistered, firstResponse.Header.Function);
        await context.WaitForDisconnectAsync(firstId);
        Assert.True(context.Engine.Metrics.ResolverFailures >= 1);

        // 第二条连接：解析器恢复正常，仍能正常接入。
        context.Resolver.Throw = false;
        context.Resolver.Devices[ConnectorTestContext.ActiveEndPoint.Address] = context.DeviceId;
        var (second, secondId) = await context.ConnectRawAsync();
        await second.SelectAsync();
        await context.WaitForStateAsync(secondId, HsmsState.Selected);

        await first.DisposeAsync();
        await second.DisposeAsync();
    }

    [Fact]
    public async Task Case57_MultipleListenersWithSameRemoteIpAreIndependent()
    {
        var firstEndPoint = new IPEndPoint(IPAddress.Loopback, 5001);
        var secondEndPoint = new IPEndPoint(IPAddress.Loopback, 5002);
        await using var context = new ConnectorTestContext(t5: TimeSpan.Zero);
        context.Resolver.Devices[ConnectorTestContext.ActiveEndPoint.Address] = context.DeviceId;

        await context.ListenAsync(firstEndPoint);
        await context.ListenAsync(secondEndPoint);

        var (firstPeer, firstId) = await context.ConnectRawAsync(firstEndPoint);
        var (secondPeer, secondId) = await context.ConnectRawAsync(secondEndPoint);
        Assert.NotEqual(firstId, secondId);

        await firstPeer.SelectAsync();
        await secondPeer.SelectAsync();
        await context.WaitForStateAsync(firstId, HsmsState.Selected);
        await context.WaitForStateAsync(secondId, HsmsState.Selected);

        // 同一远端 IP、不同本地端口：按连接独立处理，不得被判为同一设备（NAT 场景）。
        Assert.Equal(2, context.Engine.GetConnectionSnapshots().Count(s => s.Role == ConnectorRole.Passive));
        Assert.Equal(2, context.Resolver.CallCount);

        await firstPeer.DisposeAsync();
        await secondPeer.DisposeAsync();
    }
}

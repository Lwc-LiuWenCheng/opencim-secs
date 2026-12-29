using OpenCim.Secs.Connector;
using OpenCim.Secs.Connector.Tests.TestSupport;

namespace OpenCim.Secs.Connector.Tests;

/// <summary>M4 交付与背压（需求 §8.2/§8.4/§8.8；验收用例 27/28/29/32/49）。</summary>
public sealed class BackpressureTests
{
    [Fact]
    public async Task Case27_SlowPullConsumerBackpressureKeepsEveryFrame()
    {
        // 拉取式有界队列容量只有 2：消费者慢时解析流必须停滞等待，而不是丢帧（BP-1）。
        var queue = new ConnectorFrameQueue(capacity: 2);
        await using var context = new ConnectorTestContext(frameSink: queue);
        var (activeId, passiveId) = await context.StartPairAsync();

        const int total = 200;
        var received = new List<QueuedFrame>();
        var consumer = Task.Run(async () =>
        {
            await foreach (var frame in queue.ReadAllAsync())
            {
                received.Add(frame);
                if (received.Count == total)
                {
                    break;
                }

                // 每 10 帧停顿一次即可稳定制造慢消费者，避免高并发测试下线程池调度把 200 次
                // 单帧延迟放大成秒级等待。
                if (received.Count % 10 == 0)
                {
                    await Task.Delay(1);
                }
            }
        });

        for (var i = 0; i < total; i++)
        {
            var result = await context.Engine.SendAsync(
                activeId,
                stream: 1,
                function: (byte)(i % 2 == 0 ? 1 : 3),
                wBit: true,
                body: new byte[] { (byte)i });
            Assert.Equal(SendStatus.Queued, result.Status);
        }

        await consumer.WaitAsync(TimeSpan.FromSeconds(20));

        Assert.Equal(total, received.Count);
        Assert.Equal(0, context.Engine.Metrics.FramesDropped);
        Assert.Equal(total, context.Engine.Metrics.FramesDelivered);
        Assert.Equal((byte)0, received[0].Body[0]);
        Assert.Equal((byte)(total - 1), received[^1].Body[0]);
        Assert.True(context.Engine.TryGetConnectionSnapshot(passiveId, out var snapshot));
        Assert.Equal(HsmsState.Selected, snapshot.State);
    }

    [Fact]
    public async Task Case28_PendingFramesAreDeliveredBeforeDisconnectedEvent()
    {
        var order = new List<string>();
        await using var context = new ConnectorTestContext();
        context.Resolver.Devices[ConnectorTestContext.ActiveEndPoint.Address] = context.DeviceId;
        context.Events.Inner = new OrderSink(order);
        context.Frames.Inner = new OrderSink(order);
        await context.StartPassiveAsync();

        var (peer, passiveId) = await context.ConnectRawAsync();
        await peer.SelectAsync();
        await context.WaitForStateAsync(passiveId, HsmsState.Selected);

        for (var i = 0; i < 5; i++)
        {
            await peer.WriteFrameAsync(
                new HsmsHeader(42, true, 1, (byte)(i + 1), 0, 0, (uint)(100 + i)),
                new byte[] { (byte)i });
        }

        await context.Frames.WaitForFrameAsync(f => f.ConnId == passiveId && f.Header.SystemBytes == 104);
        await peer.DisposeAsync();

        var disconnected = await context.Events.WaitForEventAsync(ConnectorEventType.TcpDisconnected, passiveId);
        Assert.Equal(DisconnectReason.PeerClosed, disconnected.Reason);
        Assert.Equal(5, context.Frames.Frames.Count(f => f.ConnId == passiveId));

        // 记录型 Sink 先入表后转发 Inner，这里等到顺序表也看到断开事件，再断言它排在最后。
        await ConnectorTestContext.WaitUntilAsync(
            () =>
            {
                lock (order)
                {
                    return order.Count > 0 && order[^1] == "event:TcpDisconnected";
                }
            },
            "等待 TcpDisconnected 成为顺序表中的最后一条");

        string[] snapshot;
        lock (order)
        {
            snapshot = [.. order];
        }

        // DC-1/EV-12：5 条数据帧全部交付完毕后，TcpDisconnected 才是最后一条。
        Assert.Equal(5, snapshot.Count(entry => entry == "frame"));
        Assert.Equal("event:TcpDisconnected", snapshot[^1]);
    }

    [Fact]
    public async Task Case49_PullQueueDeliversPendingFramesBeforeClose()
    {
        var queue = new ConnectorFrameQueue(capacity: 8);
        await using var context = new ConnectorTestContext(frameSink: queue);
        context.Resolver.Devices[ConnectorTestContext.ActiveEndPoint.Address] = context.DeviceId;
        await context.StartPassiveAsync();

        var (peer, passiveId) = await context.ConnectRawAsync();
        await peer.SelectAsync();
        await context.WaitForStateAsync(passiveId, HsmsState.Selected);

        for (var i = 0; i < 5; i++)
        {
            await peer.WriteFrameAsync(
                new HsmsHeader(42, true, 1, 1, 0, 0, (uint)(200 + i)),
                new byte[] { (byte)i });
        }

        await peer.DisposeAsync();
        var disconnected = await context.Events.WaitForEventAsync(ConnectorEventType.TcpDisconnected, passiveId);

        var delivered = new List<QueuedFrame>();
        for (var i = 0; i < 5; i++)
        {
            delivered.Add(await queue.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5)));
        }

        await ConnectorTestContext.WaitUntilAsync(() => queue.Count == 0, "队列应在断链后清空");

        Assert.Equal(DisconnectReason.PeerClosed, disconnected.Reason);
        Assert.Equal(5, delivered.Count);
        Assert.Equal(new byte[] { 4 }, delivered[^1].Body);
        Assert.Equal(0, context.Engine.Metrics.FramesDropped);
    }

    [Fact]
    public async Task Case29_ThrowingFrameSinkDisconnectsWithLocalError()
    {
        await using var context = new ConnectorTestContext(frameSink: new ThrowingFrameSink());
        var (activeId, passiveId) = await context.StartPairAsync();

        await context.Engine.SendAsync(activeId, stream: 1, function: 1, wBit: true, body: new byte[] { 0x01 });

        var disconnected = await context.Events.WaitForEventAsync(ConnectorEventType.TcpDisconnected, passiveId);
        Assert.Equal(DisconnectReason.LocalError, disconnected.Reason);
        Assert.True(context.Engine.Metrics.CallbackErrors >= 1);
        Assert.Equal(0, context.Engine.Metrics.FramesDelivered);
    }

    [Fact]
    public async Task Case32_BufferOverPerConnectionLimitDisconnectsInsteadOfDropping()
    {
        // 消费者完全不读：接收缓冲超过每连接上限必须断链（BP-2），而不是悄悄丢帧。
        var queue = new ConnectorFrameQueue(capacity: 1);
        await using var context = new ConnectorTestContext(frameSink: queue, maxBufferedBytes: 16 * 1024);
        context.Resolver.Devices[ConnectorTestContext.ActiveEndPoint.Address] = context.DeviceId;
        await context.StartPassiveAsync();

        var (peer, passiveId) = await context.ConnectRawAsync();
        await peer.SelectAsync();
        await context.WaitForStateAsync(passiveId, HsmsState.Selected);

        // 一次写入约 100KB（1000 帧 × 100 字节正文），远超每连接 16KB 上限。
        var payload = new byte[100];
        var frames = new MemoryStream();
        for (var i = 0; i < 1000; i++)
        {
            var frame = HsmsHeaderCodec.BuildFrame(
                new HsmsHeader(42, true, 1, 1, 0, 0, (uint)(1000 + i)),
                payload);
            frames.Write(frame);
        }

        try
        {
            await peer.WriteAsync(frames.ToArray(), CancellationToken.None).AsTask().WaitAsync(TimeSpan.FromSeconds(10));
        }
        catch (IOException)
        {
            // 断链后对端写入失败属预期。
        }

        var disconnected = await context.Events.WaitForEventAsync(
            ConnectorEventType.TcpDisconnected,
            passiveId,
            TimeSpan.FromSeconds(10));
        Assert.Equal(DisconnectReason.LocalError, disconnected.Reason);
        Assert.True(context.Engine.Metrics.BufferOverflows >= 1);
        Assert.Equal(0, context.Engine.Metrics.FramesDropped);
    }

    [Fact]
    public async Task PullQueueCopiesBodyAndSupportsSingleRead()
    {
        var queue = new ConnectorFrameQueue(capacity: 4);
        await using var context = new ConnectorTestContext(frameSink: queue);
        var (activeId, passiveId) = await context.StartPairAsync();

        await context.Engine.SendAsync(activeId, stream: 1, function: 1, wBit: true, body: new byte[] { 0xAA, 0xBB });

        var frame = await queue.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(passiveId, frame.ConnId);
        Assert.Equal(new byte[] { 0xAA, 0xBB }, frame.Body);
        Assert.Equal(0, context.Engine.Metrics.FramesDropped);
    }

    /// <summary>把帧/事件按发生顺序记录到共享列表，用于断言 Disconnected 一定是最后一条。</summary>
    private sealed class OrderSink(List<string> order) : IConnectorEventSink, IConnectorFrameSink
    {
        public void OnEvent(in ConnectorEvent connectorEvent)
        {
            lock (order)
            {
                order.Add($"event:{connectorEvent.EventType}");
            }
        }

        public bool OnFrame(in InboundFrame frame)
        {
            lock (order)
            {
                order.Add("frame");
            }

            return true;
        }
    }
}

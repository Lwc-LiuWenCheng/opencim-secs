using System.Buffers;
using System.IO.Pipelines;
using System.Net;
using OpenCim.Secs.Connector;
using OpenCim.Secs.Connector.Tests.TestSupport;

namespace OpenCim.Secs.Connector.Tests;

/// <summary>M7 主动断开与资源归还（需求 §7 / 用例 17/18/59–66）。</summary>
public sealed class CloseTests
{
    [Fact]
    public async Task Case59_CloseInSelectedEmitsClosedByRequest()
    {
        await using var context = new ConnectorTestContext(t5: TimeSpan.Zero);
        var (activeId, passiveId) = await context.StartPairAsync();

        Assert.Equal(CloseResult.Accepted, context.Engine.CloseAsync(activeId));

        var disconnected = await context.WaitForDisconnectAsync(activeId);
        Assert.Equal(DisconnectReason.ClosedByRequest, disconnected.Reason);

        var activeEvents = context.Events.Events.Where(e => e.ConnId == activeId).ToList();
        var deselectIndex = activeEvents.FindIndex(e => e.EventType == ConnectorEventType.HsmsDeselected);
        var disconnectIndex = activeEvents.FindIndex(e => e.EventType == ConnectorEventType.TcpDisconnected);
        Assert.True(deselectIndex >= 0, "SELECTED 关闭必须先发 HsmsDeselected。");
        Assert.True(deselectIndex < disconnectIndex, "TcpDisconnected 必须是最后一条事件。");
        Assert.Equal(DisconnectReason.ClosedByRequest, activeEvents[deselectIndex].Reason);

        // 对端收到 Separate.req 后按 PeerClosed 收敛。
        var passiveDisconnected = await context.WaitForDisconnectAsync(passiveId);
        Assert.Equal(DisconnectReason.PeerClosed, passiveDisconnected.Reason);
        Assert.Equal(DisconnectReason.SeparateReceived, context.Events.Events
            .Single(e => e.ConnId == passiveId && e.EventType == ConnectorEventType.HsmsDeselected).Reason);
    }

    [Fact]
    public async Task Case60_CloseInNotSelectedStillCloses()
    {
        await using var context = new ConnectorTestContext(t5: TimeSpan.Zero);
        await context.StartPassiveAsync();
        var (_, passiveId) = await context.ConnectRawAsync();
        await context.WaitForStateAsync(passiveId, HsmsState.NotSelected);

        Assert.Equal(CloseResult.Accepted, context.Engine.CloseAsync(passiveId));
        var disconnected = await context.WaitForDisconnectAsync(passiveId);
        Assert.Equal(DisconnectReason.ClosedByRequest, disconnected.Reason);
        Assert.DoesNotContain(
            context.Events.Events,
            e => e.ConnId == passiveId && e.EventType == ConnectorEventType.HsmsDeselected);
    }

    [Fact]
    public async Task Case61_CloseIsIdempotentForEveryState()
    {
        await using var context = new ConnectorTestContext(t5: TimeSpan.Zero);

        // 从未连接：视为已关闭（CD-1），不抛异常。
        Assert.Equal(CloseResult.AlreadyClosed, context.Engine.CloseAsync(987_654));

        var (activeId, _) = await context.StartPairAsync();
        Assert.Equal(CloseResult.Accepted, context.Engine.CloseAsync(activeId));

        // 正在关闭 / 已关闭：都返回成功语义。
        var second = context.Engine.CloseAsync(activeId);
        Assert.True(second.IsSuccess());

        await context.WaitForConnectionGoneAsync(activeId);
        Assert.Equal(CloseResult.AlreadyClosed, context.Engine.CloseAsync(activeId));
        Assert.True(await context.Engine.WaitForClosedAsync(activeId));
    }

    [Fact]
    public async Task Case62_CloseInsideEventSinkDoesNotDeadlock()
    {
        await using var context = new ConnectorTestContext(t5: TimeSpan.Zero);
        context.Resolver.Devices[ConnectorTestContext.ActiveEndPoint.Address] = context.DeviceId;
        await context.StartPassiveAsync();

        long? closingId = null;
        context.Events.Inner = new CallbackEventSink(e =>
        {
            if (e.EventType == ConnectorEventType.TcpConnected && e.Role == ConnectorRole.Active)
            {
                closingId = e.ConnId;
                // 需求 CD-7/J4：Sink 内只投递关闭，不等待；返回即证明不死锁。
                context.Engine.CloseAsync(e.ConnId);
            }
        });

        var activeId = await context.ConnectActiveAsync();
        var disconnected = await context.WaitForDisconnectAsync(activeId);
        Assert.Equal(DisconnectReason.ClosedByRequest, disconnected.Reason);
        Assert.Equal(activeId, closingId);
    }

    [Fact]
    public async Task Case63_DeviceLeaseReleasedBeforeTcpDisconnected()
    {
        var order = new OrderLog();
        await using var context = new ConnectorTestContext(t5: TimeSpan.Zero);
        context.Lease.OnRelease = (_, deviceId) => order.Add($"lease:{deviceId}");
        context.Events.Inner = new CallbackEventSink(e =>
        {
            if (e.EventType == ConnectorEventType.TcpDisconnected)
            {
                order.Add("event:TcpDisconnected");
            }
        });

        var (activeId, _) = await context.StartPairAsync();
        Assert.Equal(CloseResult.Accepted, context.Engine.CloseAsync(activeId));
        await context.WaitForDisconnectAsync(activeId);
        await ConnectorTestContext.WaitUntilAsync(
            () => order.Contains("event:TcpDisconnected"),
            "等待断链事件超时");

        var entries = order.Snapshot();
        var leaseIndex = entries.ToList().IndexOf("lease:42");
        var eventIndex = entries.ToList().IndexOf("event:TcpDisconnected");
        Assert.True(leaseIndex >= 0, "关闭时必须释放设备号占用。");
        Assert.True(leaseIndex < eventIndex, "设备号释放必须早于 TcpDisconnected（LC-8/CD-8）。");
        Assert.Contains(context.Lease.Releases, r => r.DeviceId == 42);
    }

    [Fact]
    public async Task Case64_DeviceIndexReleaseEnablesCf2()
    {
        var index = new DeviceIndex();
        await using var context = new ConnectorTestContext(t5: TimeSpan.Zero);
        context.Lease.OnRelease = (_, deviceId) => index.Release(deviceId);
        var policy = new IndexedPolicy(index);
        context.Policy.NextSelectStatus = SelectStatus.Established;

        // 用带索引的准入策略替换引擎策略：索引被占用时回 AlreadyActive（模拟 CF1 尚未释放）。
        await using var engine = new HsmsConnectorEngine(new ConnectorEngineOptions
        {
            Transport = context.Network,
            DeviceResolver = context.Resolver,
            Policy = policy,
            EventSink = context.Events,
            FrameSink = context.Frames,
            DeviceLease = context.Lease,
            T5ConnectSeparation = TimeSpan.Zero,
            T6ControlTransaction = TimeSpan.FromSeconds(5),
        });
        context.Resolver.Devices[ConnectorTestContext.ActiveEndPoint.Address] = context.DeviceId;
        await engine.ListenAsync(new ConnectorOptions
        {
            Role = ConnectorRole.Passive,
            LocalEndPoint = ConnectorTestContext.PassiveEndPoint,
        });

        var cf1 = await engine.ConnectAsync(new ConnectorOptions
        {
            Role = ConnectorRole.Active,
            RemoteEndPoint = ConnectorTestContext.PassiveEndPoint,
            LocalEndPoint = ConnectorTestContext.ActiveEndPoint,
            DeviceId = context.DeviceId,
        });
        await context.Events.WaitForEventAsync(ConnectorEventType.HsmsSelected, cf1);
        Assert.True(index.IsBusy(context.DeviceId), "CF1 建链后应持有设备号索引。");

        // CF1 未释放前，CF2 的 Select 必须被 1（Already Active）拒绝并断链。
        var cf2 = await engine.ConnectAsync(new ConnectorOptions
        {
            Role = ConnectorRole.Active,
            RemoteEndPoint = ConnectorTestContext.PassiveEndPoint,
            LocalEndPoint = ConnectorTestContext.ActiveEndPoint,
            DeviceId = context.DeviceId,
        });
        var cf2Disconnected = await context.Events.WaitForEventAsync(ConnectorEventType.TcpDisconnected, cf2);
        Assert.Equal(DisconnectReason.SelectRejected, cf2Disconnected.Reason);

        // 关闭 CF1：释放索引早于 TcpDisconnected，之后 CF2 才能 Select。
        Assert.Equal(CloseResult.Accepted, engine.CloseAsync(cf1));
        await context.Events.WaitForEventAsync(ConnectorEventType.TcpDisconnected, cf1);
        Assert.False(index.IsBusy(context.DeviceId), "关闭后设备号索引必须已释放。");

        var cf3 = await engine.ConnectAsync(new ConnectorOptions
        {
            Role = ConnectorRole.Active,
            RemoteEndPoint = ConnectorTestContext.PassiveEndPoint,
            LocalEndPoint = ConnectorTestContext.ActiveEndPoint,
            DeviceId = context.DeviceId,
        });
        await context.Events.WaitForEventAsync(ConnectorEventType.HsmsSelected, cf3);
    }

    [Fact]
    public async Task Case66_ConcurrentCloseIsIdempotent()
    {
        await using var context = new ConnectorTestContext(t5: TimeSpan.Zero);
        var (activeId, _) = await context.StartPairAsync();

        var results = await Task.WhenAll(
            Enumerable.Range(0, 10).Select(_ => Task.Run(() => context.Engine.CloseAsync(activeId))));

        Assert.All(results, r => Assert.True(r.IsSuccess()));
        Assert.Equal(1, results.Count(r => r == CloseResult.Accepted));
        await context.WaitForDisconnectAsync(activeId);
        await context.WaitForConnectionGoneAsync(activeId);

        Assert.Single(
            context.Events.Events,
            e => e.ConnId == activeId && e.EventType == ConnectorEventType.TcpDisconnected);
    }

    [Fact]
    public async Task Case17_CloseCompletesWhenSendQueueIsStuck()
    {
        var network = new InMemoryTransportNetwork();
        var blocking = new BlockingWriteTransport(network);
        var clock = TimeProvider.System;
        var resolver = new StubDeviceResolver();
        resolver.Devices[ConnectorTestContext.ActiveEndPoint.Address] = 42;
        var passiveEvents = new RecordingEventSink();
        var passiveFrames = new RecordingFrameSink();
        var closeTimeout = TimeSpan.FromMilliseconds(300);

        await using var passiveEngine = new HsmsConnectorEngine(new ConnectorEngineOptions
        {
            Transport = network,
            Clock = clock,
            DeviceResolver = resolver,
            Policy = new ScriptedPolicy(),
            EventSink = passiveEvents,
            FrameSink = passiveFrames,
            T5ConnectSeparation = TimeSpan.Zero,
        });
        await using var activeEngine = new HsmsConnectorEngine(new ConnectorEngineOptions
        {
            Transport = blocking,
            Clock = clock,
            Policy = new ScriptedPolicy(),
            EventSink = new RecordingEventSink(),
            FrameSink = new RecordingFrameSink(),
            T5ConnectSeparation = TimeSpan.Zero,
            SendQueueCapacity = 4,
            CloseTimeout = closeTimeout,
        });

        await passiveEngine.ListenAsync(new ConnectorOptions
        {
            Role = ConnectorRole.Passive,
            LocalEndPoint = ConnectorTestContext.PassiveEndPoint,
        });
        var activeId = await activeEngine.ConnectAsync(new ConnectorOptions
        {
            Role = ConnectorRole.Active,
            RemoteEndPoint = ConnectorTestContext.PassiveEndPoint,
            LocalEndPoint = ConnectorTestContext.ActiveEndPoint,
            DeviceId = 42,
        });
        await passiveEvents.WaitForEventAsync(ConnectorEventType.HsmsSelected);

        // 对端不再接收：写循环卡在 WriteAsync 上，发送队列被灌满。
        blocking.LastConnection!.BlockWrites = true;
        for (var i = 0; i < 16; i++)
        {
            var result = await activeEngine.SendAsync(activeId, 1, 1, true, new byte[] { 1, 2, 3 });
            if (!result.IsQueued)
            {
                break;
            }
        }

        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        Assert.Equal(CloseResult.Accepted, activeEngine.CloseAsync(activeId));
        var disconnected = await activeEngine.WaitForClosedAsync(activeId, TimeSpan.FromSeconds(5));
        stopwatch.Stop();

        Assert.True(disconnected);
        Assert.True(
            stopwatch.Elapsed < closeTimeout + closeTimeout + TimeSpan.FromSeconds(1),
            $"关闭应在 close_timeout 预算内完成，实际 {stopwatch.Elapsed}。");
    }

    [Fact]
    public async Task Case18_RepeatedOpenCloseDoesNotLeak()
    {
        await using var context = new ConnectorTestContext(t5: TimeSpan.Zero);
        context.Resolver.Devices[ConnectorTestContext.ActiveEndPoint.Address] = context.DeviceId;
        await context.StartPassiveAsync();

        var baseline = GC.GetTotalMemory(forceFullCollection: true);
        const int iterations = 1000;
        long lastPassiveConnId = 0;
        for (var i = 0; i < iterations; i++)
        {
            var activeId = await context.ConnectActiveAsync();

            // F1：只看本轮新连接的事件（ConnId 单调递增），否则会命中上一轮已关闭的旧连接。
            var passiveSelected = await context.Events.WaitForAfterAsync(
                lastPassiveConnId,
                e => e.EventType == ConnectorEventType.HsmsSelected && e.Role == ConnectorRole.Passive);
            lastPassiveConnId = passiveSelected.ConnId;
            var passiveId = passiveSelected.ConnId;

            Assert.Equal(CloseResult.Accepted, context.Engine.CloseAsync(activeId));
            await context.WaitForClosedAsync(activeId);
            await context.WaitForClosedAsync(passiveId);
        }

        await ConnectorTestContext.WaitUntilAsync(
            () => context.Engine.GetConnectionSnapshots().Count == 0,
            "反复开关后仍有连接残留",
            TimeSpan.FromSeconds(10));

        // F1：accept 侧可能晚于 ACTIVE 侧完成登记，断言前再等 opened 到本轮总量。
        await ConnectorTestContext.WaitUntilAsync(
            () => context.Engine.Metrics.ConnectionsOpened == iterations * 2,
            "ConnectionsOpened 未达到本轮总量",
            TimeSpan.FromSeconds(10));

        Assert.Equal(0, context.Engine.Metrics.ActiveConnections);
        Assert.Equal(iterations * 2, context.Engine.Metrics.ConnectionsOpened);
        Assert.Equal(iterations * 2, context.Engine.Metrics.ConnectionsClosed);
        Assert.Equal(0, context.Engine.CountArmedTimeoutSlots());

        var after = GC.GetTotalMemory(forceFullCollection: true);
        Assert.True(
            after - baseline < 32L * 1024 * 1024,
            $"反复开关 1000 次后托管内存增长过大：{after - baseline} 字节。");
    }

    [Fact]
    public async Task MetricsExposeConnectionFrameAndTimerState()
    {
        await using var context = new ConnectorTestContext(t5: TimeSpan.Zero);
        var (activeId, _) = await context.StartPairAsync();

        Assert.Equal(2, context.Engine.Metrics.ActiveConnections);
        Assert.Equal(2, context.Engine.GetStateCounts()[HsmsState.Selected]);
        Assert.True(context.Engine.CountArmedTimeoutSlots() >= 2);

        for (var i = 0; i < 3; i++)
        {
            var sent = await context.Engine.SendAsync(activeId, 1, 1, true, new byte[] { 0x01 });
            Assert.True(sent.IsQueued);
        }

        await ConnectorTestContext.WaitUntilAsync(
            () => context.Frames.Frames.Count(f => f.ConnId != activeId) >= 3,
            "等待被动侧收到 3 帧超时");
        Assert.True(context.Engine.Metrics.FramesSent >= 4);
        Assert.True(context.Engine.Metrics.FramesReceived >= 3);

        Assert.Equal(2, context.Engine.Metrics.ActiveConnections);
        Assert.Equal(CloseResult.Accepted, context.Engine.CloseAsync(activeId));
        await context.WaitForClosedAsync(activeId);
        Assert.Equal(1, context.Engine.Metrics.GetDisconnectCount(DisconnectReason.ClosedByRequest));

        // Separate.req 让对端也收敛，最终连接数归零。
        await context.WaitForConnectionGoneAsync(activeId);
        await ConnectorTestContext.WaitUntilAsync(
            () => context.Engine.Metrics.ActiveConnections == 0,
            "主动断开后连接数应归零");
        Assert.Equal(0, context.Engine.Metrics.ActiveConnections);
    }

    private sealed class CallbackEventSink : IConnectorEventSink
    {
        private readonly Action<ConnectorEvent> _callback;

        public CallbackEventSink(Action<ConnectorEvent> callback) => _callback = callback;

        public void OnEvent(in ConnectorEvent connectorEvent) => _callback(connectorEvent);
    }

    private sealed class OrderLog
    {
        private readonly List<string> _entries = [];

        public void Add(string entry)
        {
            lock (_entries)
            {
                _entries.Add(entry);
            }
        }

        public bool Contains(string entry)
        {
            lock (_entries)
            {
                return _entries.Contains(entry);
            }
        }

        public IReadOnlyList<string> Snapshot()
        {
            lock (_entries)
            {
                return _entries.ToArray();
            }
        }
    }

    private sealed class DeviceIndex
    {
        private readonly object _gate = new();
        private readonly HashSet<ushort> _busy = [];

        public bool IsBusy(ushort deviceId)
        {
            lock (_gate)
            {
                return _busy.Contains(deviceId);
            }
        }

        public bool TryAcquire(ushort deviceId)
        {
            lock (_gate)
            {
                return _busy.Add(deviceId);
            }
        }

        public void Release(ushort deviceId)
        {
            lock (_gate)
            {
                _busy.Remove(deviceId);
            }
        }
    }

    /// <summary>准入策略 + 设备号索引（模拟 CF1/CF2 迁移，需求用例 64）。</summary>
    private sealed class IndexedPolicy : IConnectorPolicy
    {
        private readonly DeviceIndex _index;

        public IndexedPolicy(DeviceIndex index) => _index = index;

        public SelectStatus EvaluateSelectRequest(in SelectRequestContext context) =>
            _index.TryAcquire(context.ResolvedDeviceId) ? SelectStatus.Established : SelectStatus.AlreadyActive;

        public SelectRejectAction OnSelectRejected(in SelectRejectedContext context) => SelectRejectAction.Disconnect;
    }

    /// <summary>ACTIVE 侧传输包装：可让写操作挂起（模拟对端不收）。</summary>
    private sealed class BlockingWriteTransport : IConnectorTransport
    {
        private readonly InMemoryTransportNetwork _inner;

        public BlockingWriteTransport(InMemoryTransportNetwork inner) => _inner = inner;

        public BlockingWriteConnection? LastConnection { get; private set; }

        public async ValueTask<ITransportConnection> ConnectAsync(
            EndPoint remote,
            EndPoint? local,
            CancellationToken cancellationToken)
        {
            var connection = await _inner.ConnectAsync(remote, local, cancellationToken);
            LastConnection = new BlockingWriteConnection(connection);
            return LastConnection;
        }

        public ValueTask<ITransportListener> ListenAsync(EndPoint local, CancellationToken cancellationToken) =>
            _inner.ListenAsync(local, cancellationToken);
    }

    private sealed class BlockingWriteConnection : ITransportConnection
    {
        private readonly ITransportConnection _inner;
        private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public BlockingWriteConnection(ITransportConnection inner) => _inner = inner;

        public volatile bool BlockWrites;

        public EndPoint LocalEndPoint => _inner.LocalEndPoint;

        public EndPoint RemoteEndPoint => _inner.RemoteEndPoint;

        public PipeReader Input => _inner.Input;

        public async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken)
        {
            if (BlockWrites)
            {
                await _release.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
            }

            await _inner.WriteAsync(buffer, cancellationToken).ConfigureAwait(false);
        }

        public async ValueTask CloseAsync(CancellationToken cancellationToken)
        {
            _release.TrySetResult();
            await _inner.CloseAsync(cancellationToken).ConfigureAwait(false);
        }

        public async ValueTask DisposeAsync()
        {
            _release.TrySetResult();
            await _inner.DisposeAsync().ConfigureAwait(false);
        }
    }
}

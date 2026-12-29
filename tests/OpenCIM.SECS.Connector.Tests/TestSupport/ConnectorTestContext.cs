using System.Net;
using OpenCim.Secs.Connector;

namespace OpenCim.Secs.Connector.Tests.TestSupport;

/// <summary>
/// 内存传输下的连接器测试夹具：引擎 + 事件/帧记录 + 设备号桩 + 策略桩。
/// 默认使用回环地址对（PASSIVE 监听 127.0.0.1:5000，ACTIVE 本地 10.1.1.5:40000）。
/// </summary>
public sealed class ConnectorTestContext : IAsyncDisposable
{
    /// <summary>PASSIVE 监听端点。</summary>
    public static readonly IPEndPoint PassiveEndPoint = new(IPAddress.Loopback, 5000);

    /// <summary>ACTIVE 本地端点（也是 PASSIVE 观察到的远端 IP）。</summary>
    public static readonly IPEndPoint ActiveEndPoint = new(IPAddress.Parse("10.1.1.5"), 40000);

    private bool _disposed;

    /// <summary>创建夹具（尚未监听/连接）。可注入虚拟时钟与各超时参数。</summary>
    public ConnectorTestContext(
        TimeProvider? clock = null,
        TimeSpan? t5 = null,
        TimeSpan? t6 = null,
        TimeSpan? t7 = null,
        TimeSpan? t8 = null,
        TimeSpan? linktestIdle = null,
        int? maxMessageSize = null,
        TimeSpan? t5Jitter = null,
        IConnectorFrameSink? frameSink = null,
        int? maxBufferedBytes = null,
        long? maxTotalBufferedBytes = null,
        int? maxConnections = null,
        TimeSpan? closeTimeout = null,
        IConnectorTraceSink? traceSink = null,
        IConnectorDeviceLease? deviceLease = null,
        IConnectorReconnectPolicy? reconnectPolicy = null,
        double? timerJitterFraction = null,
        int? minWorkerThreads = null,
        uint? initialSystemBytes = null)
    {
        Clock = clock ?? TimeProvider.System;
        T5 = t5 ?? TimeSpan.FromSeconds(10);
        T6 = t6 ?? TimeSpan.FromSeconds(5);
        T7 = t7 ?? TimeSpan.FromSeconds(10);
        T8 = t8 ?? TimeSpan.FromSeconds(5);
        LinktestIdle = linktestIdle ?? TimeSpan.FromSeconds(15);
        MaxMessageSize = maxMessageSize ?? 16 * 1024 * 1024;
        T5Jitter = t5Jitter ?? TimeSpan.Zero;
        MaxBufferedBytes = maxBufferedBytes ?? 1024 * 1024;
        MaxTotalBufferedBytes = maxTotalBufferedBytes ?? 64L * 1024 * 1024;
        MaxConnections = maxConnections ?? 5000;
        CloseTimeout = closeTimeout ?? TimeSpan.FromSeconds(3);
        FrameSink = frameSink ?? Frames;
        TraceSink = traceSink ?? Traces;
        DeviceLease = deviceLease ?? Lease;
        ReconnectPolicy = reconnectPolicy ?? NoReconnectPolicy.Instance;
        TimerJitterFraction = timerJitterFraction ?? 0;
        MinWorkerThreads = minWorkerThreads ?? 0;
        InitialSystemBytes = initialSystemBytes ?? 0;

        Engine = new HsmsConnectorEngine(new ConnectorEngineOptions
        {
            Transport = Network,
            Clock = Clock,
            DeviceResolver = Resolver,
            Policy = Policy,
            EventSink = Events,
            FrameSink = FrameSink,
            TraceSink = TraceSink,
            DeviceLease = DeviceLease,
            ReconnectPolicy = ReconnectPolicy,
            T5ConnectSeparation = T5,
            T5Jitter = T5Jitter,
            T6ControlTransaction = T6,
            T7NotSelected = T7,
            T8InterCharacter = T8,
            LinktestIdle = LinktestIdle,
            MaxMessageSize = MaxMessageSize,
            MaxBufferedBytes = MaxBufferedBytes,
            MaxTotalBufferedBytes = MaxTotalBufferedBytes,
            MaxConnections = MaxConnections,
            CloseTimeout = CloseTimeout,
            TimerJitterFraction = TimerJitterFraction,
            MinWorkerThreads = MinWorkerThreads,
            InitialSystemBytes = InitialSystemBytes,
        });
    }

    /// <summary>引擎使用的时钟（虚拟时钟时由测试手动推进）。</summary>
    public TimeProvider Clock { get; }

    /// <summary>T5 连接分离间隔。</summary>
    public TimeSpan T5 { get; }

    /// <summary>T6 控制事务超时。</summary>
    public TimeSpan T6 { get; }

    /// <summary>T7 未选中超时。</summary>
    public TimeSpan T7 { get; }

    /// <summary>T8 字节间超时。</summary>
    public TimeSpan T8 { get; }

    /// <summary>Linktest 空闲阈值。</summary>
    public TimeSpan LinktestIdle { get; }

    /// <summary>最大报文长度。</summary>
    public int MaxMessageSize { get; }

    /// <summary>T5 非负抖动上限。</summary>
    public TimeSpan T5Jitter { get; }

    /// <summary>每连接接收缓冲上限。</summary>
    public int MaxBufferedBytes { get; }

    /// <summary>进程内接收缓冲总配额。</summary>
    public long MaxTotalBufferedBytes { get; }

    /// <summary>进程内连接数上限。</summary>
    public int MaxConnections { get; }

    /// <summary>关闭阶段硬超时。</summary>
    public TimeSpan CloseTimeout { get; }

    /// <summary>T7/Linktest 抖动比例（测试默认 0 以保证确定性）。</summary>
    public double TimerJitterFraction { get; }

    /// <summary>启动期提升的线程池最小工作线程数（0 表示不调整）。</summary>
    public int MinWorkerThreads { get; }

    /// <summary>系统字节计数器起点。</summary>
    public uint InitialSystemBytes { get; }

    /// <summary>实际使用的数据帧 Sink（默认是 <see cref="Frames"/>）。</summary>
    public IConnectorFrameSink FrameSink { get; }

    /// <summary>实际使用的追踪 Sink（默认是 <see cref="Traces"/>）。</summary>
    public IConnectorTraceSink TraceSink { get; }

    /// <summary>实际使用的设备号释放钩子（默认是 <see cref="Lease"/>）。</summary>
    public IConnectorDeviceLease DeviceLease { get; }

    /// <summary>实际使用的重连策略。</summary>
    public IConnectorReconnectPolicy ReconnectPolicy { get; }

    /// <summary>内存传输网络。</summary>
    public InMemoryTransportNetwork Network { get; } = new();

    /// <summary>事件记录器。</summary>
    public RecordingEventSink Events { get; } = new();

    /// <summary>数据帧记录器。</summary>
    public RecordingFrameSink Frames { get; } = new();

    /// <summary>追踪记录器。</summary>
    public RecordingTraceSink Traces { get; } = new();

    /// <summary>设备号释放记录器。</summary>
    public RecordingDeviceLease Lease { get; } = new();

    /// <summary>设备号解析器桩。</summary>
    public StubDeviceResolver Resolver { get; } = new();

    /// <summary>准入策略桩。</summary>
    public ScriptedPolicy Policy { get; } = new();

    /// <summary>被测引擎。</summary>
    public HsmsConnectorEngine Engine { get; }

    /// <summary>PASSIVE 监听器（调用 <see cref="StartPassiveAsync"/> 后非空）。</summary>
    public ConnectorListener? Listener { get; private set; }

    /// <summary>全部 PASSIVE 监听器（多监听端口场景）。</summary>
    public List<ConnectorListener> Listeners { get; } = [];

    /// <summary>ACTIVE 使用的设备号。</summary>
    public ushort DeviceId { get; set; } = 42;

    /// <summary>设置设备号（链式）。</summary>
    public ConnectorTestContext WithDevice(ushort deviceId)
    {
        DeviceId = deviceId;
        return this;
    }

    /// <summary>启动 PASSIVE 监听。</summary>
    public Task<ConnectorListener> StartPassiveAsync() => ListenAsync(PassiveEndPoint);

    /// <summary>在指定端点启动 PASSIVE 监听（支持多监听端口，需求用例 57）。</summary>
    public async Task<ConnectorListener> ListenAsync(IPEndPoint endPoint)
    {
        var listener = await Engine.ListenAsync(new ConnectorOptions
        {
            Role = ConnectorRole.Passive,
            LocalEndPoint = endPoint,
        });
        Listener = listener;
        Listeners.Add(listener);
        return listener;
    }

    /// <summary>发起 ACTIVE 连接，返回 ConnId。</summary>
    public async Task<long> ConnectActiveAsync()
    {
        return await Engine.ConnectAsync(new ConnectorOptions
        {
            Role = ConnectorRole.Active,
            RemoteEndPoint = PassiveEndPoint,
            LocalEndPoint = ActiveEndPoint,
            DeviceId = DeviceId,
        });
    }

    /// <summary>建立一对已 SELECTED 的连接，返回 (activeConnId, passiveConnId)。</summary>
    public async Task<(long ActiveId, long PassiveId)> StartPairAsync()
    {
        Resolver.Devices[ActiveEndPoint.Address] = DeviceId;
        await StartPassiveAsync();
        var activeId = await ConnectActiveAsync();
        var activeSelected = await Events.WaitForEventAsync(ConnectorEventType.HsmsSelected, activeId);
        var passiveSelected = await Events.WaitForAsync(
            e => e.EventType == ConnectorEventType.HsmsSelected && e.Role == ConnectorRole.Passive);
        Assert.Equal(ConnectorRole.Active, activeSelected.Role);
        Assert.Equal(DeviceId, passiveSelected.SessionId);
        return (activeId, passiveSelected.ConnId);
    }


    /// <summary>建立一条原始对端连接（绕过 HSMS 引擎，便于注入非法帧），等待 PASSIVE 侧登记后返回。</summary>
    public Task<(ITransportConnection Peer, long PassiveConnId)> ConnectRawAsync() =>
        ConnectRawAsync(PassiveEndPoint);

    /// <summary>在指定监听端点建立一条原始对端连接。</summary>
    public async Task<(ITransportConnection Peer, long PassiveConnId)> ConnectRawAsync(IPEndPoint endPoint)
    {
        var before = Engine.GetConnectionSnapshots().Select(s => s.ConnId).ToHashSet();
        var peer = await Network.ConnectAsync(endPoint, ActiveEndPoint, CancellationToken.None);
        var passiveConnId = 0L;
        await WaitUntilAsync(
            () =>
            {
                foreach (var snapshot in Engine.GetConnectionSnapshots())
                {
                    if (snapshot.Role == ConnectorRole.Passive && !before.Contains(snapshot.ConnId))
                    {
                        passiveConnId = snapshot.ConnId;
                        return true;
                    }
                }

                return false;
            },
            "等待 PASSIVE 接受原始连接超时");
        return (peer, passiveConnId);
    }

    /// <summary>等待指定超时槽位在该连接上登记。</summary>
    public Task WaitForTimeoutArmedAsync(long connId, ConnectorTimeoutKind kind, TimeSpan? timeout = null) =>
        WaitUntilAsync(
            () => Engine.TryGetConnectionSnapshot(connId, out var snapshot)
                && (snapshot.ArmedTimeoutMask & (1 << (int)kind)) != 0,
            $"等待连接 {connId} 的 {kind} 定时器登记超时",
            timeout);

    /// <summary>等待指定超时槽位在该连接上取消。</summary>
    public Task WaitForTimeoutClearedAsync(long connId, ConnectorTimeoutKind kind, TimeSpan? timeout = null) =>
        WaitUntilAsync(
            () => !Engine.TryGetConnectionSnapshot(connId, out var snapshot)
                || (snapshot.ArmedTimeoutMask & (1 << (int)kind)) == 0,
            $"等待连接 {connId} 的 {kind} 定时器取消超时",
            timeout);

    /// <summary>等待指定连接发出 TcpDisconnected 事件。</summary>
    public Task<ConnectorEvent> WaitForDisconnectAsync(long connId, TimeSpan? timeout = null) =>
        Events.WaitForEventAsync(ConnectorEventType.TcpDisconnected, connId, timeout);

    /// <summary>等待连接关闭流程完成（ClosedTask 完成，索引已释放）。</summary>
    public Task<bool> WaitForClosedAsync(long connId, TimeSpan? timeout = null) =>
        timeout is null
            ? Engine.WaitForClosedAsync(connId)
            : Engine.WaitForClosedAsync(connId, timeout.Value);

    /// <summary>轮询等待连接从引擎登记中消失（关闭完成）。</summary>
    public Task WaitForConnectionGoneAsync(long connId, TimeSpan? timeout = null) =>
        WaitUntilAsync(
            () => !Engine.TryGetConnectionSnapshot(connId, out _),
            $"等待连接 {connId} 关闭超时",
            timeout);

    /// <summary>轮询等待连接进入指定状态。</summary>
    public async Task WaitForStateAsync(long connId, HsmsState state, TimeSpan? timeout = null)
    {
        await WaitUntilAsync(
            () => Engine.TryGetConnectionSnapshot(connId, out var snapshot) && snapshot.State == state,
            $"等待连接 {connId} 进入 {state} 超时",
            timeout);
    }

    /// <summary>轮询等待条件成立。</summary>
    public static async Task WaitUntilAsync(Func<bool> predicate, string message, TimeSpan? timeout = null)
    {
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(5));
        while (!predicate())
        {
            if (DateTime.UtcNow >= deadline)
            {
                throw new TimeoutException(message);
            }

            await Task.Delay(10).ConfigureAwait(false);
        }
    }

    /// <summary>关闭引擎。</summary>
    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        await Engine.DisposeAsync();
    }
}

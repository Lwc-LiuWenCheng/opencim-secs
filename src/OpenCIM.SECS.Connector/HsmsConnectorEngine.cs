using System.Collections.Concurrent;
using System.Net;

namespace OpenCim.Secs.Connector;

/// <summary>
/// 连接器引擎级配置（需求 C3：四件套全部可注入；本类只承载进程内共享依赖）。
/// </summary>
public sealed class ConnectorEngineOptions
{
    /// <summary>传输实现（必填；生产用 <see cref="SocketConnectorTransport"/>，测试用内存传输）。</summary>
    public required IConnectorTransport Transport { get; init; }

    /// <summary>时间来源（需求 TST-1/G1；禁止直接使用 <see cref="DateTime.UtcNow"/>）。</summary>
    public TimeProvider Clock { get; init; } = TimeProvider.System;

    /// <summary>会话准入策略（需求 §2.5 / §4.1）。</summary>
    public IConnectorPolicy Policy { get; init; } = DefaultConnectorPolicy.Instance;

    /// <summary>PASSIVE 侧设备号解析器；未提供时一律按「IP 未注册」拒绝（需求 IDR-4）。</summary>
    public IDeviceResolver? DeviceResolver { get; init; }

    /// <summary>事件接收器（需求 §8.2 推送通道；默认空实现）。</summary>
    public IConnectorEventSink EventSink { get; init; } = NullConnectorEventSink.Instance;

    /// <summary>数据帧接收器（需求 §8.2；默认空实现）。</summary>
    public IConnectorFrameSink FrameSink { get; init; } = NullConnectorFrameSink.Instance;

    /// <summary>单条报文长度上限（字节，含 4 字节长度前缀；需求 FR-3）。</summary>
    public int MaxMessageSize { get; init; } = 16 * 1024 * 1024;

    /// <summary>每连接发送队列容量（需求 BP-4；满时返回 <see cref="SendStatus.QueueFull"/>）。</summary>
    public int SendQueueCapacity { get; init; } = 256;

    /// <summary>关闭阶段的硬超时（需求 close_timeout，默认 3s）。</summary>
    public TimeSpan CloseTimeout { get; init; } = TimeSpan.FromSeconds(3);

    /// <summary>T5 连接分离间隔（需求 §6.2：ACTIVE 两次尝试之间的最小间隔，默认 10s）。</summary>
    public TimeSpan T5ConnectSeparation { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>T5 非负抖动上限（需求 §6.5 规则 9：只允许加长，绝不缩短，默认不加抖动）。</summary>
    public TimeSpan T5Jitter { get; init; } = TimeSpan.Zero;

    /// <summary>T6 控制事务超时（Select.req / Linktest.req 等 .rsp，默认 5s）。</summary>
    public TimeSpan T6ControlTransaction { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>T7 未选中超时（仅 PASSIVE，默认 10s）。</summary>
    public TimeSpan T7NotSelected { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>T8 字节间超时（默认 5s；每次消费到新字节重置，不是整帧窗口）。</summary>
    public TimeSpan T8InterCharacter { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>Linktest 空闲阈值（默认 15s；到期先判空闲再发，无论发不发都重排）。</summary>
    public TimeSpan LinktestIdle { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>TCP 连接超时（需求 tcp_connect_timeout，默认 5s）。</summary>
    public TimeSpan ConnectTimeout { get; init; } = TimeSpan.FromSeconds(5);

    /// <summary>T5 远端尝试表容量上限（有界，默认 1024）。</summary>
    public int RemoteAttemptTableCapacity { get; init; } = 1024;

    /// <summary>每连接接收缓冲上限（字节，默认 1MB）；超限断链而不是丢帧（需求 BP-2/CON-3）。</summary>
    public int MaxBufferedBytes { get; init; } = 1024 * 1024;

    /// <summary>进程内接收缓冲总配额（字节，默认 64MB）；超限拒绝新读取并断链（需求 CON-4）。</summary>
    public long MaxTotalBufferedBytes { get; init; } = 64L * 1024 * 1024;

    /// <summary>进程内连接数上限（默认 5000）；超限时 ACTIVE 抛异常、PASSIVE 拒绝接入（需求 CON-4）。</summary>
    public int MaxConnections { get; init; } = 5000;

    /// <summary>
    /// 定时器抖动比例（需求 CON-5：T7 与 Linktest 空闲到期必须加抖动，建议 ±5%）。
    /// 只作用于 T7 与 Linktest 槽；T5/T6/T8 绝不加抖动。0 表示不加抖动（测试可固定时序）。
    /// </summary>
    public double TimerJitterFraction { get; init; } = 0.05;

    /// <summary>
    /// 系统字节计数器起点（默认 0，即首个主消息分配 1）。
    /// 仅供测试与迁移场景把计数器置于回绕边界，正常使用保持默认（需求 SB-1/SB-6）。
    /// </summary>
    public uint InitialSystemBytes { get; init; }

    /// <summary>
    /// 启动时提升线程池最小工作线程数（需求 D4）；0 表示不调整。
    /// 只提升不降低，且为进程级设置。
    /// </summary>
    public int MinWorkerThreads { get; init; }

    /// <summary>设备号占用释放钩子（需求 LC-8/CD-8：在 TcpDisconnected 之前调用；默认空实现）。</summary>
    public IConnectorDeviceLease DeviceLease { get; init; } = NullConnectorDeviceLease.Instance;

    /// <summary>重连策略（需求 §2.4；默认不重连，ClosedByRequest 永不重连）。</summary>
    public IConnectorReconnectPolicy ReconnectPolicy { get; init; } = NoReconnectPolicy.Instance;

    /// <summary>追踪接收器（需求 §9.3：与事件 Sink 独立的注入点；默认空实现）。</summary>
    public IConnectorTraceSink TraceSink { get; init; } = NullConnectorTraceSink.Instance;

    /// <summary>全局追踪开关初值（需求 TR-4：之后可通过 <see cref="HsmsConnectorEngine.SetTraceSettings"/> 热更新）。</summary>
    public ConnectorTraceSettings InitialTraceSettings { get; init; } = ConnectorTraceSettings.Off;
}

/// <summary>单条连接的建链参数。</summary>
public sealed class ConnectorOptions
{
    /// <summary>本端角色（ACTIVE 主动连、PASSIVE 被动听）。</summary>
    public ConnectorRole Role { get; init; } = ConnectorRole.Active;

    /// <summary>远端地址；ACTIVE 必填。</summary>
    public EndPoint? RemoteEndPoint { get; init; }

    /// <summary>本地绑定地址；为空则由传输实现决定。</summary>
    public EndPoint? LocalEndPoint { get; init; }

    /// <summary>本端设备号；ACTIVE 必填，用于填 Select.req 的 SessionID（需求 §2.5）。</summary>
    public ushort? DeviceId { get; init; }
}

/// <summary>连接状态快照（需求 SM-6：只读、不阻塞 I/O）。</summary>
public readonly record struct ConnectionSnapshot(
    long ConnId,
    ConnectorRole Role,
    HsmsState State,
    string Remote,
    ushort SessionId,
    long SelectRequestsSent,
    long SelectResponsesSent,
    long RejectRequestsSent,
    long SeparateRequestsSent,
    byte LastSelectStatus,
    bool CloseRequested,
    int ArmedTimeoutMask,
    long TimerChanges,
    long TimerWakeups,
    int TimerOverflows,
    int TimerCount);

/// <summary>连接器运行指标（需求 §8.1 追踪通道；进程内累计值）。</summary>
public sealed class ConnectorMetrics
{
    private long _connectionsOpened;
    private long _connectionsClosed;
    private long _sinkErrors;
    private long _callbackErrors;
    private long _protocolErrors;
    private long _resolverFailures;
    private long _acceptFailures;
    private long _sendQueueFull;
    private long _localErrors;
    private long _selectRejections;
    private long _rejectedDataFrames;
    private long _rejectsReceived;
    private long _timeouts;
    private long _timerOverflows;
    private long _linktestsSent;
    private long _linktestsReceived;
    private long _t5Throttled;
    private long _framesDelivered;
    private long _framesDropped;
    private long _bufferOverflows;
    private long _connectionLimitRejections;
    private long _activeConnections;
    private long _framesSent;
    private long _framesReceived;
    private long _traceErrors;
    private readonly long[] _disconnectsByReason = new long[16];

    /// <summary>成功建立的 TCP 连接数。</summary>
    public long ConnectionsOpened => Interlocked.Read(ref _connectionsOpened);

    /// <summary>已完成关闭的连接数。</summary>
    public long ConnectionsClosed => Interlocked.Read(ref _connectionsClosed);

    /// <summary>事件接收器抛异常的次数（需求 EV-10）。</summary>
    public long SinkErrors => Interlocked.Read(ref _sinkErrors);

    /// <summary>数据帧接收器抛异常的次数（需求 BP-1 / H7）。</summary>
    public long CallbackErrors => Interlocked.Read(ref _callbackErrors);

    /// <summary>协议错误（长度非法 / 控制帧长度不符）次数。</summary>
    public long ProtocolErrors => Interlocked.Read(ref _protocolErrors);

    /// <summary>设备号解析器异常次数（需求 IDR-7）。</summary>
    public long ResolverFailures => Interlocked.Read(ref _resolverFailures);

    /// <summary>accept 失败次数（需求 CON-8：失败继续监听）。</summary>
    public long AcceptFailures => Interlocked.Read(ref _acceptFailures);

    /// <summary>发送队列满次数（需求 BP-4）。</summary>
    public long SendQueueFull => Interlocked.Read(ref _sendQueueFull);

    /// <summary>本地错误（写失败 / 回调失败 / 未知异常）次数。</summary>
    public long LocalErrors => Interlocked.Read(ref _localErrors);

    /// <summary>Select 被拒绝次数（含 128/129 与策略返回的非 0 状态）。</summary>
    public long SelectRejections => Interlocked.Read(ref _selectRejections);

    /// <summary>未 SELECTED 时收到的数据帧数（需求 SM-3）。</summary>
    public long RejectedDataFrames => Interlocked.Read(ref _rejectedDataFrames);

    /// <summary>收到的 Reject.req 数。</summary>
    public long RejectsReceived => Interlocked.Read(ref _rejectsReceived);

    /// <summary>因协议计时器（T6/T7/T8）到期而断链的次数。</summary>
    public long Timeouts => Interlocked.Read(ref _timeouts);

    /// <summary>定时器槽位/事务表溢出次数（需求 A10）。</summary>
    public long TimerOverflows => Interlocked.Read(ref _timerOverflows);

    /// <summary>发出的 Linktest.req 数。</summary>
    public long LinktestsSent => Interlocked.Read(ref _linktestsSent);

    /// <summary>收到的 Linktest.rsp 数。</summary>
    public long LinktestsReceived => Interlocked.Read(ref _linktestsReceived);

    /// <summary>因 T5 连接分离间隔被拒绝的连接尝试次数。</summary>
    public long T5Throttled => Interlocked.Read(ref _t5Throttled);

    /// <summary>已交付给上层的数据帧数（推送与拉取合计）。</summary>
    public long FramesDelivered => Interlocked.Read(ref _framesDelivered);

    /// <summary>被丢弃的数据帧数（正常恒为 0；背压必须走等待而不是丢弃，需求 BP-1）。</summary>
    public long FramesDropped => Interlocked.Read(ref _framesDropped);

    /// <summary>接收缓冲超限次数（需求 BP-2）。</summary>
    public long BufferOverflows => Interlocked.Read(ref _bufferOverflows);

    /// <summary>因连接数上限被拒绝的接入次数（需求 CON-4）。</summary>
    public long ConnectionLimitRejections => Interlocked.Read(ref _connectionLimitRejections);

    /// <summary>当前在册连接数（需求 §9.1：当前状态分布的一部分）。</summary>
    public long ActiveConnections => Interlocked.Read(ref _activeConnections);

    /// <summary>已写出的数据帧数（提交 socket 即计数，不代表对端已收到）。</summary>
    public long FramesSent => Interlocked.Read(ref _framesSent);

    /// <summary>已解析的入站数据帧数（含未 SELECTED 被拒收的帧）。</summary>
    public long FramesReceived => Interlocked.Read(ref _framesReceived);

    /// <summary>追踪接收器抛异常的次数（需求 TR-2：只计数，不影响收发）。</summary>
    public long TraceErrors => Interlocked.Read(ref _traceErrors);

    /// <summary>按断链原因统计的关闭次数（需求 §9.1：告警与重连策略依据）。</summary>
    public long GetDisconnectCount(DisconnectReason reason)
    {
        var index = (int)reason;
        return index >= 0 && index < _disconnectsByReason.Length
            ? Interlocked.Read(ref _disconnectsByReason[index])
            : 0;
    }

    internal void OnConnectionOpened()
    {
        Interlocked.Increment(ref _connectionsOpened);
        Interlocked.Increment(ref _activeConnections);
    }

    internal void OnConnectionClosed(DisconnectReason reason)
    {
        Interlocked.Increment(ref _connectionsClosed);
        Interlocked.Decrement(ref _activeConnections);
        var index = (int)reason;
        if (index >= 0 && index < _disconnectsByReason.Length)
        {
            Interlocked.Increment(ref _disconnectsByReason[index]);
        }
    }

    internal void IncrementFrameSent() => Interlocked.Increment(ref _framesSent);

    internal void IncrementFrameReceived() => Interlocked.Increment(ref _framesReceived);

    internal void IncrementTraceError() => Interlocked.Increment(ref _traceErrors);

    internal void IncrementSinkError() => Interlocked.Increment(ref _sinkErrors);

    internal void IncrementCallbackError() => Interlocked.Increment(ref _callbackErrors);

    internal void IncrementProtocolError() => Interlocked.Increment(ref _protocolErrors);

    internal void IncrementResolverFailure() => Interlocked.Increment(ref _resolverFailures);

    internal void IncrementAcceptFailure() => Interlocked.Increment(ref _acceptFailures);

    internal void IncrementSendQueueFull() => Interlocked.Increment(ref _sendQueueFull);

    internal void IncrementLocalError() => Interlocked.Increment(ref _localErrors);

    internal void IncrementSelectRejection(byte status)
    {
        _ = status;
        Interlocked.Increment(ref _selectRejections);
    }

    internal void IncrementRejectedDataFrame() => Interlocked.Increment(ref _rejectedDataFrames);

    internal void IncrementRejectReceived() => Interlocked.Increment(ref _rejectsReceived);

    internal void IncrementTimeout() => Interlocked.Increment(ref _timeouts);

    internal void IncrementTimerOverflow() => Interlocked.Increment(ref _timerOverflows);

    internal void IncrementLinktestSent() => Interlocked.Increment(ref _linktestsSent);

    internal void IncrementLinktestReceived() => Interlocked.Increment(ref _linktestsReceived);

    internal void IncrementT5Throttled() => Interlocked.Increment(ref _t5Throttled);

    internal void IncrementFrameDelivered() => Interlocked.Increment(ref _framesDelivered);

    internal void IncrementFrameDropped() => Interlocked.Increment(ref _framesDropped);

    internal void IncrementBufferOverflow() => Interlocked.Increment(ref _bufferOverflows);

    internal void IncrementConnectionLimitRejection() => Interlocked.Increment(ref _connectionLimitRejections);
}

/// <summary>
/// 连接数达到引擎上限时抛出（需求 CON-4：超限必须有明确拒绝策略）。
/// </summary>
public sealed class ConnectorConnectionLimitException : InvalidOperationException
{
    /// <summary>创建异常。</summary>
    /// <param name="maxConnections">引擎配置的连接数上限。</param>
    public ConnectorConnectionLimitException(int maxConnections)
        : base($"连接数已达上限 {maxConnections}，拒绝新建连接。")
    {
        MaxConnections = maxConnections;
    }

    /// <summary>引擎配置的连接数上限。</summary>
    public int MaxConnections { get; }
}

/// <summary>单帧交付结果（需求 §8.2/§8.4：区分已接收、背压等待、消费失败、取消）。</summary>
internal enum FrameDeliveryStatus
{
    /// <summary>已接收并交付。</summary>
    Accepted = 0,

    /// <summary>消费者已等到空位但本次未接收，解析流应重试同一帧。</summary>
    Backpressure = 1,

    /// <summary>回调抛异常或拒收且无背压协作能力。</summary>
    Faulted = 2,

    /// <summary>等待容量时被取消（连接关闭中）。</summary>
    Canceled = 3,
}

/// <summary>
/// HSMS 连接器引擎（需求 §1：一条 TCP 连接一个 HSMS 端点的可嵌入实现）。
/// 进程内无全局状态（C2）：所有依赖由构造注入，所有连接由本实例登记。
/// </summary>
public sealed class HsmsConnectorEngine : IAsyncDisposable
{
    private readonly ConnectorEngineOptions _options;
    private readonly ConcurrentDictionary<long, HsmsConnection> _connections = new();
    private readonly ConcurrentDictionary<long, byte> _closedIds = new();
    private readonly List<Task> _tasks = [];
    private readonly RemoteAttemptTable _remoteAttempts;
    private readonly List<ConnectorListener> _listeners = [];
    private readonly long _startTimestamp;
    private long _bufferedBytes;
    private long _nextConnId;
    private int _disposed;
    private ConnectorTraceSettings _traceSettings;
    private readonly CancellationTokenSource _lifetime = new();

    /// <summary>创建引擎；参数非法时抛 <see cref="ArgumentException"/>。</summary>
    public HsmsConnectorEngine(ConnectorEngineOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.MaxMessageSize < HsmsHeaderCodec.MinimumFrameSize)
        {
            throw new ArgumentException(
                $"MaxMessageSize 不得小于最小报文长度 {HsmsHeaderCodec.MinimumFrameSize}。",
                nameof(options));
        }

        if (options.SendQueueCapacity <= 0)
        {
            throw new ArgumentException("SendQueueCapacity 必须为正数。", nameof(options));
        }

        if (options.CloseTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentException("CloseTimeout 必须为正数。", nameof(options));
        }

        if (options.T5ConnectSeparation < TimeSpan.Zero || options.T5Jitter < TimeSpan.Zero)
        {
            throw new ArgumentException("T5 连接分离间隔与抖动均不得为负。", nameof(options));
        }

        if (options.T6ControlTransaction <= TimeSpan.Zero
            || options.T7NotSelected <= TimeSpan.Zero
            || options.T8InterCharacter <= TimeSpan.Zero
            || options.LinktestIdle <= TimeSpan.Zero
            || options.ConnectTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentException("协议计时器与 TCP 连接超时都必须为正数。", nameof(options));
        }

        if (options.RemoteAttemptTableCapacity <= 0)
        {
            throw new ArgumentException("RemoteAttemptTableCapacity 必须为正数。", nameof(options));
        }

        if (options.MaxBufferedBytes <= 0)
        {
            throw new ArgumentException("MaxBufferedBytes 必须为正数。", nameof(options));
        }

        if (options.MaxTotalBufferedBytes <= 0)
        {
            throw new ArgumentException("MaxTotalBufferedBytes 必须为正数。", nameof(options));
        }

        if (options.MaxConnections <= 0)
        {
            throw new ArgumentException("MaxConnections 必须为正数。", nameof(options));
        }

        if (options.TimerJitterFraction < 0 || options.TimerJitterFraction >= 1)
        {
            throw new ArgumentException("TimerJitterFraction 必须在 [0, 1) 区间内。", nameof(options));
        }

        if (options.MinWorkerThreads < 0)
        {
            throw new ArgumentException("MinWorkerThreads 不得为负。", nameof(options));
        }

        if (options.MinWorkerThreads > 0)
        {
            EnsureMinWorkerThreads(options.MinWorkerThreads);
        }

        _options = options;
        _startTimestamp = options.Clock.GetTimestamp();
        _traceSettings = options.InitialTraceSettings ?? ConnectorTraceSettings.Off;
        _remoteAttempts = new RemoteAttemptTable(
            options.Clock,
            options.T5ConnectSeparation,
            options.T5Jitter,
            options.RemoteAttemptTableCapacity);
    }

    /// <summary>引擎级配置。</summary>
    public ConnectorEngineOptions Options => _options;

    /// <summary>
    /// 启动期提升线程池最小工作线程数（需求 D4）。只提升不降低；设置失败（平台不支持）时静默忽略。
    /// </summary>
    private static void EnsureMinWorkerThreads(int minWorkerThreads)
    {
        ThreadPool.GetMinThreads(out var workerThreads, out var completionPortThreads);
        if (workerThreads >= minWorkerThreads)
        {
            return;
        }

        var target = Math.Max(completionPortThreads, minWorkerThreads);
        try
        {
            ThreadPool.SetMinThreads(minWorkerThreads, target);
        }
        catch (Exception)
        {
            // 平台不允许调整时保持默认；D4 是启动优化，不是功能前提。
        }
    }

    /// <summary>运行指标。</summary>
    public ConnectorMetrics Metrics { get; } = new();

    internal IConnectorTransport Transport => _options.Transport;

    internal IConnectorPolicy Policy => _options.Policy;

    internal IDeviceResolver DeviceResolver => _options.DeviceResolver ?? NullDeviceResolver.Instance;

    internal TimeProvider Clock => _options.Clock;

    /// <summary>引擎启动以来的单调时间（需求 §6.5 规则 6）。</summary>
    internal TimeSpan Elapsed => _options.Clock.GetElapsedTime(_startTimestamp);

    /// <summary>
    /// 发起一条 ACTIVE 连接：先完成 TCP 建链（受 tcp_connect_timeout 约束），
    /// 再启动 HSMS 执行流。T5 间隔由进程级远端表保证（需求 §6.2 / §4.5 / A13）。
    /// </summary>
    public async ValueTask<long> ConnectAsync(ConnectorOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        cancellationToken.ThrowIfCancellationRequested();

        if (options.Role != ConnectorRole.Active)
        {
            throw new ArgumentException("ConnectAsync 只用于 ACTIVE 角色；PASSIVE 请使用 ListenAsync。", nameof(options));
        }

        if (options.RemoteEndPoint is null)
        {
            throw new ArgumentException("ACTIVE 连接必须指定 RemoteEndPoint。", nameof(options));
        }

        if (options.DeviceId is null)
        {
            throw new ArgumentException("ACTIVE 连接必须指定 DeviceId（填入 Select.req 的 SessionID）。", nameof(options));
        }

        if (_connections.Count >= _options.MaxConnections)
        {
            Metrics.IncrementConnectionLimitRejection();
            throw new ConnectorConnectionLimitException(_options.MaxConnections);
        }

        var remote = options.RemoteEndPoint;
        if (!_remoteAttempts.TryBeginAttempt(remote, out var retryAfter))
        {
            Metrics.IncrementT5Throttled();
            throw new ConnectorConnectThrottledException(remote, retryAfter);
        }

        ITransportConnection transport;
        try
        {
            transport = await ConnectTransportAsync(remote, options.LocalEndPoint, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            // T5 起算于一次连接尝试结束（成功或失败），需求 §6.2。
            _remoteAttempts.EndAttempt(remote);
        }

        var connId = Interlocked.Increment(ref _nextConnId);
        var connection = new HsmsConnection(this, connId, options, transport);
        _connections[connId] = connection;
        connection.Start();
        Track(connection.RunTask);
        return connId;
    }

    private async Task<ITransportConnection> ConnectTransportAsync(
        EndPoint remote,
        EndPoint? local,
        CancellationToken cancellationToken)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var connectTask = _options.Transport.ConnectAsync(remote, local, timeoutCts.Token).AsTask();
        var timeoutTask = Task.Delay(_options.ConnectTimeout, _options.Clock, timeoutCts.Token);
        if (await Task.WhenAny(connectTask, timeoutTask).ConfigureAwait(false) != connectTask)
        {
            timeoutCts.Cancel();
            try
            {
                await connectTask.ConfigureAwait(false);
            }
            catch (Exception)
            {
                // 已判定超时，连接任务自身的异常不再单独上报；统一以 TimeoutException 表达。
            }

            throw new TimeoutException(
                $"连接 {remote} 超过 tcp_connect_timeout（{_options.ConnectTimeout.TotalSeconds:0.###}s）。");
        }

        timeoutCts.Cancel();
        return await connectTask.ConfigureAwait(false);
    }

    /// <summary>开始 PASSIVE 监听；accept 循环由返回的监听器持有。</summary>
    public async ValueTask<ConnectorListener> ListenAsync(
        ConnectorOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        if (options.Role != ConnectorRole.Passive)
        {
            throw new ArgumentException("ListenAsync 只用于 PASSIVE 角色；ACTIVE 请使用 ConnectAsync。", nameof(options));
        }

        if (options.LocalEndPoint is null)
        {
            throw new ArgumentException("PASSIVE 监听必须指定 LocalEndPoint。", nameof(options));
        }

        var transportListener = await _options.Transport
            .ListenAsync(options.LocalEndPoint, cancellationToken)
            .ConfigureAwait(false);
        var listener = new ConnectorListener(this, transportListener, options);
        lock (_listeners)
        {
            _listeners.Add(listener);
        }

        return listener;
    }

    /// <summary>向指定连接发送一条数据消息（需求 §8.7 TX-1/2/3）。</summary>
    public ValueTask<SendResult> SendAsync(
        long connId,
        byte stream,
        byte function,
        bool wBit,
        ReadOnlyMemory<byte> body,
        uint? systemBytes = null,
        CancellationToken cancellationToken = default)
    {
        if (_connections.TryGetValue(connId, out var connection))
        {
            return connection.SendAsync(stream, function, wBit, body, systemBytes, cancellationToken);
        }

        return new ValueTask<SendResult>(new SendResult(SendStatus.Closed, 0));
    }

    /// <summary>
    /// 主动断开一条连接（需求 LC-7/CD-1/CD-2：只投递关闭请求，不等待完成）。
    /// 幂等：已断开、从未连接或正在关闭都返回成功，绝不抛异常。
    /// </summary>
    /// <param name="connId">连接标识。</param>
    /// <param name="reason">断链原因（默认 <see cref="DisconnectReason.ClosedByRequest"/>；只作附加说明）。</param>
    public CloseResult CloseAsync(long connId, DisconnectReason reason = DisconnectReason.ClosedByRequest)
    {
        if (_connections.TryGetValue(connId, out var connection))
        {
            return connection.RequestClose(reason);
        }

        // CD-1：从未连接 / 已被引擎回收都视为已关闭（幂等，不抛）。
        return CloseResult.AlreadyClosed;
    }

    /// <summary>
    /// 等待指定连接关闭完成（需求 CD-5：单独的等待方式，<see cref="CloseAsync"/> 本身不等待）。
    /// </summary>
    /// <param name="connId">连接标识。</param>
    /// <param name="cancellationToken">取消等待。</param>
    /// <returns>连接已关闭返回 true；从未建立过该连接返回 false。</returns>
    public async Task<bool> WaitForClosedAsync(long connId, CancellationToken cancellationToken = default)
    {
        if (_connections.TryGetValue(connId, out var connection))
        {
            await connection.ClosedTask.WaitAsync(cancellationToken).ConfigureAwait(false);
            return true;
        }

        return _closedIds.ContainsKey(connId);
    }

    /// <summary>等待连接关闭流程完成，超时抛 <see cref="TimeoutException"/>（需求 CD-5）。</summary>
    public async Task<bool> WaitForClosedAsync(long connId, TimeSpan timeout)
    {
        using var cts = new CancellationTokenSource(timeout);
        return await WaitForClosedAsync(connId, cts.Token).ConfigureAwait(false);
    }

    /// <summary>当前全局追踪开关快照（需求 TR-4：无锁读取）。</summary>
    public ConnectorTraceSettings TraceSettings => Volatile.Read(ref _traceSettings);

    /// <summary>热更新全局追踪开关（传 <see langword="null"/> 等价于关闭）。</summary>
    public void SetTraceSettings(ConnectorTraceSettings? settings) =>
        Volatile.Write(ref _traceSettings, settings ?? ConnectorTraceSettings.Off);

    /// <summary>
    /// 设置单连接追踪开关（需求 §9.3：作用域只两档，全局/单连接；传 null 表示回落到全局）。
    /// </summary>
    /// <returns>连接存在并已应用返回 true。</returns>
    public bool SetConnectionTraceSettings(long connId, ConnectorTraceSettings? settings)
    {
        if (_connections.TryGetValue(connId, out var connection))
        {
            connection.SetTraceSettings(settings);
            return true;
        }

        return false;
    }

    /// <summary>按状态统计当前在册连接（需求 §9.1：当前状态分布）。</summary>
    public IReadOnlyDictionary<HsmsState, int> GetStateCounts()
    {
        var counts = new Dictionary<HsmsState, int>
        {
            [HsmsState.NotConnected] = 0,
            [HsmsState.NotSelected] = 0,
            [HsmsState.Selected] = 0,
        };
        foreach (var connection in _connections.Values)
        {
            counts[connection.State]++;
        }

        return counts;
    }

    /// <summary>统计当前已登记的定时器槽位数（需求 §9.1：定时器槽占用）。</summary>
    public int CountArmedTimeoutSlots()
    {
        var count = 0;
        foreach (var connection in _connections.Values)
        {
            count += System.Numerics.BitOperations.PopCount((uint)connection.Snapshot().ArmedTimeoutMask);
        }

        return count;
    }

    /// <summary>读取一条连接的状态快照（需求 SM-6）。</summary>
    public bool TryGetConnectionSnapshot(long connId, out ConnectionSnapshot snapshot)
    {
        if (_connections.TryGetValue(connId, out var connection))
        {
            snapshot = connection.Snapshot();
            return true;
        }

        snapshot = default;
        return false;
    }

    /// <summary>读取全部在册连接的状态快照。</summary>
    public IReadOnlyList<ConnectionSnapshot> GetConnectionSnapshots()
    {
        var snapshots = new List<ConnectionSnapshot>(_connections.Count);
        foreach (var connection in _connections.Values)
        {
            snapshots.Add(connection.Snapshot());
        }

        return snapshots;
    }

    /// <summary>关闭引擎：停止监听、断开全部连接、等待连接任务收敛。</summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        ConnectorListener[] listeners;
        lock (_listeners)
        {
            listeners = [.. _listeners];
            _listeners.Clear();
        }

        foreach (var listener in listeners)
        {
            await listener.DisposeAsync().ConfigureAwait(false);
        }

        foreach (var connection in _connections.Values)
        {
            connection.RequestClose(DisconnectReason.ClosedByRequest);
        }

        // 取消重连循环（需求 LC-9：关闭不得触发自动重连）。
        try
        {
            _lifetime.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // 已释放：幂等。
        }

        Task[] tasks;
        lock (_tasks)
        {
            tasks = [.. _tasks];
        }

        if (tasks.Length > 0)
        {
            try
            {
                await Task.WhenAll(tasks).WaitAsync(_options.CloseTimeout).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // 关闭超时或连接异常：引擎释放不因此失败。
            }
        }

        _lifetime.Dispose();
    }

    /// <summary>发布事件（需求 EV-10/H7：Sink 异常只计数，不断链）。</summary>
    internal void Publish(in ConnectorEvent connectorEvent)
    {
        try
        {
            _options.EventSink.OnEvent(in connectorEvent);
        }
        catch (Exception)
        {
            Metrics.IncrementSinkError();
        }
    }

    /// <summary>发布一条追踪记录（需求 TR-2：Sink 异常只计数，绝不影响收发）。</summary>
    internal void PublishTrace(in ConnectorTraceRecord record)
    {
        try
        {
            _options.TraceSink.OnTrace(in record);
        }
        catch (Exception)
        {
            Metrics.IncrementTraceError();
        }
    }

    /// <summary>
    /// 交付一条数据帧（需求 §8.2/§8.4）：推送返回 true 即完成；返回 false 时，
    /// 若 Sink 实现 <see cref="IConnectorFrameBackpressure"/> 则等待容量后返回 <see cref="FrameDeliveryStatus.Backpressure"/>，
    /// 由解析流重试同一帧；否则按回调失败处理（断链）。
    /// </summary>
    internal async ValueTask<FrameDeliveryStatus> DeliverFrameAsync(InboundFrame frame, CancellationToken cancellationToken)
    {
        bool accepted;
        try
        {
            accepted = _options.FrameSink.OnFrame(in frame);
        }
        catch (Exception)
        {
            Metrics.IncrementCallbackError();
            return FrameDeliveryStatus.Faulted;
        }

        if (accepted)
        {
            Metrics.IncrementFrameDelivered();
            return FrameDeliveryStatus.Accepted;
        }

        if (_options.FrameSink is not IConnectorFrameBackpressure backpressure)
        {
            // 没有背压协作能力却拒收：视为消费失败（需求 H7 / 用例 29）。
            Metrics.IncrementCallbackError();
            return FrameDeliveryStatus.Faulted;
        }

        try
        {
            await backpressure.WaitForCapacityAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return FrameDeliveryStatus.Canceled;
        }
        catch (Exception)
        {
            Metrics.IncrementCallbackError();
            return FrameDeliveryStatus.Faulted;
        }

        // 已等到空位：本次未交付，由解析流重试同一帧。
        return FrameDeliveryStatus.Backpressure;
    }

    /// <summary>占用接收缓冲配额（需求 CON-4）；超总配额时回滚并返回 false。</summary>
    internal bool TryReserveBufferedBytes(int bytes)
    {
        var total = Interlocked.Add(ref _bufferedBytes, bytes);
        if (total > _options.MaxTotalBufferedBytes)
        {
            Interlocked.Add(ref _bufferedBytes, -bytes);
            return false;
        }

        return true;
    }

    /// <summary>归还接收缓冲配额。</summary>
    internal void ReleaseBufferedBytes(int bytes)
    {
        if (bytes > 0)
        {
            Interlocked.Add(ref _bufferedBytes, -bytes);
        }
    }

    /// <summary>当前接收缓冲总占用（诊断用）。</summary>
    public long BufferedBytes => Interlocked.Read(ref _bufferedBytes);

    internal bool Accept(ITransportConnection transport, ConnectorOptions listenerOptions)
    {
        if (_connections.Count >= _options.MaxConnections)
        {
            Metrics.IncrementConnectionLimitRejection();
            return false;
        }

        var connId = Interlocked.Increment(ref _nextConnId);
        var options = new ConnectorOptions
        {
            Role = ConnectorRole.Passive,
            LocalEndPoint = listenerOptions.LocalEndPoint,
            RemoteEndPoint = transport.RemoteEndPoint,
        };
        var connection = new HsmsConnection(this, connId, options, transport);
        _connections[connId] = connection;
        connection.Start();
        Track(connection.RunTask);
        return true;
    }

    internal void OnConnectionCompleted(long connId, ConnectorOptions options, DisconnectReason reason)
    {
        _connections.TryRemove(connId, out _);
        _closedIds[connId] = 1;
        if (_closedIds.Count > 10_000)
        {
            _closedIds.Clear();
        }

        // 需求 J10/§2.4：ClosedByRequest 一律不重连；只有 ACTIVE 连接参与重连。
        if (options.Role != ConnectorRole.Active
            || reason == DisconnectReason.ClosedByRequest
            || options.RemoteEndPoint is null
            || Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        var context = new ConnectorReconnectContext(connId, options.RemoteEndPoint, options.Role, reason, 0);
        if (_options.ReconnectPolicy.NextDelay(in context) is null)
        {
            return;
        }

        Track(Task.Run(() => ReconnectLoopAsync(options, context)));
    }

    private async Task ReconnectLoopAsync(ConnectorOptions options, ConnectorReconnectContext context)
    {
        var cancellationToken = _lifetime.Token;
        var attempt = 0;
        while (!cancellationToken.IsCancellationRequested)
        {
            var delay = _options.ReconnectPolicy.NextDelay(context with { Attempt = attempt });
            if (delay is null)
            {
                return;
            }

            try
            {
                await Task.Delay(delay.Value, _options.Clock, cancellationToken).ConfigureAwait(false);
                await ConnectAsync(options, cancellationToken).ConfigureAwait(false);
                return;
            }
            catch (ConnectorConnectThrottledException throttled)
            {
                attempt++;
                try
                {
                    await Task.Delay(throttled.RetryAfter, _options.Clock, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception)
            {
                // 连接失败：按策略继续退避重试（策略决定次数上限）。
                attempt++;
            }
        }
    }

    private void Track(Task task)
    {
        lock (_tasks)
        {
            _tasks.RemoveAll(static t => t.IsCompleted);
            _tasks.Add(task);
        }
    }
}

/// <summary>PASSIVE 监听器：accept 循环不得同步处理握手，异常就地捕获继续（需求 CON-8/D9）。</summary>
public sealed class ConnectorListener : IAsyncDisposable
{
    private readonly HsmsConnectorEngine _engine;
    private readonly ITransportListener _listener;
    private readonly ConnectorOptions _options;
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _acceptLoop;
    private int _disposed;

    internal ConnectorListener(HsmsConnectorEngine engine, ITransportListener listener, ConnectorOptions options)
    {
        _engine = engine;
        _listener = listener;
        _options = options;
        _acceptLoop = Task.Run(AcceptLoopAsync);
    }

    /// <summary>实际监听端点。</summary>
    public EndPoint LocalEndPoint => _listener.LocalEndPoint;

    /// <summary>停止监听并释放底层监听器。</summary>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _cts.Cancel();
        try
        {
            await _acceptLoop.WaitAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // accept 循环异常或超时：继续释放监听器。
        }

        await _listener.DisposeAsync().ConfigureAwait(false);
        _cts.Dispose();
    }

    private async Task AcceptLoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            ITransportConnection transport;
            try
            {
                transport = await _listener.AcceptAsync(_cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (Exception)
            {
                // 需求 CON-8：单个 accept 失败不得终止监听。
                _engine.Metrics.IncrementAcceptFailure();
                try
                {
                    await Task.Delay(TimeSpan.FromMilliseconds(10), _cts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    break;
                }

                continue;
            }

            try
            {
                if (!_engine.Accept(transport, _options))
                {
                    // 连接数上限：拒绝接入并释放传输（需求 CON-4）。
                    await transport.CloseAsync(CancellationToken.None).ConfigureAwait(false);
                }
            }
            catch (Exception)
            {
                _engine.Metrics.IncrementAcceptFailure();
                try
                {
                    await transport.CloseAsync(CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception)
                {
                    // 连接登记失败时尽力释放。
                }
            }
        }
    }
}

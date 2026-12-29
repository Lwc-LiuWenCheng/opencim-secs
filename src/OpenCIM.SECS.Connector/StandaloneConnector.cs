using System.Net;

namespace OpenCim.Secs.Connector;

/// <summary>
/// 单连接零配置门面的配置（需求 TST-4 / G4）。
/// 只暴露一条连接需要的参数；未提供的注入点使用组件默认实现（Socket 传输、系统时钟、默认策略）。
/// </summary>
public sealed class StandaloneConnectorOptions
{
    /// <summary>角色（默认 PASSIVE）。</summary>
    public ConnectorRole Role { get; init; } = ConnectorRole.Passive;

    /// <summary>ACTIVE 必填：对端地址。</summary>
    public EndPoint? RemoteEndPoint { get; init; }

    /// <summary>PASSIVE 必填：本地监听地址；ACTIVE 可选：本地绑定地址。</summary>
    public EndPoint? LocalEndPoint { get; init; }

    /// <summary>ACTIVE 必填：本端设备号（写入 Select.req 的 SessionID）。</summary>
    public ushort? DeviceId { get; init; }

    /// <summary>传输实现；默认 <see cref="SocketConnectorTransport"/>（测试可注入内存传输）。</summary>
    public IConnectorTransport? Transport { get; init; }

    /// <summary>
    /// 设备号解析器。PASSIVE 未提供时使用 <see cref="AcceptReportedDeviceResolver"/>
    /// （信任报文自称设备号，仅适合零配置/调试；生产必须注入真实解析器）。
    /// </summary>
    public IDeviceResolver? DeviceResolver { get; init; }

    /// <summary>事件 Sink（四类连接事件）。</summary>
    public IConnectorEventSink? EventSink { get; init; }

    /// <summary>数据帧 Sink（SType=0 数据消息）。</summary>
    public IConnectorFrameSink? FrameSink { get; init; }

    /// <summary>时钟；默认 <see cref="TimeProvider.System"/>（测试可注入虚拟时钟）。</summary>
    public TimeProvider? Clock { get; init; }
}

/// <summary>
/// 信任报文自称设备号的解析器（需求 TST-4 的零配置默认值）。
/// 仅用于零配置/调试/测试：PASSIVE 侧直接接受 Select.req 里的 SessionID。
/// 生产环境必须注入按 (远端 IP, 设备号) 校验的真实 <see cref="IDeviceResolver"/>。
/// </summary>
public sealed class AcceptReportedDeviceResolver : IDeviceResolver
{
    private AcceptReportedDeviceResolver()
    {
    }

    /// <summary>单例（无状态）。</summary>
    public static AcceptReportedDeviceResolver Instance { get; } = new();

    /// <inheritdoc />
    public DeviceMatch Resolve(IPAddress remoteAddress, ushort reportedSessionId, out ushort deviceId)
    {
        deviceId = reportedSessionId;
        return DeviceMatch.Matched;
    }
}

/// <summary>
/// 单连接零配置门面（需求 TST-4 / G4）：内部创建 <see cref="HsmsConnectorEngine"/> 并托管唯一一条连接。
/// 需要多连接、批量运行时或完整注入能力时请直接使用 <see cref="HsmsConnectorEngine"/>。
/// </summary>
public sealed class HsmsStandaloneConnector : IAsyncDisposable
{
    private readonly HsmsConnectorEngine _engine;
    private readonly ConnectorOptions _connectionOptions;
    private readonly FirstConnectionSink _firstConnection;
    private long _connId = -1;
    private int _started;
    private int _disposed;

    /// <summary>创建门面；参数不完整时抛 <see cref="ArgumentException"/>。</summary>
    public HsmsStandaloneConnector(StandaloneConnectorOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.Role == ConnectorRole.Active)
        {
            if (options.RemoteEndPoint is null)
            {
                throw new ArgumentException("ACTIVE 单连接门面必须提供 RemoteEndPoint。", nameof(options));
            }

            if (options.DeviceId is null)
            {
                throw new ArgumentException("ACTIVE 单连接门面必须提供 DeviceId。", nameof(options));
            }
        }
        else if (options.LocalEndPoint is null)
        {
            throw new ArgumentException("PASSIVE 单连接门面必须提供 LocalEndPoint。", nameof(options));
        }

        _firstConnection = new FirstConnectionSink(
            options.EventSink ?? NullConnectorEventSink.Instance,
            connId => Volatile.Write(ref _connId, connId));
        var resolver = options.DeviceResolver
            ?? (options.Role == ConnectorRole.Passive ? AcceptReportedDeviceResolver.Instance : null);
        _engine = new HsmsConnectorEngine(new ConnectorEngineOptions
        {
            Transport = options.Transport ?? new SocketConnectorTransport(),
            Clock = options.Clock ?? TimeProvider.System,
            DeviceResolver = resolver,
            EventSink = _firstConnection,
            FrameSink = options.FrameSink ?? NullConnectorFrameSink.Instance,
        });
        _connectionOptions = new ConnectorOptions
        {
            Role = options.Role,
            RemoteEndPoint = options.RemoteEndPoint,
            LocalEndPoint = options.LocalEndPoint,
            DeviceId = options.DeviceId,
        };
    }

    /// <summary>内部引擎（需要快照、指标或额外能力时使用）。</summary>
    public HsmsConnectorEngine Engine => _engine;

    /// <summary>当前连接标识；<c>-1</c> 表示尚未建立连接。</summary>
    public long ConnId => Volatile.Read(ref _connId);

    /// <summary>当前连接状态；未建立连接时为 <see cref="HsmsState.NotConnected"/>。</summary>
    public HsmsState State =>
        ConnId >= 0 && _engine.TryGetConnectionSnapshot(ConnId, out var snapshot)
            ? snapshot.State
            : HsmsState.NotConnected;

    /// <summary>
    /// 启动：ACTIVE 发起连接并返回；PASSIVE 开始监听并返回。
    /// PASSIVE 的对端接入用 <see cref="WaitForConnectionAsync"/> 等待。只能调用一次。
    /// </summary>
    public async ValueTask StartAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        if (Interlocked.CompareExchange(ref _started, 1, 0) != 0)
        {
            throw new InvalidOperationException("StartAsync 只能调用一次。");
        }

        if (_connectionOptions.Role == ConnectorRole.Passive)
        {
            await _engine.ListenAsync(_connectionOptions, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            var connected = await _engine.ConnectAsync(_connectionOptions, cancellationToken).ConfigureAwait(false);
            Volatile.Write(ref _connId, connected);
        }
    }

    /// <summary>等待连接建立（ACTIVE 已建立时立即返回）；返回 ConnId。</summary>
    public async ValueTask<long> WaitForConnectionAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        var connId = ConnId;
        return connId >= 0 ? connId : await _firstConnection.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>发送数据消息（透传引擎语义，需求 §8.7）。</summary>
    public ValueTask<SendResult> SendAsync(
        byte stream,
        byte function,
        bool wBit,
        ReadOnlyMemory<byte> body,
        uint? systemBytes = null,
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);
        var connId = ConnId;
        if (connId < 0)
        {
            return ValueTask.FromResult(new SendResult(SendStatus.NotConnected, systemBytes ?? 0));
        }

        return _engine.SendAsync(connId, stream, function, wBit, body, systemBytes, cancellationToken);
    }

    /// <summary>主动断开（需求 CD-1：幂等，不阻塞）。</summary>
    public CloseResult Close()
    {
        var connId = ConnId;
        return connId < 0 ? CloseResult.AlreadyClosed : _engine.CloseAsync(connId);
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        await _engine.DisposeAsync().ConfigureAwait(false);
    }

    /// <summary>把第一条 TcpConnected 的 ConnId 暴露给门面，同时透传用户 Sink。</summary>
    private sealed class FirstConnectionSink(IConnectorEventSink inner, Action<long> onFirstConnection)
        : IConnectorEventSink
    {
        private readonly TaskCompletionSource<long> _first =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public void OnEvent(in ConnectorEvent connectorEvent)
        {
            if (connectorEvent.EventType == ConnectorEventType.TcpConnected)
            {
                onFirstConnection(connectorEvent.ConnId);
                _first.TrySetResult(connectorEvent.ConnId);
            }

            inner.OnEvent(in connectorEvent);
        }

        public Task<long> WaitAsync(CancellationToken cancellationToken) => _first.Task.WaitAsync(cancellationToken);
    }
}

using System.Buffers;
using System.Collections.Concurrent;
using System.IO.Pipelines;
using System.Net;
using System.Threading.Channels;
using OpenCim.Secs.Contracts;

namespace OpenCim.Secs.Connector;

internal enum ClosePhase
{
    None = 0,
    Requested = 1,
    Completed = 2,
}

internal readonly record struct OutboundItem(byte[] Frame, TaskCompletionSource? Written);

/// <summary>单帧处理结果（区分继续、背压停滞、断链）。</summary>
internal enum HandleOutcome
{
    Continue = 0,
    Stalled = 1,
    Disconnect = 2,
}

/// <summary>单帧处理结果与断链原因。</summary>
internal readonly record struct FrameOutcome(HandleOutcome Outcome, DisconnectReason Reason)
{
    public static FrameOutcome Continue => new(HandleOutcome.Continue, DisconnectReason.None);

    public static FrameOutcome Stalled => new(HandleOutcome.Stalled, DisconnectReason.None);

    public static FrameOutcome Disconnect(DisconnectReason reason) => new(HandleOutcome.Disconnect, reason);
}

/// <summary>
/// 一条 HSMS 连接（需求 §3、§8.7）：拥有读循环、单写者发送队列与关闭时序。
/// </summary>
internal sealed class HsmsConnection
{
    private static class RejectReasonCode
    {
        public const byte STypeNotSupported = 1;
        public const byte PTypeNotSupported = 2;
        public const byte TransactionNotOpen = 3;
        public const byte EntityNotSelected = 4;
    }

    private readonly HsmsConnectorEngine _engine;
    private readonly ConnectorOptions _options;
    private readonly object _gate = new();
    private readonly CancellationTokenSource _lifetime = new();
    private readonly Channel<OutboundItem> _sendQueue;
    private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly ITransportConnection _transport;
    private readonly TimeoutScheduler _timer;
    private readonly ConcurrentDictionary<uint, byte> _pendingLinktests = new();
    private readonly long _connId;

    private string _remote;
    private Task? _writerTask;
    private Task? _runTask;
    private int _state;
    private int _closePhase;
    private int _closeReason;
    private ushort _sessionId;
    private uint? _pendingSelectSystemBytes;
    private bool _deviceResolved;
    private bool _tcpConnected;
    private TimeSpan _connectedMonotonic;
    private long _lastActivityTicks;
    private int _partialPending;
    private int _reservedBufferedBytes;
    private int _closing;
    private ConnectorTraceSettings? _traceOverride;
    private long _selectRequestsSent;
    private long _selectResponsesSent;
    private long _rejectRequestsSent;
    private long _separateRequestsSent;
    private byte _lastSelectStatus;
    private uint _systemBytes;

    internal HsmsConnection(
        HsmsConnectorEngine engine,
        long connId,
        ConnectorOptions options,
        ITransportConnection transport)
    {
        _engine = engine;
        _connId = connId;
        _options = options;
        _transport = transport;
        _remote = transport.RemoteEndPoint.ToString() ?? string.Empty;
        _systemBytes = engine.Options.InitialSystemBytes;
        _timer = new TimeoutScheduler(engine.Clock, OnTimeout);
        _sendQueue = Channel.CreateBounded<OutboundItem>(new BoundedChannelOptions(engine.Options.SendQueueCapacity)
        {
            SingleReader = true,
            SingleWriter = false,
            FullMode = BoundedChannelFullMode.Wait,
        });
    }

    internal long ConnId => _connId;

    internal Task ClosedTask => _closed.Task;

    internal Task RunTask => _runTask ?? Task.CompletedTask;

    internal void Start() => _runTask = Task.Run(RunAsync);

    /// <summary>设置本连接追踪开关（<see langword="null"/> 表示回落到全局，需求 §9.3 两档作用域）。</summary>
    internal void SetTraceSettings(ConnectorTraceSettings? settings) => Volatile.Write(ref _traceOverride, settings);

    internal HsmsState State
    {
        get
        {
            lock (_gate)
            {
                return (HsmsState)_state;
            }
        }
    }

    internal ConnectionSnapshot Snapshot()
    {
        lock (_gate)
        {
            return new ConnectionSnapshot(
                _connId,
                _options.Role,
                (HsmsState)_state,
                _remote,
                _sessionId,
                Interlocked.Read(ref _selectRequestsSent),
                Interlocked.Read(ref _selectResponsesSent),
                Interlocked.Read(ref _rejectRequestsSent),
                Interlocked.Read(ref _separateRequestsSent),
                _lastSelectStatus,
                (ClosePhase)_closePhase != ClosePhase.None,
                _timer.ArmedMask,
                _timer.ChangeCount,
                _timer.WakeupCount,
                _timer.OverflowCount,
                _timer.TimerCount);
        }
    }

    /// <summary>主动断开（需求 CD-2：只投递，不等待完成）。</summary>
    internal CloseResult RequestClose(DisconnectReason reason)
    {
        if (Interlocked.CompareExchange(ref _closePhase, (int)ClosePhase.Requested, (int)ClosePhase.None) != (int)ClosePhase.None)
        {
            return Volatile.Read(ref _closePhase) == (int)ClosePhase.Completed
                ? CloseResult.AlreadyClosed
                : CloseResult.AlreadyClosing;
        }

        SetCloseReason(reason);
        CancelLifetime();
        return CloseResult.Accepted;
    }

    /// <summary>数据发送（需求 §8.7 TX-1/2/3、§8.7.1 SB-3）。</summary>
    internal ValueTask<SendResult> SendAsync(
        byte stream,
        byte function,
        bool wBit,
        ReadOnlyMemory<byte> body,
        uint? systemBytes,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (Volatile.Read(ref _closePhase) != (int)ClosePhase.None)
        {
            return new ValueTask<SendResult>(new SendResult(SendStatus.Closed, 0));
        }

        if (State != HsmsState.Selected)
        {
            return new ValueTask<SendResult>(new SendResult(SendStatus.NotSelected, 0));
        }

        if (stream > 127)
        {
            return new ValueTask<SendResult>(new SendResult(SendStatus.InvalidRequest, 0));
        }

        // 应答（Function 偶数）必须由上层给出 SystemBytes，绝不自动补齐（SB-3）。
        if ((function & 1) == 0 && systemBytes is null)
        {
            return new ValueTask<SendResult>(new SendResult(SendStatus.SystemBytesRequired, 0));
        }

        var resolvedSystemBytes = systemBytes ?? NextSystemBytes();
        var header = new HsmsHeader(SessionId, wBit, stream, function, 0, 0, resolvedSystemBytes);
        var frame = HsmsHeaderCodec.BuildFrame(header, body.Span);
        if (!_sendQueue.Writer.TryWrite(new OutboundItem(frame, null)))
        {
            _engine.Metrics.IncrementSendQueueFull();
            return new ValueTask<SendResult>(new SendResult(SendStatus.QueueFull, resolvedSystemBytes));
        }

        return new ValueTask<SendResult>(new SendResult(SendStatus.Queued, resolvedSystemBytes));
    }

    private async Task RunAsync()
    {
        var reason = DisconnectReason.None;
        try
        {
            // 传输层已在 ConnectAsync / accept 阶段完成建链（T5 与 tcp_connect_timeout 由引擎负责）。
            _tcpConnected = true;
            _connectedMonotonic = _engine.Elapsed;
            Interlocked.Exchange(ref _lastActivityTicks, _connectedMonotonic.Ticks);
            _engine.Metrics.OnConnectionOpened();
            PublishEvent(ConnectorEventType.TcpConnected, DisconnectReason.None, TimeSpan.Zero);

            _writerTask = WriteLoopAsync();
            SetState(HsmsState.NotSelected);
            if (_options.Role == ConnectorRole.Active)
            {
                await SendSelectRequestAsync().ConfigureAwait(false);
            }

            reason = await ReadLoopAsync().ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested)
        {
            reason = CurrentCloseReason();
        }
        catch (IOException)
        {
            reason = DisconnectReason.PeerReset;
        }
        catch (System.Net.Sockets.SocketException)
        {
            reason = DisconnectReason.PeerReset;
        }
        catch (Exception)
        {
            _engine.Metrics.IncrementLocalError();
            reason = DisconnectReason.LocalError;
        }
        finally
        {
            await CloseCoreAsync(reason).ConfigureAwait(false);
        }
    }

    private async Task<DisconnectReason> ReadLoopAsync()
    {
        var reader = _transport.Input;
        try
        {
            while (true)
            {
                ReadResult result;
                try
                {
                    result = await reader.ReadAsync(_lifetime.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return CurrentCloseReason();
                }
                catch (IOException)
                {
                    return DisconnectReason.PeerReset;
                }
                catch (ObjectDisposedException)
                {
                    return DisconnectReason.PeerReset;
                }

                var buffer = result.Buffer;
                var consumed = buffer.Start;
                var examined = buffer.End;
                DisconnectReason? pending = null;
                var drainable = false;
                var stalled = false;

                try
                {
                    if (!TryReserveBuffer((int)buffer.Length))
                    {
                        // BP-2/CON-3：超每连接上限或总配额 → 断链，绝不丢帧（用例 32）。
                        _engine.Metrics.IncrementBufferOverflow();
                        pending = DisconnectReason.LocalError;
                    }
                    else
                    {
                        // SequenceReader 是 ref struct，不能跨 await：每帧用剩余切片重建一个。
                        while (true)
                        {
                            var remaining = buffer.Slice(consumed);
                            var sequence = new SequenceReader<byte>(remaining);
                            var status = HsmsFrameParser.TryRead(
                                ref sequence,
                                _engine.Options.MaxMessageSize,
                                out var frame,
                                out _);
                            if (status == HsmsFrameParseStatus.NeedMoreData)
                            {
                                break;
                            }

                            if (status == HsmsFrameParseStatus.Error)
                            {
                                _engine.Metrics.IncrementProtocolError();
                                pending = DisconnectReason.ProtocolError;
                                break;
                            }

                            if (pending.HasValue)
                            {
                                // DC-1：断链已决定时先把同批已到达的数据帧交付完，再发 TcpDisconnected。
                                if (drainable)
                                {
                                    await DrainFrameAsync(frame).ConfigureAwait(false);
                                }

                                consumed = buffer.GetPosition(frame.FrameLength, consumed);
                                continue;
                            }

                            var outcome = await HandleFrameAsync(frame).ConfigureAwait(false);
                            if (outcome.Outcome == HandleOutcome.Stalled)
                            {
                                // 背压：不推进 consumed，等消费者腾出空位后重读同一帧（BP-1）。
                                stalled = true;
                                break;
                            }

                            consumed = buffer.GetPosition(frame.FrameLength, consumed);
                            if (outcome.Outcome == HandleOutcome.Disconnect)
                            {
                                pending = outcome.Reason;
                                drainable = true;
                            }
                        }

                        UpdateInterCharacterTimer(buffer.Length > 0, !buffer.Slice(consumed).IsEmpty);
                    }

                    if (pending.HasValue)
                    {
                        return pending.Value;
                    }

                    if (stalled)
                    {
                        // 未消费的数据保持未消费，下一次 ReadAsync 会重新返回。
                        examined = consumed;
                        continue;
                    }

                    if (result.IsCompleted)
                    {
                        return DisconnectReason.PeerClosed;
                    }

                    if (result.IsCanceled)
                    {
                        return CurrentCloseReason();
                    }
                }
                finally
                {
                    var consumedBytes = (int)buffer.Slice(buffer.Start, consumed).Length;
                    if (consumedBytes > 0)
                    {
                        _reservedBufferedBytes -= consumedBytes;
                        _engine.ReleaseBufferedBytes(consumedBytes);
                    }

                    reader.AdvanceTo(consumed, examined);
                }
            }
        }
        finally
        {
            await reader.CompleteAsync().ConfigureAwait(false);
        }
    }

    /// <summary>占用接收缓冲配额；返回 false 表示超每连接上限或进程总配额。</summary>
    private bool TryReserveBuffer(int buffered)
    {
        var delta = buffered - _reservedBufferedBytes;
        if (delta <= 0)
        {
            return true;
        }

        if (buffered > _engine.Options.MaxBufferedBytes)
        {
            return false;
        }

        if (!_engine.TryReserveBufferedBytes(delta))
        {
            return false;
        }

        _reservedBufferedBytes = buffered;
        return true;
    }

    /// <summary>
    /// 断链排空（需求 DC-1）：只交付已到达的数据帧，控制消息不再处理；
    /// 消费者长时间不腾空位时按 close_timeout 有界等待，超时计丢帧后放弃（DC-10）。
    /// </summary>
    private async ValueTask DrainFrameAsync(ParsedHsmsFrame frame)
    {
        if (!frame.Header.IsDataMessage || frame.Header.PType != 0 || State != HsmsState.Selected)
        {
            return;
        }

        var inbound = new InboundFrame(
            _connId,
            frame.Header,
            frame.Body,
            _engine.Clock.GetUtcNow(),
            _engine.Elapsed);
        using var drainCts = new CancellationTokenSource(_engine.Options.CloseTimeout);
        while (true)
        {
            var status = await _engine.DeliverFrameAsync(inbound, drainCts.Token).ConfigureAwait(false);
            if (status == FrameDeliveryStatus.Accepted)
            {
                return;
            }

            if (status == FrameDeliveryStatus.Backpressure)
            {
                continue;
            }

            _engine.Metrics.IncrementFrameDropped();
            return;
        }
    }

    private async ValueTask<FrameOutcome> HandleFrameAsync(ParsedHsmsFrame frame)
    {
        var header = frame.Header;
        if (header.IsDataMessage)
        {
            _engine.Metrics.IncrementFrameReceived();
        }

        // 需求 §9.3：先判开关（关闭时零记录零分配），再做任何格式化/拷贝。
        TraceInbound(header, frame.Body);

        if (header.IsDataMessage)
        {
            // SM-2/SM-3：未 SELECTED 不得交付数据帧，必须回 Reject(Entity Not Selected)。
            if (State != HsmsState.Selected)
            {
                _engine.Metrics.IncrementRejectedDataFrame();
                // 先计数再回包：客户端收到 Reject 时指标必须已可见，避免读响应与计数自增竞争。
                await SendRejectAsync(header, RejectReasonCode.EntityNotSelected).ConfigureAwait(false);
                return FrameOutcome.Continue;
            }

            if (header.PType != 0)
            {
                await SendRejectAsync(header, RejectReasonCode.PTypeNotSupported).ConfigureAwait(false);
                return FrameOutcome.Continue;
            }

            var inbound = new InboundFrame(
                _connId,
                header,
                frame.Body,
                _engine.Clock.GetUtcNow(),
                _engine.Elapsed);
            var status = await _engine.DeliverFrameAsync(inbound, _lifetime.Token).ConfigureAwait(false);
            return status switch
            {
                FrameDeliveryStatus.Accepted => FrameOutcome.Continue,
                FrameDeliveryStatus.Backpressure => FrameOutcome.Stalled,
                FrameDeliveryStatus.Canceled => FrameOutcome.Disconnect(CurrentCloseReason()),
                _ => FrameOutcome.Disconnect(DisconnectReason.LocalError),
            };
        }

        if (!HsmsControlKindInfo.TryFromSType(header.SType, out var kind))
        {
            await SendRejectAsync(header, RejectReasonCode.STypeNotSupported).ConfigureAwait(false);
            return FrameOutcome.Continue;
        }

        if (header.PType != 0)
        {
            await SendRejectAsync(header, RejectReasonCode.PTypeNotSupported).ConfigureAwait(false);
            return FrameOutcome.Continue;
        }

        switch (kind)
        {
            case HsmsControlKind.SelectRequest:
                return ToOutcome(await HandleSelectRequestAsync(header).ConfigureAwait(false));
            case HsmsControlKind.SelectResponse:
                return ToOutcome(await HandleSelectResponseAsync(header).ConfigureAwait(false));
            case HsmsControlKind.DeselectRequest:
                return ToOutcome(await HandleDeselectRequestAsync(header).ConfigureAwait(false));
            case HsmsControlKind.DeselectResponse:
                return FrameOutcome.Continue;
            case HsmsControlKind.LinktestRequest:
                await SendControlAsync(new HsmsHeader(
                    header.SessionId,
                    false,
                    0,
                    0,
                    0,
                    (byte)HsmsControlKind.LinktestResponse,
                    header.SystemBytes)).ConfigureAwait(false);
                return FrameOutcome.Continue;
            case HsmsControlKind.LinktestResponse:
                return ToOutcome(await HandleLinktestResponseAsync(header).ConfigureAwait(false));
            case HsmsControlKind.RejectRequest:
                _engine.Metrics.IncrementRejectReceived();
                return FrameOutcome.Continue;
            case HsmsControlKind.SeparateRequest:
                return ToOutcome(HandleSeparateRequest(header));
            default:
                return FrameOutcome.Continue;
        }
    }

    private static FrameOutcome ToOutcome(DisconnectReason? reason) =>
        reason.HasValue ? FrameOutcome.Disconnect(reason.Value) : FrameOutcome.Continue;

    private async ValueTask<DisconnectReason?> HandleSelectRequestAsync(HsmsHeader header)
    {
        if (_options.Role == ConnectorRole.Active)
        {
            // §2.1：ACTIVE 收到 Select.req 属配置错误，回 Reject，不迁移状态。
            await SendRejectAsync(header, RejectReasonCode.STypeNotSupported).ConfigureAwait(false);
            return null;
        }

        if (State == HsmsState.Selected)
        {
            await SendSelectResponseAsync(header, (byte)SelectStatus.AlreadyActive).ConfigureAwait(false);
            return null;
        }

        // IDR-11：0xFFFF 是 Linktest 专用，不得当作设备号；直接 129，不查表。
        if (header.SessionId == HsmsHeaderCodec.LinktestSessionId)
        {
            await SendSelectResponseAsync(header, SelectStatusCodes.DeviceIdMismatch).ConfigureAwait(false);
            _engine.Metrics.IncrementSelectRejection(SelectStatusCodes.DeviceIdMismatch);
            return DisconnectReason.SelectRejected;
        }

        if (!_deviceResolved)
        {
            var match = ResolveDevice(header.SessionId, out var deviceId);
            switch (match)
            {
                case DeviceMatch.Matched:
                    _sessionId = deviceId;
                    _deviceResolved = true;
                    break;
                case DeviceMatch.IdMismatch:
                    await SendSelectResponseAsync(header, SelectStatusCodes.DeviceIdMismatch).ConfigureAwait(false);
                    _engine.Metrics.IncrementSelectRejection(SelectStatusCodes.DeviceIdMismatch);
                    return DisconnectReason.SelectRejected;
                default:
                    await SendSelectResponseAsync(header, SelectStatusCodes.IpUnregistered).ConfigureAwait(false);
                    _engine.Metrics.IncrementSelectRejection(SelectStatusCodes.IpUnregistered);
                    return DisconnectReason.SelectRejected;
            }
        }

        var status = _engine.Policy.EvaluateSelectRequest(
            new SelectRequestContext(_connId, RemoteAddress, header.SessionId, _sessionId));
        _lastSelectStatus = (byte)status;
        if (status != SelectStatus.Established)
        {
            await SendSelectResponseAsync(header, (byte)status).ConfigureAwait(false);
            _engine.Metrics.IncrementSelectRejection((byte)status);
            return DisconnectReason.SelectRejected;
        }

        await SendSelectResponseAsync(header, (byte)SelectStatus.Established).ConfigureAwait(false);
        EnterSelected();
        return null;
    }

    private async ValueTask<DisconnectReason?> HandleSelectResponseAsync(HsmsHeader header)
    {
        // PASSIVE 收到未请求的 Select.rsp：Reject(Transaction Not Open)（§4.4 ReasonCode 3）。
        if (_options.Role != ConnectorRole.Active)
        {
            await SendRejectAsync(header, RejectReasonCode.TransactionNotOpen).ConfigureAwait(false);
            return null;
        }

        uint? pending;
        lock (_gate)
        {
            pending = _pendingSelectSystemBytes;
            if (pending == header.SystemBytes)
            {
                _pendingSelectSystemBytes = null;
            }
        }

        if (pending is null || pending.Value != header.SystemBytes)
        {
            // 没有对应的未决 Select.req：Reject(Transaction Not Open)，连接保持。
            await SendRejectAsync(header, RejectReasonCode.TransactionNotOpen).ConfigureAwait(false);
            return null;
        }

        _timer.Cancel(ConnectorTimeoutKind.ControlTransaction, header.SystemBytes);

        var status = header.Function;
        _lastSelectStatus = status;
        var expectedDeviceId = _options.DeviceId ?? 0;

        // I7 / SR-1：Select.rsp 的 SessionID 必须等于本端发出的设备号，否则断链。
        if (header.SessionId != expectedDeviceId)
        {
            _engine.Metrics.IncrementSelectRejection(status);
            return DisconnectReason.SelectRejected;
        }

        if (status == (byte)SelectStatus.Established)
        {
            _sessionId = expectedDeviceId;
            _deviceResolved = true;
            EnterSelected();
            return null;
        }

        _engine.Metrics.IncrementSelectRejection(status);
        var action = _engine.Policy.OnSelectRejected(
            new SelectRejectedContext(_connId, header.SessionId, status, false));
        return action == SelectRejectAction.Disconnect ? DisconnectReason.SelectRejected : null;
    }

    private async ValueTask<DisconnectReason?> HandleLinktestResponseAsync(HsmsHeader header)
    {
        // §4.4 ReasonCode 3：没有对应未决 Linktest.req 的 .rsp。
        if (!_pendingLinktests.TryRemove(header.SystemBytes, out _))
        {
            await SendRejectAsync(header, RejectReasonCode.TransactionNotOpen).ConfigureAwait(false);
            return null;
        }

        _timer.Cancel(ConnectorTimeoutKind.ControlTransaction, header.SystemBytes);
        _engine.Metrics.IncrementLinktestReceived();
        Interlocked.Exchange(ref _lastActivityTicks, _engine.Elapsed.Ticks);
        return null;
    }

    private async ValueTask<DisconnectReason?> HandleDeselectRequestAsync(HsmsHeader header)
    {
        if (State == HsmsState.Selected)
        {
            await SendControlAsync(new HsmsHeader(
                header.SessionId,
                false,
                0,
                0,
                0,
                (byte)HsmsControlKind.DeselectResponse,
                header.SystemBytes)).ConfigureAwait(false);
            SetState(HsmsState.NotSelected);
            PublishEvent(ConnectorEventType.HsmsDeselected, DisconnectReason.DeselectReceived, _engine.Elapsed - _connectedMonotonic);

            // ACTIVE 负责发起 Select：被 Deselect 后重新建会话（§2.1）。
            if (_options.Role == ConnectorRole.Active && Volatile.Read(ref _closePhase) == (int)ClosePhase.None)
            {
                await SendSelectRequestAsync().ConfigureAwait(false);
            }

            return null;
        }

        // 未 SELECTED 时回非 0（1 = Not Established）。
        await SendControlAsync(new HsmsHeader(
            header.SessionId,
            false,
            0,
            1,
            0,
            (byte)HsmsControlKind.DeselectResponse,
            header.SystemBytes)).ConfigureAwait(false);
        return null;
    }

    private DisconnectReason? HandleSeparateRequest(in HsmsHeader header)
    {
        if (State != HsmsState.Selected)
        {
            // B6：NOT_SELECTED 收到 Separate.req 忽略。
            return null;
        }

        SetState(HsmsState.NotSelected);
        PublishEvent(ConnectorEventType.HsmsDeselected, DisconnectReason.SeparateReceived, _engine.Elapsed - _connectedMonotonic);
        return DisconnectReason.PeerClosed;
    }

    private void EnterSelected()
    {
        // J11：关闭请求已受理后不得再迁移 SELECTED（主动断开可打断任何状态）。
        if (Volatile.Read(ref _closePhase) != (int)ClosePhase.None)
        {
            return;
        }

        // SM-8：进入 SELECTED 的前提是设备号已确定且校验通过。
        if (!_deviceResolved)
        {
            throw new InvalidOperationException("设备号未校验通过，不得进入 SELECTED（SM-8）。");
        }

        SetState(HsmsState.Selected);
        PublishEvent(ConnectorEventType.HsmsSelected, DisconnectReason.None, _engine.Elapsed - _connectedMonotonic);
    }

    private DeviceMatch ResolveDevice(ushort reportedSessionId, out ushort deviceId)
    {
        try
        {
            return _engine.DeviceResolver.Resolve(RemoteAddress, reportedSessionId, out deviceId);
        }
        catch (Exception)
        {
            // IDR-7：解析器异常转 Failed，不向协议层穿透。
            deviceId = 0;
            _engine.Metrics.IncrementResolverFailure();
            return DeviceMatch.Failed;
        }
    }

    private IPAddress RemoteAddress => _transport.RemoteEndPoint is IPEndPoint ip ? ip.Address : IPAddress.None;

    private async ValueTask SendSelectRequestAsync()
    {
        var deviceId = _options.DeviceId ?? 0;
        var systemBytes = NextSystemBytes();
        if (!_timer.TryArm(
                ConnectorTimeoutKind.ControlTransaction,
                systemBytes,
                _engine.Options.T6ControlTransaction,
                out _))
        {
            // A10：槽位/事务表溢出必须明确失败，不得静默丢弃。
            _engine.Metrics.IncrementTimerOverflow();
            RequestClose(DisconnectReason.LocalError);
            return;
        }

        lock (_gate)
        {
            _pendingSelectSystemBytes = systemBytes;
        }

        Interlocked.Increment(ref _selectRequestsSent);
        await SendControlAsync(new HsmsHeader(
            deviceId,
            false,
            0,
            0,
            0,
            (byte)HsmsControlKind.SelectRequest,
            systemBytes)).ConfigureAwait(false);
    }

    private async ValueTask SendSelectResponseAsync(HsmsHeader request, byte status)
    {
        Interlocked.Increment(ref _selectResponsesSent);
        _lastSelectStatus = status;
        await SendControlAsync(new HsmsHeader(
            request.SessionId,
            false,
            0,
            status,
            0,
            (byte)HsmsControlKind.SelectResponse,
            request.SystemBytes)).ConfigureAwait(false);
    }

    private async ValueTask SendRejectAsync(HsmsHeader rejected, byte reasonCode)
    {
        // §4.4：SessionID/SystemBytes 抄被拒消息，SType=7，HB2 定死为被拒消息的 SType。
        Interlocked.Increment(ref _rejectRequestsSent);
        await SendControlAsync(new HsmsHeader(
            rejected.SessionId,
            false,
            rejected.SType,
            reasonCode,
            0,
            (byte)HsmsControlKind.RejectRequest,
            rejected.SystemBytes)).ConfigureAwait(false);
    }

    private async ValueTask SendControlAsync(HsmsHeader header)
    {
        var frame = HsmsHeaderCodec.BuildFrame(header, ReadOnlySpan<byte>.Empty);
        await _sendQueue.Writer.WriteAsync(new OutboundItem(frame, null), _lifetime.Token).ConfigureAwait(false);
    }

    private async ValueTask SendSeparateRequestAsync()
    {
        Interlocked.Increment(ref _separateRequestsSent);
        var frame = HsmsHeaderCodec.BuildFrame(
            new HsmsHeader(SessionId, false, 0, 0, 0, (byte)HsmsControlKind.SeparateRequest, NextSystemBytes()),
            ReadOnlySpan<byte>.Empty);
        var written = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_sendQueue.Writer.TryWrite(new OutboundItem(frame, written)))
        {
            return;
        }

        try
        {
            await written.Task.WaitAsync(_engine.Options.CloseTimeout).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // 写失败 / 超时：继续走强制关闭（CD-10）。
        }
    }

    private void SendLinktest()
    {
        var systemBytes = NextSystemBytes();
        if (!_timer.TryArm(
                ConnectorTimeoutKind.ControlTransaction,
                systemBytes,
                _engine.Options.T6ControlTransaction,
                out _))
        {
            _engine.Metrics.IncrementTimerOverflow();
            RequestClose(DisconnectReason.LocalError);
            return;
        }

        _pendingLinktests[systemBytes] = 1;
        _engine.Metrics.IncrementLinktestSent();

        var frame = HsmsHeaderCodec.BuildFrame(
            new HsmsHeader(SessionId, false, 0, 0, 0, (byte)HsmsControlKind.LinktestRequest, systemBytes),
            ReadOnlySpan<byte>.Empty);
        if (!_sendQueue.Writer.TryWrite(new OutboundItem(frame, null)))
        {
            _pendingLinktests.TryRemove(systemBytes, out _);
            _timer.Cancel(ConnectorTimeoutKind.ControlTransaction, systemBytes);
            _engine.Metrics.IncrementSendQueueFull();
        }
    }

    /// <summary>
    /// T7 与 Linktest 空闲到期抖动（需求 CON-5：±5%，只允许这两类；T5/T6/T8 绝不加）。
    /// </summary>
    private TimeSpan Jittered(TimeSpan delay)
    {
        var fraction = _engine.Options.TimerJitterFraction;
        if (fraction <= 0)
        {
            return delay;
        }

        var maxTicks = (long)(delay.Ticks * fraction);
        if (maxTicks <= 0)
        {
            return delay;
        }

        var offset = Random.Shared.NextInt64(-maxTicks, maxTicks + 1);
        var ticks = delay.Ticks + offset;
        return TimeSpan.FromTicks(ticks < 1 ? 1 : ticks);
    }

    /// <summary>
    /// T8 是字节间超时（需求 §6.5 规则 8）：只判「距上次收到新字节」，
    /// 存在半包时重置截止时刻，收齐后取消；重置不得触发 ITimer.Change（A14）。
    /// </summary>
    private void UpdateInterCharacterTimer(bool hasNewBytes, bool partialPending)
    {
        if (hasNewBytes)
        {
            Interlocked.Exchange(ref _lastActivityTicks, _engine.Elapsed.Ticks);
        }

        Volatile.Write(ref _partialPending, partialPending ? 1 : 0);
        if (partialPending)
        {
            _timer.Touch(ConnectorTimeoutKind.InterCharacter, 0, _engine.Options.T8InterCharacter);
        }
        else
        {
            _timer.Cancel(ConnectorTimeoutKind.InterCharacter, 0);
        }
    }

    /// <summary>
    /// 状态迁移后无条件重排定时器（需求 §6.5 规则 2 / A5）：
    /// 先取消新状态下不应存在的槽，再按新状态登记。
    /// </summary>
    private void ResyncTimers()
    {
        if (Volatile.Read(ref _closing) != 0 || Volatile.Read(ref _closePhase) != (int)ClosePhase.None)
        {
            _timer.CancelAll();
            return;
        }

        if (State == HsmsState.Selected)
        {
            _timer.Cancel(ConnectorTimeoutKind.NotSelected, 0);
            if (!_timer.TryArm(ConnectorTimeoutKind.LinktestIdle, 0, Jittered(_engine.Options.LinktestIdle), out _))
            {
                _engine.Metrics.IncrementTimerOverflow();
            }

            return;
        }

        _timer.Cancel(ConnectorTimeoutKind.LinktestIdle, 0);
        if (_options.Role == ConnectorRole.Passive && State == HsmsState.NotSelected)
        {
            if (!_timer.TryArm(ConnectorTimeoutKind.NotSelected, 0, Jittered(_engine.Options.T7NotSelected), out _))
            {
                _engine.Metrics.IncrementTimerOverflow();
            }
        }
        else
        {
            _timer.Cancel(ConnectorTimeoutKind.NotSelected, 0);
        }
    }

    /// <summary>
    /// 定时器回调（需求 A6/A7）：只做标记与入队，不做 I/O；处理前双校验状态与超时类型。
    /// </summary>
    private void OnTimeout(ConnectorTimeoutKind kind, uint referenceId)
    {
        switch (kind)
        {
            case ConnectorTimeoutKind.ControlTransaction:
                OnControlTransactionTimeout(referenceId);
                break;
            case ConnectorTimeoutKind.NotSelected:
                if (_options.Role == ConnectorRole.Passive && State == HsmsState.NotSelected)
                {
                    _engine.Metrics.IncrementTimeout();
                    RequestClose(DisconnectReason.Timeout);
                }

                break;
            case ConnectorTimeoutKind.InterCharacter:
                if (Volatile.Read(ref _partialPending) != 0)
                {
                    _engine.Metrics.IncrementTimeout();
                    RequestClose(DisconnectReason.Timeout);
                }

                break;
            case ConnectorTimeoutKind.LinktestIdle:
                HandleLinktestIdle();
                break;
        }
    }

    private void OnControlTransactionTimeout(uint systemBytes)
    {
        var selectTimedOut = false;
        lock (_gate)
        {
            if (_pendingSelectSystemBytes == systemBytes)
            {
                _pendingSelectSystemBytes = null;
                selectTimedOut = true;
            }
        }

        var linktestTimedOut = _pendingLinktests.TryRemove(systemBytes, out _);
        if (selectTimedOut || linktestTimedOut)
        {
            _engine.Metrics.IncrementTimeout();
            RequestClose(DisconnectReason.Timeout);
        }
    }

    private void HandleLinktestIdle()
    {
        if (State != HsmsState.Selected)
        {
            return;
        }

        var idle = _engine.Elapsed - TimeSpan.FromTicks(Interlocked.Read(ref _lastActivityTicks));
        if (idle >= _engine.Options.LinktestIdle)
        {
            SendLinktest();
        }

        // A11：无论是否发送都重排下一次，不使用固定周期参数。
        if (!_timer.TryArm(ConnectorTimeoutKind.LinktestIdle, 0, Jittered(_engine.Options.LinktestIdle), out _))
        {
            _engine.Metrics.IncrementTimerOverflow();
        }
    }

    private async Task WriteLoopAsync()
    {
        try
        {
            while (await _sendQueue.Reader.WaitToReadAsync().ConfigureAwait(false))
            {
                while (_sendQueue.Reader.TryRead(out var item))
                {
                    try
                    {
                        await _transport.WriteAsync(item.Frame, CancellationToken.None).ConfigureAwait(false);
                        Interlocked.Exchange(ref _lastActivityTicks, _engine.Elapsed.Ticks);
                        _engine.Metrics.IncrementFrameSent();
                        TraceOutbound(item.Frame);
                        item.Written?.TrySetResult();
                    }
                    catch (Exception ex)
                    {
                        item.Written?.TrySetException(ex);
                        _engine.Metrics.IncrementLocalError();
                        SetCloseReason(DisconnectReason.LocalError);
                        CancelLifetime();
                        return;
                    }
                }
            }
        }
        catch (Exception)
        {
            // 队列被完成或传输关闭：读循环会观察并收敛。
        }
    }

    private async Task CloseCoreAsync(DisconnectReason reason)
    {
        try
        {
            Volatile.Write(ref _closing, 1);
            _timer.CancelAll();

            if (_tcpConnected)
            {
                if (State == HsmsState.Selected)
                {
                    if (reason == DisconnectReason.ClosedByRequest)
                    {
                        await SendSeparateRequestAsync().ConfigureAwait(false);
                    }

                    SetState(HsmsState.NotSelected);
                    PublishEvent(ConnectorEventType.HsmsDeselected, reason, _engine.Elapsed - _connectedMonotonic);
                }

                _sendQueue.Writer.TryComplete();
                if (_writerTask is not null)
                {
                    try
                    {
                        await _writerTask.WaitAsync(_engine.Options.CloseTimeout).ConfigureAwait(false);
                    }
                    catch (Exception)
                    {
                        // 超时 / 写失败：继续强制关闭（CD-10）。
                    }
                }

                try
                {
                    // CD-10：关闭动作本身也受 close_timeout 约束，避免传输实现卡死关闭路径。
                    await _transport.CloseAsync(CancellationToken.None)
                        .AsTask()
                        .WaitAsync(_engine.Options.CloseTimeout)
                        .ConfigureAwait(false);
                }
                catch (Exception)
                {
                    // 关闭幂等，异常不外抛。
                }

                // B9/SM-5：关闭后状态必须收敛 NOT_CONNECTED（事件观察者看到的也应是终态）。
                SetState(HsmsState.NotConnected);

                // LC-8/CD-8：设备号索引释放必须严格早于 TcpDisconnected（CF2 依赖该顺序）。
                ReleaseDeviceLease();

                // EV-12/H8：TcpDisconnected 必须是同一连接的最后一条事件。
                PublishEvent(ConnectorEventType.TcpDisconnected, reason, _engine.Elapsed - _connectedMonotonic);
                _engine.Metrics.OnConnectionClosed(reason);
            }
            else
            {
                try
                {
                    await _transport.CloseAsync(CancellationToken.None)
                        .AsTask()
                        .WaitAsync(_engine.Options.CloseTimeout)
                        .ConfigureAwait(false);
                }
                catch (Exception)
                {
                    // 连接未建立成功，关闭异常忽略。
                }

                ReleaseDeviceLease();
            }
        }
        finally
        {
            if (_reservedBufferedBytes > 0)
            {
                _engine.ReleaseBufferedBytes(_reservedBufferedBytes);
                _reservedBufferedBytes = 0;
            }

            // B9/SM-5：未建立 TCP 的失败路径同样收敛到 NOT_CONNECTED。
            SetState(HsmsState.NotConnected);
            _timer.Dispose();
            Volatile.Write(ref _closePhase, (int)ClosePhase.Completed);
            _closed.TrySetResult();
            _engine.OnConnectionCompleted(_connId, _options, reason);
        }
    }

    /// <summary>释放设备号占用（需求 LC-8：实现方保证同步、非阻塞、不抛异常）。</summary>
    private void ReleaseDeviceLease()
    {
        if (!_deviceResolved)
        {
            return;
        }

        try
        {
            _engine.Options.DeviceLease.Release(_connId, _sessionId);
        }
        catch (Exception)
        {
            // 钩子异常不得破坏关闭收敛；索引实现应自行保证不抛。
        }
    }

    private ConnectorTraceSettings? EffectiveTraceSettings()
    {
        var settings = Volatile.Read(ref _traceOverride) ?? _engine.TraceSettings;
        if (settings.Level == ConnectorTraceLevel.Off)
        {
            return null;
        }

        // TR-6：L2 限时，到期后按关闭处理（懒判断，不额外挂定时器）。
        return settings.IsActive(_engine.Clock.GetUtcNow()) ? settings : null;
    }

    private void TraceInbound(in HsmsHeader header, ReadOnlySequence<byte> body)
    {
        var settings = EffectiveTraceSettings();
        if (settings is null || (settings.Direction & ConnectorTraceDirection.Inbound) == 0)
        {
            return;
        }

        // TR-2：追踪失败不得影响收发（异常只计数）。
        try
        {
            var length = (int)Math.Min(body.Length, int.MaxValue);
            byte[]? copy = null;
            var truncated = false;
            if (settings.Level >= ConnectorTraceLevel.Bytes)
            {
                var take = Math.Min(length, settings.EffectiveMaxBodyBytes);
                if (take > 0)
                {
                    copy = new byte[take];
                    body.Slice(0, take).CopyTo(copy);
                }

                truncated = take < length;
            }

            var record = new ConnectorTraceRecord(
                _connId,
                SessionId,
                ConnectorTraceDirection.Inbound,
                header.IsDataMessage ? ConnectorTraceCategory.DataMessage : ConnectorTraceCategory.ControlMessage,
                _engine.Clock.GetUtcNow(),
                _engine.Elapsed,
                header,
                copy,
                length,
                truncated);
            _engine.PublishTrace(in record);
        }
        catch (Exception)
        {
            _engine.Metrics.IncrementTraceError();
        }
    }

    private void TraceOutbound(byte[] frame)
    {
        var settings = EffectiveTraceSettings();
        if (settings is null || (settings.Direction & ConnectorTraceDirection.Outbound) == 0)
        {
            return;
        }

        // TR-2：追踪失败不得影响收发（异常只计数）。
        try
        {
            var header = HsmsHeaderCodec.Parse(
                frame.AsSpan(HsmsHeaderCodec.LengthPrefixSize, HsmsHeaderCodec.HeaderSize));
            var length = frame.Length - HsmsHeaderCodec.MinimumFrameSize;
            byte[]? copy = null;
            var truncated = false;
            if (settings.Level >= ConnectorTraceLevel.Bytes && length > 0)
            {
                var take = Math.Min(length, settings.EffectiveMaxBodyBytes);
                if (take > 0)
                {
                    copy = new byte[take];
                    Array.Copy(frame, HsmsHeaderCodec.MinimumFrameSize, copy, 0, take);
                }

                truncated = take < length;
            }

            var record = new ConnectorTraceRecord(
                _connId,
                SessionId,
                ConnectorTraceDirection.Outbound,
                header.IsDataMessage ? ConnectorTraceCategory.DataMessage : ConnectorTraceCategory.ControlMessage,
                _engine.Clock.GetUtcNow(),
                _engine.Elapsed,
                header,
                copy,
                length,
                truncated);
            _engine.PublishTrace(in record);
        }
        catch (Exception)
        {
            _engine.Metrics.IncrementTraceError();
        }
    }

    private void PublishEvent(ConnectorEventType eventType, DisconnectReason reason, TimeSpan duration)
    {
        var connectorEvent = new ConnectorEvent(
            eventType,
            _connId,
            _engine.Clock.GetUtcNow(),
            _engine.Elapsed,
            _remote,
            _options.Role,
            SessionId,
            reason,
            duration);
        _engine.Publish(in connectorEvent);
    }

    private void SetState(HsmsState state)
    {
        // J11：关闭请求已受理后不得再迁移 SELECTED（NOT_SELECTED/NOT_CONNECTED 的收敛仍允许）。
        if (state == HsmsState.Selected && Volatile.Read(ref _closePhase) != (int)ClosePhase.None)
        {
            return;
        }

        lock (_gate)
        {
            _state = (int)state;
        }

        // 需求 §6.5 规则 2 / A5：每次迁移末尾无条件重排定时器。
        ResyncTimers();
    }

    private void SetCloseReason(DisconnectReason reason) =>
        Interlocked.CompareExchange(ref _closeReason, (int)reason, (int)DisconnectReason.None);

    private DisconnectReason CurrentCloseReason()
    {
        var reason = (DisconnectReason)Volatile.Read(ref _closeReason);
        return reason == DisconnectReason.None ? DisconnectReason.ClosedByRequest : reason;
    }

    private void CancelLifetime()
    {
        try
        {
            _lifetime.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // 已完成关闭。
        }
    }

    private uint NextSystemBytes()
    {
        while (true)
        {
            var next = unchecked((uint)Interlocked.Increment(ref _systemBytes));
            if (next != 0)
            {
                return next;
            }
        }
    }

    private ushort SessionId
    {
        get
        {
            lock (_gate)
            {
                return _sessionId;
            }
        }
    }
}

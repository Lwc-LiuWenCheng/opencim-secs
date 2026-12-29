using System.Buffers;
using System.Collections.Concurrent;
using OpenCim.Secs.Connector;

namespace OpenCim.Secs.Connector.Tests.TestSupport;

/// <summary>记录型事件 Sink（需求 G6）；可选串联一个下游 Sink 以验证异常隔离（G7）。</summary>
public sealed class RecordingEventSink : IConnectorEventSink
{
    private readonly List<ConnectorEvent> _events = [];
    private readonly SemaphoreSlim _signal = new(0, int.MaxValue);

    /// <summary>下游 Sink；其抛出的异常由引擎计数，不应影响记录。</summary>
    public IConnectorEventSink? Inner { get; set; }

    /// <summary>当前已记录事件（快照）。</summary>
    public IReadOnlyList<ConnectorEvent> Events
    {
        get
        {
            lock (_events)
            {
                return _events.ToArray();
            }
        }
    }

    /// <inheritdoc />
    public void OnEvent(in ConnectorEvent connectorEvent)
    {
        lock (_events)
        {
            _events.Add(connectorEvent);
        }

        _signal.Release();
        Inner?.OnEvent(in connectorEvent);
    }

    /// <summary>等待第一条满足条件的事件。</summary>
    public async Task<ConnectorEvent> WaitForAsync(
        Func<ConnectorEvent, bool> predicate,
        TimeSpan? timeout = null)
    {
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(5));
        while (true)
        {
            lock (_events)
            {
                foreach (var recorded in _events)
                {
                    if (predicate(recorded))
                    {
                        return recorded;
                    }
                }
            }

            var remaining = deadline - DateTime.UtcNow;
            if (remaining <= TimeSpan.Zero)
            {
                throw new TimeoutException($"等待事件超时。已收到：{Describe()}");
            }

            if (!await _signal.WaitAsync(remaining).ConfigureAwait(false))
            {
                throw new TimeoutException($"等待事件超时。已收到：{Describe()}");
            }
        }
    }

    /// <summary>
    /// 只扫描 ConnId 大于 <paramref name="afterConnId"/> 的事件（F1：避免命中上一轮已关闭连接的旧事件）。
    /// </summary>
    public Task<ConnectorEvent> WaitForAfterAsync(
        long afterConnId,
        Func<ConnectorEvent, bool> predicate,
        TimeSpan? timeout = null) =>
        WaitForAsync(e => e.ConnId > afterConnId && predicate(e), timeout);

    /// <summary>等待指定类型（可限定连接）的事件。</summary>
    public Task<ConnectorEvent> WaitForEventAsync(ConnectorEventType eventType, long? connId = null, TimeSpan? timeout = null) =>
        WaitForAsync(
            e => e.EventType == eventType && (connId is null || e.ConnId == connId.Value),
            timeout);

    /// <summary>等待某连接的事件数达到指定值（用于顺序断言）。</summary>
    public async Task WaitForCountAsync(long connId, int count, TimeSpan? timeout = null)
    {
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(5));
        while (true)
        {
            int actual;
            lock (_events)
            {
                actual = _events.Count(e => e.ConnId == connId);
            }

            if (actual >= count)
            {
                return;
            }

            var remaining = deadline - DateTime.UtcNow;
            if (remaining <= TimeSpan.Zero)
            {
                throw new TimeoutException($"等待连接 {connId} 的事件数达到 {count} 超时。已收到：{Describe()}");
            }

            if (!await _signal.WaitAsync(remaining).ConfigureAwait(false))
            {
                throw new TimeoutException($"等待连接 {connId} 的事件数达到 {count} 超时。已收到：{Describe()}");
            }
        }
    }

    /// <summary>等待某连接某类型事件累计达到指定条数（用于多轮 Select/Deselect 断言）。</summary>
    public async Task WaitForEventCountAsync(
        long connId,
        ConnectorEventType eventType,
        int count,
        TimeSpan? timeout = null)
    {
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(5));
        while (true)
        {
            int actual;
            lock (_events)
            {
                actual = _events.Count(e => e.ConnId == connId && e.EventType == eventType);
            }

            if (actual >= count)
            {
                return;
            }

            var remaining = deadline - DateTime.UtcNow;
            if (remaining <= TimeSpan.Zero)
            {
                throw new TimeoutException($"等待连接 {connId} 的 {eventType} 达到 {count} 条超时。已收到：{Describe()}");
            }

            if (!await _signal.WaitAsync(remaining).ConfigureAwait(false))
            {
                throw new TimeoutException($"等待连接 {connId} 的 {eventType} 达到 {count} 条超时。已收到：{Describe()}");
            }
        }
    }

    private string Describe()
    {
        lock (_events)
        {
            return string.Join(", ", _events.Select(e => $"{e.ConnId}:{e.EventType}({e.Reason})"));
        }
    }
}

/// <summary>总是抛异常的事件 Sink（需求 G7 / EV-10）。</summary>
public sealed class ThrowingEventSink : IConnectorEventSink
{
    /// <inheritdoc />
    public void OnEvent(in ConnectorEvent connectorEvent) => throw new InvalidOperationException("事件 Sink 故障注入。");
}

/// <summary>记录型数据帧 Sink（需求 G6）；Body 在回调内立即拷贝。</summary>
public sealed class RecordingFrameSink : IConnectorFrameSink
{
    private readonly ConcurrentQueue<RecordedFrame> _frames = new();
    private readonly SemaphoreSlim _signal = new(0, int.MaxValue);

    /// <summary>下游 Sink；抛异常由引擎计数（需求 H7）。</summary>
    public IConnectorFrameSink? Inner { get; set; }

    /// <summary>当前已记录帧（快照）。</summary>
    public IReadOnlyList<RecordedFrame> Frames => _frames.ToArray();

    /// <inheritdoc />
    public bool OnFrame(in InboundFrame frame)
    {
        _frames.Enqueue(new RecordedFrame(frame.ConnId, frame.Header, frame.Body.ToArray()));
        _signal.Release();
        return Inner?.OnFrame(in frame) ?? true;
    }

    /// <summary>等待第一条满足条件的帧。</summary>
    public async Task<RecordedFrame> WaitForFrameAsync(
        Func<RecordedFrame, bool> predicate,
        TimeSpan? timeout = null)
    {
        var deadline = DateTime.UtcNow + (timeout ?? TimeSpan.FromSeconds(5));
        while (true)
        {
            foreach (var recorded in _frames)
            {
                if (predicate(recorded))
                {
                    return recorded;
                }
            }

            var remaining = deadline - DateTime.UtcNow;
            if (remaining <= TimeSpan.Zero)
            {
                throw new TimeoutException("等待数据帧超时。");
            }

            if (!await _signal.WaitAsync(remaining).ConfigureAwait(false))
            {
                throw new TimeoutException("等待数据帧超时。");
            }
        }
    }
}

/// <summary>记录下来的数据帧。</summary>
public sealed record RecordedFrame(long ConnId, HsmsHeader Header, byte[] Body);

/// <summary>总是抛异常的数据帧 Sink（需求用例 29：回调异常必须断链）。</summary>
public sealed class ThrowingFrameSink : IConnectorFrameSink
{
    /// <inheritdoc />
    public bool OnFrame(in InboundFrame frame) => throw new InvalidOperationException("数据帧 Sink 故障注入。");
}

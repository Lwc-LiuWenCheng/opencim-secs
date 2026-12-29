using System.Net;

namespace OpenCim.Secs.Connector;

/// <summary>
/// T5 连接分离间隔未满足时抛出（需求 §6.2 / §4.5：T5 不得用定时器，入口校验远端表并返回「需等待」）。
/// </summary>
public sealed class ConnectorConnectThrottledException : Exception
{
    /// <summary>创建异常。</summary>
    public ConnectorConnectThrottledException(EndPoint remoteEndPoint, TimeSpan retryAfter)
        : base($"远端 {remoteEndPoint} 尚在 T5 连接分离间隔内，需等待 {retryAfter.TotalSeconds:0.###}s。")
    {
        RemoteEndPoint = remoteEndPoint;
        RetryAfter = retryAfter;
    }

    /// <summary>被限流的远端地址。</summary>
    public EndPoint RemoteEndPoint { get; }

    /// <summary>建议等待时长（严格非负）。</summary>
    public TimeSpan RetryAfter { get; }
}

/// <summary>
/// 进程级远端连接尝试表（需求 §6.2 T5 / §4.5 / 评审 A13）：
/// 记录每个远端上一次 ACTIVE 连接尝试结束时刻，保证下一次尝试间隔严格 ≥ T5；
/// 抖动只允许非负，绝不缩短间隔。表有容量上限，超限按 FIFO 淘汰。
/// </summary>
internal sealed class RemoteAttemptTable
{
    private readonly TimeProvider _clock;
    private readonly long _originTimestamp;
    private readonly TimeSpan _separationInterval;
    private readonly TimeSpan _maxJitter;
    private readonly int _capacity;
    private readonly object _gate = new();
    private readonly Dictionary<string, TimeSpan> _nextAllowed = new(StringComparer.Ordinal);
    private readonly Queue<string> _order = new();

    internal RemoteAttemptTable(
        TimeProvider clock,
        TimeSpan separationInterval,
        TimeSpan maxJitter,
        int capacity)
    {
        _clock = clock;
        _originTimestamp = clock.GetTimestamp();
        _separationInterval = separationInterval;
        _maxJitter = maxJitter;
        _capacity = capacity;
    }

    /// <summary>当前登记条目数。</summary>
    internal int Count
    {
        get
        {
            lock (_gate)
            {
                return _nextAllowed.Count;
            }
        }
    }

    /// <summary>检查现在是否允许对 <paramref name="remote"/> 发起新的连接尝试。</summary>
    internal bool TryBeginAttempt(EndPoint remote, out TimeSpan retryAfter)
    {
        var now = Now();
        lock (_gate)
        {
            if (_nextAllowed.TryGetValue(Key(remote), out var nextAllowed) && nextAllowed > now)
            {
                retryAfter = nextAllowed - now;
                return false;
            }

            retryAfter = TimeSpan.Zero;
            return true;
        }
    }

    /// <summary>登记一次尝试已结束（成功或失败），并计算下一次最早允许时刻。</summary>
    internal void EndAttempt(EndPoint remote)
    {
        var key = Key(remote);
        var nextAllowed = Now() + _separationInterval + NonNegativeJitter();
        lock (_gate)
        {
            if (!_nextAllowed.ContainsKey(key))
            {
                _order.Enqueue(key);
                while (_order.Count > _capacity)
                {
                    _nextAllowed.Remove(_order.Dequeue());
                }
            }

            _nextAllowed[key] = nextAllowed;
        }
    }

    private TimeSpan Now() => _clock.GetElapsedTime(_originTimestamp);

    private TimeSpan NonNegativeJitter()
    {
        if (_maxJitter <= TimeSpan.Zero)
        {
            return TimeSpan.Zero;
        }

        // 只加不减：抖动范围 [0, maxJitter]，保证间隔严格 ≥ T5（需求 §6.5 规则 9）。
        return TimeSpan.FromTicks(Random.Shared.NextInt64(_maxJitter.Ticks + 1));
    }

    private static string Key(EndPoint remote) => remote.ToString() ?? string.Empty;
}

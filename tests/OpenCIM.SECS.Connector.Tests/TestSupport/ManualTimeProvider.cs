namespace OpenCim.Secs.Connector.Tests.TestSupport;

/// <summary>
/// 手动推进的虚拟时钟（需求 TST-1/G1、A12：库内只用 TimeProvider，测试用虚拟时钟保证秒级用例瞬时完成）。
/// 定时器在 <see cref="Advance"/> 时同步到期，便于断言 Change 次数与空唤醒次数。
/// </summary>
public sealed class ManualTimeProvider : TimeProvider
{
    private readonly object _gate = new();
    private readonly List<ManualTimer> _timers = [];
    private DateTimeOffset _utcNow = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private int _createdTimerCount;

    /// <inheritdoc />
    public override long TimestampFrequency => TimeSpan.TicksPerSecond;

    /// <inheritdoc />
    public override DateTimeOffset GetUtcNow()
    {
        lock (_gate)
        {
            return _utcNow;
        }
    }

    /// <inheritdoc />
    public override long GetTimestamp()
    {
        lock (_gate)
        {
            return _utcNow.UtcTicks;
        }
    }

    /// <summary>累计创建的定时器数量。</summary>
    public int CreatedTimerCount
    {
        get
        {
            lock (_gate)
            {
                return _createdTimerCount;
            }
        }
    }

    /// <summary>当前仍存活的定时器数量。</summary>
    public int ActiveTimerCount
    {
        get
        {
            lock (_gate)
            {
                return _timers.Count;
            }
        }
    }

    /// <summary>推进虚拟时间并同步触发所有到期定时器。</summary>
    public void Advance(TimeSpan delta)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(delta, TimeSpan.Zero);

        List<ManualTimer> due;
        lock (_gate)
        {
            _utcNow += delta;
            due = [];
            foreach (var timer in _timers)
            {
                if (timer.IsDue(_utcNow.UtcTicks))
                {
                    due.Add(timer);
                }
            }

            // 先算出下一次到期时刻，避免回调里再 Change 造成重复触发。
            foreach (var timer in due)
            {
                timer.AdvancePastDue(_utcNow.UtcTicks);
            }
        }

        foreach (var timer in due)
        {
            timer.Fire();
        }
    }

    /// <summary>推进指定秒数。</summary>
    public void AdvanceSeconds(double seconds) => Advance(TimeSpan.FromSeconds(seconds));

    /// <inheritdoc />
    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        ArgumentNullException.ThrowIfNull(callback);

        var timer = new ManualTimer(this, callback, state);
        lock (_gate)
        {
            _timers.Add(timer);
            _createdTimerCount++;
        }

        timer.Change(dueTime, period);
        return timer;
    }

    private long NowTicks()
    {
        lock (_gate)
        {
            return _utcNow.UtcTicks;
        }
    }

    private void Remove(ManualTimer timer)
    {
        lock (_gate)
        {
            _timers.Remove(timer);
        }
    }

    private sealed class ManualTimer : ITimer
    {
        private readonly ManualTimeProvider _owner;
        private readonly TimerCallback _callback;
        private readonly object? _state;
        private long _dueTicks = long.MaxValue;
        private long _periodTicks = Timeout.Infinite;
        private bool _disposed;

        public ManualTimer(ManualTimeProvider owner, TimerCallback callback, object? state)
        {
            _owner = owner;
            _callback = callback;
            _state = state;
        }

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            lock (_owner._gate)
            {
                if (_disposed)
                {
                    return false;
                }

                _dueTicks = ToDueTicks(dueTime);
                _periodTicks = period == Timeout.InfiniteTimeSpan ? Timeout.Infinite : period.Ticks;
                return true;
            }
        }

        public void Dispose()
        {
            lock (_owner._gate)
            {
                if (_disposed)
                {
                    return;
                }

                _disposed = true;
            }

            _owner.Remove(this);
        }

        public ValueTask DisposeAsync()
        {
            Dispose();
            return ValueTask.CompletedTask;
        }

        internal bool IsDue(long nowTicks) => !_disposed && _dueTicks <= nowTicks;

        internal void AdvancePastDue(long nowTicks)
        {
            _dueTicks = _periodTicks == Timeout.Infinite ? long.MaxValue : nowTicks + _periodTicks;
        }

        internal void Fire()
        {
            if (_disposed)
            {
                return;
            }

            _callback(_state);
        }

        private long ToDueTicks(TimeSpan dueTime)
        {
            if (dueTime == Timeout.InfiniteTimeSpan)
            {
                return long.MaxValue;
            }

            var now = _owner.NowTicks();
            if (dueTime <= TimeSpan.Zero)
            {
                return now;
            }

            return now + dueTime.Ticks;
        }
    }
}

namespace OpenCim.Secs.Connector;

/// <summary>
/// 定时器槽位（需求 §6.5 规则 1：各超时独立成立域，互不互斥）。
/// 槽位与超时类型一一对应：T6 控制事务 / T7 未选中 / T8 字节间 / Linktest 空闲。
/// </summary>
public enum ConnectorTimeoutKind
{
    /// <summary>T6：控制事务超时（Select.req / Linktest.req 等 .rsp）。</summary>
    ControlTransaction = 0,

    /// <summary>T7：PASSIVE 建链后未进入 SELECTED。</summary>
    NotSelected = 1,

    /// <summary>T8：字节间超时（存在半包且长时间没有新字节）。</summary>
    InterCharacter = 2,

    /// <summary>Linktest 空闲周期。</summary>
    LinktestIdle = 3,
}

/// <summary>定时器操作失败原因（需求 A10：溢出必须明确失败并计数）。</summary>
public enum ConnectorTimeoutError
{
    /// <summary>成功。</summary>
    None = 0,

    /// <summary>槽位/事务表已满，无法登记新的截止时刻。</summary>
    Overflow = 1,

    /// <summary>调度器已释放。</summary>
    Disposed = 2,
}

/// <summary>
/// 单连接超时调度器（需求 §4.2 / 评审 A2/A3/A4/A5/A6/A7/A9/A10/A11/A14）：
/// 一个 <see cref="ITimer"/> + 4 个 deadline 槽；T6 槽只保存最早到期者，
/// 每个未决控制事务的截止时刻登记在独立事务表里（按 SystemBytes 区分）。
/// 到期回调只做收集与标记，不做 I/O，也不在锁内调用外部代码。
/// </summary>
public sealed class TimeoutScheduler : IDisposable
{
    /// <summary>槽位数量（T6/T7/T8/Linktest）。</summary>
    public const int SlotCount = 4;

    /// <summary>并发控制事务上限（超出按溢出处理，需求 A10）。</summary>
    public const int MaxControlTransactions = 4;

    private readonly TimeProvider _clock;
    private readonly long _originTimestamp;
    private readonly ITimer _timer;
    private readonly Action<ConnectorTimeoutKind, uint> _onExpired;
    private readonly object _gate = new();

    private readonly TimeSpan?[] _deadlines = new TimeSpan?[SlotCount];
    private readonly uint[] _references = new uint[SlotCount];
    private readonly Dictionary<uint, TimeSpan> _controlTransactions = [];

    private TimeSpan? _programmed;
    private long _changeCount;
    private long _wakeupCount;
    private int _overflowCount;
    private bool _disposed;

    /// <summary>创建调度器；<paramref name="onExpired"/> 在定时器线程上被调用，必须快速返回。</summary>
    public TimeoutScheduler(TimeProvider clock, Action<ConnectorTimeoutKind, uint> onExpired)
    {
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(onExpired);

        _clock = clock;
        _onExpired = onExpired;
        _originTimestamp = clock.GetTimestamp();
        _timer = clock.CreateTimer(static state => ((TimeoutScheduler)state!).OnTimer(), this, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    /// <summary>ITimer 数量：每个调度器恰好一个（需求 A2）。</summary>
    public int TimerCount => 1;

    /// <summary>累计 <see cref="ITimer.Change"/> 次数（需求 A1：与消息条数无关）。</summary>
    public long ChangeCount => Interlocked.Read(ref _changeCount);

    /// <summary>累计定时器回调次数（需求 A21：取消后不得有空唤醒）。</summary>
    public long WakeupCount => Interlocked.Read(ref _wakeupCount);

    /// <summary>累计槽位/事务表溢出次数（需求 A10）。</summary>
    public int OverflowCount => Volatile.Read(ref _overflowCount);

    /// <summary>当前已登记的槽位掩码（位序号 = <see cref="ConnectorTimeoutKind"/>）。</summary>
    public int ArmedMask
    {
        get
        {
            lock (_gate)
            {
                var mask = 0;
                for (var slot = 0; slot < SlotCount; slot++)
                {
                    if (_deadlines[slot].HasValue)
                    {
                        mask |= 1 << slot;
                    }
                }

                return mask;
            }
        }
    }

    /// <summary>当前未决控制事务数。</summary>
    public int ControlTransactionCount
    {
        get
        {
            lock (_gate)
            {
                return _controlTransactions.Count;
            }
        }
    }

    /// <summary>登记一个截止时刻（T6 需给出 SystemBytes 作为引用标识）。</summary>
    public bool TryArm(ConnectorTimeoutKind kind, uint referenceId, TimeSpan delay, out ConnectorTimeoutError error)
    {
        lock (_gate)
        {
            if (_disposed)
            {
                error = ConnectorTimeoutError.Disposed;
                return false;
            }

            var deadline = NowLocked() + delay;
            if (kind == ConnectorTimeoutKind.ControlTransaction)
            {
                if (!_controlTransactions.ContainsKey(referenceId) && _controlTransactions.Count >= MaxControlTransactions)
                {
                    _overflowCount++;
                    error = ConnectorTimeoutError.Overflow;
                    return false;
                }

                _controlTransactions[referenceId] = deadline;
                RecomputeControlSlotLocked();
            }
            else
            {
                var slot = (int)kind;
                if (_deadlines[slot].HasValue && _references[slot] != referenceId)
                {
                    _overflowCount++;
                    error = ConnectorTimeoutError.Overflow;
                    return false;
                }

                _deadlines[slot] = deadline;
                _references[slot] = referenceId;
            }

            error = ConnectorTimeoutError.None;
            ReprogramLocked();
            return true;
        }
    }

    /// <summary>
    /// 只更新截止时刻、不重排 ITimer（需求 A14：T8 每消费新字节重置不得触发 Change）。
    /// 槽位未登记时按普通登记处理。
    /// </summary>
    public void Touch(ConnectorTimeoutKind kind, uint referenceId, TimeSpan delay)
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            if (kind == ConnectorTimeoutKind.ControlTransaction)
            {
                if (!_controlTransactions.ContainsKey(referenceId))
                {
                    return;
                }

                _controlTransactions[referenceId] = NowLocked() + delay;
                RecomputeControlSlotLocked();
                ReprogramLocked();
                return;
            }

            var slot = (int)kind;
            if (!_deadlines[slot].HasValue || _references[slot] != referenceId)
            {
                _deadlines[slot] = NowLocked() + delay;
                _references[slot] = referenceId;
                ReprogramLocked();
                return;
            }

            // 仅推进截止时刻；到期回调会双校验，必要时再重排。
            _deadlines[slot] = NowLocked() + delay;
        }
    }

    /// <summary>取消一个截止时刻；取消后立即重算最近到期（需求 A4）。</summary>
    public void Cancel(ConnectorTimeoutKind kind, uint referenceId)
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            if (kind == ConnectorTimeoutKind.ControlTransaction)
            {
                if (!_controlTransactions.Remove(referenceId))
                {
                    return;
                }

                RecomputeControlSlotLocked();
            }
            else
            {
                var slot = (int)kind;
                if (!_deadlines[slot].HasValue || _references[slot] != referenceId)
                {
                    return;
                }

                _deadlines[slot] = null;
            }

            ReprogramLocked();
        }
    }

    /// <summary>取消全部截止时刻（关闭路径使用）。</summary>
    public void CancelAll()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            Array.Clear(_deadlines);
            _controlTransactions.Clear();
            ReprogramLocked();
        }
    }

    /// <summary>按当前槽位重新计算最近到期并重排（状态迁移后无条件调用，需求 A5）。</summary>
    public void Resync()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            ReprogramLocked();
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            Array.Clear(_deadlines);
            _controlTransactions.Clear();
        }

        _timer.Dispose();
    }

    private TimeSpan NowLocked() => _clock.GetElapsedTime(_originTimestamp);

    private void RecomputeControlSlotLocked()
    {
        if (_controlTransactions.Count == 0)
        {
            _deadlines[0] = null;
            _references[0] = 0;
            return;
        }

        var earliestReference = 0u;
        var earliestDeadline = TimeSpan.MaxValue;
        foreach (var (reference, deadline) in _controlTransactions)
        {
            if (deadline < earliestDeadline)
            {
                earliestDeadline = deadline;
                earliestReference = reference;
            }
        }

        _deadlines[0] = earliestDeadline;
        _references[0] = earliestReference;
    }

    private TimeSpan? NearestLocked()
    {
        TimeSpan? nearest = null;
        for (var slot = 0; slot < SlotCount; slot++)
        {
            if (_deadlines[slot] is { } deadline && (nearest is null || deadline < nearest.Value))
            {
                nearest = deadline;
            }
        }

        return nearest;
    }

    private void ReprogramLocked()
    {
        var nearest = NearestLocked();
        if (nearest == _programmed)
        {
            return;
        }

        _programmed = nearest;
        Interlocked.Increment(ref _changeCount);
        if (nearest is null)
        {
            _timer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            return;
        }

        var delay = nearest.Value - NowLocked();
        if (delay < TimeSpan.Zero)
        {
            delay = TimeSpan.Zero;
        }

        _timer.Change(delay, Timeout.InfiniteTimeSpan);
    }

    private void OnTimer()
    {
        Interlocked.Increment(ref _wakeupCount);
        var expired = new List<(ConnectorTimeoutKind Kind, uint Reference)>(SlotCount);

        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            var now = NowLocked();
            if (_deadlines[0] is { } controlDeadline && controlDeadline <= now)
            {
                // T6：槽位只指向最早到期者，实际到期项要查事务表（需求 §4.2）。
                List<uint>? due = null;
                foreach (var (reference, deadline) in _controlTransactions)
                {
                    if (deadline <= now)
                    {
                        (due ??= []).Add(reference);
                    }
                }

                if (due is not null)
                {
                    foreach (var reference in due)
                    {
                        _controlTransactions.Remove(reference);
                        expired.Add((ConnectorTimeoutKind.ControlTransaction, reference));
                    }
                }

                RecomputeControlSlotLocked();
            }

            for (var slot = 1; slot < SlotCount; slot++)
            {
                if (_deadlines[slot] is { } deadline && deadline <= now)
                {
                    expired.Add(((ConnectorTimeoutKind)slot, _references[slot]));
                    _deadlines[slot] = null;
                }
            }
        }

        foreach (var (kind, reference) in expired)
        {
            try
            {
                _onExpired(kind, reference);
            }
            catch (Exception)
            {
                // 回调异常不得破坏定时器线程；连接侧自行收敛。
            }
        }

        lock (_gate)
        {
            if (!_disposed)
            {
                ReprogramLocked();
            }
        }
    }
}

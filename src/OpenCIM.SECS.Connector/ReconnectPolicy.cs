using System.Net;

namespace OpenCim.Secs.Connector;

/// <summary>
/// 重连决策上下文（需求 §2.4：重连策略不得内嵌状态机，只根据事实返回下一次延迟）。
/// </summary>
/// <param name="ConnId">刚结束的连接标识。</param>
/// <param name="RemoteEndPoint">远端地址。</param>
/// <param name="Role">本端角色。</param>
/// <param name="Reason">断链原因（<see cref="DisconnectReason.ClosedByRequest"/> 必须不重连）。</param>
/// <param name="Attempt">本次重连循环内的第几次尝试（从 0 开始）。</param>
public readonly record struct ConnectorReconnectContext(
    long ConnId,
    EndPoint RemoteEndPoint,
    ConnectorRole Role,
    DisconnectReason Reason,
    int Attempt);

/// <summary>
/// 重连策略（需求 §2.4：只决定「等多久再连」，不实现连接与状态机）。
/// </summary>
public interface IConnectorReconnectPolicy
{
    /// <summary>返回下一次重连前的等待时间；返回 <see langword="null"/> 表示不再重连。</summary>
    TimeSpan? NextDelay(in ConnectorReconnectContext context);
}

/// <summary>不重连（默认策略）。</summary>
public sealed class NoReconnectPolicy : IConnectorReconnectPolicy
{
    /// <summary>单例。</summary>
    public static NoReconnectPolicy Instance { get; } = new();

    private NoReconnectPolicy()
    {
    }

    /// <inheritdoc />
    public TimeSpan? NextDelay(in ConnectorReconnectContext context) => null;
}

/// <summary>固定间隔重连（需求 §2.4 FixedInterval）。</summary>
public sealed class FixedIntervalReconnectPolicy : IConnectorReconnectPolicy
{
    /// <summary>创建固定间隔策略。</summary>
    /// <param name="interval">两次尝试之间的间隔。</param>
    /// <param name="maxAttempts">最大尝试次数（含首次）；默认不限。</param>
    public FixedIntervalReconnectPolicy(TimeSpan interval, int maxAttempts = int.MaxValue)
    {
        if (interval <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(interval), "重连间隔必须大于零。");
        }

        if (maxAttempts <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxAttempts), "最大尝试次数必须大于零。");
        }

        Interval = interval;
        MaxAttempts = maxAttempts;
    }

    /// <summary>重连间隔。</summary>
    public TimeSpan Interval { get; }

    /// <summary>最大尝试次数。</summary>
    public int MaxAttempts { get; }

    /// <inheritdoc />
    public TimeSpan? NextDelay(in ConnectorReconnectContext context) =>
        context.Attempt >= MaxAttempts ? null : Interval;
}

/// <summary>指数退避重连（需求 §2.4 ExponentialBackoff）。</summary>
public sealed class ExponentialBackoffReconnectPolicy : IConnectorReconnectPolicy
{
    /// <summary>创建指数退避策略。</summary>
    /// <param name="initialDelay">首次重连间隔。</param>
    /// <param name="maxDelay">退避封顶间隔。</param>
    /// <param name="maxAttempts">最大尝试次数；默认不限。</param>
    public ExponentialBackoffReconnectPolicy(TimeSpan initialDelay, TimeSpan maxDelay, int maxAttempts = int.MaxValue)
    {
        if (initialDelay <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(initialDelay), "初始重连间隔必须大于零。");
        }

        if (maxDelay < initialDelay)
        {
            throw new ArgumentOutOfRangeException(nameof(maxDelay), "封顶间隔不得小于初始间隔。");
        }

        if (maxAttempts <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxAttempts), "最大尝试次数必须大于零。");
        }

        InitialDelay = initialDelay;
        MaxDelay = maxDelay;
        MaxAttempts = maxAttempts;
    }

    /// <summary>首次重连间隔。</summary>
    public TimeSpan InitialDelay { get; }

    /// <summary>退避封顶间隔。</summary>
    public TimeSpan MaxDelay { get; }

    /// <summary>最大尝试次数。</summary>
    public int MaxAttempts { get; }

    /// <inheritdoc />
    public TimeSpan? NextDelay(in ConnectorReconnectContext context)
    {
        if (context.Attempt >= MaxAttempts)
        {
            return null;
        }

        var ticks = InitialDelay.Ticks * Math.Pow(2, Math.Min(context.Attempt, 20));
        var capped = Math.Min(ticks, MaxDelay.Ticks);
        return TimeSpan.FromTicks((long)capped);
    }
}

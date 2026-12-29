namespace OpenCim.Secs.Connector;

/// <summary>
/// 追踪档位（需求 TR-3 / §9.3：只有两档，默认关闭）。
/// </summary>
public enum ConnectorTraceLevel
{
    /// <summary>关闭：零记录、零额外分配（每次判断只是一次枚举比较）。</summary>
    Off = 0,

    /// <summary>L1 摘要：只记录 Header 与长度，不转储正文。</summary>
    Summary = 1,

    /// <summary>L2 帧级：记录 Header 与按上限截断的正文副本。</summary>
    Bytes = 2,
}

/// <summary>追踪方向（需求 §9.3：收发可分别开启）。</summary>
[Flags]
public enum ConnectorTraceDirection
{
    /// <summary>不记录任何方向。</summary>
    None = 0,

    /// <summary>入站（收到的帧）。</summary>
    Inbound = 1,

    /// <summary>出站（发出的帧）。</summary>
    Outbound = 2,

    /// <summary>双向。</summary>
    Both = Inbound | Outbound,
}

/// <summary>追踪记录类别（需求 §9.3.3：数据帧与控制消息默认分开统计）。</summary>
public enum ConnectorTraceCategory
{
    /// <summary>数据消息（SType=0）。</summary>
    DataMessage = 0,

    /// <summary>控制消息（SType≠0）。</summary>
    ControlMessage = 1,
}

/// <summary>
/// 追踪开关快照（需求 TR-4：只读快照热更新，连接执行流无锁读取）。
/// </summary>
public sealed record ConnectorTraceSettings
{
    /// <summary>正文转储默认上限（字节，需求 TR-3）。</summary>
    public const int DefaultMaxBodyBytes = 256;

    /// <summary>正文转储硬上限（字节，需求 TR-3）。</summary>
    public const int MaxBodyBytesLimit = 4096;

    /// <summary>关闭追踪的默认快照。</summary>
    public static ConnectorTraceSettings Off { get; } = new();

    /// <summary>档位（默认关闭）。</summary>
    public ConnectorTraceLevel Level { get; init; } = ConnectorTraceLevel.Off;

    /// <summary>记录方向（默认双向）。</summary>
    public ConnectorTraceDirection Direction { get; init; } = ConnectorTraceDirection.Both;

    /// <summary>到期时间；L2 默认限时，到期后按关闭处理（需求 TR-6）。</summary>
    public DateTimeOffset? ExpiresAt { get; init; }

    /// <summary>正文转储上限（默认 256B，超过 4KB 时按 4KB 截断）。</summary>
    public int MaxBodyBytes { get; init; } = DefaultMaxBodyBytes;

    /// <summary>生效的正文上限（夹在 0..<see cref="MaxBodyBytesLimit"/>）。</summary>
    public int EffectiveMaxBodyBytes => Math.Clamp(MaxBodyBytes, 0, MaxBodyBytesLimit);

    /// <summary>在指定时刻是否仍然生效（关闭或过期都返回 false）。</summary>
    public bool IsActive(DateTimeOffset now) =>
        Level != ConnectorTraceLevel.Off && (ExpiresAt is null || now < ExpiresAt.Value);
}

/// <summary>
/// 一条帧级追踪记录（需求 §9.3.3：连接标识、方向、Header、截断后的正文与原始长度）。
/// 连接器只提供原始字段，十六进制格式化由 Sink 完成（TR-1）。
/// </summary>
public readonly record struct ConnectorTraceRecord(
    long ConnId,
    ushort SessionId,
    ConnectorTraceDirection Direction,
    ConnectorTraceCategory Category,
    DateTimeOffset Timestamp,
    TimeSpan MonotonicTimestamp,
    HsmsHeader Header,
    byte[]? Body,
    int OriginalBodyLength,
    bool Truncated);

/// <summary>
/// 追踪接收器（需求 §9.3：与事件 Sink 相互独立的第二个注入点）。
/// 实现方必须非阻塞（只入有界队列，满则丢弃并计数），不得在回调内等待异步。
/// </summary>
public interface IConnectorTraceSink
{
    /// <summary>接收一条追踪记录；连接器保证同一连接内按收发顺序调用。</summary>
    void OnTrace(in ConnectorTraceRecord record);
}

/// <summary>空追踪接收器（默认实现；调用零分配）。</summary>
public sealed class NullConnectorTraceSink : IConnectorTraceSink
{
    /// <summary>单例。</summary>
    public static NullConnectorTraceSink Instance { get; } = new();

    private NullConnectorTraceSink()
    {
    }

    /// <inheritdoc />
    public void OnTrace(in ConnectorTraceRecord record)
    {
    }
}

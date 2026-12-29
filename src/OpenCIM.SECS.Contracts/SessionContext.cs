namespace OpenCim.Secs.Contracts;

/// <summary>SECS 消息方向（JSON 契约 <c>dir</c>：rx / tx）。</summary>
public enum SecsDirection : byte
{
    /// <summary>设备 → 主机（接收）。</summary>
    Rx = 0,

    /// <summary>主机 → 设备（发送）。</summary>
    Tx = 1,
}

/// <summary>
/// 编解码会话上下文（session-routing-design §13.2）：<c>session_id / conn_id / eqp_no / e5_version / direction</c>。
/// </summary>
/// <remarks>
/// <see cref="EqpNo"/> 是设备主键（EQPNO），不是 device_id；设备配置以它唯一。
/// 值类型且不可变，可安全地以 <c>in</c> 参数跨调用传递。
/// </remarks>
public readonly record struct SessionContext
{
    /// <summary>创建会话上下文。</summary>
    /// <exception cref="ArgumentException"><paramref name="connId"/> 或 <paramref name="eqpNo"/> 为空。</exception>
    public SessionContext(
        ushort sessionId,
        string connId,
        string eqpNo,
        string? e5Version,
        SecsDirection direction)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connId);
        ArgumentException.ThrowIfNullOrWhiteSpace(eqpNo);
        SessionId = sessionId;
        ConnId = connId;
        EqpNo = eqpNo;
        E5Version = e5Version;
        Direction = direction;
    }

    /// <summary>HSMS Session ID（16 位）。</summary>
    public ushort SessionId { get; }

    /// <summary>连接标识（会话时间线关联用）。</summary>
    public string ConnId { get; }

    /// <summary>设备号 EQPNO（设备主键）。</summary>
    public string EqpNo { get; }

    /// <summary>E5 标准版本（如 "5.1"）；可为 null。</summary>
    public string? E5Version { get; }

    /// <summary>消息方向。</summary>
    public SecsDirection Direction { get; }
}

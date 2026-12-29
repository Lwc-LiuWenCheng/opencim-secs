namespace OpenCim.Secs.Connector;

/// <summary>
/// 连接状态事件（需求 §8.10.2 EV-1）：恰好四类，只含元数据，不携带正文（EV-6）。
/// </summary>
/// <param name="EventType">事件类型。</param>
/// <param name="ConnId">连接标识（引擎内唯一，单调递增）。</param>
/// <param name="Timestamp">墙上时间（由注入的 <see cref="TimeProvider"/> 提供，便于测试）。</param>
/// <param name="MonotonicTimestamp">自引擎启动以来的单调时间，用于计算耗时 / 排序。</param>
/// <param name="Remote">对端地址文本（仅用于诊断，不做格式化解析）。</param>
/// <param name="Role">连接角色。</param>
/// <param name="SessionId">当前会话设备号；未确定时为 0。</param>
/// <param name="Reason">断链 / 去选择原因；<see cref="ConnectorEventType.TcpConnected"/> / <see cref="ConnectorEventType.HsmsSelected"/> 为 <see cref="DisconnectReason.None"/>。</param>
/// <param name="Duration">语义随事件类型：TcpConnected 为 0；HsmsSelected 为建链耗时；HsmsDeselected / TcpDisconnected 为会话或连接存活时长。</param>
public readonly record struct ConnectorEvent(
    ConnectorEventType EventType,
    long ConnId,
    DateTimeOffset Timestamp,
    TimeSpan MonotonicTimestamp,
    string Remote,
    ConnectorRole Role,
    ushort SessionId,
    DisconnectReason Reason,
    TimeSpan Duration)
{
    /// <summary>是否为连接终止事件（同一连接的最后一条事件，需求 EV-12）。</summary>
    public bool IsTerminal => EventType == ConnectorEventType.TcpDisconnected;
}

/// <summary>
/// 事件接收器（需求 §8.10.2 EV-9）：单一方法、单一 Sink，回调内不得阻塞（EV-10）。
/// </summary>
/// <remarks>
/// 实现抛出的异常会被引擎捕获并计数（<see cref="ConnectorMetrics.SinkErrors"/>），不会导致断链。
/// 事件在连接状态锁外投递（H6），同一连接内有序，<see cref="ConnectorEventType.TcpDisconnected"/> 必为最后一条（EV-12/H8）。
/// </remarks>
public interface IConnectorEventSink
{
    /// <summary>接收一条连接事件。</summary>
    void OnEvent(in ConnectorEvent connectorEvent);
}

/// <summary>空事件接收器：零成本实现（需求 H9），用于不需要事件的生产路径。</summary>
public sealed class NullConnectorEventSink : IConnectorEventSink
{
    /// <summary>单例（无状态）。</summary>
    public static NullConnectorEventSink Instance { get; } = new();

    private NullConnectorEventSink()
    {
    }

    /// <inheritdoc />
    public void OnEvent(in ConnectorEvent connectorEvent)
    {
    }
}

namespace OpenCim.Secs.Connector;

/// <summary>
/// 设备号占用释放钩子（需求 LC-8 / CD-8：连接关闭完成时必须立即释放设备号占用，
/// 且释放必须早于 <see cref="ConnectorEventType.TcpDisconnected"/> 事件，否则后续连接
/// 会被 SelectStatus=1 拒绝）。
/// </summary>
/// <remarks>
/// 连接器本身不维护设备号索引；索引由调用方（CF/Worker）持有。连接器只负责在
/// 关闭收敛路径上调用本接口，调用发生在 TcpDisconnected 投递之前。
/// 实现必须同步、非阻塞且不得抛异常。
/// </remarks>
public interface IConnectorDeviceLease
{
    /// <summary>释放指定连接占用的设备号。</summary>
    /// <param name="connId">连接标识。</param>
    /// <param name="deviceId">已确认的设备号（SessionID）。</param>
    void Release(long connId, ushort deviceId);
}

/// <summary>空设备号释放钩子（默认实现，单例）。</summary>
public sealed class NullConnectorDeviceLease : IConnectorDeviceLease
{
    /// <summary>单例。</summary>
    public static NullConnectorDeviceLease Instance { get; } = new();

    private NullConnectorDeviceLease()
    {
    }

    /// <inheritdoc />
    public void Release(long connId, ushort deviceId)
    {
    }
}

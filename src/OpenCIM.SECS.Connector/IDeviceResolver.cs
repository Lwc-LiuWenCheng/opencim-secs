using System.Net;

namespace OpenCim.Secs.Connector;

/// <summary>
/// 设备号解析器（需求 §2.5、评审 C4）：设备号外置，连接器不内建设备表。
/// </summary>
/// <remarks>
/// 仅在 PASSIVE 收到 <c>Select.req</c> 后、回 <c>Select.rsp</c> 前同步调用一次（IDR-1/IDR-6）；
/// 实现必须是本地同步查表，不得派发线程池或 await 远程（IDR-2）；
/// 抛出的异常由连接器转成 <see cref="DeviceMatch.Failed"/>，不向协议层穿透（IDR-7）。
/// </remarks>
public interface IDeviceResolver
{
    /// <summary>按 (远端 IP, 报文 Session ID) 联合解析设备号。</summary>
    /// <param name="remoteAddress">对端 IP。</param>
    /// <param name="reportedSessionId">报文中自称的 Session ID（只是自称，IDR-9）。</param>
    /// <param name="deviceId">解析出的设备号；失败时可为 0。</param>
    /// <returns>四态解析结果。</returns>
    DeviceMatch Resolve(IPAddress remoteAddress, ushort reportedSessionId, out ushort deviceId);
}

/// <summary>空解析器：任何远端都视为未注册（PASSIVE 拒绝一切 Select）。</summary>
public sealed class NullDeviceResolver : IDeviceResolver
{
    /// <summary>单例（无状态）。</summary>
    public static NullDeviceResolver Instance { get; } = new();

    private NullDeviceResolver()
    {
    }

    /// <inheritdoc />
    public DeviceMatch Resolve(IPAddress remoteAddress, ushort reportedSessionId, out ushort deviceId)
    {
        deviceId = 0;
        return DeviceMatch.IpUnregistered;
    }
}

using System.Net;

namespace OpenCim.Secs.Connector;

/// <summary>
/// PASSIVE 侧 <c>Select.req</c> 准入上下文（需求 §2.5、§4.1：状态码由注入策略返回，连接器不硬编码业务判断）。
/// </summary>
/// <param name="ConnId">连接标识。</param>
/// <param name="RemoteAddress">对端 IP。</param>
/// <param name="ReportedSessionId">报文自称的 Session ID。</param>
/// <param name="ResolvedDeviceId">解析器确认的设备号（仅 <see cref="DeviceMatch.Matched"/> 时有效）。</param>
public readonly record struct SelectRequestContext(
    long ConnId,
    IPAddress RemoteAddress,
    ushort ReportedSessionId,
    ushort ResolvedDeviceId);

/// <summary>
/// 收到非 0 <c>Select.rsp</c> 时的处置上下文（需求 §4.3 SR-2/SR-3）。
/// </summary>
/// <param name="ConnId">连接标识。</param>
/// <param name="SessionId">对端返回的 Session ID。</param>
/// <param name="Status">对端返回的状态码（原样上报）。</param>
/// <param name="RejectedByLocalSide">是否为本地拒绝（M1 恒 false，保留字段供后续区分）。</param>
public readonly record struct SelectRejectedContext(
    long ConnId,
    ushort SessionId,
    byte Status,
    bool RejectedByLocalSide);

/// <summary>
/// 连接器准入策略（需求 §2.5、§4.1、§4.3）：只承载业务判断，不承载协议时序。
/// </summary>
public interface IConnectorPolicy
{
    /// <summary>PASSIVE 收到 <c>Select.req</c> 且设备号校验通过后调用；返回 0 表示准入。</summary>
    SelectStatus EvaluateSelectRequest(in SelectRequestContext context);

    /// <summary>ACTIVE 收到非 0 <c>Select.rsp</c> 后调用，决定断链还是保持连接。</summary>
    SelectRejectAction OnSelectRejected(in SelectRejectedContext context);
}

/// <summary>默认策略：一律准入；收到非 0 <c>Select.rsp</c> 一律断链（需求 §4.3 默认行为）。</summary>
public sealed class DefaultConnectorPolicy : IConnectorPolicy
{
    /// <summary>单例（无状态）。</summary>
    public static DefaultConnectorPolicy Instance { get; } = new();

    private DefaultConnectorPolicy()
    {
    }

    /// <inheritdoc />
    public SelectStatus EvaluateSelectRequest(in SelectRequestContext context) => SelectStatus.Established;

    /// <inheritdoc />
    public SelectRejectAction OnSelectRejected(in SelectRejectedContext context) => SelectRejectAction.Disconnect;
}

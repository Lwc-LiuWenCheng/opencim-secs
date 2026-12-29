namespace OpenCim.Secs.Connector;

/// <summary>
/// 连接角色（需求 §2.1）：ACTIVE 主动建链并发起 <c>Select.req</c>，PASSIVE 只应答、禁止发起 Select。
/// </summary>
public enum ConnectorRole
{
    /// <summary>主动方：客户端，建链后由本端发起 Select。</summary>
    Active = 0,

    /// <summary>被动方：服务端 accept，只应答对端 Select。</summary>
    Passive = 1,
}

/// <summary>
/// HSMS 连接状态（需求 §3）：只允许三态，不得引入协议外状态（评审 B1）。
/// </summary>
public enum HsmsState
{
    /// <summary>未连接：TCP 不存在，或已收敛到该态（所有异常路径的终点）。</summary>
    NotConnected = 0,

    /// <summary>TCP 已建立但 HSMS 未 Select。</summary>
    NotSelected = 1,

    /// <summary>HSMS 已 Select，可交付数据帧。</summary>
    Selected = 2,
}

/// <summary>
/// 断链 / 去选择原因（需求 §8.8 DC-3、§8.10.2 EV-2、评审 H12）。
/// </summary>
/// <remarks>
/// 前八个值用于 <see cref="ConnectorEventType.TcpDisconnected"/>；
/// <see cref="SeparateReceived"/> / <see cref="DeselectReceived"/> 是
/// <see cref="ConnectorEventType.HsmsDeselected"/> 的专属原因（去选择不一定断链）。
/// 两类原因共用 <see cref="ConnectorEvent.Reason"/> 一个字段，避免事件结构膨胀。
/// </remarks>
public enum DisconnectReason
{
    /// <summary>未指定（事件不适用该字段时填 0）。</summary>
    None = 0,

    /// <summary>对端正常关闭（FIN / <c>Separate.req</c> 后断开）。</summary>
    PeerClosed = 1,

    /// <summary>对端重置（RST）或传输层异常。</summary>
    PeerReset = 2,

    /// <summary>本端超时触发（M2 起使用；子原因由后续版本补充）。</summary>
    Timeout = 3,

    /// <summary>协议错误：长度非法、未定义 SType/PType、控制消息长度 ≠ 10。</summary>
    ProtocolError = 4,

    /// <summary>外部通过 <c>CloseAsync</c> 主动请求断开（需求 CD-6，必须与其它原因分开）。</summary>
    ClosedByRequest = 5,

    /// <summary>本端内部错误：背压溢出、写失败、数据回调异常。</summary>
    LocalError = 6,

    /// <summary>Select 未通过：准入拒绝、设备号不符、<c>Select.rsp</c> 非 0 或 SessionID 不符。</summary>
    SelectRejected = 7,

    /// <summary>收到对端 <c>Separate.req</c>（仅用于 <see cref="ConnectorEventType.HsmsDeselected"/>）。</summary>
    SeparateReceived = 8,

    /// <summary>收到对端 <c>Deselect.req</c>（仅用于 <see cref="ConnectorEventType.HsmsDeselected"/>）。</summary>
    DeselectReceived = 9,
}

/// <summary>四类连接状态事件（需求 §8.10.2、评审 H1：只允许这四个值）。</summary>
public enum ConnectorEventType
{
    /// <summary>TCP 建立成功（ACTIVE 连上 / PASSIVE accept）。</summary>
    TcpConnected = 1,

    /// <summary>进入 <see cref="HsmsState.Selected"/>。</summary>
    HsmsSelected = 2,

    /// <summary>离开 <see cref="HsmsState.Selected"/>。</summary>
    HsmsDeselected = 3,

    /// <summary>TCP 断开（收敛到 <see cref="HsmsState.NotConnected"/>），同一连接的最后一条事件。</summary>
    TcpDisconnected = 4,
}

/// <summary>
/// <c>Select.rsp</c> 状态码（需求 §4.1、评审 B8）：只允许 0–3；4–127 为子标准保留，禁止使用。
/// </summary>
public enum SelectStatus : byte
{
    /// <summary>0：Select 成功。</summary>
    Established = 0,

    /// <summary>1：已有活动会话（同设备号第二条 Select）。</summary>
    AlreadyActive = 1,

    /// <summary>2：连接未就绪，请按 T5 退避后重试。</summary>
    ConnectionNotReady = 2,

    /// <summary>3：连接资源耗尽。</summary>
    ConnectExhaust = 3,
}

/// <summary>
/// <c>Select.rsp</c> 本地定义状态码（需求 §4.1：128–255 由实现本地定义）。
/// </summary>
public static class SelectStatusCodes
{
    /// <summary>128：远端 IP 未注册（需求 §2.5.4、IDR-4）。</summary>
    public const byte IpUnregistered = 128;

    /// <summary>129：设备号不符 / 0xFFFF 非法设备号（需求 IDR-4、IDR-11）。</summary>
    public const byte DeviceIdMismatch = 129;
}

/// <summary>收到非 0 <c>Select.rsp</c> 后的处置（需求 §4.3 SR-2）。</summary>
public enum SelectRejectAction
{
    /// <summary>默认：回包后断链（E37.1 迁移 4），并让上层按 T5 退避。</summary>
    Disconnect = 0,

    /// <summary>保持 TCP 连接（不进入 SELECTED），由上层决定后续动作。</summary>
    KeepConnected = 1,
}

/// <summary>
/// PASSIVE 侧设备号解析结果（需求 §2.5.4、IDR-3）。
/// </summary>
public enum DeviceMatch
{
    /// <summary>IP 命中且设备号一致。</summary>
    Matched = 0,

    /// <summary>IP 命中但报文设备号与登记值不同（回 129）。</summary>
    IdMismatch = 1,

    /// <summary>IP 不在设备表中（回 128）。</summary>
    IpUnregistered = 2,

    /// <summary>resolver 内部异常，已转成失败态（回 128，不穿透；需求 IDR-7）。</summary>
    Failed = 3,
}

/// <summary>发送入队结果（评审 E8/E10：入队成功 ≠ 已写出 ≠ 对端收到）。</summary>
public enum SendStatus
{
    /// <summary>已入队，等待单写者写出。</summary>
    Queued = 0,

    /// <summary>连接不存在或已断开（返回错误值，不抛异常）。</summary>
    NotConnected = 1,

    /// <summary>TCP 已建立但尚未进入 SELECTED，数据帧不得发送。</summary>
    NotSelected = 2,

    /// <summary>发送队列已满（背压，需求 BP-4）。</summary>
    QueueFull = 3,

    /// <summary>连接正在关闭或已关闭。</summary>
    Closed = 4,

    /// <summary>应答（Function 偶数）未提供 SystemBytes：拒绝发送，绝不自动补齐（需求 SB-3）。</summary>
    SystemBytesRequired = 5,

    /// <summary>请求字段非法（如 Stream &gt; 127）。</summary>
    InvalidRequest = 6,
}

/// <summary>
/// 主动断开请求结果（需求 §7.1 CD-1：已断开 / 从未连接 / 正在关闭都算成功，绝不抛异常）。
/// </summary>
public enum CloseResult
{
    /// <summary>已受理：关闭请求已投递，完成由 <see cref="ConnectorEventType.TcpDisconnected"/> 确认。</summary>
    Accepted = 0,

    /// <summary>已在关闭中（幂等，视为成功）。</summary>
    AlreadyClosing = 1,

    /// <summary>已关闭或从未建立（幂等，视为成功；未知 ConnId 也归入此类）。</summary>
    AlreadyClosed = 2,
}

/// <summary><see cref="CloseResult"/> 的语义辅助。</summary>
public static class CloseResultExtensions
{
    /// <summary>是否为成功结果（已受理 / 已关闭 / 关闭中）。</summary>
    public static bool IsSuccess(this CloseResult result) =>
        result is CloseResult.Accepted or CloseResult.AlreadyClosing or CloseResult.AlreadyClosed;
}

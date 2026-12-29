namespace OpenCim.Secs.Contracts;

/// <summary>
/// HSMS 控制消息类别（SEMI E37 SType），JSON 契约 <c>ctl</c> 的取值来源（sml-class-model §7.3）。
/// </summary>
public enum HsmsControlKind : byte
{
    /// <summary>Select.req（SType 1）。</summary>
    SelectRequest = 1,

    /// <summary>Select.rsp（SType 2）。</summary>
    SelectResponse = 2,

    /// <summary>Deselect.req（SType 3）。</summary>
    DeselectRequest = 3,

    /// <summary>Deselect.rsp（SType 4）。</summary>
    DeselectResponse = 4,

    /// <summary>Linktest.req（SType 5）。</summary>
    LinktestRequest = 5,

    /// <summary>Linktest.rsp（SType 6）。</summary>
    LinktestResponse = 6,

    /// <summary>Reject.req（SType 7）。</summary>
    RejectRequest = 7,

    /// <summary>Separate.req（SType 9）。</summary>
    SeparateRequest = 9,
}

/// <summary>HSMS 控制消息类别的派生信息：SType、JSON <c>ctl</c> 名称、是否有状态码。</summary>
public static class HsmsControlKindInfo
{
    /// <summary>是否为已定义类别。</summary>
    public static bool IsDefined(HsmsControlKind kind) => kind is
        HsmsControlKind.SelectRequest or HsmsControlKind.SelectResponse or
        HsmsControlKind.DeselectRequest or HsmsControlKind.DeselectResponse or
        HsmsControlKind.LinktestRequest or HsmsControlKind.LinktestResponse or
        HsmsControlKind.RejectRequest or HsmsControlKind.SeparateRequest;

    /// <summary>是否为请求（.req）。</summary>
    public static bool IsRequest(HsmsControlKind kind) => kind is
        HsmsControlKind.SelectRequest or HsmsControlKind.DeselectRequest or
        HsmsControlKind.LinktestRequest or HsmsControlKind.SeparateRequest or
        HsmsControlKind.RejectRequest;

    /// <summary>是否为应答（.rsp）。</summary>
    public static bool IsResponse(HsmsControlKind kind) => kind is
        HsmsControlKind.SelectResponse or HsmsControlKind.DeselectResponse or
        HsmsControlKind.LinktestResponse;

    /// <summary>是否携带状态码：仅 .rsp 与 reject.req 有（§7.3）。</summary>
    public static bool HasStatus(HsmsControlKind kind) =>
        IsResponse(kind) || kind == HsmsControlKind.RejectRequest;

    /// <summary>类别的 SType 字节（即枚举值）。</summary>
    /// <exception cref="ArgumentOutOfRangeException">未定义类别。</exception>
    public static byte ToSType(HsmsControlKind kind)
    {
        if (!IsDefined(kind))
        {
            throw new ArgumentOutOfRangeException(nameof(kind), kind, "未定义的 HSMS 控制消息类别。");
        }

        return (byte)kind;
    }

    /// <summary>SType 字节 → 类别。</summary>
    public static bool TryFromSType(byte sType, out HsmsControlKind kind)
    {
        if (IsDefined((HsmsControlKind)sType))
        {
            kind = (HsmsControlKind)sType;
            return true;
        }

        kind = default;
        return false;
    }

    /// <summary>类别 → JSON <c>ctl</c> 名称（如 <c>select.req</c>）。</summary>
    /// <exception cref="ArgumentOutOfRangeException">未定义类别。</exception>
    public static string ToCtlString(HsmsControlKind kind) => kind switch
    {
        HsmsControlKind.SelectRequest => "select.req",
        HsmsControlKind.SelectResponse => "select.rsp",
        HsmsControlKind.DeselectRequest => "deselect.req",
        HsmsControlKind.DeselectResponse => "deselect.rsp",
        HsmsControlKind.LinktestRequest => "linktest.req",
        HsmsControlKind.LinktestResponse => "linktest.rsp",
        HsmsControlKind.SeparateRequest => "separate.req",
        HsmsControlKind.RejectRequest => "reject.req",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "未定义的 HSMS 控制消息类别。"),
    };

    /// <summary>JSON <c>ctl</c> 名称 → 类别（不区分大小写）。</summary>
    public static bool TryParseCtl(string ctl, out HsmsControlKind kind)
    {
        ArgumentNullException.ThrowIfNull(ctl);
        switch (ctl.ToLowerInvariant())
        {
            case "select.req": kind = HsmsControlKind.SelectRequest; return true;
            case "select.rsp": kind = HsmsControlKind.SelectResponse; return true;
            case "deselect.req": kind = HsmsControlKind.DeselectRequest; return true;
            case "deselect.rsp": kind = HsmsControlKind.DeselectResponse; return true;
            case "linktest.req": kind = HsmsControlKind.LinktestRequest; return true;
            case "linktest.rsp": kind = HsmsControlKind.LinktestResponse; return true;
            case "separate.req": kind = HsmsControlKind.SeparateRequest; return true;
            case "reject.req": kind = HsmsControlKind.RejectRequest; return true;
            default: kind = default; return false;
        }
    }
}

/// <summary>
/// HSMS 控制消息（sml-class-model §2.2）：独立类型，不套 <see cref="SecsMessage"/>。
/// </summary>
/// <remarks>
/// 控制消息无正文（<see cref="Body"/> 恒为 null），状态码是独立字段；
/// <see cref="RefHeader"/> 仅 reject.req 使用，携带被拒消息的头字段摘要。
/// </remarks>
public sealed class HsmsControlMessage
{
    /// <summary>创建控制消息。</summary>
    /// <param name="kind">控制消息类别。</param>
    /// <param name="sessionId">Session ID（16 位）。</param>
    /// <param name="systemBytes">System Bytes（32 位）。</param>
    /// <param name="status">状态码：仅 .rsp 与 reject.req 必填，其余必须为 null。</param>
    /// <param name="refHeader">被拒消息头：仅 reject.req 必填，其余必须为 null。</param>
    /// <exception cref="SecsValidationException">类别未定义，或 status/refHeader 与类别不匹配。</exception>
    public HsmsControlMessage(
        HsmsControlKind kind,
        ushort sessionId = 0,
        uint systemBytes = 0,
        byte? status = null,
        SecsHeader? refHeader = null)
    {
        if (!HsmsControlKindInfo.IsDefined(kind))
        {
            throw new SecsValidationException($"未定义的 HSMS 控制消息类别：{kind}。");
        }

        var hasStatus = HsmsControlKindInfo.HasStatus(kind);
        if (hasStatus && !status.HasValue)
        {
            throw new SecsValidationException($"控制消息 {HsmsControlKindInfo.ToCtlString(kind)} 必须携带状态码。");
        }

        if (!hasStatus && status.HasValue)
        {
            throw new SecsValidationException($"控制消息 {HsmsControlKindInfo.ToCtlString(kind)} 不携带状态码。");
        }

        if (kind == HsmsControlKind.RejectRequest)
        {
            if (refHeader is null)
            {
                throw new SecsValidationException("reject.req 必须携带被拒消息的头字段摘要。");
            }
        }
        else if (refHeader is not null)
        {
            throw new SecsValidationException($"控制消息 {HsmsControlKindInfo.ToCtlString(kind)} 不携带被拒消息头。");
        }

        Kind = kind;
        SessionId = sessionId;
        SystemBytes = systemBytes;
        Status = status;
        RefHeader = refHeader;
    }

    /// <summary>控制消息类别。</summary>
    public HsmsControlKind Kind { get; }

    /// <summary>HSMS SType 字节（即类别枚举值）。</summary>
    public byte SType => (byte)Kind;

    /// <summary>Session ID。</summary>
    public ushort SessionId { get; }

    /// <summary>System Bytes。</summary>
    public uint SystemBytes { get; }

    /// <summary>状态码；仅 .rsp 与 reject.req 非 null。</summary>
    public byte? Status { get; }

    /// <summary>被拒消息头摘要；仅 reject.req 非 null。</summary>
    public SecsHeader? RefHeader { get; }

    /// <summary>控制消息无正文，恒为 <see langword="null"/>（§2.2）。</summary>
    public SecsItem? Body => null;

    /// <summary>是否为应答（.rsp）。</summary>
    public bool IsResponse => HsmsControlKindInfo.IsResponse(Kind);

    /// <summary>是否为请求（.req）。</summary>
    public bool IsRequest => HsmsControlKindInfo.IsRequest(Kind);

    /// <summary>构造 select.req。</summary>
    public static HsmsControlMessage SelectRequest(ushort sessionId = 0, uint systemBytes = 0) =>
        new(HsmsControlKind.SelectRequest, sessionId, systemBytes);

    /// <summary>构造 select.rsp。</summary>
    public static HsmsControlMessage SelectResponse(byte status, ushort sessionId = 0, uint systemBytes = 0) =>
        new(HsmsControlKind.SelectResponse, sessionId, systemBytes, status);

    /// <summary>构造 deselect.req。</summary>
    public static HsmsControlMessage DeselectRequest(ushort sessionId = 0, uint systemBytes = 0) =>
        new(HsmsControlKind.DeselectRequest, sessionId, systemBytes);

    /// <summary>构造 deselect.rsp。</summary>
    public static HsmsControlMessage DeselectResponse(byte status, ushort sessionId = 0, uint systemBytes = 0) =>
        new(HsmsControlKind.DeselectResponse, sessionId, systemBytes, status);

    /// <summary>构造 linktest.req。</summary>
    public static HsmsControlMessage LinktestRequest(ushort sessionId = 0, uint systemBytes = 0) =>
        new(HsmsControlKind.LinktestRequest, sessionId, systemBytes);

    /// <summary>构造 linktest.rsp。</summary>
    public static HsmsControlMessage LinktestResponse(byte status, ushort sessionId = 0, uint systemBytes = 0) =>
        new(HsmsControlKind.LinktestResponse, sessionId, systemBytes, status);

    /// <summary>构造 separate.req。</summary>
    public static HsmsControlMessage SeparateRequest(ushort sessionId = 0, uint systemBytes = 0) =>
        new(HsmsControlKind.SeparateRequest, sessionId, systemBytes);

    /// <summary>构造 reject.req。</summary>
    /// <param name="reason">拒绝原因（E37 Reject reason）。</param>
    /// <param name="refHeader">被拒消息的头字段摘要。</param>
    /// <param name="sessionId">Session ID。</param>
    /// <param name="systemBytes">System Bytes。</param>
    public static HsmsControlMessage RejectRequest(
        byte reason,
        SecsHeader refHeader,
        ushort sessionId = 0,
        uint systemBytes = 0) =>
        new(HsmsControlKind.RejectRequest, sessionId, systemBytes, reason, refHeader);
}

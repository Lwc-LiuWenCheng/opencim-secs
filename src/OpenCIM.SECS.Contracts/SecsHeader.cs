namespace OpenCim.Secs.Contracts;

/// <summary>
/// SECS 消息头（sml-class-model §2.1）。
/// </summary>
/// <remarks>
/// 派生性质（<see cref="IsPrimary"/> / <see cref="IsReply"/> / <see cref="IsDataMessage"/>）按需计算，不冗余存储。
/// 头部字段允许修改（模型可变，B2），但 <see cref="Stream"/> 赋 0–127 之外的值会被拒绝。
/// </remarks>
public sealed class SecsHeader
{
    private byte _stream;

    /// <summary>创建空头（Stream=0, Function=0, WBit=false）。</summary>
    public SecsHeader()
    {
    }

    /// <summary>创建并初始化头。</summary>
    /// <exception cref="SecsValidationException"><paramref name="stream"/> 超出 0–127。</exception>
    public SecsHeader(
        byte stream,
        byte function,
        bool wBit = false,
        ushort sessionId = 0,
        uint systemBytes = 0,
        byte pType = 0,
        byte sType = 0)
    {
        Stream = stream;
        Function = function;
        WBit = wBit;
        SessionId = sessionId;
        SystemBytes = systemBytes;
        PType = pType;
        SType = sType;
    }

    /// <summary>Stream（7 位无符号，0–127）。</summary>
    /// <exception cref="SecsValidationException">赋值超出 0–127。</exception>
    public byte Stream
    {
        get => _stream;
        set
        {
            if (value > 127)
            {
                throw new SecsValidationException($"Stream 必须是 7 位无符号数（0–127），实际 {value}。");
            }

            _stream = value;
        }
    }

    /// <summary>Function（8 位无符号，0–255；0 表示中止事务）。</summary>
    public byte Function { get; set; }

    /// <summary>W-Bit：是否请求应答。</summary>
    public bool WBit { get; set; }

    /// <summary>Session ID（16 位）；未指定时为 0，由连接上下文决定。</summary>
    public ushort SessionId { get; set; }

    /// <summary>System Bytes（32 位事务标识）；未指定时为 0。</summary>
    public uint SystemBytes { get; set; }

    /// <summary>PType；默认 0（SECS-II）。</summary>
    public byte PType { get; set; }

    /// <summary>SType；默认 0（数据消息），非 0 表示 HSMS 控制消息。</summary>
    public byte SType { get; set; }

    /// <summary>主消息（Function 为奇数）。</summary>
    public bool IsPrimary => (Function & 1) == 1;

    /// <summary>应答消息（Function 为偶数）。</summary>
    public bool IsReply => !IsPrimary;

    /// <summary>数据消息（SType == 0）。</summary>
    public bool IsDataMessage => SType == 0;

    /// <summary>是否匹配给定 Stream/Function。</summary>
    public bool Matches(byte stream, byte function) => Stream == stream && Function == function;
}

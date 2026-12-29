using System.Buffers;
using System.Buffers.Binary;
using OpenCim.Secs.Contracts;

namespace OpenCim.Secs.Connector;

/// <summary>
/// HSMS 10 字节报文头（需求 §5 FR-5/FR-8）：保留全部字段，不做业务解释。
/// </summary>
/// <param name="SessionId">Session ID（设备号 / Linktest 用 0xFFFF）。</param>
/// <param name="WBit">W-Bit（HB2 bit7）。</param>
/// <param name="Stream">Stream（HB2 低 7 位，0–127）。</param>
/// <param name="Function">Function（HB3）；控制消息里 HB3 承载状态码 / ReasonCode。</param>
/// <param name="PType">PType（数据消息为 0）。</param>
/// <param name="SType">SType（0=数据消息，1–9=控制消息）。</param>
/// <param name="SystemBytes">System Bytes（大端 4 字节）。</param>
public readonly record struct HsmsHeader(
    ushort SessionId,
    bool WBit,
    byte Stream,
    byte Function,
    byte PType,
    byte SType,
    uint SystemBytes)
{
    /// <summary>是否控制消息（SType ≠ 0）。</summary>
    public bool IsControlMessage => SType != 0;

    /// <summary>是否数据消息（SType = 0，正文原样交付、不解析）。</summary>
    public bool IsDataMessage => SType == 0;

    /// <summary>是否主消息（Function 为奇数，E37 定义）。</summary>
    public bool IsPrimary => (Function & 1) == 1;

    /// <summary>HB2 字节（W-Bit + Stream）。</summary>
    public byte Hb2 => (byte)((WBit ? 0x80 : 0x00) | (Stream & 0x7F));

    /// <summary>转成 <see cref="SecsHeader"/>（与 Contracts 的通用头模型互通）。</summary>
    public SecsHeader ToSecsHeader() => new()
    {
        SessionId = SessionId,
        WBit = WBit,
        Stream = Stream,
        Function = Function,
        PType = PType,
        SType = SType,
        SystemBytes = SystemBytes,
    };

    /// <summary>从 <see cref="SecsHeader"/> 构造（保留全部字段）。</summary>
    public static HsmsHeader FromSecsHeader(SecsHeader header)
    {
        ArgumentNullException.ThrowIfNull(header);
        return new HsmsHeader(
            header.SessionId,
            header.WBit,
            header.Stream,
            header.Function,
            header.PType,
            header.SType,
            header.SystemBytes);
    }
}

/// <summary>
/// HSMS 报文头编解码（需求 §5 FR-8：大端、W-Bit=HB2 bit7、Stream=HB2 低 7 位、Function=HB3）。
/// </summary>
public static class HsmsHeaderCodec
{
    /// <summary>长度前缀字节数（4 字节大端 MessageLength）。</summary>
    public const int LengthPrefixSize = 4;

    /// <summary>报文头字节数。</summary>
    public const int HeaderSize = 10;

    /// <summary>最短完整帧长度（长度前缀 + 报文头）。</summary>
    public const int MinimumFrameSize = LengthPrefixSize + HeaderSize;

    /// <summary>Linktest 专用 Session ID（需求 IDR-11：不得当作设备号）。</summary>
    public const ushort LinktestSessionId = 0xFFFF;

    /// <summary>解析 10 字节报文头（源不足 10 字节时抛异常，调用方应先保证长度）。</summary>
    public static HsmsHeader Parse(ReadOnlySpan<byte> source)
    {
        if (source.Length < HeaderSize)
        {
            throw new ArgumentException($"报文头至少需要 {HeaderSize} 字节，实际 {source.Length} 字节。", nameof(source));
        }

        var sessionId = BinaryPrimitives.ReadUInt16BigEndian(source);
        var hb2 = source[2];
        var hb3 = source[3];
        var pType = source[4];
        var sType = source[5];
        var systemBytes = BinaryPrimitives.ReadUInt32BigEndian(source[6..]);
        return new HsmsHeader(
            sessionId,
            (hb2 & 0x80) != 0,
            (byte)(hb2 & 0x7F),
            hb3,
            pType,
            sType,
            systemBytes);
    }

    /// <summary>从 <see cref="SequenceReader{T}"/> 读 10 字节报文头（不足时抛异常）。</summary>
    public static HsmsHeader Read(ref SequenceReader<byte> reader)
    {
        if (reader.Remaining < HeaderSize)
        {
            throw new ArgumentException($"报文头至少需要 {HeaderSize} 字节，实际剩余 {reader.Remaining} 字节。", nameof(reader));
        }

        if (!reader.TryReadBigEndian(out short sessionId) ||
            !reader.TryRead(out var hb2) ||
            !reader.TryRead(out var hb3) ||
            !reader.TryRead(out var pType) ||
            !reader.TryRead(out var sType) ||
            !reader.TryReadBigEndian(out int systemBytes))
        {
            throw new ArgumentException("报文头读取失败。", nameof(reader));
        }

        return new HsmsHeader(
            unchecked((ushort)sessionId),
            (hb2 & 0x80) != 0,
            (byte)(hb2 & 0x7F),
            hb3,
            pType,
            sType,
            unchecked((uint)systemBytes));
    }

    /// <summary>把 10 字节报文头写入目标缓冲（目标至少 10 字节）。</summary>
    public static void Write(Span<byte> destination, in HsmsHeader header)
    {
        if (destination.Length < HeaderSize)
        {
            throw new ArgumentException($"报文头至少需要 {HeaderSize} 字节空间，实际 {destination.Length} 字节。", nameof(destination));
        }

        BinaryPrimitives.WriteUInt16BigEndian(destination, header.SessionId);
        destination[2] = header.Hb2;
        destination[3] = header.Function;
        destination[4] = header.PType;
        destination[5] = header.SType;
        BinaryPrimitives.WriteUInt32BigEndian(destination[6..], header.SystemBytes);
    }

    /// <summary>
    /// 组装完整帧：4 字节长度前缀（= 10 + 正文长度）+ 10 字节头 + 正文。
    /// </summary>
    public static byte[] BuildFrame(in HsmsHeader header, ReadOnlySpan<byte> body)
    {
        var frame = new byte[MinimumFrameSize + body.Length];
        BinaryPrimitives.WriteInt32BigEndian(frame, HeaderSize + body.Length);
        Write(frame.AsSpan(LengthPrefixSize), in header);
        body.CopyTo(frame.AsSpan(MinimumFrameSize));
        return frame;
    }
}

/// <summary>帧切分结果状态。</summary>
public enum HsmsFrameParseStatus
{
    /// <summary>当前缓冲不足一帧，需要继续读。</summary>
    NeedMoreData = 0,

    /// <summary>解析出一帧。</summary>
    Frame = 1,

    /// <summary>协议错误（长度非法 / 控制消息长度 ≠ 10），调用方必须断链（需求 FR-2/FR-3/FR-9）。</summary>
    Error = 2,
}

/// <summary>帧切分错误种类。</summary>
public enum HsmsFrameError
{
    /// <summary>无错误。</summary>
    None = 0,

    /// <summary>MessageLength &lt; 10（需求 FR-2）。</summary>
    LengthTooSmall = 1,

    /// <summary>MessageLength &gt; 配置上限（需求 FR-3）。</summary>
    LengthTooLarge = 2,

    /// <summary>SType ≠ 0 时 MessageLength ≠ 10（需求 FR-9）。</summary>
    ControlMessageLengthMismatch = 3,
}

/// <summary>切分出的单帧视图（正文是零拷贝借用视图，仅在下一次 AdvanceTo 前有效）。</summary>
public readonly struct ParsedHsmsFrame
{
    internal ParsedHsmsFrame(HsmsHeader header, ReadOnlySequence<byte> body, int frameLength, int declaredLength)
    {
        Header = header;
        Body = body;
        FrameLength = frameLength;
        DeclaredLength = declaredLength;
    }

    /// <summary>报文头。</summary>
    public HsmsHeader Header { get; }

    /// <summary>正文（数据消息才有内容；控制消息为空序列）。</summary>
    public ReadOnlySequence<byte> Body { get; }

    /// <summary>整帧字节数（4 + MessageLength）。</summary>
    public int FrameLength { get; }

    /// <summary>MessageLength 字段声明的值。</summary>
    public int DeclaredLength { get; }
}

/// <summary>
/// HSMS 帧切分器（需求 §5、评审 C1）：基于 <see cref="SequenceReader{T}"/> 处理粘包 / 半包 / 混合。
/// </summary>
/// <remarks>
/// 不解析正文（需求 E14）；只校验长度与控制消息长度约束。
/// 返回 <see cref="HsmsFrameParseStatus.Error"/> 时读取游标不前进，调用方应直接断链。
/// </remarks>
public static class HsmsFrameParser
{
    /// <summary>
    /// 尝试从 <paramref name="reader"/> 读出一帧；成功时游标前进整帧长度。
    /// </summary>
    /// <param name="reader">待解析的读取器（基于 PipeReader 的缓冲）。</param>
    /// <param name="maxMessageSize">允许的最大 MessageLength（含 10 字节头）。</param>
    /// <param name="frame">解析出的帧。</param>
    /// <param name="error">错误种类。</param>
    public static HsmsFrameParseStatus TryRead(
        ref SequenceReader<byte> reader,
        int maxMessageSize,
        out ParsedHsmsFrame frame,
        out HsmsFrameError error)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxMessageSize, HsmsHeaderCodec.HeaderSize);
        frame = default;
        error = HsmsFrameError.None;

        var remaining = reader.Sequence.Slice(reader.Position);
        if (remaining.Length < HsmsHeaderCodec.LengthPrefixSize)
        {
            return HsmsFrameParseStatus.NeedMoreData;
        }

        Span<byte> lengthBytes = stackalloc byte[HsmsHeaderCodec.LengthPrefixSize];
        remaining.Slice(0, HsmsHeaderCodec.LengthPrefixSize).CopyTo(lengthBytes);
        var declaredLength = BinaryPrimitives.ReadInt32BigEndian(lengthBytes);

        if (declaredLength < HsmsHeaderCodec.HeaderSize)
        {
            error = HsmsFrameError.LengthTooSmall;
            return HsmsFrameParseStatus.Error;
        }

        if (declaredLength > maxMessageSize)
        {
            error = HsmsFrameError.LengthTooLarge;
            return HsmsFrameParseStatus.Error;
        }

        var frameLength = HsmsHeaderCodec.LengthPrefixSize + declaredLength;
        if (remaining.Length < frameLength)
        {
            return HsmsFrameParseStatus.NeedMoreData;
        }

        var frameSequence = remaining.Slice(0, frameLength);
        var headerReader = new SequenceReader<byte>(frameSequence);
        headerReader.Advance(HsmsHeaderCodec.LengthPrefixSize);
        var header = HsmsHeaderCodec.Read(ref headerReader);

        if (header.IsControlMessage && declaredLength != HsmsHeaderCodec.HeaderSize)
        {
            error = HsmsFrameError.ControlMessageLengthMismatch;
            return HsmsFrameParseStatus.Error;
        }

        var body = frameSequence.Slice(HsmsHeaderCodec.MinimumFrameSize);
        frame = new ParsedHsmsFrame(header, body, frameLength, declaredLength);
        reader.Advance(frameLength);
        return HsmsFrameParseStatus.Frame;
    }
}

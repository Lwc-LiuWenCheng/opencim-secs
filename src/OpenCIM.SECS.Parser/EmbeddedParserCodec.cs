using System.Buffers.Binary;
using OpenCim.Secs.Contracts;

namespace OpenCim.Secs.Parser;

/// <summary>
/// CF 内嵌的 <see cref="ISecsCodec"/> 实现（session-routing-design §13.2/§13.3）：
/// HSMS 原始帧 ↔ SML 类模型，body 走 <see cref="E5ItemCodec"/>。
/// </summary>
/// <remarks>
/// <para>帧布局：4 字节大端 MessageLength（10 + body）+ 10 字节头 + body。
/// 头：SessionID(2) / W-Bit+Stream(1) / Function(1) / PType(1) / SType(1) / SystemBytes(4)。</para>
/// <para><see cref="Decode"/> 只接受 SType=0 的数据消息；控制消息用 <see cref="DecodeControl"/> 单独处理，
/// 数据路径收到控制消息会抛 <see cref="SecsCodecErrorKind.ControlMessage"/>。
/// 解析失败一律抛带分类与字节偏移的 <see cref="SecsCodecException"/>，由 CF 转原始帧兜底。</para>
/// </remarks>
public sealed class EmbeddedParserCodec : ISecsCodec
{
    /// <summary>长度前缀字节数。</summary>
    public const int LengthPrefixSize = 4;

    /// <summary>HSMS 头字节数。</summary>
    public const int HeaderSize = 10;

    /// <summary>最短帧长度（4 + 10）。</summary>
    public const int MinimumFrameSize = LengthPrefixSize + HeaderSize;

    private readonly E5CodecOptions _e5Options;

    /// <summary>创建编解码器。</summary>
    /// <param name="e5Options">E5 body 编解码选项；null 使用默认值。</param>
    public EmbeddedParserCodec(E5CodecOptions? e5Options = null)
    {
        _e5Options = e5Options ?? E5CodecOptions.Default;
    }

    /// <summary>设备 → 内部：数据帧 → 类模型。</summary>
    /// <exception cref="SecsCodecException">
    /// FrameTooShort / LengthMismatch / UnsupportedPType / UnsupportedSType / ControlMessage / ParseError。
    /// </exception>
    public SecsMessage Decode(ReadOnlySpan<byte> frame, in SessionContext ctx)
    {
        var header = ValidateFrame(frame, out _, out _);

        if (header.SType != 0)
        {
            if (!HsmsControlKindInfo.TryFromSType(header.SType, out var kind))
            {
                throw new SecsCodecException(
                    SecsCodecErrorKind.UnsupportedSType,
                    $"未定义的 HSMS SType={header.SType}。",
                    LengthPrefixSize + 5);
            }

            throw new SecsCodecException(
                SecsCodecErrorKind.ControlMessage,
                $"控制消息 {HsmsControlKindInfo.ToCtlString(kind)} 不能经 Decode 处理，请使用 DecodeControl。",
                LengthPrefixSize + 5);
        }

        var body = frame[MinimumFrameSize..];
        SecsItem? bodyItem = null;
        if (!body.IsEmpty)
        {
            try
            {
                bodyItem = E5ItemCodec.Decode(body, _e5Options);
            }
            catch (E5CodecException ex)
            {
                throw new SecsCodecException(
                    SecsCodecErrorKind.ParseError,
                    ex.Message,
                    MinimumFrameSize + ex.Offset,
                    ex);
            }
        }

        return new SecsMessage(header, bodyItem);
    }

    /// <summary>内部 → 设备：类模型 → 数据帧。</summary>
    /// <exception cref="SecsCodecException">UnsupportedPType / UnsupportedSType / ParseError。</exception>
    public byte[] Encode(SecsMessage message, in SessionContext ctx)
    {
        ArgumentNullException.ThrowIfNull(message);
        var header = message.Header;

        if (header.PType != 0)
        {
            throw new SecsCodecException(
                SecsCodecErrorKind.UnsupportedPType,
                $"PType={header.PType} 不支持；数据消息必须为 0（SECS-II）。",
                LengthPrefixSize + 4);
        }

        if (header.SType != 0)
        {
            throw new SecsCodecException(
                SecsCodecErrorKind.UnsupportedSType,
                $"SType={header.SType} 不能经 SecsMessage 编码；控制消息请使用 EncodeControl。",
                LengthPrefixSize + 5);
        }

        byte[] body;
        try
        {
            body = message.Body is null ? [] : E5ItemCodec.Encode(message.Body, _e5Options);
        }
        catch (E5CodecException ex)
        {
            throw new SecsCodecException(SecsCodecErrorKind.ParseError, ex.Message, 0, ex);
        }

        var sessionId = header.SessionId != 0 ? header.SessionId : ctx.SessionId;
        var messageLength = HeaderSize + body.Length;
        var frame = new byte[LengthPrefixSize + messageLength];
        BinaryPrimitives.WriteInt32BigEndian(frame.AsSpan(0, LengthPrefixSize), messageLength);
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(LengthPrefixSize, 2), sessionId);
        frame[LengthPrefixSize + 2] = (byte)(header.Stream | (header.WBit ? 0x80 : 0));
        frame[LengthPrefixSize + 3] = header.Function;
        frame[LengthPrefixSize + 4] = header.PType;
        frame[LengthPrefixSize + 5] = header.SType;
        BinaryPrimitives.WriteUInt32BigEndian(frame.AsSpan(LengthPrefixSize + 6, 4), header.SystemBytes);
        body.CopyTo(frame.AsSpan(MinimumFrameSize));
        return frame;
    }

    /// <summary>控制消息单独解码：Select/Deselect/Linktest/Separate/Reject（SType ≠ 0，无 body）。</summary>
    /// <exception cref="SecsCodecException">FrameTooShort / LengthMismatch / UnsupportedPType / UnsupportedSType。</exception>
    public HsmsControlMessage DecodeControl(ReadOnlySpan<byte> frame)
    {
        var header = ValidateFrame(frame, out _, out _);
        if (header.SType == 0)
        {
            throw new SecsCodecException(
                SecsCodecErrorKind.UnsupportedSType,
                "SType=0 是数据消息；DecodeControl 只接受控制消息。",
                LengthPrefixSize + 5);
        }

        if (!HsmsControlKindInfo.TryFromSType(header.SType, out var kind))
        {
            throw new SecsCodecException(
                SecsCodecErrorKind.UnsupportedSType,
                $"未定义的 HSMS SType={header.SType}。",
                LengthPrefixSize + 5);
        }

        var statusOrReason = frame[LengthPrefixSize + 3];
        if (kind == HsmsControlKind.RejectRequest)
        {
            var rejectedSType = frame[LengthPrefixSize + 2];
            var rejectedHeader = new SecsHeader(
                stream: 0,
                function: 0,
                wBit: false,
                sessionId: header.SessionId,
                systemBytes: header.SystemBytes,
                pType: 0,
                sType: rejectedSType);
            return HsmsControlMessage.RejectRequest(
                statusOrReason,
                rejectedHeader,
                header.SessionId,
                header.SystemBytes);
        }

        return HsmsControlKindInfo.HasStatus(kind)
            ? new HsmsControlMessage(kind, header.SessionId, header.SystemBytes, statusOrReason)
            : new HsmsControlMessage(kind, header.SessionId, header.SystemBytes);
    }

    /// <summary>控制消息单独编码：Select/Deselect/Linktest/Separate/Reject（14 字节，无 body）。</summary>
    /// <exception cref="ArgumentNullException"><paramref name="message"/> 为 null。</exception>
    public byte[] EncodeControl(HsmsControlMessage message, in SessionContext ctx)
    {
        ArgumentNullException.ThrowIfNull(message);
        var sessionId = message.SessionId != 0 ? message.SessionId : ctx.SessionId;
        var frame = new byte[MinimumFrameSize];
        BinaryPrimitives.WriteInt32BigEndian(frame.AsSpan(0, LengthPrefixSize), HeaderSize);
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(LengthPrefixSize, 2), sessionId);

        var headerByte2 = message.Kind == HsmsControlKind.RejectRequest
            ? message.RefHeader?.SType ?? 0
            : (byte)0;
        var headerByte3 = message.Status ?? 0;
        frame[LengthPrefixSize + 2] = headerByte2;
        frame[LengthPrefixSize + 3] = headerByte3;
        frame[LengthPrefixSize + 4] = 0;
        frame[LengthPrefixSize + 5] = message.SType;
        BinaryPrimitives.WriteUInt32BigEndian(frame.AsSpan(LengthPrefixSize + 6, 4), message.SystemBytes);
        return frame;
    }

    private SecsHeader ValidateFrame(ReadOnlySpan<byte> frame, out int messageLength, out int bodyLength)
    {
        if (frame.Length < MinimumFrameSize)
        {
            throw new SecsCodecException(
                SecsCodecErrorKind.FrameTooShort,
                $"帧长度 {frame.Length} 小于最短 {MinimumFrameSize} 字节（4 字节长度 + 10 字节头）。",
                0);
        }

        messageLength = BinaryPrimitives.ReadInt32BigEndian(frame);
        if (messageLength < HeaderSize)
        {
            throw new SecsCodecException(
                SecsCodecErrorKind.LengthMismatch,
                $"MessageLength={messageLength} 小于头长度 {HeaderSize}。",
                0);
        }

        if (messageLength != frame.Length - LengthPrefixSize)
        {
            throw new SecsCodecException(
                SecsCodecErrorKind.LengthMismatch,
                $"MessageLength={messageLength} 与实际帧长 {frame.Length} 不符（应为 {frame.Length - LengthPrefixSize}）。",
                0);
        }

        var sessionId = BinaryPrimitives.ReadUInt16BigEndian(frame.Slice(LengthPrefixSize, 2));
        var streamAndWBit = frame[LengthPrefixSize + 2];
        var function = frame[LengthPrefixSize + 3];
        var pType = frame[LengthPrefixSize + 4];
        var sType = frame[LengthPrefixSize + 5];
        var systemBytes = BinaryPrimitives.ReadUInt32BigEndian(frame.Slice(LengthPrefixSize + 6, 4));

        if (pType != 0)
        {
            throw new SecsCodecException(
                SecsCodecErrorKind.UnsupportedPType,
                $"PType={pType} 不支持；只接受 PType=0（SECS-II）。",
                LengthPrefixSize + 4);
        }

        bodyLength = messageLength - HeaderSize;
        if (sType != 0 && bodyLength != 0)
        {
            throw new SecsCodecException(
                SecsCodecErrorKind.LengthMismatch,
                $"控制消息 SType={sType} 的 MessageLength 必须为 {HeaderSize}，实际 {messageLength}。",
                0);
        }

        return new SecsHeader(
            stream: (byte)(streamAndWBit & 0x7F),
            function: function,
            wBit: (streamAndWBit & 0x80) != 0,
            sessionId: sessionId,
            systemBytes: systemBytes,
            pType: pType,
            sType: sType);
    }
}

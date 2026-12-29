using System.Buffers.Binary;

namespace OpenCim.Secs.Contracts;

/// <summary>
/// HSMS 原始帧（sml-class-model §7.1 / session-routing-design §13.3）：4 字节长度前缀 + 10 字节头 + n 字节 body 的借用视图。
/// </summary>
/// <remarks>
/// 用于解析失败兜底：CF 把无法解析的帧原样交给 Worker，保证「解析失败不断链」。
/// 本类型不复制字节；生命周期由传入的 <see cref="ReadOnlyMemory{T}"/> 持有者负责。
/// 长度前缀按 HSMS 规范为大端序，值为「头 + body」的字节数（不含前缀自身）。
/// </remarks>
public sealed class SecsFrame
{
    /// <summary>长度前缀字节数。</summary>
    public const int LengthPrefixSize = 4;

    /// <summary>HSMS 头字节数。</summary>
    public const int HeaderSize = 10;

    /// <summary>最短帧长度（4 + 10）。</summary>
    public const int MinimumSize = LengthPrefixSize + HeaderSize;

    private SecsFrame(ReadOnlyMemory<byte> raw, int lengthPrefix, SecsHeader header, ReadOnlyMemory<byte> body)
    {
        Raw = raw;
        LengthPrefix = lengthPrefix;
        Header = header;
        Body = body;
    }

    /// <summary>完整原始帧（含长度前缀）的借用视图。</summary>
    public ReadOnlyMemory<byte> Raw { get; }

    /// <summary>长度前缀声明的值（头 + body 字节数）。</summary>
    public int LengthPrefix { get; }

    /// <summary>从原始帧解析出的头字段。</summary>
    public SecsHeader Header { get; }

    /// <summary>body 的借用视图；无正文时为空。</summary>
    public ReadOnlyMemory<byte> Body { get; }

    /// <summary>完整帧字节数。</summary>
    public int TotalLength => Raw.Length;

    /// <summary>是否为 HSMS 控制消息（SType ≠ 0）。</summary>
    public bool IsControlMessage => Header.SType != 0;

    /// <summary>从原始帧构造借用视图；不复制字节。</summary>
    /// <param name="frame">完整帧：4 字节长度前缀 + 10 字节头 + body。</param>
    /// <exception cref="SecsValidationException">长度不足、前缀与实际长度不符。</exception>
    public static SecsFrame FromBytes(ReadOnlyMemory<byte> frame)
    {
        if (frame.Length < MinimumSize)
        {
            throw new SecsValidationException(
                $"HSMS 帧至少 {MinimumSize} 字节（4 字节长度 + 10 字节头），实际 {frame.Length} 字节。");
        }

        var span = frame.Span;
        var lengthPrefix = BinaryPrimitives.ReadInt32BigEndian(span);
        if (lengthPrefix < HeaderSize)
        {
            throw new SecsValidationException($"HSMS 长度前缀 {lengthPrefix} 小于头长度 {HeaderSize}。");
        }

        if (lengthPrefix != frame.Length - LengthPrefixSize)
        {
            throw new SecsValidationException(
                $"HSMS 长度前缀 {lengthPrefix} 与实际帧长 {frame.Length} 不符（应为 {frame.Length - LengthPrefixSize}）。");
        }

        var header = ParseHeader(span.Slice(LengthPrefixSize, HeaderSize));
        return new SecsFrame(frame, lengthPrefix, header, frame.Slice(MinimumSize));
    }

    /// <summary>复制出完整帧字节（需要脱离借用视图时使用）。</summary>
    public byte[] ToArray() => Raw.ToArray();

    private static SecsHeader ParseHeader(ReadOnlySpan<byte> header)
    {
        var sessionId = BinaryPrimitives.ReadUInt16BigEndian(header);
        var streamAndWBit = header[2];
        var function = header[3];
        var pType = header[4];
        var sType = header[5];
        var systemBytes = BinaryPrimitives.ReadUInt32BigEndian(header.Slice(6, 4));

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

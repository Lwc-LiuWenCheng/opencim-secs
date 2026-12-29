using System.Buffers;
using OpenCim.Secs.Connector;

namespace OpenCim.Secs.Connector.Tests;

public sealed class FrameParserTests
{
    private const int MaxMessageSize = 1024;

    [Fact]
    public void LengthTooSmall_ReportsError()
    {
        var buffer = new byte[] { 0, 0, 0, 9, 0, 0, 0, 0, 0, 0, 0, 0, 0 };
        var reader = new SequenceReader<byte>(new ReadOnlySequence<byte>(buffer));

        var status = HsmsFrameParser.TryRead(ref reader, MaxMessageSize, out _, out var error);

        Assert.Equal(HsmsFrameParseStatus.Error, status);
        Assert.Equal(HsmsFrameError.LengthTooSmall, error);
    }

    [Fact]
    public void LengthTooLarge_ReportsError()
    {
        var frame = HsmsHeaderCodec.BuildFrame(new HsmsHeader(1, false, 0, 1, 0, 0, 1), default);
        // 把长度前缀改成 max + 1（大端）。
        frame[2] = (byte)((MaxMessageSize + 1) >> 8);
        frame[3] = (byte)((MaxMessageSize + 1) & 0xFF);
        var reader = new SequenceReader<byte>(new ReadOnlySequence<byte>(frame));

        var status = HsmsFrameParser.TryRead(ref reader, MaxMessageSize, out _, out var error);

        Assert.Equal(HsmsFrameParseStatus.Error, status);
        Assert.Equal(HsmsFrameError.LengthTooLarge, error);
    }

    [Fact]
    public void ControlMessageWithBody_ReportsError()
    {
        // SType=1（控制消息）却声明 length=11（10 字节头 + 1 字节正文）。
        var frame = new byte[4 + 11];
        frame[3] = 11;
        frame[5] = 0x01; // SessionId = 1
        frame[9] = 0x01; // SType = 1
        var reader = new SequenceReader<byte>(new ReadOnlySequence<byte>(frame));

        var status = HsmsFrameParser.TryRead(ref reader, MaxMessageSize, out _, out var error);

        Assert.Equal(HsmsFrameParseStatus.Error, status);
        Assert.Equal(HsmsFrameError.ControlMessageLengthMismatch, error);
    }

    [Fact]
    public void PartialFrame_NeedsMoreData()
    {
        var frame = HsmsHeaderCodec.BuildFrame(new HsmsHeader(1, false, 0, 1, 0, 0, 1), [0xAA, 0xBB, 0xCC]);
        var partial = frame.AsSpan(0, frame.Length - 1).ToArray();
        var reader = new SequenceReader<byte>(new ReadOnlySequence<byte>(partial));

        var status = HsmsFrameParser.TryRead(ref reader, MaxMessageSize, out _, out var error);

        Assert.Equal(HsmsFrameParseStatus.NeedMoreData, status);
        Assert.Equal(HsmsFrameError.None, error);
    }

    [Fact]
    public void MultipleFrames_AreParsedInOrder()
    {
        var first = HsmsHeaderCodec.BuildFrame(new HsmsHeader(1, false, 1, 1, 0, 0, 0x11), [0x01]);
        var second = HsmsHeaderCodec.BuildFrame(new HsmsHeader(1, false, 2, 1, 0, 0, 0x12), [0x02, 0x03]);
        var buffer = first.Concat(second).ToArray();
        var reader = new SequenceReader<byte>(new ReadOnlySequence<byte>(buffer));

        Assert.Equal(HsmsFrameParseStatus.Frame, HsmsFrameParser.TryRead(ref reader, MaxMessageSize, out var one, out _));
        Assert.Equal(1, one.Header.Stream);
        Assert.Equal(new byte[] { 0x01 }, one.Body.ToArray());

        Assert.Equal(HsmsFrameParseStatus.Frame, HsmsFrameParser.TryRead(ref reader, MaxMessageSize, out var two, out _));
        Assert.Equal(2, two.Header.Stream);
        Assert.Equal(new byte[] { 0x02, 0x03 }, two.Body.ToArray());

        Assert.Equal(HsmsFrameParseStatus.NeedMoreData, HsmsFrameParser.TryRead(ref reader, MaxMessageSize, out _, out _));
    }
}

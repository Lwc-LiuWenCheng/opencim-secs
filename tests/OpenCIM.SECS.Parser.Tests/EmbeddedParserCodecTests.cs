using System.Buffers.Binary;
using OpenCim.Secs.Contracts;

namespace OpenCim.Secs.Parser.Tests;

/// <summary>EmbeddedParserCodec（session-routing §13.2/§13.3）：帧校验、控制消息分流、往返与坏帧分类。</summary>
public sealed class EmbeddedParserCodecTests
{
    private static readonly SessionContext Context = new(
        sessionId: 101,
        connId: "conn-1",
        eqpNo: "EQP-01",
        e5Version: "5.1",
        direction: SecsDirection.Rx);

    private static readonly EmbeddedParserCodec Codec = new();

    [Fact]
    public void EncodeS1F13UsesHeaderAndContextSessionId()
    {
        var message = new SecsMessage(
            new SecsHeader(stream: 1, function: 13, wBit: true, sessionId: 0, systemBytes: 42),
            SecsItem.List());

        var frame = Codec.Encode(message, in Context);

        var expected = new byte[]
        {
            0x00, 0x00, 0x00, 0x0C,
            0x00, 0x65, 0x81, 0x0D, 0x00, 0x00,
            0x00, 0x00, 0x00, 0x2A,
            0x01, 0x00,
        };
        Assert.Equal(expected, frame);

        var decoded = Codec.Decode(frame, in Context);
        Assert.Equal(1, decoded.Header.Stream);
        Assert.Equal(13, decoded.Header.Function);
        Assert.True(decoded.Header.WBit);
        Assert.Equal(101, decoded.Header.SessionId);
        Assert.Equal(42u, decoded.Header.SystemBytes);
        Assert.NotNull(decoded.Body);
        Assert.Empty(decoded.Body.Children);
    }

    [Fact]
    public void DecodeHeaderOnlyDataMessage()
    {
        var frame = BuildFrame(stream: 1, function: 1, wBit: true, sessionId: 7, systemBytes: 9);

        var decoded = Codec.Decode(frame, in Context);

        Assert.True(decoded.IsHeaderOnly);
        Assert.Null(decoded.Body);
        Assert.Equal(7, decoded.Header.SessionId);
    }

    [Fact]
    public void DecodeRejectsControlMessageOnDataPath()
    {
        var frame = BuildFrame(stream: 0, function: 0, wBit: false, sessionId: 101, systemBytes: 42, sType: 1);

        var exception = Assert.Throws<SecsCodecException>(() => Codec.Decode(frame, in Context));
        Assert.Equal(SecsCodecErrorKind.ControlMessage, exception.Kind);
        Assert.Equal(9, exception.Offset);

        var control = Codec.DecodeControl(frame);
        Assert.Equal(HsmsControlKind.SelectRequest, control.Kind);
        Assert.Equal((ushort)101, control.SessionId);
        Assert.Equal(42u, control.SystemBytes);
        Assert.Null(control.Status);
        Assert.Null(control.Body);
    }

    [Fact]
    public void DecodeControlSelectResponseCarriesStatus()
    {
        var frame = BuildFrame(stream: 0, function: 0, wBit: false, sessionId: 101, systemBytes: 42, sType: 2);

        var control = Codec.DecodeControl(frame);
        Assert.Equal(HsmsControlKind.SelectResponse, control.Kind);
        Assert.Equal((byte)0, control.Status);
    }

    [Fact]
    public void DecodeControlRejectCarriesReasonAndRejectedSType()
    {
        var frame = BuildFrame(stream: 1, function: 3, wBit: false, sessionId: 101, systemBytes: 42, sType: 7);

        var control = Codec.DecodeControl(frame);
        Assert.Equal(HsmsControlKind.RejectRequest, control.Kind);
        Assert.Equal((byte)3, control.Status);
        Assert.NotNull(control.RefHeader);
        Assert.Equal(1, control.RefHeader.SType);
    }

    [Fact]
    public void EncodeControlSelectRequestProducesFourteenByteFrame()
    {
        var message = HsmsControlMessage.SelectRequest(sessionId: 101, systemBytes: 42);

        var frame = Codec.EncodeControl(message, in Context);

        var expected = new byte[]
        {
            0x00, 0x00, 0x00, 0x0A,
            0x00, 0x65, 0x00, 0x00, 0x00, 0x01,
            0x00, 0x00, 0x00, 0x2A,
        };
        Assert.Equal(expected, frame);

        var decoded = Codec.DecodeControl(frame);
        Assert.Equal(HsmsControlKind.SelectRequest, decoded.Kind);
    }

    [Fact]
    public void ControlMessagesRoundTripThroughControlMethods()
    {
        var messages = new[]
        {
            HsmsControlMessage.SelectRequest(sessionId: 1, systemBytes: 2),
            HsmsControlMessage.SelectResponse(status: 0, sessionId: 1, systemBytes: 2),
            HsmsControlMessage.DeselectRequest(sessionId: 1, systemBytes: 2),
            HsmsControlMessage.DeselectResponse(status: 1, sessionId: 1, systemBytes: 2),
            HsmsControlMessage.LinktestRequest(sessionId: 1, systemBytes: 2),
            HsmsControlMessage.LinktestResponse(status: 0, sessionId: 1, systemBytes: 2),
            HsmsControlMessage.SeparateRequest(sessionId: 1, systemBytes: 2),
            HsmsControlMessage.RejectRequest(1, new SecsHeader(0, 0, false, 1, 2, 0, 1), 1, 2),
        };

        foreach (var message in messages)
        {
            var frame = Codec.EncodeControl(message, in Context);
            Assert.Equal(EmbeddedParserCodec.MinimumFrameSize, frame.Length);

            var decoded = Codec.DecodeControl(frame);
            Assert.Equal(message.Kind, decoded.Kind);
            Assert.Equal(message.Status, decoded.Status);
            Assert.Equal(message.SessionId, decoded.SessionId);
            Assert.Equal(message.SystemBytes, decoded.SystemBytes);
        }
    }

    [Fact]
    public void DataMessageRoundTripsWithGoldenBody()
    {
        var body = E5ItemCodec.Decode(TestSamples.ReadHex("s6f11-nested"));
        var message = new SecsMessage(
            new SecsHeader(stream: 6, function: 11, wBit: true, sessionId: 101, systemBytes: 42),
            body);

        var frame = Codec.Encode(message, in Context);
        var decoded = Codec.Decode(frame, in Context);

        Assert.Equal(6, decoded.Header.Stream);
        Assert.Equal(11, decoded.Header.Function);
        Assert.True(decoded.Header.WBit);
        Assert.Equal(42u, decoded.Header.SystemBytes);
        Assert.Equal(TestSamples.ReadHex("s6f11-nested"), E5ItemCodec.Encode(decoded.Body!));
        Assert.Equal(frame, Codec.Encode(decoded, in Context));
    }

    [Fact]
    public void TooShortFramesAreClassified()
    {
        var exception = Assert.Throws<SecsCodecException>(() => Codec.Decode(new byte[13], in Context));
        Assert.Equal(SecsCodecErrorKind.FrameTooShort, exception.Kind);
    }

    [Fact]
    public void LengthMismatchFramesAreClassified()
    {
        var frame = BuildFrame(stream: 1, function: 1, wBit: true, sessionId: 1, systemBytes: 1);
        BinaryPrimitives.WriteInt32BigEndian(frame.AsSpan(0, 4), 13);

        var exception = Assert.Throws<SecsCodecException>(() => Codec.Decode(frame, in Context));
        Assert.Equal(SecsCodecErrorKind.LengthMismatch, exception.Kind);
    }

    [Fact]
    public void LengthPrefixBelowHeaderIsClassified()
    {
        var frame = BuildFrame(stream: 1, function: 1, wBit: true, sessionId: 1, systemBytes: 1);
        BinaryPrimitives.WriteInt32BigEndian(frame.AsSpan(0, 4), 9);

        var exception = Assert.Throws<SecsCodecException>(() => Codec.Decode(frame, in Context));
        Assert.Equal(SecsCodecErrorKind.LengthMismatch, exception.Kind);
    }

    [Fact]
    public void ControlMessageWithBodyIsRejected()
    {
        var frame = BuildFrame(stream: 0, function: 0, wBit: false, sessionId: 1, systemBytes: 1, sType: 1, body: new byte[] { 0x00 });

        var exception = Assert.Throws<SecsCodecException>(() => Codec.Decode(frame, in Context));
        Assert.Equal(SecsCodecErrorKind.LengthMismatch, exception.Kind);
    }

    [Fact]
    public void UnsupportedPTypeAndSTypeAreClassified()
    {
        var pTypeFrame = BuildFrame(stream: 1, function: 1, wBit: true, sessionId: 1, systemBytes: 1, pType: 1);
        var pTypeException = Assert.Throws<SecsCodecException>(() => Codec.Decode(pTypeFrame, in Context));
        Assert.Equal(SecsCodecErrorKind.UnsupportedPType, pTypeException.Kind);

        var sTypeFrame = BuildFrame(stream: 1, function: 1, wBit: true, sessionId: 1, systemBytes: 1, sType: 8);
        var sTypeException = Assert.Throws<SecsCodecException>(() => Codec.Decode(sTypeFrame, in Context));
        Assert.Equal(SecsCodecErrorKind.UnsupportedSType, sTypeException.Kind);

        var controlException = Assert.Throws<SecsCodecException>(() => Codec.DecodeControl(sTypeFrame));
        Assert.Equal(SecsCodecErrorKind.UnsupportedSType, controlException.Kind);
    }

    [Fact]
    public void MalformedBodyIsParseErrorWithFrameOffset()
    {
        var frame = BuildFrame(stream: 1, function: 2, wBit: false, sessionId: 1, systemBytes: 1, body: new byte[] { 0x00, 0x00 });

        var exception = Assert.Throws<SecsCodecException>(() => Codec.Decode(frame, in Context));
        Assert.Equal(SecsCodecErrorKind.ParseError, exception.Kind);
        Assert.Equal(EmbeddedParserCodec.MinimumFrameSize, exception.Offset);
    }

    [Fact]
    public void EncodeRejectsUnsupportedPTypeAndSType()
    {
        var pTypeMessage = new SecsMessage(new SecsHeader(1, 1, true, pType: 1));
        var pTypeException = Assert.Throws<SecsCodecException>(() => Codec.Encode(pTypeMessage, in Context));
        Assert.Equal(SecsCodecErrorKind.UnsupportedPType, pTypeException.Kind);

        var sTypeMessage = new SecsMessage(new SecsHeader(1, 1, true, sType: 1));
        var sTypeException = Assert.Throws<SecsCodecException>(() => Codec.Encode(sTypeMessage, in Context));
        Assert.Equal(SecsCodecErrorKind.UnsupportedSType, sTypeException.Kind);
    }

    [Fact]
    public void DecodeControlRejectsDataFrame()
    {
        var frame = BuildFrame(stream: 1, function: 1, wBit: true, sessionId: 1, systemBytes: 1);

        var exception = Assert.Throws<SecsCodecException>(() => Codec.DecodeControl(frame));
        Assert.Equal(SecsCodecErrorKind.UnsupportedSType, exception.Kind);
    }

    [Fact]
    public void ImplementsISecsCodecContract()
    {
        ISecsCodec codec = Codec;
        var message = new SecsMessage(new SecsHeader(1, 1, wBit: true), SecsItem.List());

        var frame = codec.Encode(message, in Context);
        var decoded = codec.Decode(frame, in Context);

        Assert.Equal(1, decoded.Header.Stream);
        Assert.Equal(1, decoded.Header.Function);
        Assert.True(decoded.Header.WBit);
    }

    private static byte[] BuildFrame(
        byte stream,
        byte function,
        bool wBit,
        ushort sessionId,
        uint systemBytes,
        byte pType = 0,
        byte sType = 0,
        byte[]? body = null)
    {
        var bodyLength = body?.Length ?? 0;
        var messageLength = EmbeddedParserCodec.HeaderSize + bodyLength;
        var frame = new byte[EmbeddedParserCodec.LengthPrefixSize + messageLength];
        BinaryPrimitives.WriteInt32BigEndian(frame.AsSpan(0, EmbeddedParserCodec.LengthPrefixSize), messageLength);
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(EmbeddedParserCodec.LengthPrefixSize, 2), sessionId);
        frame[EmbeddedParserCodec.LengthPrefixSize + 2] = (byte)((stream & 0x7F) | (wBit ? 0x80 : 0));
        frame[EmbeddedParserCodec.LengthPrefixSize + 3] = function;
        frame[EmbeddedParserCodec.LengthPrefixSize + 4] = pType;
        frame[EmbeddedParserCodec.LengthPrefixSize + 5] = sType;
        BinaryPrimitives.WriteUInt32BigEndian(frame.AsSpan(EmbeddedParserCodec.LengthPrefixSize + 6, 4), systemBytes);
        body?.CopyTo(frame, EmbeddedParserCodec.MinimumFrameSize);
        return frame;
    }
}

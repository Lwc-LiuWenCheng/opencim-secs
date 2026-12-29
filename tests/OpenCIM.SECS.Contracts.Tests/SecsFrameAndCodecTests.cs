using System.Buffers.Binary;

namespace OpenCim.Secs.Contracts.Tests;

/// <summary>HSMS 帧解析（sml-class-model §7.1）与 ISecsCodec 契约签名（session-routing-design §13.2）。</summary>
public sealed class SecsFrameAndCodecTests
{
    private static byte[] CreateDataFrame()
    {
        var frame = new byte[16];
        BinaryPrimitives.WriteInt32BigEndian(frame.AsSpan(0, 4), 12);
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(4, 2), 101);
        frame[6] = 0x86; // W-bit + Stream 6
        frame[7] = 11;
        frame[8] = 0;
        frame[9] = 0;
        BinaryPrimitives.WriteUInt32BigEndian(frame.AsSpan(10, 4), 42);
        frame[14] = 0x01;
        frame[15] = 0x02;
        return frame;
    }

    private static byte[] CreateControlFrame(byte sType)
    {
        var frame = new byte[14];
        BinaryPrimitives.WriteInt32BigEndian(frame.AsSpan(0, 4), 10);
        BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(4, 2), 101);
        frame[6] = 0;
        frame[7] = 0;
        frame[8] = 0;
        frame[9] = sType;
        BinaryPrimitives.WriteUInt32BigEndian(frame.AsSpan(10, 4), 7);
        return frame;
    }

    [Fact]
    public void ParsesHeaderBodyAndBorrowedBytes()
    {
        var bytes = CreateDataFrame();
        var frame = SecsFrame.FromBytes(bytes);

        Assert.Equal(12, frame.LengthPrefix);
        Assert.Equal(16, frame.TotalLength);
        Assert.Equal(101, frame.Header.SessionId);
        Assert.Equal(6, frame.Header.Stream);
        Assert.True(frame.Header.WBit);
        Assert.Equal(11, frame.Header.Function);
        Assert.Equal(0, frame.Header.PType);
        Assert.Equal(0, frame.Header.SType);
        Assert.Equal(42u, frame.Header.SystemBytes);
        Assert.Equal(new byte[] { 0x01, 0x02 }, frame.Body.ToArray());
        Assert.False(frame.IsControlMessage);

        var copy = frame.ToArray();
        bytes[14] = 0xFF;
        Assert.Equal(new byte[] { 0xFF, 0x02 }, frame.Body.ToArray());
        Assert.Equal(new byte[] { 0x01, 0x02 }, copy.AsSpan(14).ToArray());
    }

    [Fact]
    public void RejectsFrameShorterThanMinimum()
    {
        Assert.Throws<SecsValidationException>(() => SecsFrame.FromBytes(new byte[13]));
    }

    [Fact]
    public void RejectsLengthPrefixBelowHeaderSize()
    {
        var bytes = CreateDataFrame();
        BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(0, 4), 9);
        Assert.Throws<SecsValidationException>(() => SecsFrame.FromBytes(bytes));
    }

    [Fact]
    public void RejectsLengthPrefixThatDoesNotMatchFrame()
    {
        var bytes = CreateDataFrame();
        BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(0, 4), 13);
        Assert.Throws<SecsValidationException>(() => SecsFrame.FromBytes(bytes));
    }

    [Fact]
    public void DetectsControlFrameBySType()
    {
        var frame = SecsFrame.FromBytes(CreateControlFrame((byte)HsmsControlKind.SelectRequest));
        Assert.True(frame.IsControlMessage);
        Assert.Equal((byte)HsmsControlKind.SelectRequest, frame.Header.SType);
        Assert.Empty(frame.Body.ToArray());
    }

    [Fact]
    public void CodecInterfaceWorksWithInContext()
    {
        ISecsCodec codec = new FakeCodec();
        var context = new SessionContext(101, "conn-1", "EQP-01", e5Version: null, SecsDirection.Tx);

        var decoded = codec.Decode(new byte[] { 0x01, 0x02, 0x03 }, in context);
        Assert.Equal(101, decoded.Header.SessionId);

        var encoded = codec.Encode(decoded, in context);
        Assert.NotEmpty(encoded);
    }

    [Fact]
    public void ControlMessageStatusAndRefHeaderMustMatchKind()
    {
        Assert.Throws<SecsValidationException>(() => new HsmsControlMessage(HsmsControlKind.SelectRequest, status: 0));
        Assert.Throws<SecsValidationException>(() => new HsmsControlMessage(HsmsControlKind.SelectResponse));
        Assert.Throws<SecsValidationException>(() => new HsmsControlMessage(HsmsControlKind.SeparateRequest, status: 0));
        Assert.Throws<SecsValidationException>(() => new HsmsControlMessage(HsmsControlKind.RejectRequest, status: 1));
        var validReject = new HsmsControlMessage(HsmsControlKind.RejectRequest, status: 1, refHeader: new SecsHeader());
        Assert.Equal((byte)1, validReject.Status);
        Assert.Throws<SecsValidationException>(() => new HsmsControlMessage(HsmsControlKind.SeparateRequest, refHeader: new SecsHeader()));
        Assert.Throws<SecsValidationException>(() => new HsmsControlMessage((HsmsControlKind)8));
    }

    [Fact]
    public void ControlKindMapsToSTypeAndJsonName()
    {
        Assert.Equal((byte)1, HsmsControlKindInfo.ToSType(HsmsControlKind.SelectRequest));
        Assert.True(HsmsControlKindInfo.TryFromSType(9, out var separate));
        Assert.Equal(HsmsControlKind.SeparateRequest, separate);
        Assert.False(HsmsControlKindInfo.TryFromSType(8, out _));
        Assert.Equal("reject.req", HsmsControlKindInfo.ToCtlString(HsmsControlKind.RejectRequest));
        Assert.True(HsmsControlKindInfo.TryParseCtl("SELECT.RSP", out var select));
        Assert.Equal(HsmsControlKind.SelectResponse, select);
        Assert.False(HsmsControlKindInfo.TryParseCtl("unknown", out _));
        Assert.True(HsmsControlKindInfo.HasStatus(HsmsControlKind.RejectRequest));
        Assert.True(HsmsControlKindInfo.HasStatus(HsmsControlKind.LinktestResponse));
        Assert.False(HsmsControlKindInfo.HasStatus(HsmsControlKind.LinktestRequest));
    }

    [Fact]
    public void ControlMessageIsIndependentFromDataMessage()
    {
        var control = HsmsControlMessage.SelectRequest();
        Assert.Null(control.Body);
        Assert.False(typeof(SecsMessage).IsAssignableFrom(typeof(HsmsControlMessage)));
    }

    private sealed class FakeCodec : ISecsCodec
    {
        public SecsMessage Decode(ReadOnlySpan<byte> frame, in SessionContext context) =>
            new(new SecsHeader(1, 2, sessionId: context.SessionId));

        public byte[] Encode(SecsMessage message, in SessionContext context) =>
            [message.Header.Stream, (byte)context.Direction];
    }
}

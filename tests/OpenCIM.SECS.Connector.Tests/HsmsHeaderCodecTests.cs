using OpenCim.Secs.Connector;

namespace OpenCim.Secs.Connector.Tests;

public sealed class HsmsHeaderCodecTests
{
    [Fact]
    public void HeaderRoundTrip_PreservesAllFields()
    {
        var header = new HsmsHeader(
            SessionId: 0x1234,
            WBit: true,
            Stream: 3,
            Function: 5,
            PType: 0,
            SType: 0,
            SystemBytes: 0xDEADBEEF);

        var frame = HsmsHeaderCodec.BuildFrame(header, [1, 2, 3]);
        var parsed = HsmsHeaderCodec.Parse(frame.AsSpan(HsmsHeaderCodec.LengthPrefixSize, HsmsHeaderCodec.HeaderSize));

        Assert.Equal(header, parsed);
        Assert.Equal(0x1234, parsed.SessionId);
        Assert.True(parsed.WBit);
        Assert.Equal(3, parsed.Stream);
        Assert.Equal(5, parsed.Function);
        Assert.Equal(0, parsed.PType);
        Assert.Equal(0, parsed.SType);
        Assert.Equal(0xDEADBEEF, parsed.SystemBytes);
    }

    [Fact]
    public void BuildFrame_WritesBigEndianLengthPrefix()
    {
        var header = new HsmsHeader(42, false, 0, 1, 0, 0, 7);
        var frame = HsmsHeaderCodec.BuildFrame(header, [0xAA, 0xBB]);

        Assert.Equal(4 + 10 + 2, frame.Length);
        Assert.Equal(0x00, (int)frame[0]);
        Assert.Equal(0x00, (int)frame[1]);
        Assert.Equal(0x00, (int)frame[2]);
        Assert.Equal(0x0C, (int)frame[3]);
        Assert.Equal(0xAA, (int)frame[14]);
        Assert.Equal(0xBB, (int)frame[15]);
    }

    [Fact]
    public void Header_Hb2AndPrimaryFlags()
    {
        var header = new HsmsHeader(1, true, 0x05, 1, 0, 0, 1);
        Assert.Equal(0x85, header.Hb2);
        Assert.True(header.IsPrimary);
        Assert.True(header.IsDataMessage);
        Assert.False(header.IsControlMessage);

        var control = new HsmsHeader(1, false, 0, 0, 0, 1, 1);
        Assert.True(control.IsControlMessage);
        Assert.False(control.IsDataMessage);
    }
}

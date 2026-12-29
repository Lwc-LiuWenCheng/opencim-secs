using OpenCim.Secs.Contracts;

namespace OpenCim.Secs.Parser.Tests;

/// <summary>E5 item 编解码（README §7 / SML 语法 §10）：格式覆盖、字节布局、边界与错误。</summary>
public sealed class E5ItemCodecTests
{
    [Fact]
    public void EncodesAllScalarFormats()
    {
        var items = new[]
        {
            new SecsItem(SecsItemFormat.B, new byte[] { 0x00, 0xFF }),
            new SecsItem(SecsItemFormat.Boolean, true),
            new SecsItem(SecsItemFormat.Boolean, new[] { true, false }),
            new SecsItem(SecsItemFormat.A, "LP01"),
            new SecsItem(SecsItemFormat.J, "JIS"),
            new SecsItem(SecsItemFormat.Ch2, "AB"),
            new SecsItem(SecsItemFormat.I1, (sbyte)-1),
            new SecsItem(SecsItemFormat.I2, (short)-2),
            new SecsItem(SecsItemFormat.I4, -3),
            new SecsItem(SecsItemFormat.I8, long.MinValue),
            new SecsItem(SecsItemFormat.U1, (byte)255),
            new SecsItem(SecsItemFormat.U2, ushort.MaxValue),
            new SecsItem(SecsItemFormat.U4, uint.MaxValue),
            new SecsItem(SecsItemFormat.U8, ulong.MaxValue),
            new SecsItem(SecsItemFormat.F4, 1.5f),
            new SecsItem(SecsItemFormat.F8, double.MaxValue),
        };

        foreach (var item in items)
        {
            var bytes = E5ItemCodec.Encode(item);
            var decoded = E5ItemCodec.Decode(bytes);
            Assert.Equal(item.Format, decoded.Format);
            Assert.Equal(bytes, E5ItemCodec.Encode(decoded));
        }
    }

    [Fact]
    public void MultiValueArraysPreserveValues()
    {
        var item = new SecsItem(SecsItemFormat.U4, new uint[] { 1, 2, 300 });
        var decoded = E5ItemCodec.Decode(E5ItemCodec.Encode(item));

        Assert.Equal(item.Format, decoded.Format);
        Assert.Equal(new uint[] { 1, 2, 300 }, decoded.Value);
    }

    [Fact]
    public void SingleValueDecodesToScalar()
    {
        var item = new SecsItem(SecsItemFormat.U2, (ushort)7);
        var decoded = E5ItemCodec.Decode(E5ItemCodec.Encode(item));

        Assert.Equal((ushort)7, decoded.Value);
        Assert.IsType<ushort>(decoded.Value);
    }

    [Fact]
    public void EmptyListEncodesAsFormatBytePlusZeroLength()
    {
        var bytes = E5ItemCodec.Encode(SecsItem.List());
        Assert.Equal(new byte[] { 0x01, 0x00 }, bytes);

        var decoded = E5ItemCodec.Decode(bytes);
        Assert.True(decoded.IsList);
        Assert.Empty(decoded.Children);
    }

    [Fact]
    public void ListLengthIsElementCount()
    {
        var item = SecsItem.List(
            new SecsItem(SecsItemFormat.U1, (byte)1),
            new SecsItem(SecsItemFormat.U1, (byte)2));
        var bytes = E5ItemCodec.Encode(item);

        Assert.Equal(0x01, bytes[0]);
        Assert.Equal(0x02, bytes[1]);
        Assert.Equal(new byte[] { 0xA5, 0x01, 0x01, 0xA5, 0x01, 0x02 }, bytes[2..]);

        var decoded = E5ItemCodec.Decode(bytes);
        Assert.Equal(2, decoded.Children.Count);
    }

    [Fact]
    public void EmptyScalarArraysRoundTrip()
    {
        var item = new SecsItem(SecsItemFormat.U4, Array.Empty<uint>());
        var bytes = E5ItemCodec.Encode(item);
        var decoded = E5ItemCodec.Decode(bytes);

        Assert.Equal(new byte[] { 0xB1, 0x00 }, bytes);
        Assert.Equal(Array.Empty<uint>(), decoded.Value);
    }

    [Fact]
    public void UnknownFormatKeepsOctalAndBytes()
    {
        var item = SecsItem.Unknown(formatOctal: 12, bytes: new byte[] { 0x01, 0x02 });
        var bytes = E5ItemCodec.Encode(item);
        Assert.Equal(new byte[] { 0x29, 0x02, 0x01, 0x02 }, bytes);

        var decoded = E5ItemCodec.Decode(bytes);
        Assert.Equal(SecsItemFormat.Unknown, decoded.Format);
        Assert.Equal((ushort)12, decoded.FormatOctal);
        Assert.Equal(new byte[] { 0x01, 0x02 }, decoded.Value);
    }

    [Fact]
    public void Ch2IncludesLshInLength()
    {
        var item = new SecsItem(SecsItemFormat.Ch2, "AB");
        var bytes = E5ItemCodec.Encode(item);

        Assert.Equal(new byte[] { 0x49, 0x04, 0x00, 0x02, 0x41, 0x42 }, bytes);

        var decoded = E5ItemCodec.Decode(bytes);
        Assert.Equal((ushort)2, decoded.EncodingCode);
        Assert.Equal("AB", System.Text.Encoding.UTF8.GetString((byte[])decoded.Value!));
    }

    [Fact]
    public void Ch2CanPreserveRawBytesAndEncodingCode()
    {
        var item = new SecsItem(SecsItemFormat.Ch2, new byte[] { 0xFF, 0xFE }) { EncodingCode = 1 };
        var decoded = E5ItemCodec.Decode(E5ItemCodec.Encode(item));

        Assert.Equal((ushort)1, decoded.EncodingCode);
        Assert.Equal(new byte[] { 0xFF, 0xFE }, decoded.Value);
    }

    [Fact]
    public void LongBodyUsesTwoByteLengthField()
    {
        var text = new string('a', 300);
        var bytes = E5ItemCodec.Encode(new SecsItem(SecsItemFormat.A, text));

        Assert.Equal(0x42, bytes[0]); // A + 2-byte length
        Assert.Equal(0x01, bytes[1]);
        Assert.Equal(0x2C, bytes[2]);
        Assert.Equal(303, bytes.Length);

        var decoded = E5ItemCodec.Decode(bytes);
        Assert.Equal(300, ((byte[])decoded.Value!).Length);
    }

    [Fact]
    public void FloatUsesBigEndianIeee754()
    {
        var bytes = E5ItemCodec.Encode(new SecsItem(SecsItemFormat.F4, 1.0f));
        Assert.Equal(new byte[] { 0x91, 0x04, 0x3F, 0x80, 0x00, 0x00 }, bytes);

        Assert.Equal(1.0f, E5ItemCodec.Decode(bytes).Value);
    }

    [Fact]
    public void BooleanNonZeroDecodesTrueAndNormalizes()
    {
        var bytes = new byte[] { 0x25, 0x01, 0x02 };
        var decoded = E5ItemCodec.Decode(bytes);

        Assert.Equal(true, decoded.Value);
        Assert.Equal(new byte[] { 0x25, 0x01, 0x01 }, E5ItemCodec.Encode(decoded));
    }

    [Fact]
    public void LengthWidthZeroIsRejected()
    {
        var exception = Assert.Throws<E5CodecException>(() => E5ItemCodec.Decode(new byte[] { 0x00, 0x00 }));
        Assert.Equal(0, exception.Offset);
    }

    [Fact]
    public void InsufficientBodyIsRejected()
    {
        Assert.Throws<E5CodecException>(() => E5ItemCodec.Decode(new byte[] { 0xB1, 0x04, 0x00, 0x00 }));
    }

    [Fact]
    public void LengthNotDivisibleByWidthIsRejected()
    {
        Assert.Throws<E5CodecException>(() => E5ItemCodec.Decode(new byte[] { 0xB1, 0x03, 0x00, 0x00, 0x01 }));
    }

    [Fact]
    public void Ch2ShorterThanLshIsRejected()
    {
        Assert.Throws<E5CodecException>(() => E5ItemCodec.Decode(new byte[] { 0x49, 0x01, 0x00 }));
    }

    [Fact]
    public void TrailingBytesAreRejected()
    {
        var bytes = E5ItemCodec.Encode(new SecsItem(SecsItemFormat.U1, (byte)1));
        var padded = new byte[bytes.Length + 1];
        bytes.CopyTo(padded, 0);

        var exception = Assert.Throws<E5CodecException>(() => E5ItemCodec.Decode(padded));
        Assert.Equal(bytes.Length, exception.Offset);
    }

    [Fact]
    public void DepthLimitIsEnforced()
    {
        var nested = SecsItem.List(SecsItem.List(SecsItem.List()));
        var options = new E5CodecOptions { MaxDepth = 1 };

        Assert.Throws<E5CodecException>(() => E5ItemCodec.Encode(nested, options));
        Assert.Throws<E5CodecException>(() => E5ItemCodec.Decode(E5ItemCodec.Encode(nested), options));
    }

    [Fact]
    public void ElementLimitIsEnforced()
    {
        var list = SecsItem.List(
            new SecsItem(SecsItemFormat.U1, (byte)1),
            new SecsItem(SecsItemFormat.U1, (byte)2));
        var options = new E5CodecOptions { MaxElements = 1 };

        Assert.Throws<E5CodecException>(() => E5ItemCodec.Encode(list, options));
        Assert.Throws<E5CodecException>(() => E5ItemCodec.Decode(E5ItemCodec.Encode(list), options));
    }

    [Fact]
    public void ItemByteLimitIsEnforced()
    {
        var options = new E5CodecOptions { MaxItemBytes = 1 };
        Assert.Throws<E5CodecException>(() => E5ItemCodec.Encode(new SecsItem(SecsItemFormat.A, "ab"), options));
    }
}

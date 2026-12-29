using System.Reflection;

namespace OpenCim.Secs.Contracts.Tests;

/// <summary>类模型（sml-class-model §2–§5）的字段、派生性质与赋值约束。</summary>
public sealed class SecsModelTests
{
    [Fact]
    public void HeaderDerivedPropertiesAreComputed()
    {
        var primary = new SecsHeader(stream: 1, function: 1, wBit: true);
        Assert.True(primary.IsPrimary);
        Assert.False(primary.IsReply);
        Assert.True(primary.IsDataMessage);
        Assert.True(primary.Matches(1, 1));
        Assert.False(primary.Matches(1, 2));

        var reply = new SecsHeader(stream: 6, function: 12);
        Assert.False(reply.IsPrimary);
        Assert.True(reply.IsReply);

        var control = new SecsHeader(0, 0, sType: 1);
        Assert.False(control.IsDataMessage);
    }

    [Fact]
    public void HeaderStreamMustBeSevenBit()
    {
        var header = new SecsHeader();
        Assert.Throws<SecsValidationException>(() => header.Stream = 128);
        header.Stream = 127;
        Assert.Equal(127, header.Stream);
    }

    [Fact]
    public void HeaderOnlyMessageHasNullBody()
    {
        var message = new SecsMessage(new SecsHeader(1, 1));
        Assert.Null(message.Body);
        Assert.True(message.IsHeaderOnly);

        message.Body = SecsItem.List();
        Assert.False(message.IsHeaderOnly);
    }

    [Fact]
    public void MessageRejectsNullHeader()
    {
        Assert.Throws<ArgumentNullException>(() => new SecsMessage(null!));
    }

    [Fact]
    public void ListHasChildrenAndNoValue()
    {
        var list = SecsItem.List();
        Assert.True(list.IsList);
        Assert.False(list.IsScalar);
        Assert.Empty(list.Children);

        list.Children.Add(new SecsItem(SecsItemFormat.U1, (byte)1));
        Assert.Single(list.Children);
        Assert.Throws<SecsValidationException>(() => list.Value = 1);
        Assert.Throws<SecsValidationException>(() => list.Value = Array.Empty<byte>());
    }

    [Fact]
    public void ScalarHasNoChildren()
    {
        var scalar = new SecsItem(SecsItemFormat.U4, 1001u);
        Assert.True(scalar.IsScalar);
        Assert.Throws<SecsValidationException>(() => _ = scalar.Children);
    }

    [Fact]
    public void ValueMustMatchFormat()
    {
        var item = new SecsItem(SecsItemFormat.U4, 1u);
        Assert.Throws<SecsValidationException>(() => item.Value = "1");
        Assert.Throws<SecsValidationException>(() => item.Value = 1);
        Assert.Throws<SecsValidationException>(() => item.Value = null);

        item.Value = new uint[] { 1, 2 };
        Assert.Equal(new uint[] { 1, 2 }, item.Value);
    }

    [Fact]
    public void SingleElementArraysAreRejected()
    {
        Assert.Throws<SecsValidationException>(() => new SecsItem(SecsItemFormat.U4, new uint[] { 1 }));
        Assert.Throws<SecsValidationException>(() => new SecsItem(SecsItemFormat.I8, new long[] { 1 }));
        Assert.Throws<SecsValidationException>(() => new SecsItem(SecsItemFormat.Boolean, new[] { true }));
    }

    [Fact]
    public void EmptyArraysAreAllowed()
    {
        var numeric = new SecsItem(SecsItemFormat.U4, Array.Empty<uint>());
        Assert.Equal(Array.Empty<uint>(), numeric.Value);

        var boolean = new SecsItem(SecsItemFormat.Boolean, Array.Empty<bool>());
        Assert.Equal(Array.Empty<bool>(), boolean.Value);
    }

    [Fact]
    public void BinaryAndStringFormatsAcceptBytes()
    {
        var binary = new SecsItem(SecsItemFormat.B, new byte[] { 0x01, 0x02 });
        Assert.Equal(new byte[] { 0x01, 0x02 }, binary.Value);

        var ascii = new SecsItem(SecsItemFormat.A, new byte[] { 0x00, 0xFF });
        Assert.Equal(new byte[] { 0x00, 0xFF }, ascii.Value);

        var text = new SecsItem(SecsItemFormat.A, "LP01");
        Assert.Equal("LP01", text.Value);
    }

    [Fact]
    public void EncodingCodeOnlyForCh2()
    {
        var ch2 = new SecsItem(SecsItemFormat.Ch2, "中");
        ch2.EncodingCode = 2;
        Assert.Equal((ushort)2, ch2.EncodingCode);

        var ascii = new SecsItem(SecsItemFormat.A, "x");
        Assert.Throws<SecsValidationException>(() => ascii.EncodingCode = 2);
        Assert.Null(ascii.EncodingCode);
    }

    [Fact]
    public void ByteLengthRejectsNegativeValues()
    {
        var item = new SecsItem(SecsItemFormat.U4, 1u);
        item.ByteLength = 4;
        Assert.Equal(4, item.ByteLength);
        Assert.Throws<ArgumentOutOfRangeException>(() => item.ByteLength = -1);
    }

    [Fact]
    public void UnknownFormatKeepsOctalCodeAndBytes()
    {
        var item = SecsItem.Unknown(formatOctal: 12, bytes: new byte[] { 0x01, 0x02 });
        Assert.Equal(SecsItemFormat.Unknown, item.Format);
        Assert.Equal((ushort)12, item.FormatOctal);
        Assert.Equal(new byte[] { 0x01, 0x02 }, item.Value);

        Assert.Throws<ArgumentOutOfRangeException>(() => SecsItem.Unknown(formatOctal: 54, bytes: Array.Empty<byte>()));
        Assert.Throws<SecsValidationException>(() => new SecsItem(SecsItemFormat.Unknown, new byte[] { 0x01 }));
    }

    [Fact]
    public void FormatCodesMapToOctalAndWidths()
    {
        Assert.Equal((ushort)54, SecsItemFormatInfo.GetOctal(SecsItemFormat.U4));
        Assert.Equal((ushort)10, SecsItemFormatInfo.GetOctal(SecsItemFormat.B));
        Assert.Equal((ushort)54, SecsItemFormatInfo.ToOctalValue(0x2C));
        Assert.Equal((ushort)0x2C, SecsItemFormatInfo.FromOctalValue(54));

        Assert.Equal(4, SecsItemFormatInfo.GetValueWidth(SecsItemFormat.U4));
        Assert.Equal(2, SecsItemFormatInfo.GetValueWidth(SecsItemFormat.Ch2));
        Assert.Equal(8, SecsItemFormatInfo.GetValueWidth(SecsItemFormat.F8));
        Assert.Null(SecsItemFormatInfo.GetValueWidth(SecsItemFormat.L));
        Assert.Null(SecsItemFormatInfo.GetValueWidth(SecsItemFormat.Unknown));
        Assert.Equal(4, new SecsItem(SecsItemFormat.U4, 1u).ValueWidth);
        Assert.Null(SecsItem.List().ValueWidth);
    }

    [Fact]
    public void JsonFormatNamesRoundTrip()
    {
        Assert.Equal("BOOLEAN", SecsItemFormatInfo.ToJsonName(SecsItemFormat.Boolean));
        Assert.Equal("CH2", SecsItemFormatInfo.ToJsonName(SecsItemFormat.Ch2));
        Assert.Equal("?", SecsItemFormatInfo.ToJsonName(SecsItemFormat.Unknown));

        Assert.True(SecsItemFormatInfo.TryParseJsonName("u4", out var u4));
        Assert.Equal(SecsItemFormat.U4, u4);
        Assert.True(SecsItemFormatInfo.TryParseJsonName("BOOLEAN", out var boolean));
        Assert.Equal(SecsItemFormat.Boolean, boolean);
        Assert.False(SecsItemFormatInfo.TryParseJsonName("?", out _));
        Assert.False(SecsItemFormatInfo.TryParseJsonName("Z9", out _));
    }

    [Fact]
    public void OctalHelpersRejectInvalidValues()
    {
        Assert.Throws<ArgumentException>(() => SecsItemFormatInfo.GetOctal(SecsItemFormat.Unknown));
        Assert.Throws<ArgumentOutOfRangeException>(() => SecsItemFormatInfo.ToOctalValue(0x40));
        Assert.Throws<ArgumentOutOfRangeException>(() => SecsItemFormatInfo.FromOctalValue(78));
        Assert.Throws<ArgumentOutOfRangeException>(() => SecsItemFormatInfo.FromOctalValue(19));
    }

    [Fact]
    public void SessionContextKeepsDevicePrimaryKey()
    {
        var context = new SessionContext(
            sessionId: 101,
            connId: "conn-1",
            eqpNo: "EQP-01",
            e5Version: "5.1",
            direction: SecsDirection.Rx);

        Assert.Equal(101, context.SessionId);
        Assert.Equal("conn-1", context.ConnId);
        Assert.Equal("EQP-01", context.EqpNo);
        Assert.Equal("5.1", context.E5Version);
        Assert.Equal(SecsDirection.Rx, context.Direction);

        Assert.Throws<ArgumentException>(() => new SessionContext(1, "conn-1", " ", null, SecsDirection.Tx));
        Assert.Throws<ArgumentException>(() => new SessionContext(1, "", "EQP-01", null, SecsDirection.Tx));
    }

    [Fact]
    public void ContractsAssemblyDoesNotReferenceParser()
    {
        var references = Assembly.Load("OpenCim.Secs.Contracts").GetReferencedAssemblies();
        Assert.DoesNotContain(references, reference => reference.Name == "OpenCim.Secs.Parser");
    }
}

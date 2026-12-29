using System.Text.Json;

namespace OpenCim.Secs.Contracts.Tests;

/// <summary>JSON 契约（sml-class-model §6）：字段名、互斥约束、往返与边界。</summary>
public sealed class SecsJsonTests
{
    private static readonly string[] AllowedRootFields = ["ver", "hdr", "body", "ts", "conn", "dir", "src", "dst"];
    private static readonly string[] AllowedHeaderFields = ["s", "f", "w", "sid", "sysb"];
    private static readonly string[] AllowedItemFields = ["fmt", "val", "hex", "enc", "fmtOctal", "items", "n"];

    private static SecsMessage CreateNestedMessage()
    {
        var body = SecsItem.List(
            new SecsItem(SecsItemFormat.U4, 1001u),
            SecsItem.List(
                SecsItem.List(
                    new SecsItem(SecsItemFormat.U4, 1001u),
                    SecsItem.List(
                        new SecsItem(SecsItemFormat.A, "LP01"),
                        new SecsItem(SecsItemFormat.A, "FOUP123456")))),
            SecsItem.List());

        return new SecsMessage(new SecsHeader(6, 11, wBit: true, sessionId: 101, systemBytes: 42), body);
    }

    private static string[] Keys(JsonElement element) =>
        element.EnumerateObject()
            .Select(property => property.Name)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();

    private static void AssertRoundTrip(SecsMessage message)
    {
        var json = SecsJson.Serialize(message);
        var parsed = SecsJson.Deserialize(json);
        Assert.Equal(json, SecsJson.Serialize(parsed));
    }

    private static void AssertItemFieldsAreContractual(JsonElement item)
    {
        Assert.All(Keys(item), name => Assert.Contains(name, AllowedItemFields));
        var format = item.GetProperty("fmt").GetString();
        if (format == "L")
        {
            foreach (var child in item.GetProperty("items").EnumerateArray())
            {
                AssertItemFieldsAreContractual(child);
            }
        }
    }

    [Fact]
    public void SerializeUsesExactContractFieldNames()
    {
        var json = SecsJson.Serialize(CreateNestedMessage());
        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;

        Assert.Equal(new[] { "body", "hdr", "ver" }, Keys(root));
        Assert.Equal(1, root.GetProperty("ver").GetInt32());

        var header = root.GetProperty("hdr");
        Assert.Equal(new[] { "f", "s", "sid", "sysb", "w" }, Keys(header));
        Assert.Equal(6, header.GetProperty("s").GetInt32());
        Assert.Equal(11, header.GetProperty("f").GetInt32());
        Assert.True(header.GetProperty("w").GetBoolean());
        Assert.Equal(101, header.GetProperty("sid").GetInt32());
        Assert.Equal(42u, header.GetProperty("sysb").GetUInt32());

        var body = root.GetProperty("body");
        Assert.Equal(new[] { "fmt", "items", "n" }, Keys(body));
        Assert.Equal("L", body.GetProperty("fmt").GetString());
        Assert.Equal(3, body.GetProperty("n").GetInt32());
        Assert.Equal(3, body.GetProperty("items").GetArrayLength());

        var first = body.GetProperty("items")[0];
        Assert.Equal(new[] { "fmt", "val" }, Keys(first));
        Assert.Equal("U4", first.GetProperty("fmt").GetString());
        Assert.Equal(new[] { 1001u }, first.GetProperty("val").EnumerateArray().Select(value => value.GetUInt32()).ToArray());

        var emptyList = body.GetProperty("items")[2];
        Assert.Equal(new[] { "fmt", "items", "n" }, Keys(emptyList));
        Assert.Equal(0, emptyList.GetProperty("n").GetInt32());
        Assert.Empty(emptyList.GetProperty("items").EnumerateArray());

        AssertItemFieldsAreContractual(body);
    }

    [Fact]
    public void NestedMessageRoundTrips()
    {
        var message = CreateNestedMessage();
        var json = SecsJson.Serialize(message);
        var parsed = SecsJson.Deserialize(json);

        Assert.Equal(6, parsed.Header.Stream);
        Assert.Equal(11, parsed.Header.Function);
        Assert.True(parsed.Header.WBit);
        Assert.Equal(101, parsed.Header.SessionId);
        Assert.Equal(42u, parsed.Header.SystemBytes);

        Assert.NotNull(parsed.Body);
        Assert.Equal(SecsItemFormat.L, parsed.Body.Format);
        Assert.Equal(3, parsed.Body.Children.Count);
        Assert.Equal(1001u, parsed.Body.Children[0].Value);
        Assert.Equal("LP01", parsed.Body.Children[1].Children[0].Children[1].Children[0].Value);
        Assert.Empty(parsed.Body.Children[2].Children);

        AssertRoundTrip(message);
    }

    [Fact]
    public void HeaderOnlyMessageOmitsBody()
    {
        var message = new SecsMessage(new SecsHeader(1, 1, wBit: true));
        var json = SecsJson.Serialize(message);

        using var document = JsonDocument.Parse(json);
        Assert.False(document.RootElement.TryGetProperty("body", out _));

        var parsed = SecsJson.Deserialize(json);
        Assert.Null(parsed.Body);
        Assert.True(parsed.IsHeaderOnly);
        Assert.Equal(json, SecsJson.Serialize(parsed));
    }

    [Fact]
    public void EmptyListKeepsItemsAndCount()
    {
        var message = new SecsMessage(new SecsHeader(1, 2), SecsItem.List());
        var json = SecsJson.Serialize(message);

        using var document = JsonDocument.Parse(json);
        var body = document.RootElement.GetProperty("body");
        Assert.Equal("L", body.GetProperty("fmt").GetString());
        Assert.Equal(0, body.GetProperty("n").GetInt32());
        Assert.Equal(0, body.GetProperty("items").GetArrayLength());

        var parsed = SecsJson.Deserialize(json);
        Assert.NotNull(parsed.Body);
        Assert.Empty(parsed.Body.Children);
        AssertRoundTrip(message);
    }

    [Fact]
    public void UnknownFormatUsesQuestionMarkOctalAndHex()
    {
        var message = new SecsMessage(
            new SecsHeader(1, 2),
            SecsItem.Unknown(formatOctal: 12, bytes: new byte[] { 0x01, 0x02 }));
        var json = SecsJson.Serialize(message);

        using var document = JsonDocument.Parse(json);
        var body = document.RootElement.GetProperty("body");
        Assert.Equal(new[] { "fmt", "fmtOctal", "hex" }, Keys(body));
        Assert.Equal("?", body.GetProperty("fmt").GetString());
        Assert.Equal(12, body.GetProperty("fmtOctal").GetInt32());
        Assert.Equal("0102", body.GetProperty("hex").GetString());
        Assert.False(body.TryGetProperty("val", out _));

        var parsed = SecsJson.Deserialize(json);
        Assert.NotNull(parsed.Body);
        Assert.Equal(SecsItemFormat.Unknown, parsed.Body.Format);
        Assert.Equal((ushort)12, parsed.Body.FormatOctal);
        Assert.Equal(new byte[] { 0x01, 0x02 }, parsed.Body.Value);
        AssertRoundTrip(message);
    }

    [Fact]
    public void BinaryAlwaysUsesHex()
    {
        var message = new SecsMessage(
            new SecsHeader(1, 2),
            new SecsItem(SecsItemFormat.B, new byte[] { 0xDE, 0xAD, 0xBE, 0xEF }));
        var json = SecsJson.Serialize(message);

        using var document = JsonDocument.Parse(json);
        var body = document.RootElement.GetProperty("body");
        Assert.Equal(new[] { "fmt", "hex" }, Keys(body));
        Assert.Equal("deadbeef", body.GetProperty("hex").GetString());

        var parsed = SecsJson.Deserialize(json);
        Assert.NotNull(parsed.Body);
        Assert.Equal(new byte[] { 0xDE, 0xAD, 0xBE, 0xEF }, parsed.Body.Value);
        AssertRoundTrip(message);
    }

    [Fact]
    public void BooleanValuesAreAlwaysArrays()
    {
        var multi = new SecsMessage(
            new SecsHeader(1, 2),
            new SecsItem(SecsItemFormat.Boolean, new[] { true, false, true }));
        var single = new SecsMessage(
            new SecsHeader(1, 2),
            new SecsItem(SecsItemFormat.Boolean, true));

        using var multiDocument = JsonDocument.Parse(SecsJson.Serialize(multi));
        var multiValue = multiDocument.RootElement.GetProperty("body").GetProperty("val");
        Assert.Equal(JsonValueKind.Array, multiValue.ValueKind);
        Assert.Equal(new[] { true, false, true }, multiValue.EnumerateArray().Select(value => value.GetBoolean()).ToArray());

        using var singleDocument = JsonDocument.Parse(SecsJson.Serialize(single));
        var singleValue = singleDocument.RootElement.GetProperty("body").GetProperty("val");
        Assert.Equal(JsonValueKind.Array, singleValue.ValueKind);
        Assert.True(singleValue[0].GetBoolean());

        var parsedSingle = SecsJson.Deserialize(SecsJson.Serialize(single));
        Assert.NotNull(parsedSingle.Body);
        Assert.Equal(true, parsedSingle.Body.Value);
        AssertRoundTrip(multi);
        AssertRoundTrip(single);
    }

    [Fact]
    public void NumericValuesRoundTripForAllFormats()
    {
        var body = SecsItem.List(
            new SecsItem(SecsItemFormat.I1, (sbyte)-1),
            new SecsItem(SecsItemFormat.I2, new short[] { -2, 2 }),
            new SecsItem(SecsItemFormat.I4, new[] { -3, 3 }),
            new SecsItem(SecsItemFormat.I8, long.MinValue),
            new SecsItem(SecsItemFormat.U1, (byte)1),
            new SecsItem(SecsItemFormat.U2, new ushort[] { 2, 22 }),
            new SecsItem(SecsItemFormat.U4, 3u),
            new SecsItem(SecsItemFormat.U8, ulong.MaxValue),
            new SecsItem(SecsItemFormat.F4, 1.5f),
            new SecsItem(SecsItemFormat.F8, new[] { 2.5, -0.25 }));

        var message = new SecsMessage(new SecsHeader(6, 12), body);
        var json = SecsJson.Serialize(message);

        using var document = JsonDocument.Parse(json);
        foreach (var item in document.RootElement.GetProperty("body").GetProperty("items").EnumerateArray())
        {
            var value = item.GetProperty("val");
            Assert.Equal(JsonValueKind.Array, value.ValueKind);
            Assert.False(item.TryGetProperty("hex", out _));
        }

        var parsed = SecsJson.Deserialize(json);
        Assert.NotNull(parsed.Body);
        Assert.Equal(10, parsed.Body.Children.Count);
        Assert.Equal(long.MinValue, parsed.Body.Children[3].Value);
        Assert.Equal(ulong.MaxValue, parsed.Body.Children[7].Value);
        AssertRoundTrip(message);
    }

    [Fact]
    public void Ch2KeepsEncodingCode()
    {
        var message = new SecsMessage(
            new SecsHeader(1, 2),
            new SecsItem(SecsItemFormat.Ch2, "AB") { EncodingCode = 3 });
        var json = SecsJson.Serialize(message);

        using var document = JsonDocument.Parse(json);
        var body = document.RootElement.GetProperty("body");
        Assert.Equal(new[] { "enc", "fmt", "val" }, Keys(body));
        Assert.Equal(3, body.GetProperty("enc").GetInt32());
        Assert.Equal("AB", body.GetProperty("val").GetString());

        var parsed = SecsJson.Deserialize(json);
        Assert.NotNull(parsed.Body);
        Assert.Equal((ushort)3, parsed.Body.EncodingCode);
        AssertRoundTrip(message);
    }

    [Fact]
    public void StringBytesUseHexWhenNotText()
    {
        var message = new SecsMessage(
            new SecsHeader(1, 2),
            new SecsItem(SecsItemFormat.A, new byte[] { 0x00, 0xFF }));
        var json = SecsJson.Serialize(message);

        using var document = JsonDocument.Parse(json);
        var body = document.RootElement.GetProperty("body");
        Assert.Equal(new[] { "fmt", "hex" }, Keys(body));
        Assert.Equal("00ff", body.GetProperty("hex").GetString());

        var parsed = SecsJson.Deserialize(json);
        Assert.NotNull(parsed.Body);
        Assert.Equal(new byte[] { 0x00, 0xFF }, parsed.Body.Value);
        AssertRoundTrip(message);
    }

    [Fact]
    public void EnvelopeFieldsAreEmittedButNotRequired()
    {
        var message = new SecsMessage(new SecsHeader(1, 1));
        var json = SecsJson.Serialize(
            message,
            new SecsJsonEnvelope
            {
                Timestamp = "2026-10-30T10:00:00.000+08:00",
                ConnectionId = "conn-1",
                Direction = SecsDirection.Rx,
                Source = "cf",
                Destination = "worker-3",
            });

        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        Assert.Equal("2026-10-30T10:00:00.000+08:00", root.GetProperty("ts").GetString());
        Assert.Equal("conn-1", root.GetProperty("conn").GetString());
        Assert.Equal("rx", root.GetProperty("dir").GetString());
        Assert.Equal("cf", root.GetProperty("src").GetString());
        Assert.Equal("worker-3", root.GetProperty("dst").GetString());
        Assert.All(Keys(root), name => Assert.Contains(name, AllowedRootFields));

        var parsed = SecsJson.Deserialize(json);
        Assert.Equal(1, parsed.Header.Stream);
    }

    [Fact]
    public void UnknownFieldsAreIgnored()
    {
        const string json = """
            {
              "ver": 1,
              "future": { "x": 1 },
              "hdr": { "s": 1, "f": 1, "w": true, "sid": 0, "sysb": 0, "ptype": 9, "future": 1 },
              "body": { "fmt": "U4", "val": [7], "futureItemField": "ignored" }
            }
            """;

        var message = SecsJson.Deserialize(json);
        Assert.Equal(1, message.Header.Stream);
        Assert.Equal(0, message.Header.PType);
        Assert.NotNull(message.Body);
        Assert.Equal(7u, message.Body.Value);
    }

    [Fact]
    public void NullBodyIsTreatedAsHeaderOnly()
    {
        const string json = """{ "ver": 1, "hdr": { "s": 1, "f": 1, "w": true, "sid": 0, "sysb": 0 }, "body": null }""";
        var message = SecsJson.Deserialize(json);
        Assert.Null(message.Body);
        Assert.True(message.IsHeaderOnly);
    }

    [Fact]
    public void ValueAndHexAreMutuallyExclusive()
    {
        Assert.Throws<SecsJsonException>(() => SecsJson.Deserialize(
            """{ "ver": 1, "hdr": { "s": 1, "f": 2, "w": false }, "body": { "fmt": "A", "val": "x", "hex": "00" } }"""));

        Assert.Throws<SecsJsonException>(() => SecsJson.Deserialize(
            """{ "ver": 1, "hdr": { "s": 1, "f": 2, "w": false }, "body": { "fmt": "A" } }"""));
    }

    [Fact]
    public void ListRejectsScalarFields()
    {
        Assert.Throws<SecsJsonException>(() => SecsJson.Deserialize(
            """{ "ver": 1, "hdr": { "s": 1, "f": 2, "w": false }, "body": { "fmt": "L", "val": [1], "items": [], "n": 0 } }"""));

        Assert.Throws<SecsJsonException>(() => SecsJson.Deserialize(
            """{ "ver": 1, "hdr": { "s": 1, "f": 2, "w": false }, "body": { "fmt": "L", "hex": "00", "items": [], "n": 0 } }"""));
    }

    [Fact]
    public void ListCountMustMatchItems()
    {
        Assert.Throws<SecsJsonException>(() => SecsJson.Deserialize(
            """{ "ver": 1, "hdr": { "s": 1, "f": 2, "w": false }, "body": { "fmt": "L", "items": [{ "fmt": "U1", "val": [1] }], "n": 2 } }"""));
    }

    [Fact]
    public void ScalarRejectsListFields()
    {
        Assert.Throws<SecsJsonException>(() => SecsJson.Deserialize(
            """{ "ver": 1, "hdr": { "s": 1, "f": 2, "w": false }, "body": { "fmt": "U4", "val": [1], "items": [] } }"""));

        Assert.Throws<SecsJsonException>(() => SecsJson.Deserialize(
            """{ "ver": 1, "hdr": { "s": 1, "f": 2, "w": false }, "body": { "fmt": "U4", "val": [1], "n": 1 } }"""));
    }

    [Fact]
    public void NumericFormatsRejectHex()
    {
        Assert.Throws<SecsJsonException>(() => SecsJson.Deserialize(
            """{ "ver": 1, "hdr": { "s": 1, "f": 2, "w": false }, "body": { "fmt": "U4", "hex": "00000001" } }"""));
    }

    [Fact]
    public void MissingOrInvalidVersionIsRejected()
    {
        Assert.Throws<SecsJsonException>(() => SecsJson.Deserialize(
            """{ "hdr": { "s": 1, "f": 1, "w": true } }"""));

        Assert.Throws<SecsJsonException>(() => SecsJson.Deserialize(
            """{ "ver": 0, "hdr": { "s": 1, "f": 1, "w": true } }"""));
    }

    [Fact]
    public void UnknownFormatRequiresFmtOctalAndHex()
    {
        Assert.Throws<SecsJsonException>(() => SecsJson.Deserialize(
            """{ "ver": 1, "hdr": { "s": 1, "f": 2, "w": false }, "body": { "fmt": "?", "hex": "00" } }"""));

        Assert.Throws<SecsJsonException>(() => SecsJson.Deserialize(
            """{ "ver": 1, "hdr": { "s": 1, "f": 2, "w": false }, "body": { "fmt": "?", "fmtOctal": 54, "hex": "00" } }"""));

        Assert.Throws<SecsJsonException>(() => SecsJson.Deserialize(
            """{ "ver": 1, "hdr": { "s": 1, "f": 2, "w": false }, "body": { "fmt": "?", "fmtOctal": 12, "hex": "00", "val": 1 } }"""));
    }

    [Fact]
    public void HeaderStreamMustBeSevenBit()
    {
        Assert.Throws<SecsJsonException>(() => SecsJson.Deserialize(
            """{ "ver": 1, "hdr": { "s": 128, "f": 1, "w": true } }"""));
    }

    [Fact]
    public void ControlSelectResponseRoundTrips()
    {
        var message = HsmsControlMessage.SelectResponse(status: 0, sessionId: 101, systemBytes: 42);
        var json = SecsJson.Serialize(message);

        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        Assert.Equal(new[] { "ctl", "sid", "status", "sysb", "ver" }, Keys(root));
        Assert.Equal("select.rsp", root.GetProperty("ctl").GetString());
        Assert.Equal(101, root.GetProperty("sid").GetInt32());
        Assert.Equal(42u, root.GetProperty("sysb").GetUInt32());
        Assert.Equal(0, root.GetProperty("status").GetInt32());

        var parsed = SecsJson.DeserializeControl(json);
        Assert.Equal(HsmsControlKind.SelectResponse, parsed.Kind);
        Assert.Equal((byte)0, parsed.Status);
        Assert.Equal((ushort)101, parsed.SessionId);
        Assert.Equal(42u, parsed.SystemBytes);
        Assert.Null(parsed.RefHeader);
    }

    [Fact]
    public void ControlRejectRoundTripsWithRejectedHeader()
    {
        var message = HsmsControlMessage.RejectRequest(
            reason: 3,
            refHeader: new SecsHeader(1, 1, wBit: true, sessionId: 7, systemBytes: 8),
            sessionId: 101,
            systemBytes: 42);
        var json = SecsJson.Serialize(message);

        using var document = JsonDocument.Parse(json);
        var root = document.RootElement;
        Assert.Equal(new[] { "ctl", "ref", "sid", "status", "sysb", "ver" }, Keys(root));
        Assert.Equal("reject.req", root.GetProperty("ctl").GetString());
        var reference = root.GetProperty("ref");
        Assert.Equal(new[] { "f", "ptype", "s", "sid", "stype", "sysb", "w" }, Keys(reference));
        Assert.Equal(1, reference.GetProperty("s").GetInt32());
        Assert.Equal(1, reference.GetProperty("f").GetInt32());
        Assert.True(reference.GetProperty("w").GetBoolean());

        var parsed = SecsJson.DeserializeControl(json);
        Assert.Equal(HsmsControlKind.RejectRequest, parsed.Kind);
        Assert.Equal((byte)3, parsed.Status);
        Assert.NotNull(parsed.RefHeader);
        Assert.Equal(1, parsed.RefHeader.Stream);
        Assert.Equal(1, parsed.RefHeader.Function);
        Assert.True(parsed.RefHeader.WBit);
        Assert.Equal(7, parsed.RefHeader.SessionId);
        Assert.Equal(8u, parsed.RefHeader.SystemBytes);
    }

    [Fact]
    public void ControlRequestsHaveNoStatus()
    {
        var message = HsmsControlMessage.LinktestRequest(sessionId: 1, systemBytes: 2);
        var json = SecsJson.Serialize(message);

        using var document = JsonDocument.Parse(json);
        Assert.Equal(new[] { "ctl", "sid", "sysb", "ver" }, Keys(document.RootElement));
        Assert.Equal("linktest.req", document.RootElement.GetProperty("ctl").GetString());
    }

    [Fact]
    public void ControlUnknownFieldsAreIgnored()
    {
        const string json = """{ "ver": 1, "ctl": "separate.req", "sid": 1, "sysb": 2, "future": true, "ts": "2026-10-30T10:00:00+08:00" }""";
        var message = SecsJson.DeserializeControl(json);
        Assert.Equal(HsmsControlKind.SeparateRequest, message.Kind);
        Assert.Null(message.Status);
    }
}

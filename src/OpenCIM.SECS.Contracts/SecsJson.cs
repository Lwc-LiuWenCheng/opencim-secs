using System.Buffers;
using System.Text;
using System.Text.Json;

namespace OpenCim.Secs.Contracts;

/// <summary>
/// JSON 契约的可选信封字段（sml-class-model §6.3）：只用于日志/UI/队列，不属于消息语义。
/// </summary>
public sealed record SecsJsonEnvelope
{
    /// <summary>接收/发送时间（RFC 3339，含时区）；JSON 字段 <c>ts</c>。</summary>
    public string? Timestamp { get; init; }

    /// <summary>连接标识（会话时间线关联用）；JSON 字段 <c>conn</c>。</summary>
    public string? ConnectionId { get; init; }

    /// <summary>方向；JSON 字段 <c>dir</c>（<c>rx</c> / <c>tx</c>）。</summary>
    public SecsDirection? Direction { get; init; }

    /// <summary>逻辑来源（如 <c>cf</c>）；JSON 字段 <c>src</c>。</summary>
    public string? Source { get; init; }

    /// <summary>逻辑去向（如 <c>worker-3</c>）；JSON 字段 <c>dst</c>。</summary>
    public string? Destination { get; init; }
}

/// <summary>
/// SML 类模型的 JSON 契约序列化（sml-class-model §6）：数据消息与 HSMS 控制消息分开表达。
/// </summary>
/// <remarks>
/// <para>字段名逐字遵循 §6.3：消息级 <c>ver / hdr / body / ts / conn / dir / src / dst</c>；
/// 头 <c>s / f / w / sid / sysb</c>；item 级 <c>fmt / val / hex / enc / fmtOctal / items / n</c>。</para>
/// <para>契约不携带宽度、长度与原始字节字段；宽度由 <c>fmt</c> 派生（§6.4）。
/// 未知字段一律忽略（§6.7），<c>val</c> 与 <c>hex</c> 互斥。</para>
/// <para>字符集不在此层硬编码：字符串类值若是 <see cref="string"/> 就用 <c>val</c>，
/// 若是 <see cref="byte"/>[] 就用 <c>hex</c>（无损）；编码/解码时的字符集由解析器按 E5 版本决定。</para>
/// </remarks>
public static class SecsJson
{
    /// <summary>当前契约版本（<c>ver</c>）。</summary>
    public const int CurrentVersion = 1;

    private static readonly JsonWriterOptions WriterOptions = new()
    {
        Indented = false,
        SkipValidation = false,
    };

    /// <summary>序列化数据消息为 JSON 文本。</summary>
    /// <param name="message">消息。</param>
    /// <param name="envelope">可选信封字段（ts/conn/dir/src/dst）。</param>
    public static string Serialize(SecsMessage message, SecsJsonEnvelope? envelope = null) =>
        Encoding.UTF8.GetString(SerializeToUtf8Bytes(message, envelope));

    /// <summary>序列化数据消息为 UTF-8 JSON 字节。</summary>
    /// <exception cref="ArgumentNullException"><paramref name="message"/> 为 null。</exception>
    public static byte[] SerializeToUtf8Bytes(SecsMessage message, SecsJsonEnvelope? envelope = null)
    {
        ArgumentNullException.ThrowIfNull(message);
        var buffer = new ArrayBufferWriter<byte>(256);
        using var writer = new Utf8JsonWriter(buffer, WriterOptions);
        writer.WriteStartObject();
        writer.WriteNumber("ver", CurrentVersion);
        writer.WritePropertyName("hdr");
        WriteHeader(writer, message.Header, includePTypeSType: false);
        if (message.Body is not null)
        {
            writer.WritePropertyName("body");
            WriteItem(writer, message.Body);
        }

        WriteEnvelope(writer, envelope, includeConnectionFields: true);
        writer.WriteEndObject();
        writer.Flush();
        return buffer.WrittenSpan.ToArray();
    }

    /// <summary>反序列化 JSON 文本为数据消息；未知字段忽略。</summary>
    /// <exception cref="SecsJsonException">JSON 结构或字段值不符合契约。</exception>
    public static SecsMessage Deserialize(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        return ParseDocument(json, static root => ParseMessage(root));
    }

    /// <summary>反序列化 UTF-8 JSON 为数据消息；未知字段忽略。</summary>
    /// <exception cref="SecsJsonException">JSON 结构或字段值不符合契约。</exception>
    public static SecsMessage Deserialize(ReadOnlyMemory<byte> utf8Json)
    {
        try
        {
            using var document = JsonDocument.Parse(utf8Json);
            return ParseMessage(document.RootElement);
        }
        catch (SecsJsonException)
        {
            throw;
        }
        catch (JsonException ex)
        {
            throw new SecsJsonException($"JSON 语法错误：{ex.Message}", ex);
        }
    }

    /// <summary>序列化 HSMS 控制消息为 JSON 文本（§7.3）。</summary>
    /// <param name="message">控制消息。</param>
    /// <param name="envelope">可选信封字段；控制消息契约只使用 <c>ts</c>。</param>
    public static string Serialize(HsmsControlMessage message, SecsJsonEnvelope? envelope = null) =>
        Encoding.UTF8.GetString(SerializeControlToUtf8Bytes(message, envelope));

    /// <summary>序列化 HSMS 控制消息为 UTF-8 JSON 字节（§7.3）。</summary>
    /// <exception cref="ArgumentNullException"><paramref name="message"/> 为 null。</exception>
    public static byte[] SerializeControlToUtf8Bytes(HsmsControlMessage message, SecsJsonEnvelope? envelope = null)
    {
        ArgumentNullException.ThrowIfNull(message);
        var buffer = new ArrayBufferWriter<byte>(128);
        using var writer = new Utf8JsonWriter(buffer, WriterOptions);
        writer.WriteStartObject();
        writer.WriteNumber("ver", CurrentVersion);
        writer.WriteString("ctl", HsmsControlKindInfo.ToCtlString(message.Kind));
        writer.WriteNumber("sid", message.SessionId);
        writer.WriteNumber("sysb", message.SystemBytes);
        if (message.Status is { } status)
        {
            writer.WriteNumber("status", status);
        }

        if (message.RefHeader is { } refHeader)
        {
            writer.WritePropertyName("ref");
            WriteHeader(writer, refHeader, includePTypeSType: true);
        }

        if (!string.IsNullOrEmpty(envelope?.Timestamp))
        {
            writer.WriteString("ts", envelope.Timestamp);
        }

        writer.WriteEndObject();
        writer.Flush();
        return buffer.WrittenSpan.ToArray();
    }

    /// <summary>反序列化 JSON 文本为 HSMS 控制消息；未知字段忽略。</summary>
    /// <exception cref="SecsJsonException">JSON 结构或字段值不符合 §7.3。</exception>
    public static HsmsControlMessage DeserializeControl(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        return ParseDocument(json, static root => ParseControlMessage(root));
    }

    /// <summary>反序列化 UTF-8 JSON 为 HSMS 控制消息；未知字段忽略。</summary>
    /// <exception cref="SecsJsonException">JSON 结构或字段值不符合 §7.3。</exception>
    public static HsmsControlMessage DeserializeControl(ReadOnlyMemory<byte> utf8Json)
    {
        try
        {
            using var document = JsonDocument.Parse(utf8Json);
            return ParseControlMessage(document.RootElement);
        }
        catch (SecsJsonException)
        {
            throw;
        }
        catch (JsonException ex)
        {
            throw new SecsJsonException($"JSON 语法错误：{ex.Message}", ex);
        }
    }

    private static T ParseDocument<T>(string json, Func<JsonElement, T> parse)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            return parse(document.RootElement);
        }
        catch (SecsJsonException)
        {
            throw;
        }
        catch (JsonException ex)
        {
            throw new SecsJsonException($"JSON 语法错误：{ex.Message}", ex);
        }
    }

    private static void WriteHeader(Utf8JsonWriter writer, SecsHeader header, bool includePTypeSType)
    {
        writer.WriteStartObject();
        writer.WriteNumber("s", header.Stream);
        writer.WriteNumber("f", header.Function);
        writer.WriteBoolean("w", header.WBit);
        writer.WriteNumber("sid", header.SessionId);
        writer.WriteNumber("sysb", header.SystemBytes);
        if (includePTypeSType)
        {
            writer.WriteNumber("ptype", header.PType);
            writer.WriteNumber("stype", header.SType);
        }

        writer.WriteEndObject();
    }

    private static void WriteEnvelope(Utf8JsonWriter writer, SecsJsonEnvelope? envelope, bool includeConnectionFields)
    {
        if (envelope is null)
        {
            return;
        }

        if (!string.IsNullOrEmpty(envelope.Timestamp))
        {
            writer.WriteString("ts", envelope.Timestamp);
        }

        if (!includeConnectionFields)
        {
            return;
        }

        if (!string.IsNullOrEmpty(envelope.ConnectionId))
        {
            writer.WriteString("conn", envelope.ConnectionId);
        }

        if (envelope.Direction is { } direction)
        {
            writer.WriteString("dir", direction == SecsDirection.Rx ? "rx" : "tx");
        }

        if (!string.IsNullOrEmpty(envelope.Source))
        {
            writer.WriteString("src", envelope.Source);
        }

        if (!string.IsNullOrEmpty(envelope.Destination))
        {
            writer.WriteString("dst", envelope.Destination);
        }
    }

    private static void WriteItem(Utf8JsonWriter writer, SecsItem item)
    {
        writer.WriteStartObject();
        writer.WriteString("fmt", SecsItemFormatInfo.ToJsonName(item.Format));

        switch (item.Format)
        {
            case SecsItemFormat.L:
                writer.WriteStartArray("items");
                foreach (var child in item.Children)
                {
                    WriteItem(writer, child);
                }

                writer.WriteEndArray();
                writer.WriteNumber("n", item.Children.Count);
                break;

            case SecsItemFormat.Unknown:
                writer.WriteNumber("fmtOctal", item.FormatOctal);
                writer.WriteString("hex", ToHex(item.Value));
                break;

            case SecsItemFormat.B:
                writer.WriteString("hex", ToHex(item.Value));
                break;

            case SecsItemFormat.Boolean:
                WriteBooleanValue(writer, item.Value);
                break;

            case SecsItemFormat.A:
            case SecsItemFormat.J:
                WriteStringOrHex(writer, item.Value);
                break;

            case SecsItemFormat.Ch2:
                WriteStringOrHex(writer, item.Value);
                if (item.EncodingCode is { } encodingCode)
                {
                    writer.WriteNumber("enc", encodingCode);
                }

                break;

            default:
                WriteNumericValue(writer, item);
                break;
        }

        writer.WriteEndObject();
    }

    private static string ToHex(object? value) => value switch
    {
        byte[] bytes => Convert.ToHexStringLower(bytes),
        null => throw new SecsJsonException("字节值不能为 null。"),
        _ => throw new SecsJsonException($"值类型 {value.GetType().Name} 不能用 hex 表达。"),
    };

    private static void WriteStringOrHex(Utf8JsonWriter writer, object? value)
    {
        switch (value)
        {
            case string text:
                writer.WriteString("val", text);
                break;
            case byte[] bytes:
                writer.WriteString("hex", ToHex(bytes));
                break;
            default:
                throw new SecsJsonException($"值类型 {value?.GetType().Name ?? "null"} 不能用于字符串类格式。");
        }
    }

    private static void WriteBooleanValue(Utf8JsonWriter writer, object? value)
    {
        writer.WriteStartArray("val");
        switch (value)
        {
            case bool flag:
                writer.WriteBooleanValue(flag);
                break;
            case bool[] flags:
                foreach (var flag in flags)
                {
                    writer.WriteBooleanValue(flag);
                }

                break;
            default:
                throw new SecsJsonException($"BOOLEAN 值必须是 bool 或 bool[]，实际 {value?.GetType().Name ?? "null"}。");
        }

        writer.WriteEndArray();
    }

    private static void WriteNumericValue(Utf8JsonWriter writer, SecsItem item)
    {
        writer.WriteStartArray("val");
        switch (item.Value)
        {
            case sbyte value:
                writer.WriteNumberValue(value);
                break;
            case sbyte[] values:
                foreach (var value in values)
                {
                    writer.WriteNumberValue(value);
                }

                break;
            case short value:
                writer.WriteNumberValue(value);
                break;
            case short[] values:
                foreach (var value in values)
                {
                    writer.WriteNumberValue(value);
                }

                break;
            case int value:
                writer.WriteNumberValue(value);
                break;
            case int[] values:
                foreach (var value in values)
                {
                    writer.WriteNumberValue(value);
                }

                break;
            case long value:
                writer.WriteNumberValue(value);
                break;
            case long[] values:
                foreach (var value in values)
                {
                    writer.WriteNumberValue(value);
                }

                break;
            case byte value:
                writer.WriteNumberValue(value);
                break;
            case byte[] values:
                foreach (var value in values)
                {
                    writer.WriteNumberValue(value);
                }

                break;
            case ushort value:
                writer.WriteNumberValue(value);
                break;
            case ushort[] values:
                foreach (var value in values)
                {
                    writer.WriteNumberValue(value);
                }

                break;
            case uint value:
                writer.WriteNumberValue(value);
                break;
            case uint[] values:
                foreach (var value in values)
                {
                    writer.WriteNumberValue(value);
                }

                break;
            case ulong value:
                writer.WriteNumberValue(value);
                break;
            case ulong[] values:
                foreach (var value in values)
                {
                    writer.WriteNumberValue(value);
                }

                break;
            case float value:
                writer.WriteNumberValue(value);
                break;
            case float[] values:
                foreach (var value in values)
                {
                    writer.WriteNumberValue(value);
                }

                break;
            case double value:
                writer.WriteNumberValue(value);
                break;
            case double[] values:
                foreach (var value in values)
                {
                    writer.WriteNumberValue(value);
                }

                break;
            default:
                throw new SecsJsonException(
                    $"格式 {SecsItemFormatInfo.ToJsonName(item.Format)} 的值类型 {item.Value?.GetType().Name ?? "null"} 不是数值类型。");
        }

        writer.WriteEndArray();
    }

    private static SecsMessage ParseMessage(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw Error("$", "消息必须是 JSON 对象。");
        }

        var version = RequireInt32(root, "ver", "$");
        if (version < 1)
        {
            throw Error("$.ver", $"契约版本必须 ≥ 1，实际 {version}。");
        }

        var headerElement = RequireProperty(root, "hdr", "$");
        var header = ParseHeader(headerElement, "$.hdr", requireStreamFunction: true, includePTypeSType: false);

        SecsItem? body = null;
        if (root.TryGetProperty("body", out var bodyElement) && bodyElement.ValueKind != JsonValueKind.Null)
        {
            body = ParseItem(bodyElement, "$.body");
        }

        return new SecsMessage(header, body);
    }

    private static HsmsControlMessage ParseControlMessage(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw Error("$", "控制消息必须是 JSON 对象。");
        }

        var version = RequireInt32(root, "ver", "$");
        if (version < 1)
        {
            throw Error("$.ver", $"契约版本必须 ≥ 1，实际 {version}。");
        }

        var ctlElement = RequireProperty(root, "ctl", "$");
        if (ctlElement.ValueKind != JsonValueKind.String)
        {
            throw Error("$.ctl", "ctl 必须是字符串。");
        }

        var ctl = ctlElement.GetString()!;
        if (!HsmsControlKindInfo.TryParseCtl(ctl, out var kind))
        {
            throw Error("$.ctl", $"未知控制消息类别：{ctl}。");
        }

        var sessionId = OptionalUInt16(root, "sid", "$") ?? 0;
        var systemBytes = OptionalUInt32(root, "sysb", "$") ?? 0;

        byte? status = null;
        if (root.TryGetProperty("status", out var statusElement))
        {
            status = ReadByte(statusElement, "$.status");
        }

        SecsHeader? refHeader = null;
        if (root.TryGetProperty("ref", out var refElement))
        {
            refHeader = ParseHeader(refElement, "$.ref", requireStreamFunction: false, includePTypeSType: true);
        }

        try
        {
            return new HsmsControlMessage(kind, sessionId, systemBytes, status, refHeader);
        }
        catch (SecsValidationException ex)
        {
            throw new SecsJsonException($"$.ctl: {ex.Message}", ex);
        }
    }

    private static SecsHeader ParseHeader(
        JsonElement element,
        string path,
        bool requireStreamFunction,
        bool includePTypeSType)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            throw Error(path, "hdr 必须是对象。");
        }

        byte stream;
        byte function;
        if (requireStreamFunction)
        {
            stream = ReadByte(RequireProperty(element, "s", path), $"{path}.s", max: 127);
            function = ReadByte(RequireProperty(element, "f", path), $"{path}.f", max: 255);
        }
        else
        {
            stream = OptionalByte(element, "s", path, max: 127) ?? 0;
            function = OptionalByte(element, "f", path, max: 255) ?? 0;
        }

        var wBit = OptionalBoolean(element, "w", path) ?? false;
        var sessionId = OptionalUInt16(element, "sid", path) ?? 0;
        var systemBytes = OptionalUInt32(element, "sysb", path) ?? 0;

        byte pType = 0;
        byte sType = 0;
        if (includePTypeSType)
        {
            pType = OptionalByte(element, "ptype", path, max: 255) ?? 0;
            sType = OptionalByte(element, "stype", path, max: 255) ?? 0;
        }

        return new SecsHeader(stream, function, wBit, sessionId, systemBytes, pType, sType);
    }

    private static SecsItem ParseItem(JsonElement element, string path)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            throw Error(path, "item 必须是对象。");
        }

        var formatElement = RequireProperty(element, "fmt", path);
        if (formatElement.ValueKind != JsonValueKind.String)
        {
            throw Error($"{path}.fmt", "fmt 必须是字符串。");
        }

        var formatName = formatElement.GetString()!;
        if (formatName == "?")
        {
            return ParseUnknownItem(element, path);
        }

        if (!SecsItemFormatInfo.TryParseJsonName(formatName, out var format))
        {
            throw Error($"{path}.fmt", $"未知格式：{formatName}。");
        }

        return format == SecsItemFormat.L
            ? ParseListItem(element, path)
            : ParseScalarItem(element, format, path);
    }

    private static SecsItem ParseListItem(JsonElement element, string path)
    {
        RejectField(element, "val", path, "L 禁用 val。");
        RejectField(element, "hex", path, "L 禁用 hex。");
        RejectField(element, "enc", path, "L 禁用 enc。");

        var itemsElement = RequireProperty(element, "items", path);
        if (itemsElement.ValueKind != JsonValueKind.Array)
        {
            throw Error($"{path}.items", "items 必须是数组。");
        }

        var count = RequireInt32(element, "n", path);
        if (count < 0)
        {
            throw Error($"{path}.n", $"n 不能为负数，实际 {count}。");
        }

        var children = new List<SecsItem>(count);
        var index = 0;
        foreach (var childElement in itemsElement.EnumerateArray())
        {
            children.Add(ParseItem(childElement, $"{path}.items[{index}]"));
            index++;
        }

        if (index != count)
        {
            throw Error($"{path}.n", $"n={count} 与 items 实际元素个数 {index} 不一致。");
        }

        return SecsItem.List(children.ToArray());
    }

    private static SecsItem ParseUnknownItem(JsonElement element, string path)
    {
        RejectField(element, "val", path, "未识别格式禁用 val。");
        RejectField(element, "items", path, "未识别格式禁用 items。");
        RejectField(element, "n", path, "未识别格式禁用 n。");
        RejectField(element, "enc", path, "未识别格式禁用 enc。");

        var octal = RequireInt32(element, "fmtOctal", path);
        if (octal < 0 || octal > 77)
        {
            throw Error($"{path}.fmtOctal", $"fmtOctal 必须是合法八进制显示值（0–77），实际 {octal}。");
        }

        ushort rawFormatCode;
        try
        {
            rawFormatCode = SecsItemFormatInfo.FromOctalValue((ushort)octal);
        }
        catch (ArgumentOutOfRangeException ex)
        {
            throw new SecsJsonException($"{path}.fmtOctal: {ex.Message}", ex);
        }

        if (SecsItemFormatInfo.IsKnown((SecsItemFormat)rawFormatCode))
        {
            throw Error($"{path}.fmtOctal", $"格式码 {octal} 是已知格式，不能用 fmt=\"?\"。");
        }

        var bytes = ReadHex(RequireProperty(element, "hex", path), $"{path}.hex");
        return SecsItem.Unknown((ushort)octal, bytes);
    }

    private static SecsItem ParseScalarItem(JsonElement element, SecsItemFormat format, string path)
    {
        RejectField(element, "items", path, "标量禁用 items。");
        RejectField(element, "n", path, "标量禁用 n。");
        if (format != SecsItemFormat.Ch2)
        {
            RejectField(element, "enc", path, "enc 仅 CH2 可用。");
        }

        var hasValue = element.TryGetProperty("val", out var valueElement);
        var hasHex = element.TryGetProperty("hex", out var hexElement);
        if (hasValue == hasHex)
        {
            throw Error(path, "标量必须且只能有 val 或 hex 之一。");
        }

        switch (format)
        {
            case SecsItemFormat.B:
                if (!hasHex)
                {
                    throw Error($"{path}.val", "B 必须用 hex 表达。");
                }

                return new SecsItem(SecsItemFormat.B, ReadHex(hexElement, $"{path}.hex"));

            case SecsItemFormat.Boolean:
                return ParseBooleanItem(element, path);

            case SecsItemFormat.A:
            case SecsItemFormat.J:
                return hasValue
                    ? new SecsItem(format, ReadString(valueElement, $"{path}.val"))
                    : new SecsItem(format, ReadHex(hexElement, $"{path}.hex"));

            case SecsItemFormat.Ch2:
            {
                var item = hasValue
                    ? new SecsItem(format, ReadString(valueElement, $"{path}.val"))
                    : new SecsItem(format, ReadHex(hexElement, $"{path}.hex"));
                if (element.TryGetProperty("enc", out var encodingElement))
                {
                    item.EncodingCode = ReadUInt16(encodingElement, $"{path}.enc");
                }

                return item;
            }

            default:
                if (!hasValue)
                {
                    throw Error($"{path}.hex", $"数值格式 {SecsItemFormatInfo.ToJsonName(format)} 必须用 val 表达。");
                }

                return ParseNumericItem(format, valueElement, $"{path}.val");
        }
    }

    private static SecsItem ParseBooleanItem(JsonElement element, string path)
    {
        if (element.TryGetProperty("hex", out var hexElement))
        {
            var bytes = ReadHex(hexElement, $"{path}.hex");
            var flags = new bool[bytes.Length];
            for (var i = 0; i < bytes.Length; i++)
            {
                flags[i] = bytes[i] switch
                {
                    0 => false,
                    1 => true,
                    _ => throw Error(
                        $"{path}.hex",
                        $"BOOLEAN 的 hex 只能含 0/1 字节；原始字节 {bytes[i]} 无法用 bool 模型无损表达。"),
                };
            }

            return flags.Length == 1
                ? new SecsItem(SecsItemFormat.Boolean, flags[0])
                : new SecsItem(SecsItemFormat.Boolean, flags);
        }

        if (!element.TryGetProperty("val", out var valueElement))
        {
            throw Error(path, "BOOLEAN 缺少 val 或 hex。");
        }

        var values = ReadValueElements(valueElement, $"{path}.val");
        var booleans = new bool[values.Count];
        for (var i = 0; i < values.Count; i++)
        {
            booleans[i] = ReadBoolean(values[i], $"{path}.val[{i}]");
        }

        return booleans.Length == 1
            ? new SecsItem(SecsItemFormat.Boolean, booleans[0])
            : new SecsItem(SecsItemFormat.Boolean, booleans);
    }

    private static SecsItem ParseNumericItem(SecsItemFormat format, JsonElement valueElement, string path) => format switch
    {
        SecsItemFormat.I1 => BuildNumericItem<sbyte>(format, valueElement, path, static (e, p) => (sbyte)ReadInteger(e, p, sbyte.MinValue, sbyte.MaxValue)),
        SecsItemFormat.I2 => BuildNumericItem<short>(format, valueElement, path, static (e, p) => (short)ReadInteger(e, p, short.MinValue, short.MaxValue)),
        SecsItemFormat.I4 => BuildNumericItem<int>(format, valueElement, path, static (e, p) => (int)ReadInteger(e, p, int.MinValue, int.MaxValue)),
        SecsItemFormat.I8 => BuildNumericItem<long>(format, valueElement, path, static (e, p) => ReadInteger(e, p, long.MinValue, long.MaxValue)),
        SecsItemFormat.U1 => BuildNumericItem<byte>(format, valueElement, path, static (e, p) => (byte)ReadUnsigned(e, p, byte.MaxValue)),
        SecsItemFormat.U2 => BuildNumericItem<ushort>(format, valueElement, path, static (e, p) => (ushort)ReadUnsigned(e, p, ushort.MaxValue)),
        SecsItemFormat.U4 => BuildNumericItem<uint>(format, valueElement, path, static (e, p) => (uint)ReadUnsigned(e, p, uint.MaxValue)),
        SecsItemFormat.U8 => BuildNumericItem<ulong>(format, valueElement, path, static (e, p) => ReadUnsigned(e, p, ulong.MaxValue)),
        SecsItemFormat.F4 => BuildNumericItem<float>(format, valueElement, path, ReadSingle),
        SecsItemFormat.F8 => BuildNumericItem<double>(format, valueElement, path, ReadDouble),
        _ => throw Error(path, $"格式 {format} 不是数值格式。"),
    };

    private static SecsItem BuildNumericItem<T>(
        SecsItemFormat format,
        JsonElement valueElement,
        string path,
        Func<JsonElement, string, T> read)
        where T : struct
    {
        var elements = ReadValueElements(valueElement, path);
        if (elements.Count == 1)
        {
            return new SecsItem(format, read(elements[0], path));
        }

        var values = new T[elements.Count];
        for (var i = 0; i < elements.Count; i++)
        {
            values[i] = read(elements[i], $"{path}[{i}]");
        }

        return new SecsItem(format, values);
    }

    private static List<JsonElement> ReadValueElements(JsonElement element, string path)
    {
        if (element.ValueKind == JsonValueKind.Number)
        {
            return new List<JsonElement> { element };
        }

        if (element.ValueKind != JsonValueKind.Array)
        {
            throw Error(path, "val 必须是数组或单个值。");
        }

        var values = new List<JsonElement>();
        foreach (var child in element.EnumerateArray())
        {
            values.Add(child);
        }

        return values;
    }

    private static long ReadInteger(JsonElement element, string path, long min, long max)
    {
        if (element.ValueKind != JsonValueKind.Number || !element.TryGetInt64(out var value))
        {
            throw Error(path, "必须是 64 位有符号整数。");
        }

        if (value < min || value > max)
        {
            throw Error(path, $"值 {value} 超出范围 [{min}, {max}]。");
        }

        return value;
    }

    private static ulong ReadUnsigned(JsonElement element, string path, ulong max)
    {
        if (element.ValueKind != JsonValueKind.Number || !element.TryGetUInt64(out var value))
        {
            throw Error(path, "必须是 64 位无符号整数。");
        }

        if (value > max)
        {
            throw Error(path, $"值 {value} 超出上限 {max}。");
        }

        return value;
    }

    private static float ReadSingle(JsonElement element, string path)
    {
        var value = ReadDouble(element, path);
        if (value > float.MaxValue || value < float.MinValue)
        {
            throw Error(path, $"值 {value} 超出 F4 范围。");
        }

        return (float)value;
    }

    private static double ReadDouble(JsonElement element, string path)
    {
        if (element.ValueKind != JsonValueKind.Number || !element.TryGetDouble(out var value))
        {
            throw Error(path, "必须是浮点数。");
        }

        return value;
    }

    private static bool ReadBoolean(JsonElement element, string path) => element.ValueKind switch
    {
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        _ => throw Error(path, "必须是布尔值。"),
    };

    private static string ReadString(JsonElement element, string path) => element.ValueKind == JsonValueKind.String
        ? element.GetString()!
        : throw Error(path, "必须是字符串。");

    private static byte[] ReadHex(JsonElement element, string path)
    {
        var text = ReadString(element, path);
        try
        {
            return Convert.FromHexString(text);
        }
        catch (FormatException ex)
        {
            throw new SecsJsonException($"{path}: 不是合法的十六进制字符串（{ex.Message}）。", ex);
        }
    }

    private static byte ReadByte(JsonElement element, string path, byte max = byte.MaxValue)
    {
        if (element.ValueKind != JsonValueKind.Number || !element.TryGetInt32(out var value))
        {
            throw Error(path, "必须是整数。");
        }

        if (value < 0 || value > max)
        {
            throw Error(path, $"值 {value} 超出范围 [0, {max}]。");
        }

        return (byte)value;
    }

    private static ushort ReadUInt16(JsonElement element, string path)
    {
        if (element.ValueKind != JsonValueKind.Number || !element.TryGetInt32(out var value))
        {
            throw Error(path, "必须是整数。");
        }

        if (value < 0 || value > ushort.MaxValue)
        {
            throw Error(path, $"值 {value} 超出范围 [0, {ushort.MaxValue}]。");
        }

        return (ushort)value;
    }

    private static JsonElement RequireProperty(JsonElement element, string name, string path)
    {
        if (!element.TryGetProperty(name, out var property))
        {
            throw Error($"{path}.{name}", "缺少必填字段。");
        }

        return property;
    }

    private static int RequireInt32(JsonElement element, string name, string path)
    {
        var property = RequireProperty(element, name, path);
        if (property.ValueKind != JsonValueKind.Number || !property.TryGetInt32(out var value))
        {
            throw Error($"{path}.{name}", "必须是 32 位整数。");
        }

        return value;
    }

    private static byte? OptionalByte(JsonElement element, string name, string path, byte max)
        => element.TryGetProperty(name, out var property) ? ReadByte(property, $"{path}.{name}", max) : null;

    private static ushort? OptionalUInt16(JsonElement element, string name, string path)
        => element.TryGetProperty(name, out var property) ? ReadUInt16(property, $"{path}.{name}") : null;

    private static uint? OptionalUInt32(JsonElement element, string name, string path)
    {
        if (!element.TryGetProperty(name, out var property))
        {
            return null;
        }

        if (property.ValueKind != JsonValueKind.Number || !property.TryGetUInt32(out var value))
        {
            throw Error($"{path}.{name}", "必须是 32 位无符号整数。");
        }

        return value;
    }

    private static bool? OptionalBoolean(JsonElement element, string name, string path)
        => element.TryGetProperty(name, out var property) ? ReadBoolean(property, $"{path}.{name}") : null;

    private static void RejectField(JsonElement element, string name, string path, string message)
    {
        if (element.TryGetProperty(name, out _))
        {
            throw Error($"{path}.{name}", message);
        }
    }

    private static SecsJsonException Error(string path, string message) =>
        new($"{path}: {message}");
}

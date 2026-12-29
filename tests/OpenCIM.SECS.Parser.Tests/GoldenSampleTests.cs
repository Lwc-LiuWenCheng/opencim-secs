using System.Text;
using OpenCim.Secs.Contracts;

namespace OpenCim.Secs.Parser.Tests;

/// <summary>黄金样例：tests/OpenCim.Secs.Parser.Tests/samples/ 下的 SML + 期望 body 十六进制成对校验。</summary>
public sealed class GoldenSampleTests
{
    [Theory]
    [InlineData("s6f11-nested")]
    [InlineData("s1f14-link")]
    [InlineData("s2f33-reports")]
    [InlineData("s2f41-command")]
    [InlineData("ch2-empty")]
    [InlineData("unknown-format")]
    [InlineData("mixed-formats")]
    public void SampleSmlHexRoundTrips(string name)
    {
        var directory = Path.Combine(AppContext.BaseDirectory, "samples");
        var sml = File.ReadAllText(Path.Combine(directory, name + ".sml")).Trim();
        var expectedBytes = ParseHex(File.ReadAllText(Path.Combine(directory, name + ".hex")));

        var message = SmlParser.Parse(sml);
        Assert.NotNull(message.Body);
        var body = message.Body!;

        var encoded = E5ItemCodec.Encode(body);
        Assert.Equal(expectedBytes, encoded);

        var decoded = E5ItemCodec.Decode(expectedBytes);
        Assert.Equal(expectedBytes, E5ItemCodec.Encode(decoded));

        var rerendered = SmlRenderer.Canonical(new SecsMessage(message.Header, decoded));
        Assert.Equal(sml, rerendered);
    }

    private static byte[] ParseHex(string text)
    {
        var compact = string.Concat(text.Where(character => !char.IsWhiteSpace(character)));
        return Convert.FromHexString(compact);
    }
}

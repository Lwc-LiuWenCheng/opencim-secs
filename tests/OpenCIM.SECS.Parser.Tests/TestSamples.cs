using OpenCim.Secs.Contracts;

namespace OpenCim.Secs.Parser.Tests;

internal static class TestSamples
{
    public static string Directory => Path.Combine(AppContext.BaseDirectory, "samples");

    public static string ReadSml(string name) =>
        File.ReadAllText(Path.Combine(Directory, name + ".sml"))
            .ReplaceLineEndings("\n")
            .Trim();

    public static byte[] ReadHex(string name)
    {
        var text = File.ReadAllText(Path.Combine(Directory, name + ".hex"));
        return Convert.FromHexString(string.Concat(text.Where(character => !char.IsWhiteSpace(character))));
    }
}

using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace LocalBackup.Tests;

/// <summary>Reads the sources, so a new text without translations fails the build instead of showing up in German.</summary>
public sealed partial class TranslationTests
{
    private static string Src([CallerFilePath] string me = "") => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(me)!, @"..\..\src"));

    public static HashSet<string> Keys()
    {
        var keys = new HashSet<string> { "Bytes", "KB", "MB", "GB" };
        foreach (var f in Directory.EnumerateFiles(Src(), "*", SearchOption.AllDirectories).Where(f => !f.Contains(@"\obj\") && !f.Contains(@"\bin\") && !f.EndsWith("L.cs")))
        {
            if (Path.GetExtension(f) is ".xaml") foreach (Match m in Xaml().Matches(File.ReadAllText(f))) keys.Add(m.Groups[1].Value);
            if (Path.GetExtension(f) is not ".cs") continue;
            var code = File.ReadAllText(f);
            foreach (Match m in Plain().Matches(code)) keys.Add(Regex.Unescape(m.Groups[1].Value));
            foreach (Match m in Format().Matches(code)) keys.Add(ToFormat(code, m.Index + m.Length));
        }
        return keys;
    }

    /// <summary>Turns the inside of $"..." into the format string the compiler makes of it.</summary>
    private static string ToFormat(string code, int i)
    {
        var s = new StringBuilder();
        for (var n = 0; code[i] != '"'; i++)
        {
            if (code[i] != '{') { s.Append(code[i]); continue; }
            var (depth, start, colon, inString) = (0, i, -1, false);
            for (i++; depth > 0 || inString || code[i] != '}'; i++)
            {
                if (code[i] == '"') inString = !inString;
                if (inString) continue;
                if (code[i] is '(' or '[' or '{') depth++;
                if (code[i] is ')' or ']' or '}') depth--;
                if (code[i] == ':' && depth == 0) colon = i;
            }
            s.Append('{').Append(n++).Append(colon < 0 ? "" : code[colon..i]).Append('}');
        }
        return s.ToString();
    }

    [Theory]
    [InlineData("en")] [InlineData("es")] [InlineData("fr")] [InlineData("it")] [InlineData("pt-BR")]
    public void Every_text_is_translated(string language)
    {
        var texts = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(Path.Combine(Src(), "LocalBackup.App", "Languages", language + ".json")))!;
        var keys = Keys();
        Assert.True(keys.All(texts.ContainsKey), "Missing:\n" + string.Join("\n", keys.Where(k => !texts.ContainsKey(k)).Order()));
        Assert.True(texts.Keys.All(keys.Contains), "No longer used:\n" + string.Join("\n", texts.Keys.Where(k => !keys.Contains(k))));
        foreach (var (k, v) in texts)
        {
            Assert.False(string.IsNullOrWhiteSpace(v), k);
            Assert.Equal(Values(k), Values(v));
            // Pieces that are put together need their spaces.
            Assert.True(k.StartsWith(' ') == v.StartsWith(' ') && k.StartsWith(',') == v.StartsWith(','), k);
        }
        static string Values(string s) => string.Join(' ', Value().Matches(s).Select(m => m.Value).Order());
    }

    [GeneratedRegex("""\{l:T '([^']*)'\}""")] private static partial Regex Xaml();
    [GeneratedRegex("""\bT\("((?:[^"\\]|\\.)*)"\)""")] private static partial Regex Plain();
    [GeneratedRegex("\\bF\\(\\$\"")] private static partial Regex Format();
    [GeneratedRegex("""\{\d+[^}]*\}""")] private static partial Regex Value();
}

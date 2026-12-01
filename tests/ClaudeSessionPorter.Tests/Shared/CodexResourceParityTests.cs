using System.Collections;
using System.Resources;
using System.Text.RegularExpressions;
using ClaudeSessionPorter.Core.Shared.Localization;
using Xunit;

namespace ClaudeSessionPorter.Tests.Shared;

/// <summary>Every Core/Codex and Core/Markdown UI string must exist in English and Vietnamese with the same placeholders.</summary>
public sealed class CodexResourceParityTests
{
    private static Dictionary<string, string> Load(string name)
    {
        using var stream = typeof(CoreText).Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException("Missing resource " + name);
        using var reader = new ResourceReader(stream);
        return reader.Cast<DictionaryEntry>().ToDictionary(e => (string)e.Key, e => (string)e.Value!);
    }

    [Fact]
    public void English_And_Vietnamese_Define_The_Same_Keys_With_Matching_Placeholders()
    {
        var en = Load("ClaudeSessionPorter.Core.Resources.CodexStringsEn.resources");
        var vi = Load("ClaudeSessionPorter.Core.Resources.CodexStringsVi.resources");

        Assert.Empty(en.Keys.Except(vi.Keys));
        Assert.Empty(vi.Keys.Except(en.Keys));
        foreach (var (key, value) in en)
        {
            Assert.False(string.IsNullOrWhiteSpace(value), key + " (en) is empty");
            Assert.False(string.IsNullOrWhiteSpace(vi[key]), key + " (vi) is empty");
            Assert.Equal(Placeholders(value), Placeholders(vi[key]));
        }
    }

    private static string Placeholders(string s) =>
        string.Join(",", Regex.Matches(s, @"\{\d+\}").Select(m => m.Value).Distinct().Order());
}

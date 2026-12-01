using System.Text.RegularExpressions;
using System.Xml.Linq;
using Xunit;

namespace ClaudeSessionPorter.Tests.Shared;

/// <summary>
/// The WPF app's English and Vietnamese string tables must stay in sync. The App project targets
/// Windows only, so the test reads the .resx files straight from the repo instead of referencing it.
/// </summary>
public sealed class AppResourceParityTests
{
    private static readonly Regex Placeholder = new(@"\{(\d+)(?:[:,][^}]*)?\}", RegexOptions.Compiled);

    private static IReadOnlyDictionary<string, string> Load(string fileName)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ClaudeSessionPorter.sln")))
        {
            dir = dir.Parent;
        }

        Assert.NotNull(dir);
        var path = Path.Combine(dir.FullName, "src", "ClaudeSessionPorter.App", "Resources", fileName);
        return XDocument.Load(path).Root!.Elements("data")
            .ToDictionary(d => (string)d.Attribute("name")!, d => (string?)d.Element("value") ?? "");
    }

    [Fact]
    public void EnglishAndVietnamese_DefineTheSameKeys()
    {
        var en = Load("AppStringsEn.resx");
        var vi = Load("AppStringsVi.resx");

        Assert.NotEmpty(en);
        // "_One" keys are English singular forms (see ResourceText.FormatCount); Vietnamese has no plural.
        Assert.Empty(en.Keys.Where(k => !k.EndsWith("_One", StringComparison.Ordinal)).Except(vi.Keys));
        Assert.Empty(vi.Keys.Except(en.Keys));
    }

    [Theory]
    [InlineData("AppStringsEn.resx")]
    [InlineData("AppStringsVi.resx")]
    public void NoValueIsEmpty(string file)
    {
        var empty = Load(file).Where(kv => string.IsNullOrWhiteSpace(kv.Value)).Select(kv => kv.Key).ToList();
        Assert.Empty(empty);
    }

    [Fact]
    public void PlaceholdersMatchBetweenLanguages()
    {
        var en = Load("AppStringsEn.resx");
        var vi = Load("AppStringsVi.resx");

        var mismatched = en.Keys.Intersect(vi.Keys)
            .Where(k => !Indexes(en[k]).SequenceEqual(Indexes(vi[k])))
            .ToList();
        Assert.Empty(mismatched);
    }

    private static IEnumerable<string> Indexes(string value) =>
        Placeholder.Matches(value).Select(m => m.Groups[1].Value).Distinct().Order(StringComparer.Ordinal);
}

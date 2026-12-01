using ClaudeSessionPorter.Core.Shared.Localization;
using Xunit;

namespace ClaudeSessionPorter.Tests.Shared;

/// <summary>English singular/plural via <c>{key}_One</c>; Vietnamese keeps one form.</summary>
[Collection("Language")]
public sealed class PluralTextTests : IDisposable
{
    // Core/Cli/App each own resx pairs; the Core pair has no plural keys, so build a ResourceText on Cli-like data
    // is not possible from here. Use Core strings that exist: only assert the fallback behavior.
    public void Dispose() => AppLanguage.Apply(null);

    [Fact]
    public void FormatCount_WithoutOneKey_UsesBaseTemplate()
    {
        AppLanguage.Apply("en");
        Assert.Equal("Package file not found: 1", CoreText.FormatCount("Package_NotFound", 1));
        Assert.Equal("Package file not found: 2", CoreText.FormatCount("Package_NotFound", 2));
    }

    [Fact]
    public void FormatCount_Vietnamese_NeverUsesSingularKey()
    {
        AppLanguage.Apply("vi");
        Assert.Equal("Không tìm thấy file package: 1", CoreText.FormatCount("Package_NotFound", 1));
    }
}

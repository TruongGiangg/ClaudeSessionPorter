using System.Globalization;
using ClaudeSessionPorter.Core.Shared.Localization;
using Xunit;

namespace ClaudeSessionPorter.Tests.Shared;

[Collection("Language")]
public sealed class LocalizationTests : IDisposable
{
    private readonly CultureInfo _culture = CultureInfo.CurrentUICulture;

    public void Dispose()
    {
        CultureInfo.CurrentUICulture = _culture;
        AppLanguage.Apply(null);
    }

    [Theory]
    [InlineData("vi", "vi")]
    [InlineData("EN", "en")]
    [InlineData("fr", "en")]
    public void Apply_ExplicitSetting_WinsOverOs(string setting, string expected)
    {
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("ja-JP");
        Assert.Equal(expected, AppLanguage.Apply(setting));
    }

    [Theory]
    [InlineData("vi-VN", "vi")]
    [InlineData("en-US", "en")]
    [InlineData("ja-JP", "en")]
    public void Apply_AutoOrNull_FollowsWindowsLanguage(string os, string expected)
    {
        CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo(os);
        Assert.Equal(expected, AppLanguage.Apply(null));
        Assert.Equal(expected, AppLanguage.Apply("auto"));
    }

    [Fact]
    public void CoreText_MissingKey_ReturnsKey()
    {
        AppLanguage.Apply("vi");
        Assert.Equal("No_Such_Key", CoreText.Get("No_Such_Key"));
    }
}

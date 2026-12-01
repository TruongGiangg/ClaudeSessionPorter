using ClaudeSessionPorter.Core.Shared.Localization;

namespace ClaudeSessionPorter.App.Services;

/// <summary>Strings owned by the WPF app (labels, messages, ViewModel text).</summary>
public static class AppText
{
    private static readonly ResourceText Text = new("ClaudeSessionPorter.App.Resources.AppStrings", typeof(AppText).Assembly);

    public static string Get(string key) => Text.Get(key);

    public static string Format(string key, params object?[] args) => Text.Format(key, args);

    public static string FormatCount(string key, long count, params object?[] extraArgs) => Text.FormatCount(key, count, extraArgs);
}

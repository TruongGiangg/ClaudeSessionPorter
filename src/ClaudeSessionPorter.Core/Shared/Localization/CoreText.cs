namespace ClaudeSessionPorter.Core.Shared.Localization;

/// <summary>Strings shown to users that originate in Core (error messages, warnings, merge labels).</summary>
public static class CoreText
{
    private static readonly ResourceText Text = new("ClaudeSessionPorter.Core.Resources.CoreStrings", typeof(CoreText).Assembly);

    public static string Get(string key) => Text.Get(key);

    public static string Format(string key, params object?[] args) => Text.Format(key, args);

    public static string FormatCount(string key, long count, params object?[] extraArgs) => Text.FormatCount(key, count, extraArgs);
}

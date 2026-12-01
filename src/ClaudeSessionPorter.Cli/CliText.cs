using ClaudeSessionPorter.Core.Shared.Localization;

namespace ClaudeSessionPorter.Cli;

/// <summary>Strings owned by the command-line tool (help text, messages).</summary>
internal static class CliText
{
    private static readonly ResourceText Text = new("ClaudeSessionPorter.Cli.Resources.CliStrings", typeof(CliText).Assembly);

    public static string Get(string key) => Text.Get(key);

    public static string Format(string key, params object?[] args) => Text.Format(key, args);
}

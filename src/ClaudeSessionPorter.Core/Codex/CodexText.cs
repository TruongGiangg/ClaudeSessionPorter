using ClaudeSessionPorter.Core.Shared.Localization;

namespace ClaudeSessionPorter.Core.Codex;

/// <summary>Strings shown to users that originate in Core/Codex and Core/Markdown (errors, warnings, step labels, Markdown labels).</summary>
internal static class CodexText
{
    private static readonly ResourceText Text = new("ClaudeSessionPorter.Core.Resources.CodexStrings", typeof(CodexText).Assembly);

    internal static string Get(string key) => Text.Get(key);

    internal static string Format(string key, params object?[] args) => Text.Format(key, args);
}

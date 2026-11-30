
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace ClaudeSessionPorter.Core.Markdown;

internal static class MarkdownText
{
    private static readonly Regex KnownKeys = new(
        @"\b(?:sk-[A-Za-z0-9_-]{8,}|gh[opusr]_[A-Za-z0-9_]{10,}|github_pat_[A-Za-z0-9_]{10,}|xox[baprs]-[A-Za-z0-9_-]{8,}|AIza[A-Za-z0-9_-]{20,}|AKIA[A-Z0-9]{16}|eyJ[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{8,})\b",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex LabeledSecrets = new(
        @"(?<label>\b(?:bearer\s+|(?:api[-_ ]?key|access[-_ ]?token|refresh[-_ ]?token|auth[-_ ]?token|token|secret|password|client[-_ ]?secret)[""']?\s*[:=]\s*[""']?))[A-Za-z0-9_+/=.-]{8,}",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly Regex HomePaths = new(
        @"(?:\\\\\?\\)?[A-Z]:[\\/]+(?:Users|Documents and Settings)[\\/]+[^\\/\r\n""'`<>()[\]]+|/(?:home|Users)/[^/\r\n""'`<>()[\]]+",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);

    internal static string Redact(string text)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile).TrimEnd('\\', '/');
        if (home.Length >= 3)
        {
            text = text.Replace(home, "***", StringComparison.OrdinalIgnoreCase)
                .Replace(home.Replace('\\', '/'), "***", StringComparison.OrdinalIgnoreCase);
        }
        return HomePaths.Replace(LabeledSecrets.Replace(KnownKeys.Replace(text, "***"), "${label}***"), "***");
    }

    internal static string OneLine(string text) =>
        string.Join(" ", text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    internal static string Preview(string text, int limit) => Clip(OneLine(text), limit);

    internal static string Clip(string value, int limit)
    {
        if (value.Length <= limit)
            return value;
        if (limit <= 0)
            return "";
        var keep = limit - 1;
        if (keep > 0 && char.IsHighSurrogate(value[keep - 1]))
            keep--;
        return value[..keep] + "…";
    }

    internal static string EscapeInline(string text)
    {
        var output = new StringBuilder(text.Length);
        foreach (var character in OneLine(text))
        {
            if (character is '\\' or '`' or '*' or '_' or '[' or ']' or '<' or '>' or '#' or '~' or '|' or '&')
                output.Append('\\');
            output.Append(character);
        }
        return output.ToString();
    }

    internal static string InlineCode(string text)
    {
        var line = OneLine(text);
        var fence = new string('`', LongestRun(line) + 1);
        return line.StartsWith('`') || line.EndsWith('`')
            ? $"{fence} {line} {fence}" : $"{fence}{line}{fence}";
    }

    internal static void AppendBody(StringBuilder output, string body, bool literal = false)
    {
        var text = body.ReplaceLineEndings("\n");
        var longest = LongestRun(text);
        if (literal || longest >= 3 || text.Contains("~~~", StringComparison.Ordinal) ||
            text.Contains("</details>", StringComparison.OrdinalIgnoreCase))
        {
            var fence = new string('`', Math.Max(3, longest + 1));
            output.Append(fence).Append('\n').Append(text);
            if (!text.EndsWith('\n'))
                output.Append('\n');
            output.Append(fence).Append("\n\n");
            return;
        }
        output.Append(text).Append("\n\n");
    }

    internal static string HtmlInline(string text) => WebUtility.HtmlEncode(OneLine(text));

    private static int LongestRun(string value)
    {
        int current = 0, longest = 0;
        foreach (var c in value)
        {
            current = c == '`' ? current + 1 : 0;
            longest = Math.Max(longest, current);
        }
        return longest;
    }
}

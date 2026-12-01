
using System.Globalization;
using System.Text;

using ClaudeSessionPorter.Core.Codex;

namespace ClaudeSessionPorter.Core.Markdown;

internal sealed record MarkdownTurn(int Number, long Offset, int Bytes, int Characters,
    string? UserPreview, string? AssistantPreview, IReadOnlyList<string> ChangedFiles);

internal sealed class MarkdownWriter(Stream spool, MarkdownOptions options)
{
    internal static readonly Encoding Utf8 = new UTF8Encoding(false);
    private readonly List<MarkdownTurn> _turns = [];
    private Turn? _current;
    private string? _subagent;

    internal DateTimeOffset? FirstTimestamp { get; private set; }

    internal DateTimeOffset? LastTimestamp { get; private set; }


    internal IReadOnlyList<MarkdownTurn> Turns => _turns;

    internal async Task StartTranscriptAsync(string? subagent, CancellationToken ct)
    {
        await FlushTurnAsync(ct).ConfigureAwait(false);
        _subagent = subagent is null ? null : Safe(subagent);
    }

    internal async Task AppendAsync(List<ConversationEntry> entries, CancellationToken ct)
    {
        foreach (var entry in entries)
        {
            ct.ThrowIfCancellationRequested();
            var text = Safe(entry.Text);
            if (entry.Role != ConversationRole.ToolCall && string.IsNullOrWhiteSpace(text))
                continue;

            if (entry.Role == ConversationRole.User)
                await FlushTurnAsync(ct).ConfigureAwait(false);
            var turn = _current ??= new Turn(_turns.Count + 1, _subagent);
            if (entry.Timestamp is { } at)
            {
                if (FirstTimestamp is null || at < FirstTimestamp)
                    FirstTimestamp = at;
                if (LastTimestamp is null || at > LastTimestamp)
                    LastTimestamp = at;
            }

            if (entry.Role == ConversationRole.User)
            {
                turn.WriteHeading(CodexText.Get("Markdown_RoleUser"), entry.Timestamp);
                turn.UserPreview = MarkdownText.Preview(text, 170);
                MarkdownText.AppendBody(turn.Body, text);
                continue;
            }

            if (!turn.HasAssistant)
            {
                turn.WriteHeading(CodexText.Get("Markdown_RoleAssistant"), entry.Timestamp);
                turn.HasAssistant = true;
            }

            if (entry.Role == ConversationRole.Assistant)
            {
                turn.AssistantPreview ??= MarkdownText.Preview(text, 170);
                MarkdownText.AppendBody(turn.Body, text);
            }
            else if (entry.Role == ConversationRole.ToolCall)
            {
                var name = Safe(entry.ToolName ?? CodexText.Get("Markdown_Unknown"));
                var detail = MarkdownText.Preview(Safe(entry.ToolDetail ?? ""), 200);
                turn.Body.Append(CodexText.Get("Markdown_ToolCallPrefix")).Append(MarkdownText.EscapeInline(name));
                if (detail.Length > 0)
                    turn.Body.Append(' ').Append(MarkdownText.InlineCode(detail));
                turn.Body.Append("\n\n");
                foreach (var file in entry.ChangedFiles ?? [])
                    turn.ChangedFiles.Add(Safe(file));
            }
            else
            {
                var name = MarkdownText.HtmlInline(Safe(entry.ToolName ?? ""));
                turn.Body.Append(CodexText.Get("Markdown_ToolResultOpen"));
                if (name.Length > 0)
                    turn.Body.Append(": ").Append(name);
                turn.Body.Append("</summary>\n\n");
                MarkdownText.AppendBody(turn.Body, options.IncludeTools ? text : MarkdownText.Clip(text, 400), literal: true);
                turn.Body.Append("</details>\n\n");
            }
        }
    }

    internal async Task FlushTurnAsync(CancellationToken ct)
    {
        if (_current is not { } turn)
            return;
        var text = turn.Body.ToString();
        var bytes = Utf8.GetBytes(text);
        _turns.Add(new MarkdownTurn(turn.Number, spool.Position, bytes.Length, text.Length,
            turn.UserPreview, turn.AssistantPreview, turn.ChangedFiles.ToArray()));
        await spool.WriteAsync(bytes, ct).ConfigureAwait(false);
        _current = null;
    }

    internal string Safe(string value) => options.Redact ? MarkdownText.Redact(value) : value;

    internal static string Date(DateTimeOffset? value) =>
        value?.ToLocalTime().ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) ?? CodexText.Get("Markdown_Unknown");

    private sealed class Turn(int number, string? subagent)
    {
        internal int Number { get; } = number;
        internal string? Subagent { get; } = subagent;
        internal StringBuilder Body { get; } = new();
        internal string? UserPreview { get; set; }
        internal string? AssistantPreview { get; set; }
        internal bool HasAssistant { get; set; }
        internal HashSet<string> ChangedFiles { get; } = new(StringComparer.OrdinalIgnoreCase);

        internal void WriteHeading(string role, DateTimeOffset? at)
        {
            var first = Body.Length == 0;
            Body.Append("### [").Append(Number).Append("] ").Append(role);
            if (at is not null)
                Body.Append(" — ").Append(Date(at));
            Body.Append("\n\n");
            if (first && Subagent is not null)
                Body.Append("> Subagent: ").Append(MarkdownText.EscapeInline(Subagent)).Append("\n\n");
        }
    }
}

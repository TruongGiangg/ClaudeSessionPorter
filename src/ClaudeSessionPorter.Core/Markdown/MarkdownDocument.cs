
using System.Text;
using ClaudeSessionPorter.Core.Claude;
using ClaudeSessionPorter.Core.Shared.Contracts;

using ClaudeSessionPorter.Core.Codex;

namespace ClaudeSessionPorter.Core.Markdown;

internal sealed record MarkdownOutputTurn(MarkdownTurn Turn, string? Preview = null)
{
    internal int Characters => Preview?.Length ?? Turn.Characters;
}

internal sealed record MarkdownDocument(string Header, IReadOnlyList<MarkdownOutputTurn> Turns,
    int Omitted, bool Shortened, int Characters)
{
    internal static MarkdownDocument Prepare(AgentKind agent, MarkdownSource source, MarkdownWriter writer,
        MarkdownOptions options, CancellationToken ct)
    {
        var first = options.FromTurn ?? 1;
        if (options.LastTurns is { } last)
            first = Math.Max(first, writer.Turns.Count - last + 1);
        var selected = writer.Turns.Skip(first - 1).ToArray();
        if (selected.Length == 0)
            throw new PorterException(CodexText.Get("Markdown_NoTurnsInRange"));

        var summary = options.Summary ? BuildSummary(selected, options.SummaryTurns, ct) : "";
        var title = writer.Safe(source.Transcripts[0].Parser.Title ?? source.Title ??
            ClaudeSessionReader.Shorten(MarkdownText.Clip(selected[0].UserPreview ?? CodexText.Get("Markdown_Conversation"), 80)));
        var model = writer.Safe(source.Transcripts[0].Parser.Model ?? source.Model ?? CodexText.Get("Markdown_Unknown"));
        var project = writer.Safe(source.ProjectPath);
        var agentName = agent == AgentKind.Codex ? "Codex" : "Claude Code";
        string Header(int count, bool compact = false) =>
            BuildHeader(agentName, title, project, model, writer, count, summary, options.Summary, compact);

        var header = Header(selected.Length);
        long fullLength = header.Length + selected.Sum(turn => (long)turn.Characters);
        if (fullLength <= (options.MaxChars ?? int.MaxValue))
        {
            return new MarkdownDocument(header, selected.Select(t => new MarkdownOutputTurn(t)).ToArray(),
                0, false, (int)fullLength);
        }
        if (options.MaxChars is not { } maximum)
            throw new PorterException(CodexText.Get("Markdown_TooLarge"));

        var compact = maximum - header.Length < 320;
        header = Header(selected.Length, compact);
        var safetyMargin = Omission(selected.Length).Length;
        var remaining = maximum - header.Length - safetyMargin;
        if (remaining < 1)
            throw new PorterException(CodexText.Format("Markdown_MaxCharsTooLowHeader", maximum));

        var output = new List<MarkdownOutputTurn>();
        var firstBudget = selected.Length == 1 ? remaining :
            Math.Max(0, remaining - Math.Min(selected[^1].Characters, Math.Min(165, remaining / 2)));
        if (Pick(selected[0], firstBudget) is { } head)
        {
            output.Add(head);
            remaining -= head.Characters;
        }

        var tail = new List<MarkdownOutputTurn>();
        for (int i = selected.Length - 1; i > 0; i--)
        {
            ct.ThrowIfCancellationRequested();
            var turn = selected[i];
            var candidate = turn.Characters <= remaining ? new MarkdownOutputTurn(turn) :
                i == selected.Length - 1 ? Pick(turn, remaining) : null;
            if (candidate is null)
                break;
            tail.Add(candidate);
            remaining -= candidate.Characters;
        }
        tail.Reverse();
        output.AddRange(tail);

        if (output.Count == 0 && Pick(selected[^1], remaining) is { } latest)
            output.Add(latest);
        if (output.Count == 0)
            throw new PorterException(CodexText.Format("Markdown_MaxCharsTooLowTurn", maximum));

        var omitted = selected.Length - output.Count;
        header = Header(output.Count, compact);
        var length = header.Length + output.Sum(item => item.Characters) + (omitted > 0 ? Omission(omitted).Length : 0);
        return new MarkdownDocument(header, output, omitted, compact || output.Any(item => item.Preview is not null), length);
    }

    internal static async Task WriteAsync(MarkdownDocument format, Stream spool, Stream output, CancellationToken ct)
    {
        await WriteTextAsync(output, format.Header, ct).ConfigureAwait(false);
        var buffer = new byte[65536];
        var noticeWritten = false;
        for (int i = 0; i < format.Turns.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var item = format.Turns[i];
            if (format.Omitted > 0 && !noticeWritten && i > 0 &&
                item.Turn.Number != format.Turns[i - 1].Turn.Number + 1)
            {
                await WriteTextAsync(output, Omission(format.Omitted), ct).ConfigureAwait(false);
                noticeWritten = true;
            }

            if (item.Preview is { } preview)
            {
                await WriteTextAsync(output, preview, ct).ConfigureAwait(false);
                continue;
            }

            spool.Position = item.Turn.Offset;
            int remaining = item.Turn.Bytes;
            while (remaining > 0)
            {
                var size = Math.Min(buffer.Length, remaining);
                await spool.ReadExactlyAsync(buffer.AsMemory(0, size), ct).ConfigureAwait(false);
                await output.WriteAsync(buffer.AsMemory(0, size), ct).ConfigureAwait(false);
                remaining -= size;
            }
        }
        if (format.Omitted > 0 && !noticeWritten)
            await WriteTextAsync(output, Omission(format.Omitted), ct).ConfigureAwait(false);
    }

    private static MarkdownOutputTurn? Pick(MarkdownTurn turn, int budget)
    {
        if (turn.Characters <= budget)
            return new MarkdownOutputTurn(turn);

        var role = turn.UserPreview is null ? CodexText.Get("Markdown_RoleAssistant") : CodexText.Get("Markdown_RoleUser");
        var heading = CodexText.Format("Markdown_ShortenedHeading", turn.Number, role);
        var available = budget - heading.Length - 2;
        if (available < 1)
            return null;
        var preview = MarkdownText.EscapeInline(turn.UserPreview ?? turn.AssistantPreview ?? CodexText.Get("Markdown_ToolTurn"));
        return new MarkdownOutputTurn(turn, heading + MarkdownText.Clip(preview, available) + "\n\n");
    }

    private static string Omission(int count) => CodexText.Format("Markdown_OmissionNotice", count);

    private static string BuildHeader(string agent, string title, string project, string model, MarkdownWriter writer,
        int count, string summary, bool includeSummary, bool compact)
    {
        var host = MarkdownText.EscapeInline(writer.Safe(Environment.MachineName));
        var name = MarkdownText.EscapeInline(compact ? MarkdownText.Preview(title, 48) : title);
        var work = MarkdownText.InlineCode(compact ? MarkdownText.Preview(project, 48) : project);
        var range = $"{MarkdownWriter.Date(writer.FirstTimestamp)} → {MarkdownWriter.Date(writer.LastTimestamp)}";
        var modelText = MarkdownText.EscapeInline(compact ? MarkdownText.Preview(model, 24) : model);
        var source = CodexText.Format("Markdown_SourceFull", agent, host, work, range, modelText, count);
        if (compact)
            source = CodexText.Format("Markdown_SourceCompact", agent, work, count);

        var note = compact
            ? CodexText.Get("Markdown_NoteCompact")
            : CodexText.Get("Markdown_NoteFull");
        var instructions = compact
            ? CodexText.Get("Markdown_InstructionsCompact")
            : CodexText.Format("Markdown_InstructionsFull", agent);
        var synopsis = compact ? includeSummary ? CodexText.Get("Markdown_SummaryOmitted") : "" : summary;
        return CodexText.Format("Markdown_HeaderLayout", name, source, note, instructions, synopsis);
    }

    private static string BuildSummary(IReadOnlyList<MarkdownTurn> selected, int count, CancellationToken ct)
    {
        var text = new StringBuilder(CodexText.Get("Markdown_SummaryHeading"));
        foreach (var turn in selected.Skip(Math.Max(0, selected.Count - count)))
        {
            ct.ThrowIfCancellationRequested();
            text.Append(CodexText.Format("Markdown_SummaryTurnPrefix", turn.Number));
            if (turn.UserPreview is not null)
                text.Append(MarkdownText.EscapeInline(turn.UserPreview));
            if (turn.AssistantPreview is not null)
            {
                if (turn.UserPreview is not null)
                    text.Append(" → ");
                text.Append(MarkdownText.EscapeInline(turn.AssistantPreview));
            }
            if (turn.UserPreview is null && turn.AssistantPreview is null)
                text.Append(CodexText.Get("Markdown_ToolTurn"));
            text.Append('\n');
        }

        var files = selected.SelectMany(t => t.ChangedFiles).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (files.Count > 0)
        {
            text.Append(CodexText.Get("Markdown_SummaryChangedFiles"));
            foreach (var file in files)
                text.Append("- ").Append(MarkdownText.InlineCode(file)).Append('\n');
        }
        text.Append('\n');
        return text.ToString();
    }

    private static ValueTask WriteTextAsync(Stream output, string value, CancellationToken ct) =>
        output.WriteAsync(MarkdownWriter.Utf8.GetBytes(value), ct);
}


using System.Text;
using ClaudeSessionPorter.Core.Claude;
using ClaudeSessionPorter.Core.Shared.Contracts;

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
            throw new PorterException("Không có lượt hội thoại trong khoảng đã chọn.");

        var summary = options.Summary ? BuildSummary(selected, options.SummaryTurns, ct) : "";
        var title = writer.Safe(source.Transcripts[0].Parser.Title ?? source.Title ??
            ClaudeSessionReader.Shorten(MarkdownText.Clip(selected[0].UserPreview ?? "Hội thoại", 80)));
        var model = writer.Safe(source.Transcripts[0].Parser.Model ?? source.Model ?? "không rõ");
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
            throw new PorterException("Markdown quá lớn. Hãy giảm số lượt hoặc giới hạn ký tự.");

        var compact = maximum - header.Length < 320;
        header = Header(selected.Length, compact);
        var safetyMargin = Omission(selected.Length).Length;
        var remaining = maximum - header.Length - safetyMargin;
        if (remaining < 1)
            throw new PorterException($"--max-chars {maximum} quá thấp cho phần tiêu đề và hướng dẫn Markdown.");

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
            throw new PorterException($"--max-chars {maximum} quá thấp để giữ một lượt Markdown.");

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

        var role = turn.UserPreview is null ? "Trợ lý" : "Người dùng";
        var heading = $"### [{turn.Number}] {role} (rút gọn)\n\n";
        var available = budget - heading.Length - 2;
        if (available < 1)
            return null;
        var preview = MarkdownText.EscapeInline(turn.UserPreview ?? turn.AssistantPreview ?? "Lượt công cụ");
        return new MarkdownOutputTurn(turn, heading + MarkdownText.Clip(preview, available) + "\n\n");
    }

    private static string Omission(int count) => $"> Đã lược {count} lượt giữa để vừa giới hạn ký tự.\n\n";

    private static string BuildHeader(string agent, string title, string project, string model, MarkdownWriter writer,
        int count, string summary, bool includeSummary, bool compact)
    {
        var host = MarkdownText.EscapeInline(writer.Safe(Environment.MachineName));
        var name = MarkdownText.EscapeInline(compact ? MarkdownText.Preview(title, 48) : title);
        var work = MarkdownText.InlineCode(compact ? MarkdownText.Preview(project, 48) : project);
        var range = $"{MarkdownWriter.Date(writer.FirstTimestamp)} → {MarkdownWriter.Date(writer.LastTimestamp)}";
        var modelText = MarkdownText.EscapeInline(compact ? MarkdownText.Preview(model, 24) : model);
        var source = $"> Nguồn: {agent} · máy {host} · project {work} · {range} · model {modelText} · {count} lượt\n";
        if (compact)
            source = $"> Nguồn: {agent} · {work} · {count} lượt\n";

        var note = compact
            ? "> Xuất bởi Session Porter. **Có thể chứa secret.**\n"
            : "> Xuất bởi Session Porter. **Có thể chứa secret đã dán trong chat — kiểm tra trước khi chia sẻ.**\n";
        var instructions = compact
            ? "Đọc hội thoại trước để tiếp tục công việc còn dở. Đường dẫn có thể thuộc máy khác."
            : $"Đây là bản ghi hội thoại trước đó giữa người dùng và {agent}. Đọc để nắm bối cảnh, quyết định đã chốt và việc còn dở. Hãy tiếp tục phần việc còn dở và giữ nguyên các quyết định đã chốt. File và đường dẫn trong bản ghi có thể thuộc máy khác.";
        var synopsis = compact ? includeSummary ? "## Tóm tắt nhanh\n\nTóm tắt được lược để vừa giới hạn ký tự.\n\n" : "" : summary;
        return $"# {name}\n\n{source}{note}\n## Hướng dẫn cho agent nhận ngữ cảnh\n\n{instructions}\n\n{synopsis}## Hội thoại\n\n";
    }

    private static string BuildSummary(IReadOnlyList<MarkdownTurn> selected, int count, CancellationToken ct)
    {
        var text = new StringBuilder("## Tóm tắt nhanh\n\n");
        foreach (var turn in selected.Skip(Math.Max(0, selected.Count - count)))
        {
            ct.ThrowIfCancellationRequested();
            text.Append("- Lượt ").Append(turn.Number).Append(": ");
            if (turn.UserPreview is not null)
                text.Append(MarkdownText.EscapeInline(turn.UserPreview));
            if (turn.AssistantPreview is not null)
            {
                if (turn.UserPreview is not null)
                    text.Append(" → ");
                text.Append(MarkdownText.EscapeInline(turn.AssistantPreview));
            }
            if (turn.UserPreview is null && turn.AssistantPreview is null)
                text.Append("Lượt công cụ");
            text.Append('\n');
        }

        var files = selected.SelectMany(t => t.ChangedFiles).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (files.Count > 0)
        {
            text.Append("\nFile đã sửa hoặc tạo (suy ra từ lời gọi công cụ)\n\n");
            foreach (var file in files)
                text.Append("- ").Append(MarkdownText.InlineCode(file)).Append('\n');
        }
        text.Append('\n');
        return text.ToString();
    }

    private static ValueTask WriteTextAsync(Stream output, string value, CancellationToken ct) =>
        output.WriteAsync(MarkdownWriter.Utf8.GetBytes(value), ct);
}

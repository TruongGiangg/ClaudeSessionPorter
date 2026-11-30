using ClaudeSessionPorter.Core.Codex;
using ClaudeSessionPorter.Core.Shared.Contracts;

namespace ClaudeSessionPorter.Core.Markdown;

/// <summary>Exports a saved Codex thread and optionally its subagents to a handoff document.</summary>
public sealed class CodexMarkdownExporter : IConversationMarkdownExporter
{
    private readonly CodexPaths _paths;

    public CodexMarkdownExporter(string? codexHome = null)
    {
        try
        {
            _paths = new CodexPaths(codexHome);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            throw new PorterException("Không đọc được đường dẫn dữ liệu Codex.", ex);
        }
    }

    public AgentKind Source => AgentKind.Codex;

    public Task<MarkdownExportResult> ExportAsync(MarkdownExportRequest request,
        IProgress<PorterProgress>? progress, CancellationToken ct) =>
        ConversationMarkdownExport.ExportAsync(Source, request, token => ResolveAsync(request, token),
            [_paths.Home], progress, ct);

    private async Task<MarkdownSource> ResolveAsync(MarkdownExportRequest request, CancellationToken ct)
    {
        if (!Guid.TryParseExact(request.SessionId, "D", out var id) || !CodexPaths.IsAbsolute(request.ProjectPath))
        {
            throw new PorterException("Cần ID thread Codex hợp lệ và đường dẫn project tuyệt đối.");
        }

        var inventory = await CodexScanner.ReadAsync(_paths, includeVersions: false, ct).ConfigureAwait(false);
        if (!inventory.Threads.TryGetValue(id.ToString(), out var selected) ||
            !CodexPaths.Same(selected.Cwd, request.ProjectPath))
        {
            throw new PorterException("Không tìm thấy thread Codex trong project đã chọn.");
        }

        if (inventory.Parents.ContainsKey(selected.Id))
        {
            throw new PorterException("Hãy chọn thread cha và bật tùy chọn đưa subagent vào Markdown.");
        }

        var transcripts = new List<MarkdownTranscript> { await GetTranscriptAsync(selected, null, ct).ConfigureAwait(false) };
        if (request.Options.IncludeSubagents)
        {
            var children = inventory.Threads.Values
                .Where(thread => inventory.Parents.ContainsKey(thread.Id) &&
                    string.Equals(inventory.RootOf(thread.Id), selected.Id, StringComparison.OrdinalIgnoreCase))
                .OrderBy(thread => thread.LastActivity)
                .ThenBy(thread => thread.Id, StringComparer.Ordinal);
            foreach (var child in children)
            {
                ct.ThrowIfCancellationRequested();
                var name = child.Row?.GetText("agent_nickname");
                name = string.IsNullOrWhiteSpace(name) ? $"Subagent {transcripts.Count}" : name;
                transcripts.Add(await GetTranscriptAsync(child, name, ct).ConfigureAwait(false));
            }
        }

        return new MarkdownSource(CodexPaths.Normalize(selected.Cwd), selected.Row?.Title, selected.Model, transcripts);
    }

    private static async Task<MarkdownTranscript> GetTranscriptAsync(CodexLocalThread thread, string? subagentName, CancellationToken ct)
    {
        if (thread.Ambiguous || thread.RolloutPath is not { } path)
        {
            throw new PorterException("Thread Codex thiếu rollout hoặc có nhiều rollout cùng ID.");
        }

        await CodexRolloutCodec.ReadMetadataAsync(path, thread.Id, ct).ConfigureAwait(false);
        return new MarkdownTranscript(path, new CodexConversationParser(), subagentName);
    }
}

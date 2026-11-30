
using ClaudeSessionPorter.Core.Shared.Contracts;

namespace ClaudeSessionPorter.Core.Markdown;

/// <summary>Exports a local session as a Markdown transcript for handing off context.</summary>
public interface IConversationMarkdownExporter
{
    AgentKind Source { get; }

    Task<MarkdownExportResult> ExportAsync(MarkdownExportRequest request,
        IProgress<PorterProgress>? progress, CancellationToken ct);
}

public sealed record MarkdownExportRequest(string ProjectPath, string SessionId, string OutputPath, MarkdownOptions Options);

public sealed record MarkdownExportResult(string OutputPath, int Turns, int Characters, IReadOnlyList<string> Warnings);

/// <summary>Turn numbers are one-based. FromTurn and LastTurns can be combined by intersection.</summary>
public sealed record MarkdownOptions(
    bool IncludeTools = false,
    int? MaxChars = null,
    int? FromTurn = null,
    int? LastTurns = null,
    bool IncludeSubagents = false,
    bool Redact = false,
    bool Summary = false,
    int SummaryTurns = 3);

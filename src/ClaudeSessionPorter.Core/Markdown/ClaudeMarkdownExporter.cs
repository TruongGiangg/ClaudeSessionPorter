
using System.Text.Json;
using ClaudeSessionPorter.Core.Claude;
using ClaudeSessionPorter.Core.Codex;
using ClaudeSessionPorter.Core.Shared;
using ClaudeSessionPorter.Core.Shared.Contracts;
using ClaudeSessionPorter.Core.Shared.Packaging;

namespace ClaudeSessionPorter.Core.Markdown;

/// <summary>Exports a Claude Code session without changing its transcript or Desktop entry.</summary>
public sealed class ClaudeMarkdownExporter : IConversationMarkdownExporter
{
    private readonly ClaudePaths _paths;

    public ClaudeMarkdownExporter(ClaudePaths? paths = null)
    {
        _paths = paths ?? ClaudePaths.Detect();
    }

    public AgentKind Source => AgentKind.Claude;

    public Task<MarkdownExportResult> ExportAsync(MarkdownExportRequest request, IProgress<PorterProgress>? progress,
        CancellationToken ct) =>
        ConversationMarkdownExport.ExportAsync(Source, request, token => Task.FromResult(Resolve(request, token)),
            _paths.DesktopSessionRoots.Prepend(_paths.CliRoot), progress, ct);

    private MarkdownSource Resolve(MarkdownExportRequest request, CancellationToken ct)
    {
        if (!PackageEntryGuard.IsSafeFileName(request.SessionId))
            throw new PorterException(CodexText.Get("Markdown_ClaudeSessionIdInvalid"));
        // The project scanner loads every transcript. Locate just the selected file for streaming export.
        var expected = request.SessionId + ".jsonl";
        var encoded = ClaudePathEncoder.Encode(request.ProjectPath);
        var primary = Path.Combine(_paths.ProjectsDir, encoded, expected);
        if (!File.Exists(primary))
        {
            // Projects may have been relocated. Locate only this ID and verify cwd while streaming.
            string? candidate = null;
            if (Directory.Exists(_paths.ProjectsDir))
            {
                foreach (var folder in Directory.EnumerateDirectories(_paths.ProjectsDir))
                {
                    ct.ThrowIfCancellationRequested();
                    var other = Path.Combine(folder, expected);
                    if (!File.Exists(other) || CodexPaths.HasReparsePoint(other))
                        continue;
                    if (candidate is not null)
                        throw new PorterException(CodexText.Get("Markdown_ClaudeDuplicateTranscript"));
                    candidate = other;
                }
            }
            primary = candidate ?? throw new PorterException(CodexText.Format("Markdown_ClaudeTranscriptNotFound", request.SessionId));
        }

        if (CodexPaths.HasReparsePoint(primary))
            throw new PorterException(CodexText.Get("Markdown_ClaudeTranscriptLink"));
        var transcripts = new List<MarkdownTranscript>
        {
            new(primary, new ClaudeConversationParser(request.ProjectPath, request.Options.IncludeSubagents)),
        };

        if (request.Options.IncludeSubagents)
        {
            var subagents = Path.Combine(Path.GetDirectoryName(primary)!, request.SessionId, "subagents");
            if (Directory.Exists(subagents) && !CodexPaths.HasReparsePoint(subagents))
            {
                var enumeration = new EnumerationOptions
                {
                    RecurseSubdirectories = true,
                    AttributesToSkip = FileAttributes.ReparsePoint,
                };
                foreach (var path in Directory.EnumerateFiles(subagents, "*.jsonl", enumeration)
                    .Order(StringComparer.OrdinalIgnoreCase))
                {
                    ct.ThrowIfCancellationRequested();
                    transcripts.Add(new MarkdownTranscript(path, new ClaudeConversationParser(null, true),
                        Path.GetFileNameWithoutExtension(path)));
                }
            }
        }

        return new MarkdownSource(PathText.Normalize(request.ProjectPath), null, null, transcripts);
    }

    private sealed class ClaudeConversationParser(string? expectedProject, bool includeSidechain) : ConversationParser
    {
        private readonly Dictionary<string, string> _calls = new(StringComparer.Ordinal);
        private bool _projectMatched;

        internal override void Parse(JsonElement record, List<ConversationEntry> entries)
        {
            if (expectedProject is not null)
            {
                _projectMatched |= MatchesProject(MarkdownJson.Text(record, "cwd")) ||
                    MatchesProject(MarkdownJson.Text(record, "relocatedCwd"));
            }

            var sidechain = MarkdownJson.Property(record, "isSidechain").ValueKind == JsonValueKind.True;
            if ((!includeSidechain && sidechain) ||
                MarkdownJson.Property(record, "isMeta").ValueKind == JsonValueKind.True ||
                MarkdownJson.Property(record, "isSynthetic").ValueKind == JsonValueKind.True)
                return;

            var type = MarkdownJson.Text(record, "type");
            if (type == "custom-title")
            {
                if (MarkdownJson.Text(record, "customTitle") is { Length: > 0 } title)
                    Title = title;
                return;
            }

            if (type is not ("user" or "assistant"))
                return;

            var message = MarkdownJson.Property(record, "message");
            var content = MarkdownJson.Property(message, "content");
            var timestamp = MarkdownJson.Timestamp(record);
            var role = type == "user" ? ConversationRole.User : ConversationRole.Assistant;
            if (role == ConversationRole.Assistant && MarkdownJson.Text(message, "model") is { Length: > 0 } model)
                Model = model;

            if (content.ValueKind == JsonValueKind.String)
            {
                AppendText(content.GetString(), role, timestamp, sidechain, entries);
                return;
            }
            if (content.ValueKind != JsonValueKind.Array)
                throw new PorterException(CodexText.Format("Markdown_ClaudeRecordNoContent", type));

            var userText = new List<string>();
            foreach (var block in content.EnumerateArray())
            {
                switch (MarkdownJson.Text(block, "type"))
                {
                    case "text":
                        AddText(MarkdownJson.Text(block, "text"));
                        break;
                    case "image":
                        AddText(Image(block));
                        break;
                    case "tool_use":
                        AddCall(block, timestamp, entries);
                        break;
                    case "tool_result":
                        AddResult(block, timestamp, entries);
                        break;
                }
            }

            if (userText.Count > 0)
                AppendText(string.Join("\n\n", userText), role, timestamp, sidechain, entries);

            void AddText(string? text)
            {
                if (string.IsNullOrWhiteSpace(text))
                    return;
                if (role == ConversationRole.User)
                    userText.Add(text);
                else
                    AppendText(text, role, timestamp, sidechain, entries);
            }
        }

        internal override void Complete(List<ConversationEntry> entries)
        {
            if (expectedProject is not null && !_projectMatched)
                throw new PorterException(CodexText.Get("Markdown_ClaudeCwdMismatch"));
        }

        private bool MatchesProject(string? value) => value is not null &&
            expectedProject is not null && CodexPaths.Same(value, expectedProject);

        private static void AppendText(string? text, ConversationRole role, DateTimeOffset? timestamp, bool sidechain,
            List<ConversationEntry> entries)
        {
            if (string.IsNullOrWhiteSpace(text))
                return;
            entries.Add(new ConversationEntry(role, sidechain ? "[subagent]\n\n" + text : text, timestamp));
        }

        private void AddCall(JsonElement block, DateTimeOffset? timestamp, List<ConversationEntry> entries)
        {
            var name = MarkdownJson.Text(block, "name") ?? "Claude";
            var input = MarkdownJson.Property(block, "input");
            var path = MarkdownJson.Text(input, "file_path") ?? MarkdownJson.Text(input, "path") ??
                MarkdownJson.Text(input, "notebook_path");
            var detail = path ?? MarkdownJson.Text(input, "command") ?? MarkdownJson.Text(input, "cmd") ??
                MarkdownJson.Text(input, "pattern") ?? MarkdownJson.Text(input, "query");
            var id = MarkdownJson.Text(block, "id");
            if (id is not null)
                _calls[id] = name;
            var changes = path is not null &&
                (name.Equals("Edit", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("Write", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("MultiEdit", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("NotebookEdit", StringComparison.OrdinalIgnoreCase)) ? new[] { path } : null;
            entries.Add(new ConversationEntry(ConversationRole.ToolCall, "", timestamp, name, detail, changes));
        }

        private void AddResult(JsonElement block, DateTimeOffset? timestamp, List<ConversationEntry> entries)
        {
            var result = MarkdownJson.Property(block, "content");
            var id = MarkdownJson.Text(block, "tool_use_id");
            string? name = null;
            if (id is not null)
                _calls.Remove(id, out name);
            string? text = result.ValueKind switch
            {
                JsonValueKind.String => result.GetString(),
                JsonValueKind.Array => string.Join("\n", result.EnumerateArray().Select(part =>
                    MarkdownJson.Text(part, "type") switch
                    {
                        "text" => MarkdownJson.Text(part, "text"),
                        "image" => Image(part),
                        _ => null,
                    }).Where(part => !string.IsNullOrWhiteSpace(part))),
                _ => null,
            };
            if (!string.IsNullOrWhiteSpace(text))
                entries.Add(new ConversationEntry(ConversationRole.ToolResult, text, timestamp, name));
        }

        private static string Image(JsonElement block)
        {
            var source = MarkdownJson.Property(block, "source");
            var name = MarkdownJson.Text(block, "path") ?? MarkdownJson.Text(block, "name") ??
                MarkdownJson.Text(source, "path") ?? MarkdownJson.Text(source, "filename") ??
                MarkdownJson.Text(source, "name") ?? MarkdownJson.Text(source, "url") ?? CodexText.Get("Markdown_Attachment");
            return CodexText.Format("Markdown_ImagePlaceholder", MarkdownText.Preview(name, 220));
        }
    }
}

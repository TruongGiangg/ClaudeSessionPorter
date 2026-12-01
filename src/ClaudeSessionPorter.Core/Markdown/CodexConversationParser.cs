using System.Text.Json;

using ClaudeSessionPorter.Core.Codex;

namespace ClaudeSessionPorter.Core.Markdown;

internal sealed class CodexConversationParser : ConversationParser
{
    private enum Origin { Response, Legacy, Native }

    private sealed record Candidate(ConversationEntry Entry, Origin Origin);

    private readonly List<Candidate> _pending = [];
    private readonly Dictionary<string, string> _toolNames = new(StringComparer.Ordinal);
    private readonly HashSet<string> _changedFiles = new(StringComparer.OrdinalIgnoreCase);
    private bool _hasTurnBoundaries;

    internal override void Parse(JsonElement record, List<ConversationEntry> entries)
    {
        var payload = MarkdownJson.Property(record, "payload");
        var timestamp = MarkdownJson.Timestamp(record) ?? MarkdownJson.Timestamp(payload);
        switch (MarkdownJson.Text(record, "type"))
        {
            case "session_meta":
                Title = MarkdownJson.Text(payload, "title") ?? Title;
                Model = MarkdownJson.Text(payload, "model") ?? Model;
                break;
            case "turn_context":
                Model = MarkdownJson.Text(payload, "model") ?? Model;
                break;
            case "event_msg":
                ReadEvent(payload, timestamp, entries);
                break;
            case "response_item":
                ReadResponse(payload, timestamp, entries);
                break;
        }
    }

    internal override void Complete(List<ConversationEntry> entries) => Flush(entries);

    private void ReadEvent(JsonElement payload, DateTimeOffset? timestamp, List<ConversationEntry> entries)
    {
        switch (MarkdownJson.Text(payload, "type"))
        {
            case "task_started":
                _hasTurnBoundaries = true;
                Flush(entries);
                break;
            case "task_complete":
            case "turn_aborted":
                if (!_pending.Any(item => item.Entry.Role == ConversationRole.Assistant))
                {
                    AddMessage(ConversationRole.Assistant, MarkdownJson.Text(payload, "last_agent_message"),
                        Origin.Legacy, timestamp, entries);
                }

                _hasTurnBoundaries = true;
                Flush(entries);
                break;

            case "thread_settings_applied":
                Model = MarkdownJson.Text(MarkdownJson.Property(payload, "thread_settings"), "model") ?? Model;
                break;
            case "user_message":
                AddMessage(ConversationRole.User, LegacyUserText(payload), Origin.Legacy, timestamp, entries);
                break;
            case "agent_message":
                AddMessage(ConversationRole.Assistant, MarkdownJson.Text(payload, "message"),
                    Origin.Legacy, timestamp, entries);
                break;
            case "item_completed":
                ReadCompletedItem(MarkdownJson.Property(payload, "item"), timestamp, entries);
                break;
            case "exec_command_end":
                AddNativeTool("shell", OneLine(MarkdownJson.Property(payload, "command")),
                    FirstText(payload, "aggregated_output", "stdout", "stderr"), timestamp, origin: Origin.Legacy);
                break;
            case "patch_apply_end":
                ReadFileChange(payload, timestamp, Origin.Legacy);
                break;
            case "mcp_tool_call_end":
                var invocation = MarkdownJson.Property(payload, "invocation");
                var name = FirstText(invocation, "tool", "name") ?? "MCP";
                var (detail, files) = DescribeTool(name, MarkdownJson.Property(invocation, "arguments"));
                AddNativeTool(name, detail, ResultText(MarkdownJson.Property(payload, "result")),
                    timestamp, files, Origin.Legacy);
                break;
        }
    }

    private void ReadCompletedItem(JsonElement item, DateTimeOffset? timestamp, List<ConversationEntry> entries)
    {
        switch (MarkdownJson.Text(item, "type"))
        {
            case "UserMessage":
                AddMessage(ConversationRole.User, Content(MarkdownJson.Property(item, "content")),
                    Origin.Native, timestamp, entries);
                break;
            case "AgentMessage":
                AddMessage(ConversationRole.Assistant, Content(MarkdownJson.Property(item, "content")),
                    Origin.Native, timestamp, entries);
                break;
            case "CommandExecution":
                AddNativeTool("shell", OneLine(MarkdownJson.Property(item, "command")),
                    FirstText(item, "aggregated_output", "stdout", "stderr"), timestamp);
                break;
            case "FileChange":
                ReadFileChange(item, timestamp, Origin.Native);
                break;
            case "McpToolCall":
                var name = MarkdownJson.Text(item, "tool") ?? "MCP";
                var (detail, files) = DescribeTool(name, MarkdownJson.Property(item, "arguments"));
                AddNativeTool(name, detail, ResultText(MarkdownJson.Property(item, "result")), timestamp, files);
                break;
            case "ImageView":
                AddNativeTool("image", FirstText(item, "path"), null, timestamp);
                break;
            case "WebSearch":
                AddNativeTool("web_search", FirstText(item, "query"), ResultText(MarkdownJson.Property(item, "results")), timestamp);
                break;
        }
    }

    private void ReadResponse(JsonElement payload, DateTimeOffset? timestamp, List<ConversationEntry> entries)
    {
        var type = MarkdownJson.Text(payload, "type");
        switch (type)
        {
            case "message":
                switch (MarkdownJson.Text(payload, "role"))
                {
                    case "user":
                        var text = Content(MarkdownJson.Property(payload, "content"));
                        if (!IsEnvironmentContext(text))
                        {
                            AddMessage(ConversationRole.User, text, Origin.Response, timestamp, entries);
                        }

                        break;
                    case "assistant":
                        AddMessage(ConversationRole.Assistant, Content(MarkdownJson.Property(payload, "content")),
                            Origin.Response, timestamp, entries);
                        break;
                }

                break;
            case "function_call":
            case "custom_tool_call":
            case "tool_search_call":
                var name = MarkdownJson.Text(payload, "name") ?? (type == "tool_search_call" ? "tool_search" : "tool");
                if (MarkdownJson.Text(payload, "call_id") is { } callId)
                {
                    _toolNames[callId] = name;
                }

                var arguments = MarkdownJson.Property(payload, type == "custom_tool_call" ? "input" : "arguments");
                var (detail, files) = DescribeTool(name, arguments);
                AddTool(new ConversationEntry(ConversationRole.ToolCall, "", timestamp, name, detail, files), Origin.Response);
                break;
            case "function_call_output":
            case "custom_tool_call_output":
            case "tool_search_output":
                var resultName = MarkdownJson.Text(payload, "call_id") is { } outputId
                    ? _toolNames.GetValueOrDefault(outputId) : null;
                var result = type == "tool_search_output"
                    ? ToolSearchResult(MarkdownJson.Property(payload, "tools"))
                    : ResultText(MarkdownJson.Property(payload, "output"));
                if (!string.IsNullOrWhiteSpace(result))
                {
                    AddTool(new ConversationEntry(ConversationRole.ToolResult, result, timestamp,
                        resultName ?? MarkdownJson.Text(payload, "name")), Origin.Response);
                }

                break;
        }
    }

    private void AddMessage(ConversationRole role, string? text, Origin origin,
        DateTimeOffset? timestamp, List<ConversationEntry> entries)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        // Old rollouts without task boundary events place the next user's message after the prior turn's output.
        if (!_hasTurnBoundaries && role == ConversationRole.User &&
            _pending.Any(item => item.Entry.Role != ConversationRole.User))
        {
            Flush(entries);
        }

        _pending.Add(new Candidate(new ConversationEntry(role, text, timestamp), origin));
    }

    private void AddTool(ConversationEntry entry, Origin origin) => _pending.Add(new Candidate(entry, origin));

    private void AddNativeTool(string name, string? detail, string? result, DateTimeOffset? timestamp,
        IReadOnlyList<string>? files = null, Origin origin = Origin.Native)
    {
        AddTool(new ConversationEntry(ConversationRole.ToolCall, "", timestamp, name, detail, files), origin);
        if (!string.IsNullOrWhiteSpace(result))
        {
            AddTool(new ConversationEntry(ConversationRole.ToolResult, result, timestamp, name), origin);
        }
    }

    private void ReadFileChange(JsonElement item, DateTimeOffset? timestamp, Origin origin)
    {
        var changes = MarkdownJson.Property(item, "changes");
        if (changes.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        var files = new List<string>();
        foreach (var change in changes.EnumerateObject())
        {
            if (!string.IsNullOrWhiteSpace(change.Name))
            {
                files.Add(change.Name);
            }

            if (MarkdownJson.Text(change.Value, "move_path") is { Length: > 0 } moved)
            {
                files.Add(moved);
            }
        }

        var status = MarkdownJson.Text(item, "status");
        var success = MarkdownJson.Property(item, "success");
        var applied = status is not ("failed" or "declined" or "pending" or "in_progress") &&
            success.ValueKind != JsonValueKind.False;
        if (applied)
        {
            _changedFiles.UnionWith(files);
        }

        AddNativeTool("apply_patch", files.FirstOrDefault(), FirstText(item, "stdout", "stderr"),
            timestamp, applied ? files : null, origin);
    }

    private void Flush(List<ConversationEntry> entries)
    {
        if (_pending.Count == 0)
        {
            return;
        }

        var preferred = _pending.GroupBy(item => PreferenceKey(item.Entry))
            .ToDictionary(group => group.Key, group => group.Max(Preference));
        foreach (var candidate in _pending)
        {
            var entry = candidate.Entry;
            var key = PreferenceKey(entry);
            if (Preference(candidate) != preferred[key])
            {
                continue;
            }

            // Native FileChange events can add paths even when the corresponding response call is selected.
            if (key is (ConversationRole.ToolCall, "apply_patch") && _changedFiles.Count > 0)
            {
                entry = entry with
                {
                    ChangedFiles = (entry.ChangedFiles ?? []).Concat(_changedFiles).Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
                };
                _changedFiles.Clear();
            }

            entries.Add(entry);
        }

        _pending.Clear();
        _toolNames.Clear();
        _changedFiles.Clear();
    }

    private static int Preference(Candidate candidate) => candidate.Entry.Role is ConversationRole.User or ConversationRole.Assistant
        ? (int)candidate.Origin
        : candidate.Origin == Origin.Response ? 3 : (int)candidate.Origin;

    private static (ConversationRole Role, string? ToolFamily) PreferenceKey(ConversationEntry entry)
    {
        if (entry.Role is ConversationRole.User or ConversationRole.Assistant)
        {
            return (entry.Role, null);
        }

        var name = entry.ToolName?.ToLowerInvariant();
        if (name?.StartsWith("functions.", StringComparison.Ordinal) == true)
        {
            name = name["functions.".Length..];
        }

        var family = name switch
        {
            "exec" or "shell_command" or "exec_command" or "command_execution" or "commandexecution" => "shell",
            "filechange" or "file_change" or "patch_apply" => "apply_patch",
            "view_image" or "image_view" or "imageview" => "image",
            "search_web" or "websearch" => "web_search",
            _ => name,
        };
        return (entry.Role, family);
    }

    private static string? LegacyUserText(JsonElement payload)
    {
        var items = new List<string>();
        if (FirstText(payload, "message", "text") is { } text)
        {
            items.Add(text);
        }

        foreach (var key in new[] { "images", "local_images" })
        {
            var images = MarkdownJson.Property(payload, key);
            if (images.ValueKind == JsonValueKind.Array)
            {
                items.AddRange(images.EnumerateArray().Select(image => ImageLabel(
                    image.ValueKind == JsonValueKind.String ? image.GetString() : FirstText(image, "path", "image_url", "url"))));
            }
        }

        return string.Join("\n", items);
    }

    private static string? Content(JsonElement content)
    {
        if (content.ValueKind == JsonValueKind.String)
        {
            return content.GetString();
        }

        if (content.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        var lines = new List<string>();
        foreach (var block in content.EnumerateArray())
        {
            switch (MarkdownJson.Text(block, "type")?.ToLowerInvariant())
            {
                case "text":
                case "input_text":
                case "output_text":
                    if (MarkdownJson.Text(block, "text") is { } text)
                    {
                        lines.Add(text);
                    }

                    break;
                case "image":
                case "input_image":
                case "output_image":
                case "local_image":
                    lines.Add(ImageLabel(FirstText(block, "path", "image_url", "url", "name")));
                    break;
            }
        }

        return string.Join("\n", lines);
    }

    private static string ImageLabel(string? location)
    {
        if (string.IsNullOrWhiteSpace(location) || location.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            return CodexText.Format("Markdown_ImagePlaceholder", CodexText.Get("Markdown_Attachment"));
        }

        if (Uri.TryCreate(location, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
        {
            location = Path.GetFileName(uri.AbsolutePath);
        }

        return CodexText.Format("Markdown_ImagePlaceholder", string.IsNullOrWhiteSpace(location) ? CodexText.Get("Markdown_Attachment") : location);
    }

    private static bool IsEnvironmentContext(string? text) =>
        text?.Trim() is { } value && value.StartsWith("<environment_context>", StringComparison.Ordinal)
        && value.EndsWith("</environment_context>", StringComparison.Ordinal);

    private static string? ResultText(JsonElement output) => output.ValueKind switch
    {
        JsonValueKind.String or JsonValueKind.Array => Content(output),
        JsonValueKind.Object => Content(MarkdownJson.Property(output, "content")) ?? output.GetRawText(),
        _ => null,
    };

    private static string? ToolSearchResult(JsonElement tools) => tools.ValueKind == JsonValueKind.Array
        ? string.Join(", ", tools.EnumerateArray().Select(tool => FirstText(tool, "name", "namespace"))
            .Where(name => !string.IsNullOrWhiteSpace(name)))
        : null;

    private static (string? Detail, IReadOnlyList<string>? Files) DescribeTool(string name, JsonElement arguments)
    {
        if (arguments.ValueKind == JsonValueKind.String && arguments.GetString() is { } raw)
        {
            if (name.Equals("apply_patch", StringComparison.OrdinalIgnoreCase))
            {
                var files = PatchFiles(raw);
                return (files.FirstOrDefault(), files);
            }

            if (raw.TrimStart().StartsWith('{'))
            {
                try
                {
                    using var json = JsonDocument.Parse(raw);
                    return DescribeObject(name, json.RootElement);
                }
                catch (JsonException)
                {
                    // A custom tool's input can be source code or another non-JSON text format.
                }
            }

            return (raw.Split('\n', 2)[0], null);
        }

        return DescribeObject(name, arguments);
    }

    private static (string? Detail, IReadOnlyList<string>? Files) DescribeObject(string name, JsonElement arguments)
    {
        if (name.Equals("apply_patch", StringComparison.OrdinalIgnoreCase) &&
            FirstText(arguments, "patch", "input") is { } patch)
        {
            var files = PatchFiles(patch);
            return (files.FirstOrDefault(), files);
        }

        var path = FirstText(arguments, "file_path", "path", "output_path")
            ?? FirstText(MarkdownJson.Property(arguments, "target"), "path");
        var detail = path ?? OneLine(MarkdownJson.Property(arguments, "cmd"))
            ?? OneLine(MarkdownJson.Property(arguments, "command"))
            ?? FirstText(arguments, "query", "pattern", "url", "code");
        IReadOnlyList<string>? changed = path is not null
            && name.ToLowerInvariant() is "edit" or "write" or "edit_file" or "write_file" or "replace_file" or "create_file"
                ? [path] : null;
        return (detail, changed);
    }

    private static IReadOnlyList<string> PatchFiles(string patch)
    {
        string[] markers = ["*** Add File: ", "*** Update File: ", "*** Delete File: ", "*** Move to: "];
        var files = new List<string>();
        using var lines = new StringReader(patch);
        while (lines.ReadLine() is { } line)
        {
            var marker = markers.FirstOrDefault(prefix => line.StartsWith(prefix, StringComparison.Ordinal));
            if (marker is not null && line[marker.Length..].Trim() is { Length: > 0 } path)
            {
                files.Add(path);
            }
        }

        return files.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }

    private static string? OneLine(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString(),
        JsonValueKind.Array => string.Join(" ", value.EnumerateArray()
            .Where(part => part.ValueKind == JsonValueKind.String).Select(part => part.GetString())),
        _ => null,
    };

    private static string? FirstText(JsonElement obj, params string[] keys) =>
        keys.Select(key => MarkdownJson.Text(obj, key)).FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));
}

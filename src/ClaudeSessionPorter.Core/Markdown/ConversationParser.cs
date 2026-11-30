
using System.Globalization;
using System.Text.Json;

namespace ClaudeSessionPorter.Core.Markdown;

internal sealed record MarkdownSource(string ProjectPath, string? Title, string? Model,
    IReadOnlyList<MarkdownTranscript> Transcripts);

internal sealed record MarkdownTranscript(string Path, ConversationParser Parser, string? SubagentName = null);

internal enum ConversationRole { User, Assistant, ToolCall, ToolResult }

internal sealed record ConversationEntry(ConversationRole Role, string Text, DateTimeOffset? Timestamp = null,
    string? ToolName = null, string? ToolDetail = null, IReadOnlyList<string>? ChangedFiles = null);

internal abstract class ConversationParser
{
    internal string? Title { get; private protected set; }

    internal string? Model { get; private protected set; }

    internal abstract void Parse(JsonElement record, List<ConversationEntry> entries);

    internal virtual void Complete(List<ConversationEntry> entries) { }
}

internal static class MarkdownJson
{
    internal static JsonElement Property(JsonElement element, string name) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(name, out var property) ? property : default;

    internal static string? Text(JsonElement element, string name)
    {
        var value = Property(element, name);
        return value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    }

    internal static DateTimeOffset? Timestamp(JsonElement element) =>
        DateTimeOffset.TryParse(Text(element, "timestamp"), CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal, out var date) ? date : null;
}

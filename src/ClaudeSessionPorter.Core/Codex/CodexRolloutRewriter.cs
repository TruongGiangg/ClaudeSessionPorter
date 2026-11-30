
using System.Text.Json;
using ClaudeSessionPorter.Core.Shared;
using ClaudeSessionPorter.Core.Shared.Contracts;
using ClaudeSessionPorter.Core.Shared.Packaging;

namespace ClaudeSessionPorter.Core.Codex;

internal sealed class CodexPathMapping
{
    private readonly PathMapper _mapper;

    internal CodexPathMapping(IEnumerable<PathMapping> mappings)
    {
        _mapper = new PathMapper(mappings.Select(m =>
            new PathMapping(CodexPaths.OrdinaryPath(m.SourcePrefix), CodexPaths.OrdinaryPath(m.TargetPrefix))));
    }

    internal string? Map(string value)
    {
        var mapped = _mapper.MapOrNull(CodexPaths.OrdinaryPath(value));
        return mapped is null ? null : CodexPaths.PreservePrefix(value, mapped);
    }

    internal bool Remaining(string value)
    {
        var ordinary = CodexPaths.Normalize(value);
        return _mapper.Mappings.Any(m => !CodexPaths.Same(m.Source, m.Target)
            && CodexPaths.Under(ordinary, m.Source) && !CodexPaths.Under(ordinary, m.Target));
    }
}

internal sealed record CodexRewrite(byte[] Bytes, int Malformed, int Unmapped, int Remaining);

internal static class CodexRolloutRewriter
{
    private static readonly HashSet<string> Paths = new(StringComparer.Ordinal)
    {
        "session_meta.payload.cwd",
        "session_meta.payload.runtime_workspace_roots[]",
        "turn_context.payload.cwd",
        "turn_context.payload.workspace_roots[]",
        "event_msg.payload.thread_settings.cwd",
        "event_msg.payload.thread_settings.runtime_workspace_roots[]",
        "world_state.payload.state.environments.environments.local.cwd",
    };

    private static readonly HashSet<string> IdentityFields = new(StringComparer.Ordinal)
    {
        "session_meta.payload.id",
        "session_meta.payload.session_id",
        "session_meta.payload.parent_thread_id",
        "session_meta.payload.forked_from_id",
        "session_meta.payload.source.subagent.thread_spawn.parent_thread_id",
        "session_meta.payload.source.subagent.thread_spawn.thread_id",
        "session_meta.payload.attached_thread.parent_thread_id",
        "session_meta.payload.attached_thread.thread_id",
        "session_meta.payload.history_base.thread_id",
        "session_meta.payload.history_base.parent_thread_id",
        "turn_context.payload.thread_id",
        "turn_context.payload.session_id",
        "event_msg.payload.thread_id",
        "event_msg.payload.session_id",
        "event_msg.payload.parent_thread_id",
        "event_msg.payload.sender_thread_id",
        "event_msg.payload.receiver_thread_id",
        "event_msg.payload.child_thread_id",
        "event_msg.payload.new_thread_id",
        "event_msg.payload.receiver_thread_ids[]",
        "event_msg.payload.thread_ids[]",
        "event_msg.payload.item.thread_id",
        "event_msg.payload.item.receiver_thread_ids[]",
        "event_msg.payload.item.sender_thread_id",
        "event_msg.payload.item.receiver_thread_id",
        "inter_agent_communication_metadata.payload.sender_thread_id",
        "inter_agent_communication_metadata.payload.receiver_thread_id",
        "inter_agent_communication_metadata.payload.thread_id",
    };

    private static readonly HashSet<string> PathPrefixes = WithPrefixes(Paths);
    private static readonly HashSet<string> IdentityPrefixes = WithPrefixes(IdentityFields);

    private static HashSet<string> WithPrefixes(IEnumerable<string> fields)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        foreach (var field in fields)
        {
            result.Add(field);
            for (var i = 0; i < field.Length; i++)
            {
                if (field[i] is '.' or '[')
                    result.Add(field[..i]);
            }
        }
        return result;
    }

    internal static CodexRewrite Rewrite(byte[] content, CodexPathMapping? mapping,
        IReadOnlyDictionary<string, string>? ids, CancellationToken ct, bool inspectOnly = false)
    {
        using var output = new MemoryStream(content.Length);
        var offset = 0;
        int malformed = 0, remaining = 0, unmapped = 0;
        while (offset < content.Length)
        {
            ct.ThrowIfCancellationRequested();
            var newline = Array.IndexOf(content, (byte)'\n', offset);
            var length = newline < 0 ? content.Length - offset : newline - offset + 1;
            var line = content.AsSpan(offset, length);
            var bom = offset == 0 && line.StartsWith("\uFEFF"u8) ? 3 : 0;
            var replacements = new List<(int Start, int Length, byte[] Bytes)>();
            int lineUnmapped = 0, lineRemaining = 0;
            try
            {
                var reader = new Utf8JsonReader(line[bom..]);
                if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
                    throw new JsonException();
                var eventType = FindEventType(reader);
                Scan(ref reader, eventType ?? "", mapping, ids, replacements, ref lineUnmapped, ref lineRemaining, inspectOnly);
                if (reader.Read())
                    throw new JsonException();
                unmapped += lineUnmapped;
                remaining += lineRemaining;
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException)
            {
                malformed++;
                replacements.Clear();
            }

            var written = 0;
            foreach (var replacement in replacements)
            {
                var start = replacement.Start + bom;
                output.Write(line[written..start]);
                output.Write(replacement.Bytes);
                written = start + replacement.Length;
            }
            output.Write(line[written..]);
            offset += length;
        }
        return new CodexRewrite(output.ToArray(), malformed, unmapped, remaining);
    }

    private static string? FindEventType(Utf8JsonReader reader)
    {
        string? type = null;
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            var isType = reader.ValueTextEquals("type"u8);
            if (!reader.Read())
                throw new JsonException();
            if (isType)
                type = reader.TokenType == JsonTokenType.String ? reader.GetString() : null;
            reader.Skip();
        }
        return type;
    }

    private static void Scan(ref Utf8JsonReader reader, string field, CodexPathMapping? mapping,
        IReadOnlyDictionary<string, string>? ids, List<(int Start, int Length, byte[] Bytes)> replacements,
        ref int unmapped, ref int remaining, bool inspectOnly)
    {
        if (!(mapping is not null && PathPrefixes.Contains(field)) && !(ids is not null && IdentityPrefixes.Contains(field)))
        {
            reader.Skip();
            return;
        }

        if (reader.TokenType == JsonTokenType.StartObject)
        {
            while (reader.Read() && reader.TokenType != JsonTokenType.EndObject)
            {
                var name = reader.GetString() ?? "";
                if (!reader.Read())
                    throw new JsonException();
                if (name.IndexOfAny(['.', '[', ']']) >= 0)
                    reader.Skip();
                else
                    Scan(ref reader, field + "." + name, mapping, ids, replacements, ref unmapped, ref remaining, inspectOnly);
            }
        }
        else if (reader.TokenType == JsonTokenType.StartArray)
        {
            while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
                Scan(ref reader, field + "[]", mapping, ids, replacements, ref unmapped, ref remaining, inspectOnly);
        }
        else if (reader.TokenType == JsonTokenType.String)
        {
            string? replacement = null;
            if (mapping is not null && Paths.Contains(field))
            {
                var value = reader.GetString() ?? "";
                replacement = mapping.Map(value);
                if (replacement is null && CodexPaths.IsAbsolute(value))
                    unmapped++;
                if (mapping.Remaining(inspectOnly ? value : replacement ?? value))
                    remaining++;
                if (replacement == value)
                    replacement = null;
            }
            else if (ids is not null && IdentityFields.Contains(field))
            {
                ids.TryGetValue(reader.GetString() ?? "", out replacement);
            }

            if (!inspectOnly && replacement is not null)
            {
                replacements.Add(((int)reader.TokenStartIndex, reader.ValueSpan.Length + 2,
                    JsonSerializer.SerializeToUtf8Bytes(replacement, PackageJson.Options)));
            }
        }
    }

    internal static bool HasResumeSettingsAfter(byte[] local, int commonLines)
    {
        foreach (var line in TranscriptComparer.SplitLines(local).Skip(commonLines))
        {
            try
            {
                using var json = JsonDocument.Parse(line);
                var record = json.RootElement;
                if (CodexRolloutCodec.Text(record, "type") == "event_msg" && record.TryGetProperty("payload", out var payload)
                    && CodexRolloutCodec.Text(payload, "type") == "thread_settings_applied")
                    return true;
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException)
            {
                // A malformed line cannot establish that Codex appended a resume event.
            }
        }
        return false;
    }
}

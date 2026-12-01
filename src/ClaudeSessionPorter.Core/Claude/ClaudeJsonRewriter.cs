using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using ClaudeSessionPorter.Core.Shared;
using ClaudeSessionPorter.Core.Shared.Localization;

namespace ClaudeSessionPorter.Core.Claude;

/// <summary>Result of rewriting a JSONL transcript.</summary>
/// <param name="Bytes">New content.</param>
/// <param name="ChangedLines">Lines in which at least one value was replaced.</param>
/// <param name="MalformedLines">Lines that could not be read as JSON (kept byte-for-byte).</param>
/// <param name="UnmappedPaths">Absolute paths in path fields that no mapping covers (left unchanged).</param>
public sealed record JsonlRewriteResult(byte[] Bytes, int ChangedLines, int MalformedLines, IReadOnlySet<string> UnmappedPaths);

/// <summary>
/// Rewrites path metadata for another machine.
/// Transcripts: only the string values of top-level path fields are replaced, in place on the raw bytes, so the
/// rest of every line (chat content, escapes, emoji) stays byte-identical and a session that travels A→B→A still
/// compares as a prefix. Sidebar entries (metadata only): every string value that starts with a mapped path.
/// </summary>
public static class ClaudeJsonRewriter
{
    /// <summary>Top-level transcript fields holding absolute paths (verified on 24 projects, Claude Code 2.1.330).</summary>
    public static readonly string[] TranscriptPathFields = ["cwd", "relocatedCwd", "trackingPath", "path"];

    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = false,
    };

    /// <summary>
    /// Rewrites a transcript. <paramref name="sessionIdChange"/> (old → new) is applied to the top-level
    /// <c>sessionId</c> when a diverged session is imported as a copy.
    /// </summary>
    public static JsonlRewriteResult RewriteTranscript(byte[] content, PathMapper mapper, (string Old, string New)? sessionIdChange)
    {
        using var output = new MemoryStream(content.Length + 1024);
        var unmapped = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int changed = 0, malformed = 0, start = 0;
        for (var i = 0; i <= content.Length; i++)
        {
            var atEnd = i == content.Length;
            if (!atEnd && content[i] != (byte)'\n')
            {
                continue;
            }

            var lineEnd = atEnd ? i : i + 1; // include '\n'
            if (lineEnd > start)
            {
                var raw = new ReadOnlySpan<byte>(content, start, lineEnd - start);
                var bodyLength = TrimTerminator(raw).Length;
                var replacements = bodyLength == 0
                    ? null
                    : FindReplacements(raw[..bodyLength], mapper, sessionIdChange, unmapped, ref malformed);
                if (replacements is null || replacements.Count == 0)
                {
                    output.Write(raw);
                }
                else
                {
                    changed++;
                    var pos = 0;
                    foreach (var (offset, length, value) in replacements)
                    {
                        output.Write(raw[pos..offset]);
                        output.Write(value);
                        pos = offset + length;
                    }

                    output.Write(raw[pos..]);
                }
            }

            start = lineEnd;
        }

        return new JsonlRewriteResult(output.ToArray(), changed, malformed, unmapped);
    }

    /// <summary>Counts top-level transcript path fields still under a source prefix (post-import check).</summary>
    public static int CountRemainingSourcePaths(byte[] content, PathMapper mapper)
    {
        var count = 0;
        foreach (var line in TranscriptComparer.SplitLines(content))
        {
            foreach (var (_, value) in ReadTopLevelStrings(line.Span, TranscriptPathFields))
            {
                if (mapper.IsUnderSource(value))
                {
                    count++;
                }
            }
        }

        return count;
    }

    /// <summary>
    /// Rewrites a <c>local_*.json</c> sidebar entry: maps every path-like string, swaps CLI session ids,
    /// optionally sets a new local id and appends a title suffix. Throws <see cref="JsonException"/> when the
    /// entry cannot be read (callers skip it with a warning).
    /// </summary>
    public static byte[] RewriteDesktopEntry(byte[] json, PathMapper mapper, (string Old, string New)? cliSessionIdChange, string? newLocalId, string? titleSuffix)
    {
        JsonObject root;
        try
        {
            root = JsonNode.Parse(json) as JsonObject ?? throw new JsonException(CoreText.Get("Sidebar_NotObject"));
            MapStrings(root, mapper, cliSessionIdChange);
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            // Duplicate keys or invalid UTF-16 in the source file.
            throw new JsonException(CoreText.Format("Sidebar_Unreadable", ex.Message), ex);
        }

        if (newLocalId is not null)
        {
            root["sessionId"] = newLocalId;
        }

        if (titleSuffix is not null && root["title"] is JsonValue t && t.TryGetValue<string>(out var title))
        {
            root["title"] = title + titleSuffix;
        }

        return JsonSerializer.SerializeToUtf8Bytes(root, WriteOptions);
    }

    /// <summary>Counts string values in a sidebar entry still under a source prefix.</summary>
    public static int CountRemainingSourcePathsInDesktopEntry(byte[] json, PathMapper mapper)
    {
        var count = 0;
        var reader = new Utf8JsonReader(json);
        try
        {
            while (reader.Read())
            {
                if (reader.TokenType == JsonTokenType.String && mapper.IsUnderSource(reader.GetString()!))
                {
                    count++;
                }
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            // Written by this tool from valid JSON; nothing more to count.
        }

        return count;
    }

    /// <summary>Minimal sidebar entry for a session that only exists in the CLI (experimental).</summary>
    public static byte[] CreateMinimalDesktopEntry(string localId, string cliSessionId, string cwd, string title, DateTimeOffset createdAt, DateTimeOffset lastActivity, string? model)
    {
        var o = new JsonObject
        {
            ["sessionId"] = localId,
            ["cliSessionId"] = cliSessionId,
            ["cwd"] = cwd,
            ["originCwd"] = cwd,
            ["createdAt"] = createdAt.ToUnixTimeMilliseconds(),
            ["lastActivityAt"] = lastActivity.ToUnixTimeMilliseconds(),
            ["isArchived"] = false,
            ["title"] = title,
            ["titleSource"] = "auto",
        };
        if (model is not null)
        {
            o["model"] = model;
        }

        return JsonSerializer.SerializeToUtf8Bytes(o, WriteOptions);
    }

    /// <summary>
    /// Byte ranges (offset of the opening quote, raw token length incl. quotes, new encoded token) to replace in
    /// one line. Null for unreadable lines (kept as-is and counted as malformed).
    /// </summary>
    private static List<(int Offset, int Length, byte[] Value)>? FindReplacements(
        ReadOnlySpan<byte> line, PathMapper mapper, (string Old, string New)? idChange, HashSet<string> unmapped, ref int malformed)
    {
        var result = new List<(int, int, byte[])>();
        try
        {
            var reader = new Utf8JsonReader(line);
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
            {
                return null;
            }

            while (reader.Read())
            {
                if (reader.CurrentDepth != 1 || reader.TokenType != JsonTokenType.PropertyName)
                {
                    continue;
                }

                var isPath = IsAny(ref reader, TranscriptPathFields);
                var isSessionId = idChange is not null && reader.ValueTextEquals("sessionId"u8);
                if (!reader.Read())
                {
                    break;
                }

                if (reader.TokenType != JsonTokenType.String || !(isPath || isSessionId))
                {
                    continue;
                }

                var value = reader.GetString()!;
                string? replacement = null;
                if (isPath)
                {
                    if (mapper.TryMap(value, out var mapped))
                    {
                        replacement = mapped;
                    }
                    else if (mapper.MapOrNull(value) is null && LooksAbsolute(value))
                    {
                        unmapped.Add(value);
                    }
                }
                else if (string.Equals(value, idChange!.Value.Old, StringComparison.OrdinalIgnoreCase))
                {
                    replacement = idChange.Value.New;
                }

                if (replacement is not null)
                {
                    var tokenLength = reader.ValueSpan.Length + 2; // raw (escaped) bytes + quotes
                    result.Add(((int)reader.TokenStartIndex, tokenLength, JsonSerializer.SerializeToUtf8Bytes(replacement, WriteOptions)));
                }
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            // Not JSON, truncated, or invalid UTF-16 escapes: keep the line untouched.
            malformed++;
            return null;
        }

        return result;
    }

    /// <summary>Reads selected top-level string properties of one JSON line; unreadable lines yield nothing.</summary>
    private static List<(string Name, string Value)> ReadTopLevelStrings(ReadOnlySpan<byte> line, string[] names)
    {
        var found = new List<(string, string)>();
        try
        {
            var reader = new Utf8JsonReader(line);
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
            {
                return found;
            }

            while (reader.Read())
            {
                if (reader.CurrentDepth != 1 || reader.TokenType != JsonTokenType.PropertyName || !IsAny(ref reader, names))
                {
                    continue;
                }

                var name = reader.GetString()!;
                if (reader.Read() && reader.TokenType == JsonTokenType.String)
                {
                    found.Add((name, reader.GetString()!));
                }
            }
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            // Unreadable line: nothing to report.
        }

        return found;
    }

    private static bool IsAny(ref Utf8JsonReader reader, string[] names)
    {
        foreach (var n in names)
        {
            if (reader.ValueTextEquals(n))
            {
                return true;
            }
        }

        return false;
    }

    private static bool LooksAbsolute(string value) =>
        value.Length >= 3 && (value[1] == ':' || value.StartsWith(@"\\", StringComparison.Ordinal));

    private static void MapStrings(JsonNode node, PathMapper mapper, (string Old, string New)? idChange)
    {
        switch (node)
        {
            case JsonObject o:
                foreach (var key in o.Select(kv => kv.Key).ToList())
                {
                    var child = o[key];
                    if (child is JsonValue v && v.TryGetValue<string>(out var s))
                    {
                        o[key] = MapValue(s, mapper, idChange);
                    }
                    else if (child is not null)
                    {
                        MapStrings(child, mapper, idChange);
                    }
                }

                break;
            case JsonArray a:
                for (var i = 0; i < a.Count; i++)
                {
                    var child = a[i];
                    if (child is JsonValue v && v.TryGetValue<string>(out var s))
                    {
                        a[i] = MapValue(s, mapper, idChange);
                    }
                    else if (child is not null)
                    {
                        MapStrings(child, mapper, idChange);
                    }
                }

                break;
        }
    }

    private static string MapValue(string s, PathMapper mapper, (string Old, string New)? idChange)
    {
        if (idChange is { } c && string.Equals(s, c.Old, StringComparison.OrdinalIgnoreCase))
        {
            return c.New;
        }

        return mapper.TryMap(s, out var mapped) ? mapped : s;
    }

    private static ReadOnlySpan<byte> TrimTerminator(ReadOnlySpan<byte> raw)
    {
        var end = raw.Length;
        if (end > 0 && raw[end - 1] == (byte)'\n')
        {
            end--;
        }

        if (end > 0 && raw[end - 1] == (byte)'\r')
        {
            end--;
        }

        return raw[..end];
    }
}

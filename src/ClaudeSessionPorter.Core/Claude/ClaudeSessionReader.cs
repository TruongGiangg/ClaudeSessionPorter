using System.Text;
using System.Text.Json;
using ClaudeSessionPorter.Core.Shared;

namespace ClaudeSessionPorter.Core.Claude;

/// <summary>Summary of one Claude Code transcript (<c>&lt;sessionId&gt;.jsonl</c>).</summary>
/// <param name="SessionId">File name without extension.</param>
/// <param name="TranscriptPath">Absolute path of the jsonl.</param>
/// <param name="CustomTitle">Last <c>custom-title</c> record, if any.</param>
/// <param name="LastPrompt">Last <c>last-prompt</c> record, if any.</param>
/// <param name="FirstTimestamp">Earliest record timestamp.</param>
/// <param name="LastTimestamp">Latest record timestamp.</param>
/// <param name="LineCount">Complete lines.</param>
/// <param name="MalformedLines">Lines that are not valid JSON (kept as is on import).</param>
/// <param name="Versions">Claude Code versions in <c>version</c> fields.</param>
/// <param name="ProjectPathCandidates">Distinct <c>cwd</c>/<c>relocatedCwd</c> values, most recent last.</param>
/// <param name="Model">Last assistant model.</param>
public sealed record ClaudeSessionScan(
    string SessionId,
    string TranscriptPath,
    string? CustomTitle,
    string? LastPrompt,
    DateTimeOffset? FirstTimestamp,
    DateTimeOffset? LastTimestamp,
    int LineCount,
    int MalformedLines,
    IReadOnlyList<string> Versions,
    IReadOnlyList<string> ProjectPathCandidates,
    string? Model);

/// <summary>Parses Claude Code transcripts. Read-only, tolerant to unknown record types.</summary>
public static class ClaudeSessionReader
{
    public static async Task<ClaudeSessionScan> ScanAsync(string transcriptPath, CancellationToken cancellationToken)
    {
        var lines = await SharedFileReader.ReadCompleteLinesAsync(transcriptPath, cancellationToken).ConfigureAwait(false);
        return Scan(transcriptPath, lines.Bytes);
    }

    public static ClaudeSessionScan Scan(string transcriptPath, byte[] content)
    {
        string? customTitle = null, lastPrompt = null, model = null;
        DateTimeOffset? first = null, last = null;
        int lineCount = 0, malformed = 0;
        var versions = new List<string>();
        var candidates = new List<string>();

        foreach (var line in EnumerateLines(content))
        {
            lineCount++;
            if (line.Length == 0)
            {
                continue;
            }

            JsonDocument doc;
            try
            {
                doc = JsonDocument.Parse(line);
            }
            catch (JsonException)
            {
                malformed++;
                continue;
            }

            using (doc)
            try
            {
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var type = GetString(root, "type");
                switch (type)
                {
                    case "custom-title":
                        customTitle = GetString(root, "customTitle") ?? customTitle;
                        break;
                    case "last-prompt":
                        lastPrompt = GetString(root, "lastPrompt") ?? lastPrompt;
                        break;
                    case "relocated":
                        AddCandidate(candidates, GetString(root, "relocatedCwd"));
                        break;
                    case "assistant":
                        if (root.TryGetProperty("message", out var msg) && msg.ValueKind == JsonValueKind.Object)
                        {
                            model = GetString(msg, "model") ?? model;
                        }

                        break;
                }

                AddCandidate(candidates, GetString(root, "cwd"));

                var version = GetString(root, "version");
                if (version is not null && !versions.Contains(version))
                {
                    versions.Add(version);
                }

                if (GetString(root, "timestamp") is { } ts && DateTimeOffset.TryParse(ts, out var t))
                {
                    if (first is null || t < first)
                    {
                        first = t;
                    }

                    if (last is null || t > last)
                    {
                        last = t;
                    }
                }
            }
            catch (InvalidOperationException)
            {
                // Invalid UTF-16 escape (e.g. a lone surrogate) inside a value we read: treat the line as malformed.
                malformed++;
            }
        }

        return new ClaudeSessionScan(
            Path.GetFileNameWithoutExtension(transcriptPath),
            transcriptPath,
            customTitle,
            lastPrompt,
            first,
            last,
            lineCount,
            malformed,
            versions,
            candidates,
            model);
    }

    /// <summary>Splits on '\n', strips a trailing '\r'. Content is expected to end with '\n'.</summary>
    public static IEnumerable<ReadOnlyMemory<byte>> EnumerateLines(byte[] content)
    {
        var start = 0;
        for (var i = 0; i < content.Length; i++)
        {
            if (content[i] != (byte)'\n')
            {
                continue;
            }

            var end = i > start && content[i - 1] == (byte)'\r' ? i - 1 : i;
            yield return new ReadOnlyMemory<byte>(content, start, end - start);
            start = i + 1;
        }
    }

    /// <summary>Keeps one entry per path (case-insensitive) and moves a repeated path to the end (= most recent).</summary>
    private static void AddCandidate(List<string> candidates, string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return;
        }

        var existing = candidates.FindIndex(c => PathText.AreEqual(c, path));
        if (existing >= 0)
        {
            if (existing == candidates.Count - 1)
            {
                return; // already the most recent
            }

            candidates.RemoveAt(existing);
        }

        candidates.Add(path);
    }

    private static string? GetString(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    /// <summary>Short one-line title from a prompt.</summary>
    public static string Shorten(string text, int max = 80)
    {
        var oneLine = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            oneLine.Append(char.IsWhiteSpace(c) ? ' ' : c);
        }

        var s = oneLine.ToString().Trim();
        while (s.Contains("  ", StringComparison.Ordinal))
        {
            s = s.Replace("  ", " ", StringComparison.Ordinal);
        }

        return s.Length <= max ? s : s[..(max - 1)].TrimEnd() + "…";
    }
}

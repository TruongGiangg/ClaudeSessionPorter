
using System.Text.Json;
using System.Text.RegularExpressions;
using ClaudeSessionPorter.Core.Shared;
using ClaudeSessionPorter.Core.Shared.Contracts;
using ZstdSharp;

namespace ClaudeSessionPorter.Core.Codex;

internal sealed record CodexRolloutName(string FileName, string Id, string Date, bool Compressed)
{
    private static readonly Regex Pattern = new(
        @"^rollout-(?<date>[0-9]{4}-[0-9]{2}-[0-9]{2})T[0-9]{2}-[0-9]{2}-[0-9]{2}-(?<id>[0-9a-fA-F-]{36})\.jsonl(?<zst>\.zst)?$",
        RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    internal static CodexRolloutName? Parse(string name)
    {
        var match = Pattern.Match(name);
        if (!match.Success || !Guid.TryParseExact(match.Groups["id"].Value, "D", out var id) ||
            !DateOnly.TryParseExact(match.Groups["date"].Value, "yyyy-MM-dd",
                System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out _))
            return null;
        return new CodexRolloutName(name, id.ToString(), match.Groups["date"].Value, match.Groups["zst"].Success);
    }

    internal string PathIn(string directory, string id, bool archived = false)
    {
        var file = FileName.Replace(Id, id, StringComparison.OrdinalIgnoreCase);
        return archived ? Path.Combine(directory, file)
            : Path.Combine(directory, Date[..4], Date.Substring(5, 2), Date.Substring(8, 2), file);
    }
}

internal sealed record CodexRolloutMetadata(string Id, string Cwd, string CliVersion, string? ParentId);

internal static class CodexRolloutCodec
{
    internal const int MaxRolloutBytes = 512 * 1024 * 1024;
    internal const long MaxMergeBytes = 1024L * 1024 * 1024;

    internal static bool IsCompressed(string path) => path.EndsWith(".zst", StringComparison.OrdinalIgnoreCase);

    internal static async Task<byte[]> DecodeAsync(byte[] stored, bool compressed, CancellationToken ct)
    {
        if (!compressed)
            return stored;
        try
        {
            using var source = new MemoryStream(stored, writable: false);
            using var decoder = new DecompressionStream(source);
            return await ReadBytesAsync(decoder, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is ZstdException or InvalidDataException or IOException)
        {
            throw new PorterException("Không giải nén được rollout Codex.", ex);
        }
    }

    internal static async Task<byte[]> ReadStoredAsync(string path, CancellationToken ct)
    {
        await using var stream = SharedFileReader.OpenRead(path);
        if (stream.Length > MaxRolloutBytes)
            throw RolloutTooLarge();
        return await ReadBytesAsync(stream, ct).ConfigureAwait(false);
    }

    internal static async Task<byte[]> ReadBytesAsync(Stream stream, CancellationToken ct)
    {
        using var result = new MemoryStream();
        var buffer = new byte[81920];
        for (int read; (read = await stream.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0;)
        {
            if (result.Length + read > MaxRolloutBytes)
                throw RolloutTooLarge();
            result.Write(buffer, 0, read);
        }
        return result.ToArray();
    }

    internal static PorterException RolloutTooLarge() =>
        new("Một file Codex đã vượt giới hạn 512 MiB mỗi mục trong khi đọc hoặc giải nén.");

    internal static long CountMergeBytes(long current, params byte[]?[] buffers)
    {
        var distinct = new HashSet<byte[]>(ReferenceEqualityComparer.Instance);
        foreach (var buffer in buffers)
        {
            if (buffer is not null && distinct.Add(buffer))
                current += buffer.LongLength;
        }
        if (current > MaxMergeBytes)
            throw new PorterException("Dữ liệu merge Codex vượt 1 GiB trong một lượt. Hãy xuất và nhập theo từng nhóm thread.");
        return current;
    }

    internal static async Task<byte[]> EncodeAsync(byte[] decoded, bool compressed, CancellationToken ct)
    {
        if (decoded.LongLength > MaxRolloutBytes)
            throw RolloutTooLarge();
        if (!compressed)
            return decoded;
        try
        {
            using var encoded = new MemoryStream();
            using (var encoder = new CompressionStream(encoded, leaveOpen: true))
                await encoder.WriteAsync(decoded, ct).ConfigureAwait(false);
            return encoded.ToArray();
        }
        catch (Exception ex) when (ex is ZstdException or InvalidDataException or IOException)
        {
            throw new PorterException("Không nén được rollout Codex.", ex);
        }
    }

    internal static async Task<CodexRolloutMetadata> ReadMetadataAsync(string path, string expectedId, CancellationToken ct)
    {
        await using var stream = SharedFileReader.OpenRead(path);
        using Stream? decoder = IsCompressed(path) ? new DecompressionStream(stream, leaveOpen: true) : null;
        using var reader = new StreamReader(decoder ?? stream, leaveOpen: true);
        var first = await reader.ReadLineAsync(ct).ConfigureAwait(false);
        return ReadMetadata(System.Text.Encoding.UTF8.GetBytes(first ?? ""), expectedId);
    }


    internal static async Task<int> CountLinesAsync(string path, CancellationToken ct)
    {
        await using var stream = SharedFileReader.OpenRead(path);
        using Stream? decoder = IsCompressed(path) ? new DecompressionStream(stream, leaveOpen: true) : null;
        var input = decoder ?? stream;
        var buffer = new byte[65536];
        int count = 0;
        for (int read; (read = await input.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0;)
            count += SharedFileReader.CountLines(buffer.AsSpan(0, read));
        return count;
    }

    internal static CodexRolloutMetadata ReadMetadata(ReadOnlyMemory<byte> decoded, string expectedId)
    {
        var newline = decoded.Span.IndexOf((byte)'\n');
        var first = newline < 0 ? decoded : decoded[..newline];
        if (first.Span.StartsWith("\uFEFF"u8))
            first = first[3..];
        try
        {
            using var doc = JsonDocument.Parse(first);
            var record = doc.RootElement;
            if (Text(record, "type") != "session_meta" || !record.TryGetProperty("payload", out var meta)
                || !Guid.TryParseExact(Text(meta, "id"), "D", out var id)
                || !id.ToString().Equals(expectedId, StringComparison.OrdinalIgnoreCase))
                throw new PorterException($"Rollout Codex {expectedId} thiếu session_meta hợp lệ hoặc ID không khớp.");

            var parent = Text(meta, "parent_thread_id");
            if (parent is null && meta.TryGetProperty("source", out var source) && source.ValueKind == JsonValueKind.Object
                && source.TryGetProperty("subagent", out var subagent) && subagent.ValueKind == JsonValueKind.Object
                && subagent.TryGetProperty("thread_spawn", out var spawn))
                parent = Text(spawn, "parent_thread_id");

            return new CodexRolloutMetadata(id.ToString(), Text(meta, "cwd") ?? "", Text(meta, "cli_version") ?? "",
                Guid.TryParseExact(parent, "D", out var parentId) ? parentId.ToString() : null);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            throw new PorterException($"Không đọc được session_meta của rollout Codex {expectedId}.", ex);
        }
    }

    internal static string? Text(JsonElement element, string key) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(key, out var value) &&
        value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    internal static bool HasUnterminatedTail(byte[] content) => content.Length > 0 && content[^1] != (byte)'\n';
}


using System.Buffers;
using System.Text.Json;
using ClaudeSessionPorter.Core.Codex;
using ClaudeSessionPorter.Core.Shared.Contracts;
using ZstdSharp;

namespace ClaudeSessionPorter.Core.Markdown;

internal sealed record MarkdownReadStats(int Malformed, bool PartialTail);

internal static class MarkdownJsonLines
{
    internal static async Task<MarkdownReadStats> ReadAsync(MarkdownTranscript input,
        Func<List<ConversationEntry>, Task> consume, Action<long> progress, CancellationToken ct)
    {
        await using var file = new FileStream(input.Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite,
            65536, FileOptions.Asynchronous | FileOptions.SequentialScan);
        using Stream? decoder = CodexRolloutCodec.IsCompressed(input.Path)
            ? new DecompressionStream(file, leaveOpen: true) : null;
        var source = decoder ?? file;
        var limit = file.Length;
        var block = new byte[65536];
        var pending = new ArrayBufferWriter<byte>();
        var entries = new List<ConversationEntry>();
        int malformed = 0, lineNumber = 0;

        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var size = decoder is null ? (int)Math.Min(block.Length, limit - file.Position) : block.Length;
            if (size <= 0)
                break;
            var read = await source.ReadAsync(block.AsMemory(0, size), ct).ConfigureAwait(false);
            if (read == 0)
                break;

            int offset = 0;
            while (offset < read)
            {
                ct.ThrowIfCancellationRequested();
                var newline = Array.IndexOf(block, (byte)'\n', offset, read - offset);
                if (newline < 0)
                {
                    pending.Write(block.AsSpan(offset, read - offset));
                    break;
                }

                lineNumber++;
                ReadOnlyMemory<byte> line;
                if (pending.WrittenCount == 0)
                    line = block.AsMemory(offset, newline - offset);
                else
                {
                    pending.Write(block.AsSpan(offset, newline - offset));
                    line = pending.WrittenMemory;
                }

                if (!TryParse(line, input, lineNumber, entries))
                    malformed++;
                await consume(entries).ConfigureAwait(false);
                entries.Clear();
                pending.Clear();
                offset = newline + 1;
            }

            progress(Math.Min(file.Position, limit));
        }

        ct.ThrowIfCancellationRequested();
        input.Parser.Complete(entries);
        await consume(entries).ConfigureAwait(false);
        progress(limit);
        return new MarkdownReadStats(malformed, pending.WrittenCount > 0);
    }

    private static bool TryParse(ReadOnlyMemory<byte> line, MarkdownTranscript input, int index,
        List<ConversationEntry> entries)
    {
        if (index == 1 && line.Span.StartsWith("\uFEFF"u8))
            line = line[3..];
        if (line.IsEmpty || (line.Length == 1 && line.Span[0] == (byte)'\r'))
            return true;

        try
        {
            using var document = JsonDocument.Parse(line);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
                return false;
            input.Parser.Parse(document.RootElement, entries);
            return true;
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException)
        {
            // Leave any records already accumulated by the parser alone. Discard only this line's emitted entries.
            entries.Clear();
            return false;
        }
        catch (PorterException error)
        {
            throw new PorterException(CodexText.Format("Markdown_JsonLineError", Path.GetFileName(input.Path), index, error.Message), error);
        }
    }
}

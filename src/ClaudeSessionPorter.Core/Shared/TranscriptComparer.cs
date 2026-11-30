namespace ClaudeSessionPorter.Core.Shared;

/// <summary>Relation between the local and the incoming copy of an append-only JSONL transcript.</summary>
public enum TranscriptRelation
{
    Identical,
    /// <summary>Local is a strict prefix of incoming: the other machine continued the session.</summary>
    IncomingExtendsLocal,
    /// <summary>Incoming is a strict prefix of local: this machine continued the session.</summary>
    LocalExtendsIncoming,
    /// <summary>Both continued after a common prefix.</summary>
    Diverged,
}

/// <summary>Line-based prefix comparison of two JSONL transcripts (CRLF and LF treated alike).</summary>
public static class TranscriptComparer
{
    public static TranscriptRelation Compare(byte[] local, byte[] incoming, out int commonLines)
    {
        var a = SplitLines(local);
        var b = SplitLines(incoming);
        commonLines = 0;
        var n = Math.Min(a.Count, b.Count);
        while (commonLines < n && a[commonLines].Span.SequenceEqual(b[commonLines].Span))
        {
            commonLines++;
        }

        if (commonLines == a.Count && commonLines == b.Count)
        {
            return TranscriptRelation.Identical;
        }

        if (commonLines == a.Count)
        {
            return TranscriptRelation.IncomingExtendsLocal;
        }

        return commonLines == b.Count ? TranscriptRelation.LocalExtendsIncoming : TranscriptRelation.Diverged;
    }

    /// <summary>Complete lines only (an unterminated tail is ignored), without the line terminator.</summary>
    public static List<ReadOnlyMemory<byte>> SplitLines(byte[] content)
    {
        var lines = new List<ReadOnlyMemory<byte>>();
        var start = 0;
        for (var i = 0; i < content.Length; i++)
        {
            if (content[i] != (byte)'\n')
            {
                continue;
            }

            var end = i > start && content[i - 1] == (byte)'\r' ? i - 1 : i;
            lines.Add(new ReadOnlyMemory<byte>(content, start, end - start));
            start = i + 1;
        }

        return lines;
    }
}

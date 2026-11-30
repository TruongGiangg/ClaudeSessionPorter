using System.Security.Cryptography;

namespace ClaudeSessionPorter.Core.Shared;

/// <summary>
/// Reads agent files while the agent may still be writing them (FileShare.ReadWrite | Delete).
/// </summary>
public static class SharedFileReader
{
    public static FileStream OpenRead(string path) =>
        new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 81920,
            FileOptions.Asynchronous | FileOptions.SequentialScan);

    public static async Task<byte[]> ReadAllBytesAsync(string path, CancellationToken cancellationToken)
    {
        await using var stream = OpenRead(path);
        using var buffer = new MemoryStream(stream.CanSeek ? (int)Math.Min(stream.Length, int.MaxValue) : 0);
        await stream.CopyToAsync(buffer, cancellationToken).ConfigureAwait(false);
        return buffer.ToArray();
    }

    /// <summary>
    /// Reads a JSONL file and drops a trailing partial line (the agent may be mid-write).
    /// Returns the bytes up to and including the last '\n'.
    /// </summary>
    public static async Task<CompleteLines> ReadCompleteLinesAsync(string path, CancellationToken cancellationToken)
    {
        var bytes = await ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
        var lastNewline = Array.LastIndexOf(bytes, (byte)'\n');
        var keep = lastNewline + 1;
        if (keep == bytes.Length)
        {
            return new CompleteLines(bytes, DroppedTailBytes: 0);
        }

        return new CompleteLines(bytes[..keep], DroppedTailBytes: bytes.Length - keep);
    }

    public static string Sha256Hex(ReadOnlySpan<byte> data) => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

    public static async Task<string> Sha256HexAsync(Stream stream, CancellationToken cancellationToken)
    {
        var hash = await SHA256.HashDataAsync(stream, cancellationToken).ConfigureAwait(false);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    /// <summary>Number of '\n' terminated lines.</summary>
    public static int CountLines(ReadOnlySpan<byte> data) => data.Count((byte)'\n');
}

/// <summary>JSONL content cut at the last complete line.</summary>
/// <param name="Bytes">Content including the final '\n'.</param>
/// <param name="DroppedTailBytes">Bytes of an unterminated last line that were left out.</param>
public sealed record CompleteLines(byte[] Bytes, int DroppedTailBytes);

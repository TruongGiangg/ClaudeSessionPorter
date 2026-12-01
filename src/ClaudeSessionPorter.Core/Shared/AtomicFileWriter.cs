using ClaudeSessionPorter.Core.Shared.Contracts;
using ClaudeSessionPorter.Core.Shared.Localization;

namespace ClaudeSessionPorter.Core.Shared;

/// <summary>Writes a file via a temp file in the same folder + move, so readers never see half a file.</summary>
public static class AtomicFileWriter
{
    /// <param name="path">Target file.</param>
    /// <param name="content">Bytes to write.</param>
    /// <param name="allowOverwrite">False for files that must be new: fails instead of replacing a file that appeared meanwhile.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    public static async Task WriteAllBytesAsync(string path, byte[] content, bool allowOverwrite, CancellationToken cancellationToken)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var temp = $"{path}.csp-{Guid.NewGuid():N}.tmp";
        try
        {
            await using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous))
            {
                await stream.WriteAsync(content, cancellationToken).ConfigureAwait(false);
                stream.Flush(flushToDisk: true); // survive a power loss before the rename
            }

            if (!allowOverwrite && File.Exists(path))
            {
                throw new PorterException(CoreText.Format("Atomic_Appeared", path));
            }

            File.Move(temp, path, overwrite: allowOverwrite);
        }
        finally
        {
            if (File.Exists(temp))
            {
                File.Delete(temp);
            }
        }
    }
}

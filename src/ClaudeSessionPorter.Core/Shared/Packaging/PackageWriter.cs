using System.IO.Compression;
using System.Text.Json;
using ClaudeSessionPorter.Core.Shared.Contracts;
using ClaudeSessionPorter.Core.Shared.Localization;

namespace ClaudeSessionPorter.Core.Shared.Packaging;

/// <summary>
/// Writes a package zip to <c>&lt;output&gt;.partial</c> and moves it into place on <see cref="Commit"/>.
/// Disposing without commit (error or cancellation) always deletes the partial file.
/// </summary>
public sealed class PackageWriter : IDisposable
{
    // Zip timestamps are DOS times: 1980-01-01 .. 2107-12-31.
    private static readonly DateTime MinZipTime = new(1980, 1, 1, 0, 0, 0, DateTimeKind.Local);
    private static readonly DateTime MaxZipTime = new(2107, 12, 31, 0, 0, 0, DateTimeKind.Local);

    private readonly FileStream _stream;
    private ZipArchive? _archive;
    private bool _committed;
    private bool _closed;

    private PackageWriter(string outputPath, string partialPath, FileStream stream)
    {
        OutputPath = outputPath;
        PartialPath = partialPath;
        _stream = stream;
        _archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true);
    }

    public string OutputPath { get; }

    public string PartialPath { get; }

    /// <summary>Creates the partial file. Refuses to overwrite an existing package.</summary>
    public static PackageWriter Create(string outputPath)
    {
        string full;
        try
        {
            full = Path.GetFullPath(outputPath);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new PorterException(CoreText.Format("Package_BadPath", outputPath), ex);
        }

        if (File.Exists(full))
        {
            throw new PorterException(CoreText.Format("Package_AlreadyExists", full));
        }

        var partial = full + ".partial";
        try
        {
            var dir = Path.GetDirectoryName(full);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            var stream = new FileStream(partial, FileMode.Create, FileAccess.ReadWrite, FileShare.None, 81920, FileOptions.Asynchronous);
            return new PackageWriter(full, partial, stream);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new PorterException(CoreText.Format("Package_CannotCreate", full, ex.Message), ex);
        }
    }

    public async Task AddBytesAsync(string entryPath, byte[] content, DateTime? lastWriteTime, CancellationToken cancellationToken)
    {
        var entry = Archive.CreateEntry(PathText.ToEntryPath(entryPath), CompressionLevel.Optimal);
        entry.LastWriteTime = ClampZipTime(lastWriteTime ?? DateTime.Now);
        await using var target = entry.Open();
        await target.WriteAsync(content, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Copies a file that the agent may still have open. Throws <see cref="FileNotFoundException"/> /
    /// <see cref="DirectoryNotFoundException"/> before creating the entry when the file vanished.
    /// </summary>
    public async Task AddFileAsync(string entryPath, string sourceFile, CancellationToken cancellationToken)
    {
        await using var source = SharedFileReader.OpenRead(sourceFile);
        var entry = Archive.CreateEntry(PathText.ToEntryPath(entryPath), CompressionLevel.Optimal);
        entry.LastWriteTime = ClampZipTime(File.GetLastWriteTime(sourceFile));
        await using var target = entry.Open();
        await source.CopyToAsync(target, cancellationToken).ConfigureAwait(false);
    }

    public async Task WriteManifestAsync(PackageManifest manifest, CancellationToken cancellationToken)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(manifest, PackageJson.Options);
        await AddBytesAsync(PackageReader.ManifestEntry, bytes, DateTime.Now, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Finishes the zip and moves it to <see cref="OutputPath"/>. On failure the partial file is removed.</summary>
    public void Commit()
    {
        try
        {
            Archive.Dispose(); // writes the central directory
            _archive = null;
            _stream.Dispose();
            _closed = true;
            if (File.Exists(OutputPath))
            {
                throw new PorterException(CoreText.Format("Package_AlreadyExists", OutputPath));
            }

            File.Move(PartialPath, OutputPath, overwrite: false);
            _committed = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Abort();
            throw new PorterException(CoreText.Format("Package_CannotFinish", OutputPath, ex.Message), ex);
        }
        catch (PorterException)
        {
            Abort();
            throw;
        }
    }

    public void Dispose()
    {
        if (!_committed)
        {
            Abort();
        }
    }

    /// <summary>
    /// Abandons the package: closes handles without letting a secondary failure (e.g. disk full while
    /// writing the central directory) hide the original error, then deletes the partial file.
    /// </summary>
    private void Abort()
    {
        if (!_closed)
        {
            try
            {
                _archive?.Dispose();
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or ObjectDisposedException)
            {
                // The zip is being thrown away; the caller already has the real error.
            }
            finally
            {
                _archive = null;
                try
                {
                    _stream.Dispose();
                }
                catch (IOException)
                {
                    // Flush of an abandoned file failed; it is deleted below.
                }

                _closed = true;
            }
        }

        try
        {
            if (File.Exists(PartialPath))
            {
                File.Delete(PartialPath);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Leave the .partial file rather than masking the original failure; it is never used as a package.
        }
    }

    private static DateTime ClampZipTime(DateTime t) => t < MinZipTime ? MinZipTime : t > MaxZipTime ? MaxZipTime : t;

    private ZipArchive Archive => _archive ?? throw new InvalidOperationException(CoreText.Get("Package_Closed"));
}

using System.IO.Compression;
using System.Text;
using ClaudeSessionPorter.Core.Shared.Contracts;
using ClaudeSessionPorter.Core.Shared.Localization;

namespace ClaudeSessionPorter.Core.Shared.Packaging;

/// <summary>
/// Before an import writes anything it zips every file it will overwrite, plus a list of files it will create,
/// into <c>&lt;backupDir&gt;\&lt;yyyyMMdd-HHmmss&gt;-&lt;label&gt;.zip</c>. Entry names keep the absolute path
/// (<c>C/Users/…</c>) so a restore is unambiguous.
/// </summary>
public static class BackupWriter
{
    public const string CreatedFilesEntry = "created-files.txt";

    public static string DefaultBackupDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ClaudeSessionPorter", "backups");

    /// <summary>Creates the backup. A failure here means nothing was written to agent data yet.</summary>
    public static async Task<(string Path, long Bytes)> CreateAsync(
        string backupDir,
        string label,
        IReadOnlyCollection<string> filesToOverwrite,
        IReadOnlyCollection<string> filesToCreate,
        Action<string>? onFile,
        CancellationToken cancellationToken)
    {
        var safeLabel = string.Concat(label.Select(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' ? c : '_'));
        var stamp = $"{DateTime.Now:yyyyMMdd-HHmmss}-{safeLabel}";
        var path = Path.Combine(backupDir, stamp + ".zip");
        for (var n = 2; File.Exists(path) || File.Exists(path + ".partial"); n++)
        {
            path = Path.Combine(backupDir, $"{stamp}-{n}.zip"); // two imports within the same second
        }

        using var writer = PackageWriter.Create(path);
        foreach (var file in filesToOverwrite)
        {
            cancellationToken.ThrowIfCancellationRequested();
            onFile?.Invoke(file);
            try
            {
                await writer.AddFileAsync(EntryName(file), file, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new PorterException(CoreText.Format("Backup_Failed", file, ex.Message), ex);
            }
        }

        var created = Encoding.UTF8.GetBytes(string.Join("\r\n", filesToCreate));
        await writer.AddBytesAsync(CreatedFilesEntry, created, DateTime.Now, cancellationToken).ConfigureAwait(false);
        writer.Commit();
        return (path, new FileInfo(path).Length);
    }

    /// <summary><c>C:\Users\x\.claude\a.jsonl</c> → <c>C/Users/x/.claude/a.jsonl</c>.</summary>
    public static string EntryName(string absolutePath) =>
        PathText.Normalize(Path.GetFullPath(absolutePath)).Replace(":", "", StringComparison.Ordinal).Replace('\\', '/');
}

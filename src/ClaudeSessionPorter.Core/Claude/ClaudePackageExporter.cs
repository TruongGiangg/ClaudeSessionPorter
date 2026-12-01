using System.Globalization;
using System.IO.Compression;
using System.Reflection;
using ClaudeSessionPorter.Core.Shared;
using ClaudeSessionPorter.Core.Shared.Contracts;
using ClaudeSessionPorter.Core.Shared.Packaging;
using ClaudeSessionPorter.Core.Shared.Localization;

namespace ClaudeSessionPorter.Core.Claude;

/// <summary>
/// Writes a Claude package. Layout (files byte-identical to the source, except every <c>.jsonl</c>
/// which is cut at its last complete line because Claude may be mid-write):
/// <code>
/// manifest.json
/// claude/project/&lt;id&gt;.jsonl
/// claude/project/&lt;id&gt;/...            (custom-title.json, subagents, tool-results)
/// claude/project/memory/...
/// claude/file-history/&lt;id&gt;/...
/// claude/desktop/&lt;localId&gt;.json
/// </code>
/// </summary>
public static class ClaudePackageExporter
{
    public const string ProjectPrefix = "claude/project/";
    public const string FileHistoryPrefix = "claude/file-history/";
    public const string DesktopPrefix = "claude/desktop/";

    /// <summary>AgentData keys in the manifest.</summary>
    public const string KeyEncodedFolder = "sourceEncodedFolder";
    public const string KeyBuckets = "sourceBuckets";
    public const string KeyDroppedPartialLines = "droppedPartialLines";

    private static string[] StepLabels =>
    [
        CoreText.Get("Export_Step_Read"),
        CoreText.Get("Export_Step_Copy"),
        CoreText.Get("Export_Step_Zip"),
        CoreText.Get("Export_Step_Verify"),
    ];

    public static async Task<ExportResult> ExportAsync(
        ClaudeProjectData project,
        IReadOnlyCollection<string>? sessionIds,
        string outputPath,
        IProgress<PorterProgress>? progress,
        CancellationToken cancellationToken)
    {
        var sessions = SelectSessions(project, sessionIds);
        var desktopEntries = sessions
            .SelectMany(s => s.DesktopEntries)
            .GroupBy(e => Path.GetFileName(e.FilePath), StringComparer.OrdinalIgnoreCase)
            .Select(g => g.OrderByDescending(e => e.LastActivity).First())
            .ToList();

        var totalFiles = sessions.Sum(s => 1 + s.SessionDirFiles.Count + s.FileHistoryFiles.Count)
            + project.MemoryFiles.Count + desktopEntries.Count
            + 1 // manifest
            + sessions.Count; // verification
        var tracker = new ProgressTracker(new ThrottledProgress(progress), totalFiles);
        var entries = new List<PackageSessionEntry>(sessions.Count);
        var pending = new List<(ClaudeSessionData Session, List<string> Files, int LineCount, string Sha256)>(sessions.Count);
        var warnings = new List<string>();
        var fileCount = 0;
        var droppedPartial = 0;

        using var writer = PackageWriter.Create(outputPath);

        // Step 0: sessions
        foreach (var session in sessions)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var transcriptEntry = $"{ProjectPrefix}{session.SessionId}.jsonl";
            tracker.Report(0, transcriptEntry);
            CompleteLines transcript;
            try
            {
                transcript = await SharedFileReader.ReadCompleteLinesAsync(session.Scan.TranscriptPath, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                throw new PorterException(CoreText.Format("Export_SessionVanished", session.Title), ex);
            }

            if (transcript.DroppedTailBytes > 0)
            {
                droppedPartial++;
            }

            await writer.AddBytesAsync(transcriptEntry, transcript.Bytes, File.GetLastWriteTime(session.Scan.TranscriptPath), cancellationToken).ConfigureAwait(false);
            tracker.Done();
            fileCount++;

            var files = new List<string> { transcriptEntry };
            var sessionDir = Path.Combine(project.FolderPath, session.SessionId);
            foreach (var file in session.SessionDirFiles)
            {
                var entry = ProjectPrefix + session.SessionId + "/" + PathText.ToEntryPath(Path.GetRelativePath(sessionDir, file));
                if (await TryAddAsync(writer, tracker, 0, entry, file, warnings, cancellationToken).ConfigureAwait(false))
                {
                    files.Add(entry);
                    fileCount++;
                }
            }

            foreach (var file in session.FileHistoryFiles)
            {
                var entry = FileHistoryPrefix + session.SessionId + "/" + PathText.ToEntryPath(RelativeToSessionHistory(file, session.SessionId));
                if (await TryAddAsync(writer, tracker, 0, entry, file, warnings, cancellationToken).ConfigureAwait(false))
                {
                    files.Add(entry);
                    fileCount++;
                }
            }

            pending.Add((session, files, SharedFileReader.CountLines(transcript.Bytes), SharedFileReader.Sha256Hex(transcript.Bytes)));
        }

        // Step 1: memory + desktop sidebar entries
        var memoryRoot = Path.Combine(project.FolderPath, "memory");
        foreach (var file in project.MemoryFiles)
        {
            var entry = ProjectPrefix + "memory/" + PathText.ToEntryPath(Path.GetRelativePath(memoryRoot, file));
            if (await TryAddAsync(writer, tracker, 1, entry, file, warnings, cancellationToken).ConfigureAwait(false))
            {
                fileCount++;
            }
        }

        var addedDesktop = new List<ClaudeDesktopEntry>(desktopEntries.Count);
        foreach (var desktop in desktopEntries)
        {
            if (await TryAddAsync(writer, tracker, 1, DesktopEntryPath(desktop), desktop.FilePath, warnings, cancellationToken).ConfigureAwait(false))
            {
                addedDesktop.Add(desktop);
                fileCount++;
            }
        }

        // Manifest lists only what is really in the zip.
        foreach (var (session, files, lineCount, sha256) in pending)
        {
            files.AddRange(addedDesktop
                .Where(d => string.Equals(d.CliSessionId, session.SessionId, StringComparison.OrdinalIgnoreCase))
                .Select(DesktopEntryPath));
            entries.Add(new PackageSessionEntry(session.SessionId, session.Title, session.LastActivity, lineCount, sha256, files));
        }

        if (droppedPartial > 0)
        {
            warnings.Add(CoreText.Format("Export_PartialLines", droppedPartial));
        }

        // Step 2: manifest + finish zip
        tracker.Report(2, PackageReader.ManifestEntry);
        var manifest = new PackageManifest
        {
            Agent = AgentKind.Claude,
            ToolVersion = ToolVersion,
            ExportedAt = DateTimeOffset.Now,
            SourceMachine = Environment.MachineName,
            SourceProjectPath = project.ProjectPath,
            AgentVersions = sessions.SelectMany(s => s.Scan.Versions).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList(),
            Sessions = entries,
            AgentData = new Dictionary<string, string>
            {
                [KeyEncodedFolder] = project.EncodedFolder,
                [KeyBuckets] = string.Join(';', addedDesktop.Select(d => d.Bucket.Id).Distinct(StringComparer.OrdinalIgnoreCase)),
                [KeyDroppedPartialLines] = droppedPartial.ToString(CultureInfo.InvariantCulture),
            },
        };
        await writer.WriteManifestAsync(manifest, cancellationToken).ConfigureAwait(false);
        fileCount++;
        tracker.Done();

        cancellationToken.ThrowIfCancellationRequested();
        writer.Commit();

        // Step 3: re-open the finished zip and verify every transcript hash. A package that fails is deleted.
        await VerifyOrDeleteAsync(writer.OutputPath, entries, tracker).ConfigureAwait(false);

        return new ExportResult(writer.OutputPath, sessions.Count, fileCount, new FileInfo(writer.OutputPath).Length, HashesVerified: true,
            warnings.Count == 0 ? null : warnings);
    }

    private static IReadOnlyList<ClaudeSessionData> SelectSessions(ClaudeProjectData project, IReadOnlyCollection<string>? sessionIds)
    {
        if (sessionIds is null)
        {
            return project.Sessions;
        }

        var wanted = new HashSet<string>(sessionIds, StringComparer.OrdinalIgnoreCase);
        var selected = project.Sessions.Where(s => wanted.Contains(s.SessionId)).ToList();
        var missing = wanted.Except(selected.Select(s => s.SessionId), StringComparer.OrdinalIgnoreCase).ToList();
        if (missing.Count > 0)
        {
            throw new PorterException(CoreText.Format("Export_SessionsNotFound", string.Join(", ", missing)));
        }

        if (selected.Count == 0)
        {
            throw new PorterException(CoreText.Get("Export_NothingSelected"));
        }

        return selected;
    }

    private static async Task VerifyOrDeleteAsync(string packagePath, IReadOnlyList<PackageSessionEntry> entries, ProgressTracker tracker)
    {
        // The package is complete; verification is not cancellable so the caller never gets an unverified package.
        string? failure = null;
        try
        {
            using var archive = ZipFile.OpenRead(packagePath);
            foreach (var entry in entries)
            {
                tracker.Report(3, entry.Files[0]);
                var actual = await PackageReader.Sha256OfEntryAsync(archive, entry.Files[0], CancellationToken.None).ConfigureAwait(false);
                if (!string.Equals(actual, entry.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    failure = CoreText.Format("Export_ShaMismatch", entry.Title);
                    break;
                }

                tracker.Done();
            }
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or PorterException)
        {
            failure = CoreText.Format("Export_VerifyFailed", ex.Message);
        }

        if (failure is null)
        {
            return;
        }

        try
        {
            File.Delete(packagePath);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            failure += " " + CoreText.Format("Export_DeleteBadFailed", packagePath, ex.Message);
        }

        throw new PorterException(failure + " " + CoreText.Get("Export_BadPackageDeleted"));
    }

    /// <summary>
    /// Adds an auxiliary file. <c>.jsonl</c> files are cut at the last complete line. A file that vanished
    /// since scanning (Claude cleans up while running) is skipped with a warning instead of failing the export.
    /// </summary>
    private static async Task<bool> TryAddAsync(PackageWriter writer, ProgressTracker tracker, int step, string entry, string file, List<string> warnings, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        tracker.Report(step, entry);
        try
        {
            if (file.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase))
            {
                var lines = await SharedFileReader.ReadCompleteLinesAsync(file, cancellationToken).ConfigureAwait(false);
                await writer.AddBytesAsync(entry, lines.Bytes, File.GetLastWriteTime(file), cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await writer.AddFileAsync(entry, file, cancellationToken).ConfigureAwait(false);
            }

            return true;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            warnings.Add(CoreText.Format("Export_FileVanished", file));
            return false;
        }
        finally
        {
            tracker.Done();
        }
    }

    /// <summary>
    /// Package entry of a sidebar file. The local id comes from file content, so only a safe file-name
    /// form is used (import must still guard against zip-slip).
    /// </summary>
    private static string DesktopEntryPath(ClaudeDesktopEntry desktop)
    {
        var name = Path.GetFileNameWithoutExtension(desktop.FilePath); // local_<uuid>, never contains separators
        return DesktopPrefix + name + ".json";
    }

    /// <summary>Path of a file-history file relative to its <c>file-history\&lt;sessionId&gt;</c> folder.</summary>
    private static string RelativeToSessionHistory(string file, string sessionId)
    {
        var marker = Path.DirectorySeparatorChar + sessionId + Path.DirectorySeparatorChar;
        var idx = file.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        return idx >= 0 ? file[(idx + marker.Length)..] : Path.GetFileName(file);
    }

    private static string ToolVersion =>
        typeof(ClaudePackageExporter).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0]
        ?? "0.0.0";

    /// <summary>Counts finished files and reports through the throttled progress.</summary>
    private sealed class ProgressTracker(IProgress<PorterProgress> progress, int totalFiles)
    {
        private int _done;
        private int _step;
        private string? _file;

        public void Report(int step, string? currentFile)
        {
            _step = step;
            _file = currentFile;
            progress.Report(new PorterProgress(step, StepLabels.Length, StepLabels[step], _done, totalFiles, currentFile, CanCancel: step < 3));
        }

        public void Done()
        {
            _done++;
            progress.Report(new PorterProgress(_step, StepLabels.Length, StepLabels[_step], _done, totalFiles, _file, CanCancel: _step < 3));
        }
    }
}

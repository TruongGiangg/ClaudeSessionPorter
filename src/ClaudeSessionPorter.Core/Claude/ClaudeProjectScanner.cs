using ClaudeSessionPorter.Core.Shared;

namespace ClaudeSessionPorter.Core.Claude;

/// <summary>Everything that belongs to one session on disk.</summary>
/// <param name="Scan">Transcript summary.</param>
/// <param name="Title">Display title (sidebar title → custom title → last prompt → id).</param>
/// <param name="SessionDirFiles">Files under <c>&lt;id&gt;\</c> (custom-title.json, subagents, tool-results…).</param>
/// <param name="FileHistoryFiles">Files under <c>file-history\&lt;id&gt;\</c> (rewind snapshots).</param>
/// <param name="SubagentCount">Subagent transcripts.</param>
/// <param name="DesktopEntries">Matching Desktop sidebar entries (any bucket).</param>
/// <param name="Bytes">Total size of transcript + session dir + file history.</param>
public sealed record ClaudeSessionData(
    ClaudeSessionScan Scan,
    string Title,
    IReadOnlyList<string> SessionDirFiles,
    IReadOnlyList<string> FileHistoryFiles,
    int SubagentCount,
    IReadOnlyList<ClaudeDesktopEntry> DesktopEntries,
    long Bytes)
{
    public string SessionId => Scan.SessionId;

    public DateTimeOffset LastActivity =>
        Scan.LastTimestamp
        ?? DesktopEntries.Select(e => e.LastActivity).Max()
        ?? new DateTimeOffset(File.GetLastWriteTimeUtc(Scan.TranscriptPath), TimeSpan.Zero);
}

/// <summary>One folder under <c>~/.claude/projects</c>.</summary>
/// <param name="FolderPath">Absolute project data folder.</param>
/// <param name="ProjectPath">Real project path recovered from transcripts.</param>
/// <param name="FolderMatchesPath">False when no transcript cwd encodes to the folder name (project moved/renamed).</param>
/// <param name="Sessions">Sessions, newest first.</param>
/// <param name="MemoryFiles">Files under <c>memory\</c>.</param>
public sealed record ClaudeProjectData(
    string FolderPath,
    string ProjectPath,
    bool FolderMatchesPath,
    IReadOnlyList<ClaudeSessionData> Sessions,
    IReadOnlyList<string> MemoryFiles)
{
    public string EncodedFolder => Path.GetFileName(FolderPath);

    public long Bytes => Sessions.Sum(s => s.Bytes) + MemoryFiles.Sum(SafeLength);

    internal static long SafeLength(string file)
    {
        try
        {
            return new FileInfo(file).Length;
        }
        catch (IOException)
        {
            return 0;
        }
    }
}

/// <summary>Builds <see cref="ClaudeProjectData"/> from disk. Read-only.</summary>
public static class ClaudeProjectScanner
{
    public static async Task<IReadOnlyList<ClaudeProjectData>> ScanAllAsync(ClaudePaths paths, ICollection<string>? issues, CancellationToken cancellationToken)
    {
        if (!Directory.Exists(paths.ProjectsDir))
        {
            return [];
        }

        var desktop = LoadDesktopEntries(paths, issues);
        var result = new List<ClaudeProjectData>();
        foreach (var folder in Directory.EnumerateDirectories(paths.ProjectsDir))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var project = await ScanFolderAsync(paths, folder, desktop, cancellationToken).ConfigureAwait(false);
            if (project is not null)
            {
                result.Add(project);
            }
        }

        return result
            .OrderByDescending(p => p.Sessions.Count == 0 ? DateTimeOffset.MinValue : p.Sessions[0].LastActivity)
            .ToList();
    }

    /// <summary>Finds the project data folder for a project path: the encoded folder first, full scan as fallback.</summary>
    public static async Task<ClaudeProjectData?> FindProjectAsync(ClaudePaths paths, string projectPath, ICollection<string>? issues, CancellationToken cancellationToken)
    {
        var desktop = LoadDesktopEntries(paths, issues);
        var encoded = Path.Combine(paths.ProjectsDir, ClaudePathEncoder.Encode(projectPath));
        if (Directory.Exists(encoded))
        {
            var direct = await ScanFolderAsync(paths, encoded, desktop, cancellationToken).ConfigureAwait(false);
            if (direct is not null && PathText.AreEqual(direct.ProjectPath, projectPath))
            {
                return direct;
            }
        }

        var all = await ScanAllAsync(paths, issues, cancellationToken).ConfigureAwait(false);
        return all.FirstOrDefault(p => PathText.AreEqual(p.ProjectPath, projectPath));
    }

    public static async Task<ClaudeProjectData?> ScanFolderAsync(
        ClaudePaths paths,
        string folder,
        ILookup<string, ClaudeDesktopEntry> desktopByCliSession,
        CancellationToken cancellationToken)
    {
        var transcripts = Directory.GetFiles(folder, "*.jsonl");
        if (transcripts.Length == 0)
        {
            return null;
        }

        var sessions = new List<ClaudeSessionData>(transcripts.Length);
        foreach (var transcript in transcripts)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ClaudeSessionScan scan;
            try
            {
                scan = await ClaudeSessionReader.ScanAsync(transcript, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                continue; // deleted by Claude between listing and reading
            }

            sessions.Add(BuildSession(paths, folder, scan, desktopByCliSession[scan.SessionId].ToList()));
        }

        if (sessions.Count == 0)
        {
            return null;
        }

        sessions.Sort((a, b) => b.LastActivity.CompareTo(a.LastActivity));
        var (projectPath, matches) = ResolveProjectPath(folder, sessions);
        var memoryDir = Path.Combine(folder, "memory");
        var memory = Directory.Exists(memoryDir)
            ? Directory.GetFiles(memoryDir, "*", SearchOption.AllDirectories)
            : [];

        return new ClaudeProjectData(folder, projectPath, matches, sessions, memory);
    }

    /// <summary>Desktop entries of every bucket, keyed by CLI session id.</summary>
    public static ILookup<string, ClaudeDesktopEntry> LoadDesktopEntries(ClaudePaths paths, ICollection<string>? issues) =>
        ClaudeDesktopStore.ListBuckets(paths)
            .SelectMany(b => ClaudeDesktopStore.ReadEntries(b, issues))
            .Where(e => e.CliSessionId is not null)
            .ToLookup(e => e.CliSessionId!, StringComparer.OrdinalIgnoreCase);

    private static ClaudeSessionData BuildSession(ClaudePaths paths, string folder, ClaudeSessionScan scan, IReadOnlyList<ClaudeDesktopEntry> desktop)
    {
        var sessionDir = Path.Combine(folder, scan.SessionId);
        var sessionDirFiles = Directory.Exists(sessionDir)
            ? Directory.GetFiles(sessionDir, "*", SearchOption.AllDirectories)
            : [];
        var historyDir = Path.Combine(paths.FileHistoryDir, scan.SessionId);
        var historyFiles = Directory.Exists(historyDir)
            ? Directory.GetFiles(historyDir, "*", SearchOption.AllDirectories)
            : [];
        var subagentDir = Path.Combine(sessionDir, "subagents");
        var subagents = Directory.Exists(subagentDir) ? Directory.GetFiles(subagentDir, "*.jsonl").Length : 0;

        var title = desktop.Select(d => d.Title).FirstOrDefault(t => !string.IsNullOrWhiteSpace(t))
            ?? scan.CustomTitle
            ?? (scan.LastPrompt is { } p ? ClaudeSessionReader.Shorten(p) : null)
            ?? $"Session {scan.SessionId[..Math.Min(8, scan.SessionId.Length)]}";

        var bytes = ClaudeProjectData.SafeLength(scan.TranscriptPath)
            + sessionDirFiles.Sum(ClaudeProjectData.SafeLength)
            + historyFiles.Sum(ClaudeProjectData.SafeLength);

        return new ClaudeSessionData(scan, title, sessionDirFiles, historyFiles, subagents, desktop, bytes);
    }

    /// <summary>
    /// Prefers a transcript path that encodes to the folder name (Claude's own key); otherwise the most
    /// recent path of the newest session (project was moved or renamed after the folder was created).
    /// </summary>
    private static (string Path, bool Matches) ResolveProjectPath(string folder, IReadOnlyList<ClaudeSessionData> newestFirst)
    {
        var folderName = System.IO.Path.GetFileName(folder);
        foreach (var candidate in newestFirst.SelectMany(s => s.Scan.ProjectPathCandidates.Reverse()))
        {
            if (string.Equals(ClaudePathEncoder.Encode(candidate), folderName, StringComparison.OrdinalIgnoreCase))
            {
                return (PathText.Normalize(candidate), true);
            }
        }

        var fallback = newestFirst.Select(s => s.Scan.ProjectPathCandidates.LastOrDefault()).FirstOrDefault(c => c is not null);
        return (fallback is null ? folderName : PathText.Normalize(fallback), false);
    }
}

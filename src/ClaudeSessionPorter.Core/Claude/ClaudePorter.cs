using System.Diagnostics;
using ClaudeSessionPorter.Core.Shared;
using ClaudeSessionPorter.Core.Shared.Contracts;
using ClaudeSessionPorter.Core.Shared.Packaging;

namespace ClaudeSessionPorter.Core.Claude;

/// <summary>Claude Code implementation of <see cref="IAgentPorter"/>.</summary>
public sealed class ClaudePorter : IAgentPorter
{
    /// <summary>Claude Code versions whose on-disk format this tool was verified against.</summary>
    public static readonly IReadOnlyList<string> TestedVersions = ["2.1.330"];

    private const int VersionSampleFiles = 10;

    /// <summary>
    /// Versions newer than the newest tested one. Older versions are accepted: long sessions naturally contain
    /// lines from earlier Claude Code releases (auto-update), and newer releases keep reading them.
    /// Unparseable version strings count as untested.
    /// </summary>
    public static IReadOnlyList<string> UntestedVersions(IEnumerable<string> versions)
    {
        var newestTested = TestedVersions.Select(v => Version.TryParse(v, out var p) ? p : null).Where(p => p is not null).Max();
        return versions
            .Where(v => !Version.TryParse(v, out var p) || newestTested is null || p > newestTested)
            .Distinct(StringComparer.Ordinal)
            .ToList();
    }

    public ClaudePorter(ClaudePaths paths, string? backupDir = null)
    {
        Paths = paths;
        BackupDir = backupDir ?? BackupWriter.DefaultBackupDir;
    }

    public ClaudePaths Paths { get; }

    /// <summary>Where imports put the backup zip of files they overwrite.</summary>
    public string BackupDir { get; }

    public AgentKind Agent => AgentKind.Claude;

    public async Task<AgentEnvironmentStatus> GetEnvironmentStatusAsync(CancellationToken cancellationToken)
    {
        var exists = Directory.Exists(Paths.ProjectsDir);
        var versions = new List<string>();
        if (exists)
        {
            // Sample the most recently written transcripts; a full scan is too slow for a status check.
            var newest = new DirectoryInfo(Paths.ProjectsDir)
                .EnumerateFiles("*.jsonl", SearchOption.AllDirectories)
                .Where(f => !f.FullName.Contains($"{Path.DirectorySeparatorChar}subagents{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .Take(VersionSampleFiles);
            foreach (var file in newest)
            {
                var scan = await ClaudeSessionReader.ScanAsync(file.FullName, cancellationToken).ConfigureAwait(false);
                versions.AddRange(scan.Versions.Where(v => !versions.Contains(v)));
            }
        }

        var untested = UntestedVersions(versions);
        return new AgentEnvironmentStatus(
            AgentKind.Claude,
            Paths.CliRoot,
            exists,
            versions,
            TestedVersions,
            ImportSupported: untested.Count == 0,
            Note: untested.Count == 0 ? null : $"Claude Code {string.Join(", ", untested)} chưa được kiểm thử: import cần bật “cho phép version chưa test”.");
    }

    public IReadOnlyList<RunningProcessInfo> FindRunningProcesses()
    {
        // 1) By name: Claude Desktop (Claude.exe) and the native CLI (claude.exe); case-insensitive on Windows.
        var result = new List<RunningProcessInfo>();
        var processes = Process.GetProcessesByName("claude");
        try
        {
            result.AddRange(processes.Select(p => new RunningProcessInfo(p.ProcessName + ".exe", p.Id)));
        }
        finally
        {
            foreach (var p in processes)
            {
                p.Dispose();
            }
        }

        // 2) By the CLI's own registry <CliRoot>\sessions\<pid>.json (observed on 2.1.330: {"procStartFt": ...}).
        //    Catches a CLI hosted by node.exe (npm install). The start time guards against a reused PID.
        result.AddRange(FindRegisteredCliProcesses().Where(r => result.All(x => x.ProcessId != r.ProcessId)));
        return result;
    }

    private IEnumerable<RunningProcessInfo> FindRegisteredCliProcesses()
    {
        var dir = Path.Combine(Paths.CliRoot, "sessions");
        if (!Directory.Exists(dir))
        {
            yield break;
        }

        foreach (var file in Directory.EnumerateFiles(dir, "*.json"))
        {
            if (!int.TryParse(Path.GetFileNameWithoutExtension(file), out var pid))
            {
                continue;
            }

            RunningProcessInfo? found = null;
            try
            {
                using var process = Process.GetProcessById(pid);
                using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(file));
                var startFt = doc.RootElement.TryGetProperty("procStartFt", out var ft) && ft.ValueKind == System.Text.Json.JsonValueKind.String
                    && long.TryParse(ft.GetString(), out var v) ? v : (long?)null;
                if (startFt is null || Math.Abs(process.StartTime.ToFileTimeUtc() - startFt.Value) < TimeSpan.TicksPerSecond)
                {
                    found = new RunningProcessInfo(process.ProcessName + ".exe", pid);
                }
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or IOException
                or UnauthorizedAccessException or System.ComponentModel.Win32Exception or System.Text.Json.JsonException)
            {
                // Process gone (stale file) or not inspectable: ignore this entry.
            }

            if (found is not null)
            {
                yield return found;
            }
        }
    }

    public async Task<IReadOnlyList<ProjectInfo>> ListProjectsAsync(CancellationToken cancellationToken)
    {
        var projects = await ClaudeProjectScanner.ScanAllAsync(Paths, issues: null, cancellationToken).ConfigureAwait(false);
        return projects.Select(ToProjectInfo).ToList();
    }

    public Task<IReadOnlyList<ImportTarget>> ListImportTargetsAsync(CancellationToken cancellationToken)
    {
        var current = ClaudeAccountInfo.TryReadCurrent(Paths);
        IReadOnlyList<ImportTarget> targets = ClaudeDesktopStore.ListBuckets(Paths)
            .Select(b =>
            {
                var entries = ClaudeDesktopStore.ReadEntries(b);
                return new ImportTarget(b.Id, DescribeBucket(b, current), entries.Count, entries.Select(e => e.LastActivity).Max());
            })
            .OrderByDescending(t => t.LastActivity)
            .ToList();
        return Task.FromResult(targets);
    }

    /// <summary>"Giang · Formax-tech (đang đăng nhập)" for the signed-in account, otherwise the short ids.</summary>
    private static string DescribeBucket(ClaudeDesktopBucket bucket, ClaudeAccountInfo? current)
    {
        if (current is null || !current.Matches(bucket))
        {
            return $"Tài khoản khác ({bucket.ShortName})";
        }

        var name = string.Join(" · ", new[] { current.DisplayName, current.OrganizationName }.Where(s => s is not null));
        return (name.Length == 0 ? bucket.ShortName : name) + " (đang dùng)";
    }

    public async Task<ExportResult> ExportAsync(ExportRequest request, IProgress<PorterProgress>? progress, CancellationToken cancellationToken)
    {
        EnsureOutsideClaudeData(request.OutputPath);
        var project = await ClaudeProjectScanner.FindProjectAsync(Paths, request.ProjectPath, issues: null, cancellationToken).ConfigureAwait(false)
            ?? throw new PorterException($"Không tìm thấy dữ liệu Claude Code cho project {request.ProjectPath}.");
        return await ClaudePackageExporter.ExportAsync(project, request.SessionIds, request.OutputPath, progress, cancellationToken).ConfigureAwait(false);
    }

    public async Task<PackageManifest> ReadManifestAsync(string packagePath, CancellationToken cancellationToken)
    {
        var manifest = await PackageReader.ReadManifestAsync(packagePath, cancellationToken).ConfigureAwait(false);
        if (manifest.Agent != AgentKind.Claude)
        {
            throw new PorterException($"Package này là của {manifest.Agent}, không phải Claude Code.");
        }

        return manifest;
    }

    public async Task<ImportPlan> PlanImportAsync(ImportRequest request, IProgress<PorterProgress>? progress, CancellationToken cancellationToken)
    {
        var work = await ClaudeImportPlanner.BuildAsync(Paths, request, progress, cancellationToken).ConfigureAwait(false);
        return work.Plan;
    }

    public Task<ImportResult> ApplyImportAsync(ImportPlan plan, IProgress<PorterProgress>? progress, CancellationToken cancellationToken) =>
        ClaudeImporter.ApplyAsync(Paths, plan, BackupDir, FindRunningProcesses, progress, cancellationToken);

    /// <summary>Export never writes into Claude's own data folders.</summary>
    private void EnsureOutsideClaudeData(string outputPath)
    {
        string full;
        try
        {
            full = Path.GetFullPath(outputPath);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            throw new PorterException($"Đường dẫn file package không hợp lệ: {outputPath}", ex);
        }

        foreach (var root in Paths.DesktopSessionRoots.Prepend(Paths.CliRoot))
        {
            if (PathText.IsSameOrUnder(full, root))
            {
                throw new PorterException($"Không được lưu package vào thư mục dữ liệu của Claude ({root}). Chọn thư mục khác.");
            }
        }
    }

    private static ProjectInfo ToProjectInfo(ClaudeProjectData p) => new(
        AgentKind.Claude,
        PathText.LastSegment(p.ProjectPath),
        p.ProjectPath,
        p.Sessions.Select(s => new SessionInfo(
            s.SessionId,
            s.Title,
            s.LastActivity,
            s.Scan.LineCount,
            s.SubagentCount,
            HasDesktopEntry: s.DesktopEntries.Count > 0,
            s.Scan.Model,
            s.Scan.Versions.LastOrDefault())).ToList(),
        p.Bytes);
}

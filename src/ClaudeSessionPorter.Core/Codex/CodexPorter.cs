
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using ClaudeSessionPorter.Core.Shared.Contracts;
using ClaudeSessionPorter.Core.Shared.Packaging;
using Microsoft.Data.Sqlite;
using ZstdSharp;

namespace ClaudeSessionPorter.Core.Codex;

/// <summary>Exports and merges local Codex projects and thread trees between machines.</summary>
public sealed class CodexPorter : IAgentPorter
{
    /// <summary>Rollout formats observed in Phase 04 on the verified app-server build.</summary>
    public static IReadOnlyList<string> TestedVersions { get; } = Array.AsReadOnly(new[]
    {
        "0.133.0-alpha.1", "0.140.0-alpha.2", "0.142.0-alpha.6", "0.142.5", "0.144.0-alpha.4", "0.144.2",
        "0.146.0-alpha.9.2", "0.147.0-alpha.1.2", "0.149.0-alpha.4.1", "0.150.0-alpha.8", "0.153.0", "0.153.4",
        "0.154.0-alpha.6.2", "0.155.0-alpha.16.4", "0.155.0-alpha.9.2", "0.159.2", "0.160.0",
        "0.162.0-alpha.17.2", "0.167.0-alpha.3.2", "0.167.0-alpha.4.1", "0.169.0-alpha.11.1",
        "0.169.1", "0.171.0-alpha.13.2",
    });

    private readonly CodexPaths _paths;
    private readonly string _backupDir;
    private readonly Func<IReadOnlyList<RunningProcessInfo>> _findRunningProcesses;
    private readonly ConditionalWeakTable<ImportPlan, TaskIdentity> _plans = new();

    /// <summary>Use the specified data root, or CODEX_HOME, or the OS user's .codex directory.</summary>
    public CodexPorter(string? codexHome = null, string? backupDir = null)
        : this(codexHome, backupDir, null)
    {
    }

    internal CodexPorter(string? codexHome, string? backupDir, Func<IReadOnlyList<RunningProcessInfo>>? findRunningProcesses)
    {
        try
        {
            _paths = new CodexPaths(codexHome);
            _backupDir = CodexPaths.ResolveDirectory(string.IsNullOrWhiteSpace(backupDir) ? BackupWriter.DefaultBackupDir : backupDir);
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            throw new PorterException("Không đọc được đường dẫn home hoặc backup của Codex.", ex);
        }
        _findRunningProcesses = findRunningProcesses ?? (() => FindCodexProcesses(_paths));
    }

    public AgentKind Agent => AgentKind.Codex;

    /// <summary>The effective CODEX_HOME for this porter.</summary>
    public string DataRoot => _paths.Home;

    public Task<AgentEnvironmentStatus> GetEnvironmentStatusAsync(CancellationToken cancellationToken) =>
        RunAsync(async () =>
        {
            var disk = await CodexThreadStore.ReadAsync(_paths, includeVersions: true, cancellationToken).ConfigureAwait(false);
            var versions = disk.Threads.Values.Select(t => t.CliVersion).Where(v => !string.IsNullOrEmpty(v)).Distinct().ToArray();
            var recognized = (!File.Exists(_paths.StateDb) || disk.StateVersion == 64) &&
                (!File.Exists(_paths.HistoryDb) || disk.HistoryVersion == 9) &&
                versions.All(v => TestedVersions.Contains(v, StringComparer.Ordinal));
            return new AgentEnvironmentStatus(AgentKind.Codex, _paths.Home, Directory.Exists(_paths.Home),
                versions, TestedVersions, recognized,
                recognized ? null : "Có phiên bản Codex chưa được xác minh. Kiểm tra cảnh báo trước khi áp dụng import.");
        }, cancellationToken);

    public IReadOnlyList<RunningProcessInfo> FindRunningProcesses() => _findRunningProcesses();

    public Task<IReadOnlyList<ProjectInfo>> ListProjectsAsync(CancellationToken cancellationToken) =>
        RunAsync(() => CodexScanner.ListAsync(_paths, cancellationToken), cancellationToken);

    public Task<IReadOnlyList<ImportTarget>> ListImportTargetsAsync(CancellationToken cancellationToken) =>
        RunAsync<IReadOnlyList<ImportTarget>>(async () =>
        {
            var inventory = await CodexScanner.ReadAsync(_paths, includeVersions: false, cancellationToken).ConfigureAwait(false);
            var rows = inventory.Threads.Values.Where(t => t.RolloutPath is not null && !inventory.Parents.ContainsKey(t.Id)).ToList();
            return [new ImportTarget("local", "Codex trên máy này", rows.Count, rows.Select(t => (DateTimeOffset?)t.LastActivity).Max())];
        }, cancellationToken);

    public Task<ExportResult> ExportAsync(ExportRequest request, IProgress<PorterProgress>? progress,
        CancellationToken cancellationToken) =>
        RunAsync(() => CodexExporter.ExportAsync(_paths, request, progress, cancellationToken), cancellationToken);

    public Task<PackageManifest> ReadManifestAsync(string packagePath, CancellationToken cancellationToken) =>
        RunAsync(async () =>
        {
            var manifest = await PackageReader.ReadManifestAsync(packagePath, cancellationToken).ConfigureAwait(false);
            CodexPackage.CheckManifest(manifest);
            return manifest;
        }, cancellationToken);

    public Task<ImportPlan> PlanImportAsync(ImportRequest request, IProgress<PorterProgress>? progress,
        CancellationToken cancellationToken) =>
        RunAsync(async () =>
        {
            var work = await CodexImportPlanner.BuildAsync(_paths, request, progress, cancellationToken).ConfigureAwait(false);
            _plans.Add(work.Plan, work.Identity);
            return work.Plan;
        }, cancellationToken);

    public Task<ImportResult> ApplyImportAsync(ImportPlan plan, IProgress<PorterProgress>? progress,
        CancellationToken cancellationToken) =>
        RunAsync(async () =>
        {
            if (!_plans.TryGetValue(plan, out var identity))
                throw new PorterException("Kế hoạch import Codex không còn hiệu lực. Hãy chạy dry-run lại.");
            return await CodexImporter.ApplyAsync(_paths, _backupDir, plan, identity, FindRunningProcesses, progress,
                cancellationToken).ConfigureAwait(false);
        }, cancellationToken);

    private static async Task<T> RunAsync<T>(Func<Task<T>> operation, CancellationToken ct)
    {
        try
        {
            return await Task.Run(operation, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or
            SqliteException or ZstdException or JsonException or ArgumentException or NotSupportedException)
        {
            throw new PorterException("Không xử lý được dữ liệu hoặc đường dẫn Codex. Kiểm tra file và quyền truy cập rồi thử lại.", ex);
        }
    }

    internal static string? FindInstalledAppVersion()
    {
        foreach (var item in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            var version = PackageVersion(item);
            if (version is not null)
                return version;
        }

        var desktop = Process.GetProcessesByName("ChatGPT").Concat(Process.GetProcessesByName("Codex")).ToArray();
        try
        {
            return desktop.Select(p => PackageVersion(ReadProcessPath(p))).FirstOrDefault(v => v is not null);
        }
        finally
        {
            foreach (var process in desktop)
                process.Dispose();
        }
    }

    private static string? PackageVersion(string? path)
    {
        var package = Regex.Match(path ?? "", @"(?:^|[/\\])OpenAI\.Codex_([0-9]+(?:\.[0-9]+){3})_",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        return package.Success ? package.Groups[1].Value : null;
    }

    private static IReadOnlyList<RunningProcessInfo> FindCodexProcesses(CodexPaths paths)
    {
        var running = new List<RunningProcessInfo>();
        var processes = Process.GetProcesses();
        try
        {
            foreach (var process in processes)
            {
                try
                {
                    var name = process.ProcessName;
                    var codexNamed = name.StartsWith("codex", StringComparison.OrdinalIgnoreCase);
                    var service = name.Equals("codex-windows-sandbox-service", StringComparison.OrdinalIgnoreCase);
                    var desktop = name.Equals("ChatGPT", StringComparison.OrdinalIgnoreCase) && PackageVersion(ReadProcessPath(process)) is not null;
                    if (desktop || (codexNamed && (!service || HasOpenCodexDatabase(paths))))
                        running.Add(new RunningProcessInfo(name, process.Id));
                }
                catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
                {
                    // The process exited while the OS process list was being inspected.
                }
            }
        }
        finally
        {
            foreach (var process in processes)
                process.Dispose();
        }
        return running;
    }

    private static bool HasOpenCodexDatabase(CodexPaths paths)
    {
        foreach (var file in CodexImportPlanner.SqliteFiles(paths.StateDb).Concat(CodexImportPlanner.SqliteFiles(paths.HistoryDb)))
        {
            try
            {
                using var handle = File.Open(file, FileMode.Open, FileAccess.Read, FileShare.None);
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                // A checkpoint can remove a sidecar before it is opened.
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return true;
            }
        }
        return false;
    }

    private static string? ReadProcessPath(Process process)
    {
        try
        {
            return process.MainModule?.FileName;
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException)
        {
            // Some managed/sandboxed processes cannot be inspected from the caller's account.
            return null;
        }
    }
}

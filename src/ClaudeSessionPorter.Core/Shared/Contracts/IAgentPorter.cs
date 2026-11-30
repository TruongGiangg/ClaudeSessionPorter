namespace ClaudeSessionPorter.Core.Shared.Contracts;

/// <summary>Which coding agent a porter, project or package belongs to.</summary>
public enum AgentKind
{
    Claude,
    Codex,
}

/// <summary>
/// Export/import of one coding agent's local project data. CLI and WPF talk only to this interface;
/// ClaudePorter (Core/Claude) and CodexPorter (Core/Codex) implement it.
/// Every long-running call reports progress and honours cancellation so the UI never blocks.
/// </summary>
public interface IAgentPorter
{
    AgentKind Agent { get; }

    /// <summary>Data roots found, observed vs tested versions, and whether import is allowed.</summary>
    Task<AgentEnvironmentStatus> GetEnvironmentStatusAsync(CancellationToken cancellationToken);

    /// <summary>Agent processes currently running (import must refuse to write while any exist).</summary>
    IReadOnlyList<RunningProcessInfo> FindRunningProcesses();

    /// <summary>Projects with their sessions/threads, newest activity first.</summary>
    Task<IReadOnlyList<ProjectInfo>> ListProjectsAsync(CancellationToken cancellationToken);

    /// <summary>Places an import can write into (Claude: Desktop account buckets; Codex: a single "local" target).</summary>
    Task<IReadOnlyList<ImportTarget>> ListImportTargetsAsync(CancellationToken cancellationToken);

    /// <summary>Writes a package. On cancellation the partially written package is deleted.</summary>
    Task<ExportResult> ExportAsync(ExportRequest request, IProgress<PorterProgress>? progress, CancellationToken cancellationToken);

    /// <summary>Reads only the manifest of a package (fast, for the import step 1 summary).</summary>
    Task<PackageManifest> ReadManifestAsync(string packagePath, CancellationToken cancellationToken);

    /// <summary>Dry run: computes what an import would do. Never writes to agent data.</summary>
    Task<ImportPlan> PlanImportAsync(ImportRequest request, IProgress<PorterProgress>? progress, CancellationToken cancellationToken);

    /// <summary>
    /// Applies a plan: backup, write, verify. Implementations must re-check that the target has not
    /// changed since planning (fail with <see cref="PorterException"/> if it has), and must stop honouring
    /// cancellation once writing starts (<see cref="PorterProgress.CanCancel"/> = false).
    /// </summary>
    Task<ImportResult> ApplyImportAsync(ImportPlan plan, IProgress<PorterProgress>? progress, CancellationToken cancellationToken);
}

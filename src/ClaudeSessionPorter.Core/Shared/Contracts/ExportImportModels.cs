namespace ClaudeSessionPorter.Core.Shared.Contracts;

/// <summary>Export one project.</summary>
/// <param name="ProjectPath">Project folder as listed by <see cref="IAgentPorter.ListProjectsAsync"/>.</param>
/// <param name="SessionIds">Sessions to include; null = all.</param>
/// <param name="OutputPath">Package file to create (.cspkg.zip). Must not exist yet.</param>
public sealed record ExportRequest(string ProjectPath, IReadOnlyCollection<string>? SessionIds, string OutputPath);

/// <summary>Result of an export.</summary>
/// <param name="Warnings">Non-blocking issues (files that vanished while exporting, partial last lines dropped…); null = none.</param>
public sealed record ExportResult(
    string PackagePath,
    int SessionCount,
    int FileCount,
    long PackageBytes,
    bool HashesVerified,
    IReadOnlyList<string>? Warnings = null);

/// <summary>Old → new path prefix. Matching is case-insensitive and path-boundary aware.</summary>
public sealed record PathMapping(string SourcePrefix, string TargetPrefix);

/// <summary>What to do when the same session continued on both machines.</summary>
public enum ConflictMode
{
    /// <summary>Keep the local copy, import nothing for that session.</summary>
    Skip,
    /// <summary>Import the package copy as a new session with a new id.</summary>
    Copy,
}

/// <summary>Import options chosen in step 1.</summary>
/// <param name="PackagePath">Package file.</param>
/// <param name="PathMappings">At least the project root mapping (source project path → local path).</param>
/// <param name="TargetId">An <see cref="ImportTarget.Id"/>; null = the only target.</param>
/// <param name="ConflictMode">Diverged-session handling.</param>
/// <param name="CreateDesktopEntries">Claude only, experimental: create sidebar entries for CLI-only sessions.</param>
/// <param name="AllowUnknownVersion">Proceed although package/local versions are not in the tested list.</param>
/// <param name="IgnoreRunningProcesses">Skip the "agent is running" check. Only for sandbox data folders that the
/// running agent does not use (tests, <c>--claude-dir</c> runs); never for the real data.</param>
public sealed record ImportRequest(
    string PackagePath,
    IReadOnlyList<PathMapping> PathMappings,
    string? TargetId,
    ConflictMode ConflictMode,
    bool CreateDesktopEntries,
    bool AllowUnknownVersion,
    bool IgnoreRunningProcesses = false);

/// <summary>Per-session merge decision. Existing local sessions are never deleted.</summary>
public enum MergeAction
{
    /// <summary>Not present locally → copied.</summary>
    Added,
    /// <summary>Identical content → nothing to do.</summary>
    Unchanged,
    /// <summary>Local transcript is a prefix of the package one → replaced after backup.</summary>
    Extended,
    /// <summary>Package transcript is a prefix of the local one → local kept.</summary>
    KeptLocalNewer,
    /// <summary>Diverged, <see cref="ConflictMode.Skip"/> → local kept.</summary>
    ConflictSkipped,
    /// <summary>Diverged, <see cref="ConflictMode.Copy"/> → imported under a new id.</summary>
    ConflictCopied,
}

/// <summary>One row of the dry-run plan.</summary>
/// <param name="SessionId">Session id from the package.</param>
/// <param name="Title">Session title.</param>
/// <param name="Action">Merge decision.</param>
/// <param name="LocalLines">Lines in the local copy; null when absent.</param>
/// <param name="PackageLines">Lines in the package copy.</param>
/// <param name="NewSessionId">Set for <see cref="MergeAction.ConflictCopied"/>.</param>
/// <param name="Note">Short user-facing detail.</param>
public sealed record PlannedSessionAction(
    string SessionId,
    string Title,
    MergeAction Action,
    int? LocalLines,
    int PackageLines,
    string? NewSessionId,
    string? Note);

/// <summary>Dry-run output; pass back to <see cref="IAgentPorter.ApplyImportAsync"/>.</summary>
/// <param name="Request">Request that produced this plan.</param>
/// <param name="Manifest">Package manifest.</param>
/// <param name="LocalProjectPath">Resolved local project folder.</param>
/// <param name="Sessions">One entry per package session.</param>
/// <param name="UntouchedLocalSessions">Local sessions not in the package (left as is).</param>
/// <param name="FilesToBackup">Existing files that apply would overwrite.</param>
/// <param name="Warnings">Non-blocking warnings (unknown version, unmapped paths, memory conflicts…).</param>
/// <param name="BlockingErrors">When non-empty, apply is refused.</param>
public sealed record ImportPlan(
    ImportRequest Request,
    PackageManifest Manifest,
    string LocalProjectPath,
    IReadOnlyList<PlannedSessionAction> Sessions,
    int UntouchedLocalSessions,
    IReadOnlyList<string> FilesToBackup,
    IReadOnlyList<string> Warnings,
    IReadOnlyList<string> BlockingErrors)
{
    public bool CanApply => BlockingErrors.Count == 0;
}

/// <summary>Post-import checks.</summary>
/// <param name="RemainingSourcePaths">Metadata path fields still pointing at a source path.</param>
/// <param name="PreexistingSessionsIntact">Pre-existing local sessions whose content is unchanged (or only extended).</param>
/// <param name="PreexistingSessionsTotal">Pre-existing local sessions checked.</param>
/// <param name="SkippedMalformedLines">Unparseable lines kept byte-for-byte.</param>
public sealed record ImportVerification(
    int RemainingSourcePaths,
    int PreexistingSessionsIntact,
    int PreexistingSessionsTotal,
    int SkippedMalformedLines);

/// <summary>Result of an applied import.</summary>
public sealed record ImportResult(
    string LocalProjectPath,
    IReadOnlyList<PlannedSessionAction> Sessions,
    string? BackupPath,
    long BackupBytes,
    int DesktopEntriesCreated,
    ImportVerification Verification);

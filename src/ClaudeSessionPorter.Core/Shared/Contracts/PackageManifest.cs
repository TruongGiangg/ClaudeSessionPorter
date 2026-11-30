namespace ClaudeSessionPorter.Core.Shared.Contracts;

/// <summary>
/// <c>manifest.json</c> at the root of every package. One package holds exactly one agent.
/// Agent-specific extras go in <see cref="AgentData"/> (string map) so the shared schema stays stable.
/// </summary>
public sealed record PackageManifest
{
    /// <summary>Package format this build writes; readers refuse higher values.</summary>
    public const int CurrentFormatVersion = 1;

    public int FormatVersion { get; init; } = CurrentFormatVersion;
    public AgentKind Agent { get; init; }
    public string ToolVersion { get; init; } = "";
    public DateTimeOffset ExportedAt { get; init; }
    public string SourceMachine { get; init; } = "";
    public string SourceProjectPath { get; init; } = "";
    /// <summary>Agent versions seen in the exported sessions (Claude Code / Codex cli_version).</summary>
    public IReadOnlyList<string> AgentVersions { get; init; } = [];
    public IReadOnlyList<PackageSessionEntry> Sessions { get; init; } = [];
    /// <summary>Agent-specific metadata (e.g. Claude sourceBucket, Codex db migration versions).</summary>
    public IReadOnlyDictionary<string, string> AgentData { get; init; } = new Dictionary<string, string>();
}

/// <summary>One session in a package.</summary>
/// <param name="SessionId">Agent session id.</param>
/// <param name="Title">Title at export time.</param>
/// <param name="LastActivity">Last activity.</param>
/// <param name="LineCount">Transcript lines.</param>
/// <param name="Sha256">Hex SHA-256 of the main transcript file as stored in the package.</param>
/// <param name="Files">Package-relative paths of every file belonging to this session.</param>
public sealed record PackageSessionEntry(
    string SessionId,
    string Title,
    DateTimeOffset LastActivity,
    int LineCount,
    string Sha256,
    IReadOnlyList<string> Files);

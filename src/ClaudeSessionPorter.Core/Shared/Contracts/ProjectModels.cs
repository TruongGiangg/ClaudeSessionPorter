namespace ClaudeSessionPorter.Core.Shared.Contracts;

/// <summary>A project = the folder the agent's sessions ran in (their <c>cwd</c>).</summary>
/// <param name="Agent">Owning agent.</param>
/// <param name="Name">Display name (last folder segment).</param>
/// <param name="ProjectPath">Absolute project folder as recorded by the agent.</param>
/// <param name="Sessions">Sessions/threads, newest activity first.</param>
/// <param name="TotalBytes">Size of the agent data that an export of every session would copy.</param>
public sealed record ProjectInfo(
    AgentKind Agent,
    string Name,
    string ProjectPath,
    IReadOnlyList<SessionInfo> Sessions,
    long TotalBytes)
{
    public DateTimeOffset? LastActivity => Sessions.Count == 0 ? null : Sessions.Max(s => s.LastActivity);
}

/// <summary>One session (Claude) or top-level thread (Codex).</summary>
/// <param name="Id">Agent session id (Claude cliSessionId / Codex thread id).</param>
/// <param name="Title">Best available title.</param>
/// <param name="LastActivity">Last activity timestamp.</param>
/// <param name="LineCount">Lines in the transcript file.</param>
/// <param name="ChildCount">Subagents (Claude) or child threads (Codex).</param>
/// <param name="HasDesktopEntry">Claude: has a Desktop sidebar entry; null when not applicable.</param>
/// <param name="Model">Model name when known.</param>
/// <param name="AgentVersion">Agent version that last wrote the session, when known.</param>
public sealed record SessionInfo(
    string Id,
    string Title,
    DateTimeOffset LastActivity,
    int LineCount,
    int ChildCount,
    bool? HasDesktopEntry,
    string? Model,
    string? AgentVersion);

/// <summary>Detected local environment of an agent.</summary>
/// <param name="Agent">Agent.</param>
/// <param name="DataRoot">Main data folder (e.g. %USERPROFILE%\.claude), whether or not it exists.</param>
/// <param name="DataRootExists">True when the folder exists.</param>
/// <param name="ObservedVersions">Agent versions seen in local data.</param>
/// <param name="TestedVersions">Versions this tool was tested against.</param>
/// <param name="ImportSupported">False when versions are unknown or the agent's import is not implemented yet.</param>
/// <param name="Note">Short user-facing explanation when import is not supported.</param>
public sealed record AgentEnvironmentStatus(
    AgentKind Agent,
    string DataRoot,
    bool DataRootExists,
    IReadOnlyList<string> ObservedVersions,
    IReadOnlyList<string> TestedVersions,
    bool ImportSupported,
    string? Note);

/// <summary>A running agent process that blocks import.</summary>
public sealed record RunningProcessInfo(string ProcessName, int ProcessId);

/// <summary>Where an import writes. Claude: Desktop account bucket "accountId/orgId"; Codex: "local".</summary>
/// <param name="Id">Stable id passed back in <see cref="ImportRequest.TargetId"/>.</param>
/// <param name="DisplayName">Short label for UI.</param>
/// <param name="SessionCount">Sessions already in this target.</param>
/// <param name="LastActivity">Most recent activity in this target.</param>
public sealed record ImportTarget(string Id, string DisplayName, int SessionCount, DateTimeOffset? LastActivity);

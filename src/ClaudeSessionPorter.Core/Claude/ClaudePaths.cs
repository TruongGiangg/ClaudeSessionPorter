using System.Text;

namespace ClaudeSessionPorter.Core.Claude;

/// <summary>
/// Locations of Claude Code data on this machine.
/// CLI data: <c>%CLAUDE_CONFIG_DIR%</c> or <c>%USERPROFILE%\.claude</c>.
/// Desktop sidebar data: <c>%LOCALAPPDATA%\Claude-Data\claude_*\claude-code-sessions</c>.
/// </summary>
public sealed record ClaudePaths(string CliRoot, IReadOnlyList<string> DesktopSessionRoots)
{
    public string ProjectsDir => Path.Combine(CliRoot, "projects");

    public string FileHistoryDir => Path.Combine(CliRoot, "file-history");

    /// <summary>Detects default locations; overrides win (used by tests, sandbox runs and the Settings page).</summary>
    public static ClaudePaths Detect(string? cliRootOverride = null, string? desktopSessionsRootOverride = null)
    {
        var cliRoot = cliRootOverride
            ?? NullIfEmpty(Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR"))
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude");

        if (desktopSessionsRootOverride is not null)
        {
            return new ClaudePaths(cliRoot, [desktopSessionsRootOverride]);
        }

        var roots = new List<string>();
        var dataDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Claude-Data");
        if (Directory.Exists(dataDir))
        {
            foreach (var profile in Directory.EnumerateDirectories(dataDir, "claude_*"))
            {
                var sessions = Path.Combine(profile, "claude-code-sessions");
                if (Directory.Exists(sessions))
                {
                    roots.Add(sessions);
                }
            }
        }

        return new ClaudePaths(cliRoot, roots);
    }

    private static string? NullIfEmpty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
}

/// <summary>
/// Claude Code names a project folder after its cwd: every char outside [A-Za-z0-9] becomes '-'.
/// Verified: <c>E:\Prima\SourceCode\02_scaffolding</c> → <c>E--Prima-SourceCode-02-scaffolding</c>,
/// <c>C:\Users\giang\.claude</c> → <c>C--Users-giang--claude</c>.
/// The mapping is not reversible, so the real path always comes from the transcripts.
/// </summary>
public static class ClaudePathEncoder
{
    public static string Encode(string path)
    {
        var normalized = Shared.PathText.Normalize(path);
        var sb = new StringBuilder(normalized.Length);
        foreach (var c in normalized)
        {
            sb.Append(char.IsAsciiLetterOrDigit(c) ? c : '-');
        }

        return sb.ToString();
    }
}

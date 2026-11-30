
using ClaudeSessionPorter.Core.Shared;
using ClaudeSessionPorter.Core.Shared.Contracts;

namespace ClaudeSessionPorter.Core.Codex;

internal sealed class CodexPaths
{
    internal const string ExtendedUnc = @"\\?\UNC\";
    internal static string DefaultHome => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex");

    internal CodexPaths(string? home)
    {
        Home = ResolveDirectory(FirstPath(home, Environment.GetEnvironmentVariable("CODEX_HOME"), DefaultHome));
    }

    internal string Home { get; }
    internal string Sessions => Path.Combine(Home, "sessions");
    internal string ArchivedSessions => Path.Combine(Home, "archived_sessions");
    internal string StateDb => Path.Combine(Home, "state_5.sqlite");
    internal string HistoryDb => Path.Combine(Home, "thread_history_1.sqlite");
    internal string CatalogDb => Path.Combine(Home, "sqlite", "codex.db");
    internal string SessionIndex => Path.Combine(Home, "session_index.jsonl");

    internal static string ResolveDirectory(string path)
    {
        var fullPath = Path.GetFullPath(OrdinaryPath(path));
        var root = Path.GetPathRoot(fullPath) ?? "";
        // UNC roots include a host and share. Validate those names too, without treating the drive colon as a name.
        var names = root.StartsWith(@"\\", StringComparison.Ordinal) ? fullPath[2..] : fullPath[root.Length..];
        var invalid = Path.GetInvalidFileNameChars();
        if (names.Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries)
            .Any(segment => segment.IndexOfAny(invalid) >= 0))
        {
            throw new ArgumentException("Folder name contains invalid characters.", nameof(path));
        }

        return fullPath;
    }

    internal static string OrdinaryPath(string path) =>
        path.StartsWith(ExtendedUnc, StringComparison.OrdinalIgnoreCase) ? @"\\" + path[ExtendedUnc.Length..] :
        path.StartsWith(PathText.LongPathPrefix, StringComparison.Ordinal) ? path[PathText.LongPathPrefix.Length..] : path;

    internal static string Normalize(string path) => PathText.Normalize(OrdinaryPath(path));
    internal static bool Same(string left, string right) => PathText.AreEqual(Normalize(left), Normalize(right));
    internal static bool Under(string path, string root) => PathText.IsSameOrUnder(Normalize(path), Normalize(root));

    internal static string PreservePrefix(string original, string value)
    {
        if (!original.StartsWith(PathText.LongPathPrefix, StringComparison.Ordinal))
            return value;
        return value.StartsWith(@"\\", StringComparison.Ordinal)
            ? ExtendedUnc + value[2..]
            : PathText.LongPathPrefix + value;
    }

    internal static bool IsAbsolute(string path) =>
        !string.IsNullOrWhiteSpace(path) && Path.IsPathFullyQualified(OrdinaryPath(path));

    internal bool CanBypassProcessGuard()
    {
        var temporary = Path.GetFullPath(Path.GetTempPath());
        return !Same(Home, temporary) && Under(Home, temporary) && !IsProtected(Home)
            && (!IsAbsolute(DefaultHome) || !Under(DefaultHome, Home)) && !HasReparsePoint(Home);
    }

    internal void EnsureOutputOutsideAgentData(string path)
    {
        var fullPath = Path.GetFullPath(OrdinaryPath(path));
        if (Under(fullPath, Home) || IsProtected(fullPath) || HasReparsePoint(fullPath))
            throw new PorterException("Chọn đường dẫn xuất hoặc backup nằm ngoài thư mục dữ liệu agent và đường dẫn chuyển hướng.");
    }

    internal void EnsureSafeTarget(string path)
    {
        if (!Under(Path.GetFullPath(path), Home) || IsOtherAgentData(path) || HasReparsePoint(path))
            throw new PorterException("Đường dẫn import Codex nằm ngoài home đã chọn hoặc đi qua một liên kết thư mục.");
    }

    internal static bool HasReparsePoint(string path)
    {
        for (string? current = Path.GetFullPath(path); current is not null; current = Path.GetDirectoryName(current))
        {
            try
            {
                if ((File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                    return true;
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                // Check the nearest existing ancestors of files and folders that have not been created yet.
            }
        }
        return false;
    }

    private static bool IsProtected(string path) => Under(path, DefaultHome) || IsOtherAgentData(path);

    private static bool IsOtherAgentData(string path) =>
        Under(path, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude")) ||
        Under(path, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Claude-Data"));

    private static string FirstPath(string? explicitHome, string? environmentHome, string fallback) =>
        !string.IsNullOrWhiteSpace(explicitHome) ? explicitHome :
        !string.IsNullOrWhiteSpace(environmentHome) ? environmentHome : fallback;
}

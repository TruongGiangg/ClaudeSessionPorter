namespace ClaudeSessionPorter.Core.Shared;

/// <summary>
/// Windows path comparisons as the agents record them: optional <c>\\?\</c> prefix,
/// mixed slashes, any casing, optional trailing separator.
/// </summary>
public static class PathText
{
    public const string LongPathPrefix = @"\\?\";

    /// <summary>Strips <c>\\?\</c>, converts '/' to '\', removes a trailing '\' (except for a drive root like <c>C:\</c>).</summary>
    public static string Normalize(string path)
    {
        var p = path.Trim();
        if (p.StartsWith(LongPathPrefix, StringComparison.Ordinal))
        {
            p = p[LongPathPrefix.Length..];
        }

        p = p.Replace('/', '\\');
        while (p.Length > 3 && p.EndsWith('\\'))
        {
            p = p[..^1];
        }

        return p;
    }

    public static bool AreEqual(string a, string b) =>
        string.Equals(Normalize(a), Normalize(b), StringComparison.OrdinalIgnoreCase);

    /// <summary>True when <paramref name="path"/> equals <paramref name="root"/> or lies below it (path-boundary aware).</summary>
    public static bool IsSameOrUnder(string path, string root)
    {
        var p = Normalize(path);
        var r = Normalize(root);
        if (string.Equals(p, r, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var prefix = r.EndsWith('\\') ? r : r + "\\";
        return p.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Last folder name of a path, used as project display name.</summary>
    public static string LastSegment(string path)
    {
        var p = Normalize(path).TrimEnd('\\');
        var idx = p.LastIndexOf('\\');
        return idx >= 0 && idx < p.Length - 1 ? p[(idx + 1)..] : p;
    }

    /// <summary>Package entries always use '/' separators.</summary>
    public static string ToEntryPath(string relativePath) => relativePath.Replace('\\', '/');
}

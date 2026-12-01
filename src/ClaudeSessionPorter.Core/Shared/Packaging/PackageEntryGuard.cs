using ClaudeSessionPorter.Core.Shared.Contracts;
using ClaudeSessionPorter.Core.Shared.Localization;

namespace ClaudeSessionPorter.Core.Shared.Packaging;

/// <summary>Rejects package entry names that could escape their target folder (zip-slip).</summary>
public static class PackageEntryGuard
{
    /// <summary>Returns the part after <paramref name="prefix"/> as a safe relative Windows path, or throws.</summary>
    public static string SafeRelative(string entryName, string prefix)
    {
        if (!entryName.StartsWith(prefix, StringComparison.Ordinal))
        {
            throw Unsafe(entryName);
        }

        var rest = entryName[prefix.Length..];
        var parts = rest.Split('/');
        if (rest.Length == 0
            || rest.Contains('\\', StringComparison.Ordinal)
            || rest.Contains(':', StringComparison.Ordinal)
            || parts.Any(p => p.Length == 0 || p == "." || p == ".." || p.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0))
        {
            throw Unsafe(entryName);
        }

        return string.Join(Path.DirectorySeparatorChar, parts);
    }

    /// <summary>True for a plain file name (no separators, no traversal).</summary>
    public static bool IsSafeFileName(string name) =>
        name.Length > 0 && name != "." && name != ".." && name.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;

    private static PorterException Unsafe(string entryName) =>
        new(CoreText.Format("Package_UnsafePath", entryName));
}

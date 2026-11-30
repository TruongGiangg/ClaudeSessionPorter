using ClaudeSessionPorter.Core.Shared.Contracts;

namespace ClaudeSessionPorter.Core.Shared;

/// <summary>
/// Rewrites absolute paths by prefix: case-insensitive, path-boundary aware (<c>E:\Prima</c> never matches
/// <c>E:\Prima2</c>), longest source prefix first. Keeps the original <c>\\?\</c> prefix and '/' style.
/// </summary>
public sealed class PathMapper
{
    private readonly List<(string Source, string Target)> _mappings;

    public PathMapper(IEnumerable<PathMapping> mappings)
    {
        _mappings = mappings
            .Where(m => !string.IsNullOrWhiteSpace(m.SourcePrefix) && !string.IsNullOrWhiteSpace(m.TargetPrefix))
            .Select(m => (PathText.Normalize(m.SourcePrefix), PathText.Normalize(m.TargetPrefix)))
            .OrderByDescending(m => m.Item1.Length)
            .ToList();
    }

    public IReadOnlyList<(string Source, string Target)> Mappings => _mappings;

    /// <summary>Maps <paramref name="value"/> when it equals or lies under a source prefix; false when nothing changes.</summary>
    public bool TryMap(string value, out string mapped)
    {
        var result = MapOrNull(value);
        mapped = result ?? value;
        return result is not null && !string.Equals(result, value, StringComparison.Ordinal);
    }

    /// <summary>Mapped value when a source prefix covers <paramref name="value"/> (may equal the input), else null.</summary>
    public string? MapOrNull(string value)
    {
        if (value.Length < 2)
        {
            return null;
        }

        var hasLongPrefix = value.StartsWith(PathText.LongPathPrefix, StringComparison.Ordinal);
        var usesForwardSlash = value.Contains('/') && !value.Contains('\\', StringComparison.Ordinal);
        var normalized = PathText.Normalize(value);
        var trailingSeparator = value.Length > 3 && (value.EndsWith('\\') || value.EndsWith('/'));

        foreach (var (source, target) in _mappings)
        {
            if (!PathText.IsSameOrUnder(normalized, source))
            {
                continue;
            }

            var rest = normalized.Length > source.Length ? normalized[source.Length..].TrimStart('\\') : "";
            var result = rest.Length == 0 ? target : target.TrimEnd('\\') + "\\" + rest;
            if (trailingSeparator && !result.EndsWith('\\'))
            {
                result += "\\"; // a drive-root target like "D:\" already ends with one
            }

            if (usesForwardSlash)
            {
                result = result.Replace('\\', '/');
            }

            if (hasLongPrefix)
            {
                result = PathText.LongPathPrefix + result;
            }

            return result;
        }

        return null;
    }

    /// <summary>True when <paramref name="value"/> still lies under any source prefix (verification).</summary>
    public bool IsUnderSource(string value)
    {
        if (value.Length < 3 || !(value.Contains(":\\", StringComparison.Ordinal) || value.Contains(":/", StringComparison.Ordinal)))
        {
            return false;
        }

        // Identity mappings (same machine, other account) are never "remaining source paths", and neither are
        // values already under a target (a target may lie inside its own source, e.g. E:\A → E:\A\new).
        return _mappings.Any(m => !PathText.AreEqual(m.Source, m.Target)
                && PathText.IsSameOrUnder(value, m.Source)
                && !PathText.IsSameOrUnder(value, m.Target));
    }
}

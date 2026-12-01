using System.Text.Json;
using ClaudeSessionPorter.Core.Shared;
using ClaudeSessionPorter.Core.Shared.Localization;

namespace ClaudeSessionPorter.Core.Claude;

/// <summary>
/// One Claude Desktop sidebar store: <c>claude-code-sessions\&lt;idA&gt;\&lt;idB&gt;</c>.
/// idA/idB look like account/org ids (inferred, not verified), so the UI lets the user pick.
/// </summary>
public sealed record ClaudeDesktopBucket(string DirectoryPath, string AccountId, string OrgId)
{
    public string Id => $"{AccountId}/{OrgId}";

    public string ShortName => $"{Short(AccountId)}…/{Short(OrgId)}…";

    private static string Short(string id) => id.Length > 8 ? id[..8] : id;
}

/// <summary>A <c>local_*.json</c> sidebar entry (only the fields this tool needs).</summary>
public sealed record ClaudeDesktopEntry(
    ClaudeDesktopBucket Bucket,
    string FilePath,
    string LocalSessionId,
    string? CliSessionId,
    string? Title,
    string? Cwd,
    DateTimeOffset? LastActivity,
    bool IsArchived);

/// <summary>Reads Claude Desktop sidebar data. Read-only.</summary>
public static class ClaudeDesktopStore
{
    public static IReadOnlyList<ClaudeDesktopBucket> ListBuckets(ClaudePaths paths)
    {
        var buckets = new List<ClaudeDesktopBucket>();
        foreach (var root in paths.DesktopSessionRoots.Where(Directory.Exists))
        {
            foreach (var accountDir in Directory.EnumerateDirectories(root))
            {
                foreach (var orgDir in Directory.EnumerateDirectories(accountDir))
                {
                    buckets.Add(new ClaudeDesktopBucket(orgDir, Path.GetFileName(accountDir), Path.GetFileName(orgDir)));
                }
            }
        }

        return buckets;
    }

    /// <summary>Reads every <c>local_*.json</c> of a bucket. Unreadable files are reported in <paramref name="issues"/>.</summary>
    public static IReadOnlyList<ClaudeDesktopEntry> ReadEntries(ClaudeDesktopBucket bucket, ICollection<string>? issues = null)
    {
        var entries = new List<ClaudeDesktopEntry>();
        foreach (var file in Directory.EnumerateFiles(bucket.DirectoryPath, "local_*.json"))
        {
            try
            {
                using var stream = SharedFileReader.OpenRead(file);
                using var doc = JsonDocument.Parse(stream);
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                {
                    issues?.Add(CoreText.Format("Desktop_SidebarBadFormat", file));
                    continue;
                }

                var localId = GetString(root, "sessionId") ?? Path.GetFileNameWithoutExtension(file);
                entries.Add(new ClaudeDesktopEntry(
                    bucket,
                    file,
                    localId,
                    GetString(root, "cliSessionId"),
                    GetString(root, "title"),
                    GetString(root, "cwd"),
                    GetUnixMs(root, "lastActivityAt"),
                    root.TryGetProperty("isArchived", out var a) && a.ValueKind == JsonValueKind.True));
            }
            catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
            {
                issues?.Add(CoreText.Format("Desktop_SidebarUnreadable", file, ex.Message));
            }
        }

        return entries;
    }

    private static string? GetString(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static readonly long MinUnixMs = DateTimeOffset.MinValue.ToUnixTimeMilliseconds();
    private static readonly long MaxUnixMs = DateTimeOffset.MaxValue.ToUnixTimeMilliseconds();

    private static DateTimeOffset? GetUnixMs(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var ms)
            && ms >= MinUnixMs && ms <= MaxUnixMs
            ? DateTimeOffset.FromUnixTimeMilliseconds(ms)
            : null;
}

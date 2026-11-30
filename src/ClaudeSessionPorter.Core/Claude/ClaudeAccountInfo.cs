using System.Text.Json;
using ClaudeSessionPorter.Core.Shared;

namespace ClaudeSessionPorter.Core.Claude;

/// <summary>
/// The account currently signed in to Claude (from <c>oauthAccount</c> in <c>.claude.json</c>). Only the display
/// name, organization name and the two ids are read; the e-mail address is deliberately never loaded.
/// Desktop sidebar folders are named <c>&lt;accountUuid&gt;\&lt;organizationUuid&gt;</c> (verified by id match).
/// </summary>
public sealed record ClaudeAccountInfo(string AccountUuid, string OrganizationUuid, string? DisplayName, string? OrganizationName)
{
    /// <summary>Reads the signed-in account. Null when not signed in or the file is missing/unreadable.</summary>
    public static ClaudeAccountInfo? TryReadCurrent(ClaudePaths paths)
    {
        // Claude Code keeps it next to the config dir (CLAUDE_CONFIG_DIR) or in the user profile.
        string[] candidates =
        [
            Path.Combine(paths.CliRoot, ".claude.json"),
            Path.Combine(Path.GetDirectoryName(paths.CliRoot.TrimEnd('\\', '/')) ?? "", ".claude.json"),
        ];
        foreach (var file in candidates)
        {
            try
            {
                if (!File.Exists(file))
                {
                    continue;
                }

                using var stream = SharedFileReader.OpenRead(file);
                using var doc = JsonDocument.Parse(stream);
                if (!doc.RootElement.TryGetProperty("oauthAccount", out var o) || o.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var account = Str(o, "accountUuid");
                var org = Str(o, "organizationUuid");
                if (account is null || org is null)
                {
                    continue;
                }

                return new ClaudeAccountInfo(account, org, Str(o, "displayName") ?? Str(o, "fullName"), Str(o, "organizationName"));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                // Unreadable config: fall back to showing ids only.
            }
        }

        return null;
    }

    public bool Matches(ClaudeDesktopBucket bucket) =>
        string.Equals(bucket.AccountId, AccountUuid, StringComparison.OrdinalIgnoreCase)
        && string.Equals(bucket.OrgId, OrganizationUuid, StringComparison.OrdinalIgnoreCase);

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(v.GetString())
            ? v.GetString()
            : null;
}

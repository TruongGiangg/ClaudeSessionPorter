
using ClaudeSessionPorter.Core.Shared;
using ClaudeSessionPorter.Core.Shared.Contracts;

namespace ClaudeSessionPorter.Core.Codex;

internal sealed record CodexLocalThread(string Id, string Cwd, string Title, DateTimeOffset LastActivity,
    string CliVersion, string? Model, string? RolloutPath, bool Archived, CodexThreadRow? Row, bool Ambiguous);

internal sealed record CodexInventory(CodexDiskState Disk, Dictionary<string, CodexLocalThread> Threads,
    Dictionary<string, CodexSpawnEdge> Parents)
{
    internal string RootOf(string id)
    {
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (Parents.TryGetValue(id, out var edge))
        {
            if (!visited.Add(id))
                throw new PorterException("Dữ liệu Codex có vòng lặp trong quan hệ cha–con.");
            id = edge.ParentId;
        }
        return id;
    }
}

internal static class CodexScanner
{
    private static readonly EnumerationOptions ScanOptions = new()
    {
        RecurseSubdirectories = true,
        AttributesToSkip = FileAttributes.ReparsePoint,
        IgnoreInaccessible = false,
    };

    internal static async Task<CodexInventory> ReadAsync(CodexPaths paths, bool includeVersions, CancellationToken ct)
    {
        var disk = await CodexThreadStore.ReadAsync(paths, includeVersions, ct).ConfigureAwait(false);
        var candidates = new Dictionary<string, List<(string Path, bool Archived)>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (root, archived) in new[] { (paths.Sessions, false), (paths.ArchivedSessions, true) })
        {
            if (!Directory.Exists(root) || CodexPaths.HasReparsePoint(root))
                continue;

            foreach (var file in Directory.EnumerateFiles(root, "rollout-*.jsonl*", ScanOptions))
            {
                ct.ThrowIfCancellationRequested();
                var name = CodexRolloutName.Parse(Path.GetFileName(file));
                if (name is null)
                    continue;
                if (!candidates.TryGetValue(name.Id, out var files))
                    candidates[name.Id] = files = [];
                files.Add((file, archived));
            }
        }

        var threads = new Dictionary<string, CodexLocalThread>(StringComparer.OrdinalIgnoreCase);
        var parents = new Dictionary<string, CodexSpawnEdge>(StringComparer.OrdinalIgnoreCase);
        foreach (var edge in disk.Edges)
        {
            if (!parents.TryAdd(edge.ChildId, edge))
                throw new PorterException("Dữ liệu Codex có nhiều thread cha cho cùng một thread con.");
        }

        foreach (var id in disk.Threads.Keys.Concat(candidates.Keys).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            ct.ThrowIfCancellationRequested();
            disk.Threads.TryGetValue(id, out var row);
            candidates.TryGetValue(id, out var files);
            var single = files is { Count: 1 } ? files[0] : ((string Path, bool Archived)?)null;
            CodexRolloutMetadata? metadata = null;
                        if (single is { } rollout && (row is null || string.IsNullOrEmpty(row.Cwd) || string.IsNullOrEmpty(row.CliVersion)
                || (!parents.ContainsKey(id) && row.Values.TryGetValue("source", out var source)
                    && source.ValueKind == System.Text.Json.JsonValueKind.String
                    && source.GetString()?.Contains("subagent", StringComparison.OrdinalIgnoreCase) == true)))
            {
                try
                {
                    metadata = await CodexRolloutCodec.ReadMetadataAsync(rollout.Path, id, ct).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is PorterException or IOException or ZstdSharp.ZstdException)
                {
                    // Keep this ID visible to the planner, which refuses ambiguous or unreadable local rollouts.
                    if (row is null)
                    {
                        threads[id] = new CodexLocalThread(id, "", "", default, "", null, null, rollout.Archived, null, true);
                        continue;
                    }
                }
            }
            if (metadata?.ParentId is { } parentId)
                parents.TryAdd(id, new CodexSpawnEdge(parentId, id));

            threads[id] = new CodexLocalThread(id, NonEmpty(row?.Cwd, metadata?.Cwd),
                NonEmpty(row?.Title, id), row?.LastActivity ??
                    (single is { } file ? new DateTimeOffset(File.GetLastWriteTimeUtc(file.Path)) : default),
                NonEmpty(row?.CliVersion, metadata?.CliVersion), row?.Model,
                single?.Path, single?.Archived ?? row?.Archived ?? false, row, files is { Count: > 1 });
        }
        return new CodexInventory(disk, threads, parents);
    }

    internal static async Task<IReadOnlyList<ProjectInfo>> ListAsync(CodexPaths paths, CancellationToken ct)
    {
        var inventory = await ReadAsync(paths, includeVersions: false, ct).ConfigureAwait(false);
        var projectGroups = inventory.Threads.Values
            .Where(t => t.RolloutPath is not null && CodexPaths.IsAbsolute(t.Cwd) && !inventory.Parents.ContainsKey(t.Id))
            .GroupBy(t => CodexPaths.Normalize(t.Cwd), StringComparer.OrdinalIgnoreCase);
        var descendants = inventory.Threads.Values.Where(t => t.RolloutPath is not null && inventory.Parents.ContainsKey(t.Id))
            .GroupBy(t => inventory.RootOf(t.Id), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.OrdinalIgnoreCase);

        var projects = new List<ProjectInfo>();
        foreach (var group in projectGroups)
        {
            var sessions = new List<SessionInfo>();
            long bytes = 0;
            foreach (var thread in group.OrderByDescending(t => t.LastActivity))
            {
                ct.ThrowIfCancellationRequested();
                var path = thread.RolloutPath!;
                var lineCount = await CodexRolloutCodec.CountLinesAsync(path, ct).ConfigureAwait(false);
                bytes += new FileInfo(path).Length;
                sessions.Add(new SessionInfo(thread.Id, thread.Title, thread.LastActivity, lineCount,
                    descendants.GetValueOrDefault(thread.Id), null, thread.Model, thread.CliVersion));
            }
            bytes += inventory.Threads.Values.Where(t => t.RolloutPath is not null
                    && inventory.Parents.ContainsKey(t.Id) && group.Any(g => g.Id == inventory.RootOf(t.Id)))
                .Sum(t => new FileInfo(t.RolloutPath!).Length);
            projects.Add(new ProjectInfo(AgentKind.Codex, PathText.LastSegment(group.Key), group.Key, sessions, bytes));
        }
        return projects.OrderByDescending(p => p.LastActivity).ToList();
    }

    private static string NonEmpty(string? preferred, string? fallback) =>
        string.IsNullOrEmpty(preferred) ? fallback ?? "" : preferred;
}

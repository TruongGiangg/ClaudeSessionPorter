
using System.Security.Cryptography;
using System.Text;
using ClaudeSessionPorter.Core.Shared;
using ClaudeSessionPorter.Core.Shared.Contracts;

namespace ClaudeSessionPorter.Core.Codex;

internal sealed record CodexLocalSnapshot(CodexLocalThread Thread, string Checksum);

internal sealed record CodexRolloutWrite(string Id, string Path, byte[] Stored, byte[] Decoded,
    byte[]? OriginalStored, byte[]? OriginalDecoded, CodexIncomingThread Source, string Title, MergeAction Action);

internal sealed record CodexImportWork(ImportPlan Plan, string DatabaseSignature, IReadOnlyList<CodexRolloutWrite> Writes,
    IReadOnlyDictionary<string, CodexLocalSnapshot> Local, IReadOnlyList<CodexDbWrite> Rows,
    IReadOnlyList<CodexThreadRow> Updates, IReadOnlyList<CodexSpawnEdge> Edges,
    IReadOnlyList<string> Invalidations, TaskIdentity Identity);

internal sealed record TaskIdentity(string Signature);

internal static class CodexImportPlanner
{
    private static readonly Guid CopyNamespace = new("751fa07e-a74e-40d8-9420-af499e89b819");
    private const string CacheNote = "Làm mới cache lịch sử của đúng thread này (turns, items, projection, realtime).";

    internal static async Task<CodexImportWork> BuildAsync(CodexPaths paths, ImportRequest request,
        IProgress<PorterProgress>? progress, CancellationToken ct)
    {
        if (request.PathMappings is null || request.PathMappings.Count == 0 ||
            request.PathMappings.Any(m => m is null || !CodexPaths.IsAbsolute(m.SourcePrefix) || !CodexPaths.IsAbsolute(m.TargetPrefix)))
            throw new PorterException("Cần cung cấp mapping đường dẫn tuyệt đối cho project Codex.");
        if ((request.TargetId is not null && !request.TargetId.Equals("local", StringComparison.OrdinalIgnoreCase))
            || !Enum.IsDefined(request.ConflictMode))
            throw new PorterException("Codex chỉ hỗ trợ đích local và chế độ xử lý xung đột hợp lệ.");
        if (request.IgnoreRunningProcesses && !paths.CanBypassProcessGuard())
            throw new PorterException("Chỉ được bỏ qua kiểm tra tiến trình với sandbox thật bên dưới thư mục TEMP.");

        paths.EnsureSafeTarget(paths.Sessions);
        paths.EnsureSafeTarget(paths.ArchivedSessions);
        paths.EnsureSafeTarget(paths.StateDb);
        paths.EnsureSafeTarget(paths.HistoryDb);

        var tracker = new ThrottledProgress(progress);
        tracker.Report(new PorterProgress(0, 2, "Đọc package và dữ liệu Codex", 0, 2, null, true));
        var inputStamp = await DatabaseSignatureAsync(paths, ct).ConfigureAwait(false);
        var inventory = await CodexScanner.ReadAsync(paths, includeVersions: true, ct).ConfigureAwait(false);
        var map = new CodexPathMapping(CanonicalTargetMappings(request.PathMappings, inventory));
        var package = await CodexPackage.ReadAsync(request, map, ct).ConfigureAwait(false);
        var localProject = map.Map(package.Manifest.SourceProjectPath)
            ?? throw new PorterException("Cần mapping bao phủ đường dẫn project trong package Codex.");
        var snapshots = await ReadLocalSnapshotsAsync(inventory, ct).ConfigureAwait(false);
        var warnings = new List<string>();
        var errors = new List<string>();
        var actions = new List<PlannedSessionAction>();
        var writes = new List<CodexRolloutWrite>();
        var retainedBytes = package.DecodedBytes;
        if (request.CreateDesktopEntries)
            warnings.Add("Tùy chọn tạo mục Desktop chỉ áp dụng cho Claude.");
        ApplyVersionGuard(paths, package, inventory, request, warnings, errors);

        tracker.Report(new PorterProgress(1, 2, "So sánh rollout và quan hệ cha–con", 1, 2, null, true));
        foreach (var group in package.Threads.Keys.GroupBy(package.RootOf, StringComparer.OrdinalIgnoreCase))
        {
            ct.ThrowIfCancellationRequested();
            var sourceIds = group.OrderBy(package.DepthOf).ThenBy(id => id, StringComparer.Ordinal).ToArray();
            var comparisons = new Dictionary<string, CodexComparison>(StringComparer.OrdinalIgnoreCase);
            var comparisonBytes = retainedBytes;
            foreach (var id in sourceIds)
            {
                var source = package.Threads[id];
                var comparison = await CompareAsync(source, id, source.Details.Parent?.ParentId, inventory, snapshots, errors, ct)
                    .ConfigureAwait(false);
                comparisons[id] = comparison;
                comparisonBytes = CodexRolloutCodec.CountMergeBytes(comparisonBytes, comparison.Stored, comparison.Decoded);
            }

            var containsConflict = comparisons.Values.Any(c => c.Action == MergeAction.ConflictSkipped);
            if (containsConflict && request.ConflictMode == ConflictMode.Skip)
            {
                foreach (var id in sourceIds)
                {
                    var thread = package.Threads[id];
                    var comparison = comparisons[id];
                    var action = comparison.Action is MergeAction.Unchanged or MergeAction.KeptLocalNewer
                        ? comparison.Action : MergeAction.ConflictSkipped;
                    actions.Add(MakeAction(thread, comparison, action, null,
                        action == MergeAction.ConflictSkipped ? "Giữ nguyên cây thread Codex cục bộ vì có dữ liệu rẽ nhánh." : null));
                }
                continue;
            }

            Dictionary<string, string>? newIds = null;
            if (containsConflict)
            {
                var seed = string.Join("|", sourceIds.Select(id =>
                    id + ":" + SharedFileReader.Sha256Hex(package.Threads[id].Rewrite.Bytes)));
                var digest = SharedFileReader.Sha256Hex(Encoding.UTF8.GetBytes(seed));
                newIds = sourceIds.ToDictionary(id => id, id => Uuid5(CopyNamespace, group.Key + "/" + digest + "/" + id),
                    StringComparer.OrdinalIgnoreCase);
            }

            foreach (var id in sourceIds)
            {
                var source = package.Threads[id];
                var comparison = comparisons[id];
                var targetId = newIds?.GetValueOrDefault(id) ?? id;
                var targetTitle = newIds is null ? source.Entry.Title : CopyTitle(source.Entry.Title, package.Manifest.SourceMachine);
                var rewritten = source.Rewrite;
                if (newIds is not null)
                {
                    if (rewritten.Malformed > 0)
                        errors.Add($"Thread {id} có dòng JSON lỗi. Không thể đổi ID một cách đầy đủ khi sao chép xung đột.");
                    rewritten = CodexRolloutRewriter.Rewrite(rewritten.Bytes, mapping: null, newIds, ct);
                    var copiedParent = source.Details.Parent is { } parent ? newIds[parent.ParentId] : null;
                    comparison = await CompareAsync(source with { Rewrite = rewritten }, targetId, copiedParent,
                        inventory, snapshots, errors, ct).ConfigureAwait(false);
                    if (comparison.Action is MergeAction.ConflictSkipped or MergeAction.Extended)
                    {
                        errors.Add($"UUID bản sao của thread {id} đã tồn tại với nội dung khác. Không ghi đè bản sao đó.");
                        continue;
                    }
                }

                if (rewritten.Unmapped > 0 || source.Rewrite.Unmapped > 0)
                    warnings.Add($"Thread {id} có {source.Rewrite.Unmapped} đường dẫn workspace nằm ngoài mapping.");
                if (source.Rewrite.Malformed > 0)
                    warnings.Add($"Thread {id} có {source.Rewrite.Malformed} dòng JSON lỗi được giữ nguyên byte.");
                var action = newIds is not null && comparison.Action == MergeAction.Added
                    ? MergeAction.ConflictCopied : comparison.Action;
                var note = action == MergeAction.Extended && File.Exists(paths.HistoryDb) ? CacheNote :
                    newIds is not null ? $"Bản sao cây thread Codex ({targetId})." : null;
                actions.Add(MakeAction(source, comparison, action, newIds is null ? null : targetId, note));
                if (action is not (MergeAction.Added or MergeAction.ConflictCopied or MergeAction.Extended))
                    continue;

                var targetPath = comparison.LocalPath ?? source.Name.PathIn(
                    source.Details.Archived ? paths.ArchivedSessions : paths.Sessions, targetId, source.Details.Archived);
                paths.EnsureSafeTarget(targetPath);
                var decoded = action == MergeAction.Extended && comparison.Decoded is not null
                    ? PreserveLocalPrefix(comparison.Decoded, rewritten.Bytes) : rewritten.Bytes;
                var stored = await CodexRolloutCodec.EncodeAsync(decoded, CodexRolloutCodec.IsCompressed(targetPath), ct)
                    .ConfigureAwait(false);
                retainedBytes = CodexRolloutCodec.CountMergeBytes(retainedBytes,
                    stored == source.Rewrite.Bytes ? null : stored,
                    decoded == source.Rewrite.Bytes || decoded == stored ? null : decoded,
                    comparison.Stored, comparison.Decoded);
                writes.Add(new CodexRolloutWrite(targetId, targetPath, stored, decoded,
                    comparison.Stored, comparison.Decoded, source, targetTitle, action));
            }
        }

        var rows = new List<CodexDbWrite>();
        var updates = new List<CodexThreadRow>();
        var edges = new List<CodexSpawnEdge>();
        var versionsAllowed = File.Exists(paths.StateDb);
        if (versionsAllowed)
        {
            var changedIds = actions.Where(a => a.NewSessionId is not null)
                .ToDictionary(a => a.SessionId, a => a.NewSessionId!, StringComparer.OrdinalIgnoreCase);
            var metadataSources = new Dictionary<string, CodexIncomingThread>(StringComparer.OrdinalIgnoreCase);
            foreach (var write in writes)
            {
                if (write.Source.Details.Row is { } row && write.Action == MergeAction.Extended &&
                    inventory.Disk.Threads.ContainsKey(write.Id))
                    updates.Add(row);
                else if (!inventory.Disk.Threads.ContainsKey(write.Id))
                    AddMetadata(write.Id, write.Path, write.Source, write.Title);
            }

            // An earlier rollout-only apply or an interrupted state commit can leave identical content unindexed.
            foreach (var action in actions.Where(a => a.Action == MergeAction.Unchanged))
            {
                var id = action.NewSessionId ?? action.SessionId;
                if (inventory.Disk.Threads.ContainsKey(id) || !snapshots.TryGetValue(id, out var local))
                    continue;
                var source = package.Threads[action.SessionId];
                if (source.Details.Row is null)
                    continue;
                AddMetadata(id, local.Thread.RolloutPath!, source,
                    action.NewSessionId is null ? action.Title : CopyTitle(action.Title, package.Manifest.SourceMachine));
            }

            var indexed = inventory.Disk.Threads.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var (id, source) in metadataSources.OrderBy(item => package.DepthOf(item.Value.Metadata.Id)))
            {
                if (source.Details.Parent is { } parent)
                {
                    var parentId = changedIds.GetValueOrDefault(parent.ParentId, parent.ParentId);
                    if (!indexed.Contains(parentId))
                    {
                        warnings.Add($"Thread {source.Metadata.Id} được ghi dưới dạng rollout. Codex sẽ lập chỉ mục vì chưa có metadata của thread cha.");
                        continue;
                    }
                    edges.Add(new CodexSpawnEdge(parentId, id, parent.Status));
                }
                indexed.Add(id);
            }
            rows.RemoveAll(row => !indexed.Contains(row.Id));

            void AddMetadata(string id, string path, CodexIncomingThread source, string title)
            {
                if (source.Details.Row is not { } row)
                    return;
                var sourceCwd = CodexPaths.IsAbsolute(row.Cwd) ? row.Cwd : source.Metadata.Cwd;
                var cwd = map.Map(sourceCwd) ?? sourceCwd;
                // The native state stores a logical JSONL path even when the rollout is compressed.
                var logicalPath = CodexRolloutCodec.IsCompressed(path) ? path[..^4] : path;
                rows.Add(new CodexDbWrite(row, id, cwd, CodexPaths.PreservePrefix(row.RolloutPath, logicalPath), title));
                metadataSources.Add(id, source);
            }
        }

        var invalidations = File.Exists(paths.HistoryDb)
            ? writes.Where(w => w.Action == MergeAction.Extended).Select(w => w.Id).ToList() : [];
        var backups = writes.Where(w => w.OriginalStored is not null).Select(w => w.Path).ToList();
        if (rows.Count + updates.Count > 0)
            backups.AddRange(SqliteFiles(paths.StateDb));
        if (invalidations.Count > 0)
            backups.AddRange(SqliteFiles(paths.HistoryDb));
        var postStamp = await DatabaseSignatureAsync(paths, ct).ConfigureAwait(false);
        if (inputStamp != postStamp)
            throw new PorterException("SQLite Codex thay đổi trong lúc lập kế hoạch. Hãy thử lại.");

        var identity = new StringBuilder();
        identity.AppendLine(package.Checksum);
        identity.AppendLine(SharedFileReader.Sha256Hex(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(request)));
        identity.AppendLine(postStamp);
        foreach (var item in inventory.Threads.Values.OrderBy(s => s.Id, StringComparer.Ordinal))
            identity.AppendLine($"{item.Id}|{item.RolloutPath}|{snapshots.GetValueOrDefault(item.Id)?.Checksum}|{item.Ambiguous}");
        var plan = new ImportPlan(request, package.Manifest, localProject, actions,
            snapshots.Keys.Count(id => !package.Threads.ContainsKey(id)), backups, warnings.Distinct().ToList(), errors.Distinct().ToList());
        tracker.Report(new PorterProgress(1, 2, "Đã lập kế hoạch import Codex", 2, 2, null, true));
        return new CodexImportWork(plan, postStamp, writes, snapshots, rows, updates, edges, invalidations,
            new TaskIdentity(identity.ToString()));
    }

    private static IEnumerable<PathMapping> CanonicalTargetMappings(IEnumerable<PathMapping> mappings, CodexInventory inventory)
    {
        var known = inventory.Threads.Values
            .Where(t => t.RolloutPath is not null && CodexPaths.IsAbsolute(t.Cwd))
            .Select(t => CodexPaths.Normalize(t.Cwd))
            .OrderBy(p => p.Length).ThenBy(p => p, StringComparer.Ordinal).ToArray();
        foreach (var mapping in mappings)
        {
            var normalized = CodexPaths.Normalize(mapping.TargetPrefix);
            var match = known.FirstOrDefault(cwd => CodexPaths.Under(cwd, normalized));
            yield return match is null ? mapping : mapping with { TargetPrefix = match[..normalized.Length] };
        }
    }

    private static byte[] PreserveLocalPrefix(byte[] local, byte[] incoming)
    {
        if (incoming.AsSpan().StartsWith(local))
            return incoming;

        // TranscriptComparer intentionally treats LF and CRLF as the same line.
        var lines = SharedFileReader.CountLines(local);
        var offset = 0;
        for (var i = 0; i < lines; i++)
            offset = Array.IndexOf(incoming, (byte)'\n', offset) + 1;
        var complete = new byte[local.Length + incoming.Length - offset];
        local.CopyTo(complete, 0);
        incoming.AsSpan(offset).CopyTo(complete.AsSpan(local.Length));
        return complete;
    }

    private static PlannedSessionAction MakeAction(CodexIncomingThread source, CodexComparison comparison,
        MergeAction action, string? newId, string? note) =>
        new(source.Entry.SessionId, source.Entry.Title, action,
            comparison.LocalLines,
            SharedFileReader.CountLines(source.Rewrite.Bytes), newId, note);

    private static async Task<CodexComparison> CompareAsync(CodexIncomingThread source, string id, string? expectedParent,
        CodexInventory inventory, IReadOnlyDictionary<string, CodexLocalSnapshot> snapshots, List<string> errors, CancellationToken ct)
    {
        var incoming = source.Rewrite.Bytes;
        if (CodexRolloutCodec.HasUnterminatedTail(incoming))
            errors.Add($"Rollout nguồn {source.Entry.SessionId} có dòng cuối chưa kết thúc. Hãy đóng hoặc đợi Codex ghi xong rồi export lại.");
        if (!inventory.Threads.TryGetValue(id, out var local))
            return new CodexComparison(MergeAction.Added, null, null, null, null);

        if (local.Ambiguous || local.RolloutPath is null || !snapshots.TryGetValue(id, out var snapshot))
        {
            errors.Add($"Thread Codex cục bộ {id} thiếu rollout hoặc có nhiều rollout. Không thể merge an toàn.");
            return new CodexComparison(MergeAction.ConflictSkipped, null, null, null, null);
        }
        var stored = await CodexRolloutCodec.ReadStoredAsync(local.RolloutPath, ct).ConfigureAwait(false);
        if (SharedFileReader.Sha256Hex(stored) != snapshot.Checksum)
            throw new PorterException($"Rollout Codex {id} thay đổi trong lúc lập kế hoạch. Hãy thử lại.");
        var decoded = await CodexRolloutCodec.DecodeAsync(stored, CodexRolloutCodec.IsCompressed(local.RolloutPath), ct)
            .ConfigureAwait(false);
        var metadata = CodexRolloutCodec.ReadMetadata(decoded, id);
        var parent = inventory.Parents.GetValueOrDefault(id)?.ParentId ?? metadata.ParentId;
        var localLines = SharedFileReader.CountLines(decoded);
        if (parent is not null && !parent.Equals(expectedParent, StringComparison.OrdinalIgnoreCase))
            return new CodexComparison(MergeAction.ConflictSkipped, local.RolloutPath, localLines, null, null);
        var relation = TranscriptComparer.Compare(decoded, incoming, out var commonLines);
        var action = relation switch
        {
            TranscriptRelation.Identical when !CodexRolloutCodec.HasUnterminatedTail(decoded) => MergeAction.Unchanged,
            TranscriptRelation.IncomingExtendsLocal when !CodexRolloutCodec.HasUnterminatedTail(decoded) => MergeAction.Extended,
            TranscriptRelation.LocalExtendsIncoming when !CodexRolloutRewriter.HasResumeSettingsAfter(decoded, commonLines)
                => MergeAction.KeptLocalNewer,
            _ => MergeAction.ConflictSkipped,
        };
        return new CodexComparison(action, local.RolloutPath, localLines,
            action == MergeAction.Extended ? stored : null, action == MergeAction.Extended ? decoded : null);
    }

    private static async Task<Dictionary<string, CodexLocalSnapshot>> ReadLocalSnapshotsAsync(CodexInventory inventory, CancellationToken ct)
    {
        var result = new Dictionary<string, CodexLocalSnapshot>(StringComparer.OrdinalIgnoreCase);
        foreach (var thread in inventory.Threads.Values)
        {
            ct.ThrowIfCancellationRequested();
            if (thread.RolloutPath is null)
                continue;
            await using var input = SharedFileReader.OpenRead(thread.RolloutPath);
            result.Add(thread.Id, new CodexLocalSnapshot(thread,
                await SharedFileReader.Sha256HexAsync(input, ct).ConfigureAwait(false)));
        }
        return result;
    }

    internal static IEnumerable<string> SqliteFiles(string database)
    {
        foreach (var file in new[] { database, database + "-wal", database + "-shm" })
        {
            if (File.Exists(file))
                yield return file;
        }
    }

    internal static async Task<string> DatabaseSignatureAsync(CodexPaths paths, CancellationToken ct)
    {
        var signature = new StringBuilder();
        foreach (var database in new[] { paths.StateDb, paths.HistoryDb })
        {
            foreach (var file in new[] { database, database + "-wal" })
            {
                paths.EnsureSafeTarget(file);
                if (!File.Exists(file))
                {
                    signature.AppendLine("-");
                    continue;
                }
                await using var input = SharedFileReader.OpenRead(file);
                signature.AppendLine(await SharedFileReader.Sha256HexAsync(input, ct).ConfigureAwait(false));
            }
        }
        return signature.ToString();
    }

    private static void ApplyVersionGuard(CodexPaths paths, CodexPackage package, CodexInventory local, ImportRequest request,
        List<string> warnings, List<string> errors)
    {
        var versions = new List<string>();
        var packageVersions = package.Manifest.AgentVersions.Concat(package.Threads.Values.Select(t => t.Metadata.CliVersion))
            .Concat(package.Threads.Keys.Where(local.Threads.ContainsKey).Select(id => local.Threads[id].CliVersion));
        versions.AddRange(packageVersions.Where(v => !CodexPorter.TestedVersions.Contains(v, StringComparer.Ordinal))
            .Distinct().Select(v => string.IsNullOrEmpty(v) ? "cli_version không xác định" : "CLI " + v));
        if (File.Exists(paths.StateDb) && local.Disk.StateVersion != 64)
            versions.Add("state SQLite đích " + (local.Disk.StateVersion?.ToString() ?? "không xác định"));
        if (File.Exists(paths.HistoryDb) && local.Disk.HistoryVersion != 9)
            versions.Add("history SQLite đích " + (local.Disk.HistoryVersion?.ToString() ?? "không xác định"));
        if (package.Manifest.AgentData.TryGetValue("stateMigrationVersion", out var sourceState) && sourceState != "64")
            versions.Add("state SQLite nguồn " + sourceState);
        if (package.Manifest.AgentData.TryGetValue("historyMigrationVersion", out var sourceHistory) && sourceHistory != "9")
            versions.Add("history SQLite nguồn " + sourceHistory);
        if (versions.Count > 0)
        {
            var warning = "Phiên bản Codex chưa được xác minh: " + string.Join(", ", versions);
            warnings.Add(warning);
            if (!request.AllowUnknownVersion)
                errors.Add(warning + ". Chỉ áp dụng khi đã kiểm tra và bật cho phép phiên bản chưa thử.");
        }
    }

    private static string CopyTitle(string title, string? sourceMachine) =>
        title + (string.IsNullOrWhiteSpace(sourceMachine) ? " (imported)" : $" (imported {sourceMachine})");

    private static string Uuid5(Guid ns, string name)
    {
        var key = ns.ToByteArray(bigEndian: true).Concat(Encoding.UTF8.GetBytes(name)).ToArray();
        var hash = SHA1.HashData(key);
        hash[6] = (byte)((hash[6] & 0x0f) | 0x50);
        hash[8] = (byte)((hash[8] & 0x3f) | 0x80);
        return new Guid(hash.AsSpan(0, 16), bigEndian: true).ToString();
    }

    private sealed record CodexComparison(MergeAction Action, string? LocalPath, int? LocalLines, byte[]? Stored, byte[]? Decoded);
}

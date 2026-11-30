
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using ClaudeSessionPorter.Core.Shared;
using ClaudeSessionPorter.Core.Shared.Contracts;
using ClaudeSessionPorter.Core.Shared.Packaging;

namespace ClaudeSessionPorter.Core.Codex;

internal sealed record CodexPackageThread(string RolloutFileName, bool Archived, CodexThreadRow? Row, CodexSpawnEdge? Parent);

internal static class CodexExporter
{
    internal const string Rollouts = "codex/rollouts/";
    internal const string Threads = "codex/threads/";
    internal const string Index = "codex/session_index.jsonl";

    internal static async Task<ExportResult> ExportAsync(CodexPaths paths, ExportRequest request,
        IProgress<PorterProgress>? progress, CancellationToken ct)
    {
        paths.EnsureOutputOutsideAgentData(request.OutputPath);
        if (!CodexPaths.IsAbsolute(request.ProjectPath))
            throw new PorterException("Project Codex phải là đường dẫn tuyệt đối.");

        var inventory = await CodexScanner.ReadAsync(paths, includeVersions: true, ct).ConfigureAwait(false);
        var matching = inventory.Threads.Values
            .Where(t => CodexPaths.IsAbsolute(t.Cwd) && CodexPaths.Under(t.Cwd, request.ProjectPath))
            .Select(t => t.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var roots = matching.Select(inventory.RootOf).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (request.SessionIds is not null)
        {
            var requested = request.SessionIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
            if (requested.Any(id => !roots.Contains(id)))
                throw new PorterException("Chọn thread cha thuộc project Codex. Thread con được xuất cùng thread cha.");
            roots.IntersectWith(requested);
        }
        if (roots.Count == 0 || !roots.All(inventory.Threads.ContainsKey))
            throw new PorterException("Không tìm thấy thread cha hợp lệ cho project Codex đã chọn.");

        var selected = inventory.Threads.Values.Where(t => roots.Contains(inventory.RootOf(t.Id)))
            .OrderBy(t => t.Id, StringComparer.OrdinalIgnoreCase).ToList();
        if (selected.Any(t => t.RolloutPath is null || t.Ambiguous))
            throw new PorterException("Có thread được chọn thiếu rollout hoặc có nhiều bản rollout. Kiểm tra dữ liệu trước khi xuất.");

        using var writer = PackageWriter.Create(request.OutputPath);
        var agentData = new Dictionary<string, string>();
        AddVersion("stateMigrationVersion", inventory.Disk.StateVersion);
        AddVersion("historyMigrationVersion", inventory.Disk.HistoryVersion);
        if (inventory.Disk.CatalogVersion is not null)
            agentData["catalogMigrationVersion"] = inventory.Disk.CatalogVersion;
        var appVersion = CodexPorter.FindInstalledAppVersion();
        if (appVersion is not null)
            agentData["codexAppVersion"] = appVersion;

        var manifestThreads = new List<PackageSessionEntry>(selected.Count);
        var cliVersions = new HashSet<string>(StringComparer.Ordinal);
        var checksums = new Dictionary<string, string>(StringComparer.Ordinal);
        var warnings = new List<string>();
        var tracker = new ThrottledProgress(progress);
        var count = 0;
        foreach (var thread in selected)
        {
            ct.ThrowIfCancellationRequested();
            var diskPath = thread.RolloutPath!;
            var name = CodexRolloutName.Parse(Path.GetFileName(diskPath))
                ?? throw new PorterException($"Tên rollout Codex không hợp lệ cho thread {thread.Id}.");
            var stored = await CodexRolloutCodec.ReadStoredAsync(diskPath, ct).ConfigureAwait(false);
            var decoded = await CodexRolloutCodec.DecodeAsync(stored, name.Compressed, ct).ConfigureAwait(false);
            var metadata = CodexRolloutCodec.ReadMetadata(decoded, thread.Id);
            if (CodexRolloutCodec.HasUnterminatedTail(decoded))
                warnings.Add($"Rollout {thread.Id} có dòng cuối chưa kết thúc. Package giữ nguyên byte của file nguồn.");
            if (!string.IsNullOrWhiteSpace(metadata.CliVersion))
                cliVersions.Add(metadata.CliVersion);
            if (!string.IsNullOrWhiteSpace(thread.CliVersion))
                cliVersions.Add(thread.CliVersion);
            var rolloutEntry = Rollouts + thread.Id + (name.Compressed ? ".jsonl.zst" : ".jsonl");
            var threadEntry = Threads + thread.Id + ".json";
            inventory.Parents.TryGetValue(thread.Id, out var parent);
            var row = new CodexPackageThread(name.FileName, thread.Archived, thread.Row, parent);
            var rowBytes = JsonSerializer.SerializeToUtf8Bytes(row, PackageJson.Options);
            var checksum = SharedFileReader.Sha256Hex(stored);
            checksums.Add(rolloutEntry, checksum);
            checksums.Add(threadEntry, SharedFileReader.Sha256Hex(rowBytes));
            agentData["metadataSha256/" + thread.Id] = checksums[threadEntry];
            await writer.AddBytesAsync(rolloutEntry, stored, null, ct).ConfigureAwait(false);
            await writer.AddBytesAsync(threadEntry, rowBytes, null, ct).ConfigureAwait(false);

            manifestThreads.Add(new PackageSessionEntry(thread.Id, thread.Title, thread.LastActivity,
                SharedFileReader.CountLines(decoded), checksum, [rolloutEntry, threadEntry]));
            tracker.Report(new PorterProgress(0, 2, "Đóng gói rollout Codex", ++count, selected.Count + 1, rolloutEntry, true));
        }

        var indexBytes = await SelectIndexAsync(paths.SessionIndex, selected.Select(t => t.Id), ct).ConfigureAwait(false);
        if (indexBytes is not null)
        {
            await writer.AddBytesAsync(Index, indexBytes, null, ct).ConfigureAwait(false);
            agentData["sessionIndexSha256"] = SharedFileReader.Sha256Hex(indexBytes);
            checksums.Add(Index, agentData["sessionIndexSha256"]);
        }

        var manifest = new PackageManifest
        {
            Agent = AgentKind.Codex,
            ToolVersion = typeof(CodexPorter).Assembly.GetName().Version?.ToString() ?? "",
            SourceMachine = Environment.MachineName,
            SourceProjectPath = CodexPaths.Normalize(request.ProjectPath),
            ExportedAt = DateTimeOffset.UtcNow,
            AgentVersions = cliVersions.Order(StringComparer.Ordinal).ToArray(),
            AgentData = agentData,
            Sessions = manifestThreads,
        };
        await writer.WriteManifestAsync(manifest, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        writer.Commit();

        using var archive = ZipFile.OpenRead(writer.OutputPath);
        foreach (var (entry, expected) in checksums)
        {
            if (await PackageReader.Sha256OfEntryAsync(archive, entry, CancellationToken.None).ConfigureAwait(false) != expected)
                throw new PorterException("Package Codex đã tạo có dữ liệu không khớp SHA-256.");
        }
        tracker.Report(new PorterProgress(1, 2, "Đã xác minh package Codex", count + 1, selected.Count + 1, null, false));
        return new ExportResult(writer.OutputPath, count, checksums.Count + 1, new FileInfo(writer.OutputPath).Length,
            true, warnings.Count == 0 ? null : warnings);

        void AddVersion(string name, int? version)
        {
            if (version is not null)
                agentData[name] = version.Value.ToString(CultureInfo.InvariantCulture);
        }
    }

    private static async Task<byte[]?> SelectIndexAsync(string path, IEnumerable<string> ids, CancellationToken ct)
    {
        if (!File.Exists(path))
            return null;
        var selected = ids.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var input = await CodexRolloutCodec.ReadStoredAsync(path, ct).ConfigureAwait(false);
        using var output = new MemoryStream();
        foreach (var line in TranscriptComparer.SplitLines(input))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                using var json = JsonDocument.Parse(line);
                var id = CodexRolloutCodec.Text(json.RootElement, "id");
                if (id is not null && selected.Contains(id))
                {
                    output.Write(line.Span);
                    output.WriteByte((byte)'\n');
                }
            }
            catch (JsonException)
            {
                // The Desktop index is auxiliary and can contain a partially written entry.
            }
        }
        return output.Length == 0 ? null : output.ToArray();
    }
}

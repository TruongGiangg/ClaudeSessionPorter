
using System.IO.Compression;
using System.Text.Json;
using ClaudeSessionPorter.Core.Shared;
using ClaudeSessionPorter.Core.Shared.Contracts;
using ClaudeSessionPorter.Core.Shared.Packaging;

namespace ClaudeSessionPorter.Core.Codex;

internal sealed record CodexIncomingThread(PackageSessionEntry Entry, CodexPackageThread Details,
    CodexRolloutName Name, CodexRolloutMetadata Metadata, CodexRewrite Rewrite);

internal sealed record CodexPackage(PackageManifest Manifest, string Checksum,
    Dictionary<string, CodexIncomingThread> Threads, long DecodedBytes)
{
    internal string RootOf(string id)
    {
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        while (Threads[id].Details.Parent is { } parent)
        {
            if (!visited.Add(id) || !Threads.ContainsKey(parent.ParentId))
                throw new PorterException($"Quan hệ cha–con không đầy đủ hoặc có vòng lặp trong package Codex ({id}).");
            id = parent.ParentId;
        }
        return id;
    }

    internal int DepthOf(string id)
    {
        var depth = 0;
        while (Threads[id].Details.Parent is { } parent)
        {
            id = parent.ParentId;
            depth++;
        }
        return depth;
    }

    internal static void CheckManifest(PackageManifest manifest)
    {
        if (manifest.Agent != AgentKind.Codex)
            throw new PorterException("Package này không phải của Codex.");
        if (manifest.FormatVersion != PackageManifest.CurrentFormatVersion ||
            manifest.Sessions is null || manifest.Sessions.Count == 0 ||
            manifest.AgentData is null || manifest.AgentVersions is null ||
            string.IsNullOrEmpty(manifest.SourceProjectPath) || !CodexPaths.IsAbsolute(manifest.SourceProjectPath))
            throw new PorterException("Manifest Codex thiếu dữ liệu hoặc dùng định dạng không được hỗ trợ.");
    }

    internal static async Task<CodexPackage> ReadAsync(ImportRequest request, CodexPathMapping mapper, CancellationToken ct)
    {
        await using var file = new FileStream(request.PackagePath, FileMode.Open, FileAccess.Read, FileShare.Read,
            81920, FileOptions.Asynchronous);
        var packageChecksum = await SharedFileReader.Sha256HexAsync(file, ct).ConfigureAwait(false);
        file.Position = 0;
        using var zip = new ZipArchive(file, ZipArchiveMode.Read, leaveOpen: true);
        var manifest = await PackageReader.ReadManifestAsync(zip, ct).ConfigureAwait(false);
        CheckManifest(manifest);

        var entries = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in zip.Entries)
        {
            PackageEntryGuard.SafeRelative(item.FullName, "");
            if (!entries.Add(item.FullName))
                throw new PorterException("Package Codex chứa tên file bị trùng.");
        }
        entries.Remove(PackageReader.ManifestEntry);
        if (entries.Remove(CodexExporter.Index) || manifest.AgentData.ContainsKey("sessionIndexSha256"))
            _ = await ReadEntryAsync(zip, CodexExporter.Index, manifest.AgentData.GetValueOrDefault("sessionIndexSha256"), ct)
                .ConfigureAwait(false);

        var threads = new Dictionary<string, CodexIncomingThread>(StringComparer.OrdinalIgnoreCase);
        long decodedBytes = 0;
        foreach (var entry in manifest.Sessions)
        {
            ct.ThrowIfCancellationRequested();
            if (entry is null || !Guid.TryParseExact(entry.SessionId, "D", out var guid) ||
                entry.Title is null || entry.Files is null || entry.Files.Count != 2)
                throw new PorterException("Manifest Codex chứa mô tả thread không hợp lệ.");
            var id = guid.ToString();
            var metadataPath = CodexExporter.Threads + id + ".json";
            var plainPath = CodexExporter.Rollouts + id + ".jsonl";
            var rolloutEntry = entry.Files.Contains(plainPath + ".zst", StringComparer.Ordinal) ? plainPath + ".zst" : plainPath;
            if (!entry.Files.Contains(rolloutEntry, StringComparer.Ordinal) ||
                !entry.Files.Contains(metadataPath, StringComparer.Ordinal) ||
                !entries.Remove(rolloutEntry) || !entries.Remove(metadataPath))
                throw new PorterException($"Package Codex có file bị thiếu hoặc dùng sai đường dẫn cho thread {id}.");

            var detailsBytes = await ReadEntryAsync(zip, metadataPath, manifest.AgentData.GetValueOrDefault("metadataSha256/" + id), ct)
                .ConfigureAwait(false);
            var details = JsonSerializer.Deserialize<CodexPackageThread>(detailsBytes, PackageJson.Options);
            var name = details?.RolloutFileName is { } fileName ? CodexRolloutName.Parse(fileName) : null;
            if (details is null || name is null || name.Id != id ||
                name.Compressed != CodexRolloutCodec.IsCompressed(rolloutEntry) ||
                (details.Row is not null && (details.Row.Values is null || !id.Equals(details.Row.Id, StringComparison.OrdinalIgnoreCase))) ||
                (details.Parent is not null && (details.Parent.ChildId != id ||
                    !Guid.TryParseExact(details.Parent.ParentId, "D", out _))))
                throw new PorterException($"Metadata Codex của thread {id} không hợp lệ.");

            var stored = await ReadEntryAsync(zip, rolloutEntry, entry.Sha256, ct).ConfigureAwait(false);
            var decoded = await CodexRolloutCodec.DecodeAsync(stored, name.Compressed, ct).ConfigureAwait(false);
            var metadata = CodexRolloutCodec.ReadMetadata(decoded, id);
            if (!CodexPaths.IsAbsolute(metadata.Cwd) || entry.LineCount != SharedFileReader.CountLines(decoded) ||
                (metadata.ParentId is not null &&
                    !metadata.ParentId.Equals(details.Parent?.ParentId, StringComparison.OrdinalIgnoreCase)))
                throw new PorterException($"Rollout Codex {id} và metadata không khớp.");
            _ = CodexRolloutCodec.CountMergeBytes(decodedBytes, decoded);
            var rewritten = CodexRolloutRewriter.Rewrite(decoded, mapper, ids: null, ct);
            decodedBytes = CodexRolloutCodec.CountMergeBytes(decodedBytes, rewritten.Bytes);
            if (!threads.TryAdd(id, new CodexIncomingThread(entry, details, name, metadata, rewritten)))
                throw new PorterException($"Package Codex chứa ID thread {id} trùng lặp.");
        }

        if (entries.Count != 0)
            throw new PorterException("Package Codex có file ngoài manifest.");
        var package = new CodexPackage(manifest, packageChecksum, threads, decodedBytes);
        foreach (var id in threads.Keys)
            _ = package.RootOf(id);
        return package;
    }

    private static async Task<byte[]> ReadEntryAsync(ZipArchive zip, string name, string? sha, CancellationToken ct)
    {
        var item = zip.GetEntry(name) ?? throw new PorterException($"Package Codex thiếu file {name}.");
        if (item.Length > CodexRolloutCodec.MaxRolloutBytes)
            throw CodexRolloutCodec.RolloutTooLarge();
        await using var input = item.Open();
        var content = await CodexRolloutCodec.ReadBytesAsync(input, ct).ConfigureAwait(false);
        if (!SharedFileReader.Sha256Hex(content).Equals(sha, StringComparison.OrdinalIgnoreCase))
            throw new PorterException($"SHA-256 không khớp cho {name} trong package Codex.");
        return content;
    }
}

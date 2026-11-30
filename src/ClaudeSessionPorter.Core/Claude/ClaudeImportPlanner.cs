using System.IO.Compression;
using ClaudeSessionPorter.Core.Shared;
using ClaudeSessionPorter.Core.Shared.Contracts;
using ClaudeSessionPorter.Core.Shared.Packaging;

namespace ClaudeSessionPorter.Core.Claude;

/// <summary>Kind of file an import writes (drives step grouping and verification).</summary>
internal enum ImportFileKind
{
    Transcript,
    SessionFile,
    Memory,
    Desktop,
}

/// <summary>One file the import will write. <paramref name="Overwrites"/> = an existing file is replaced (backed up first).</summary>
internal sealed record PlannedWrite(string TargetPath, byte[] Content, bool Overwrites, ImportFileKind Kind);

/// <summary>Snapshot of a local transcript before import, for the "pre-existing sessions intact" check.</summary>
internal sealed record LocalTranscriptSnapshot(string SessionId, string Path, byte[] Content, bool HadPartialTail);

/// <summary>Full import work: the public plan plus the concrete writes behind it.</summary>
internal sealed record ClaudeImportWork(
    ImportPlan Plan,
    IReadOnlyList<PlannedWrite> Writes,
    IReadOnlyList<LocalTranscriptSnapshot> LocalBefore,
    PathMapper Mapper);

/// <summary>
/// Dry run of a Claude import. Reads the package and local data, decides per session (merge rules of
/// phase-02) and prepares every write in memory. Never writes anything.
/// </summary>
internal static class ClaudeImportPlanner
{
    private const string PlanStepLabel = "Đọc package & so sánh với máy này";

    public static async Task<ClaudeImportWork> BuildAsync(ClaudePaths paths, ImportRequest request, IProgress<PorterProgress>? progress, CancellationToken cancellationToken)
    {
        var warnings = new List<string>();
        var blocking = new List<string>();

        using var zip = OpenPackage(request.PackagePath);
        var manifest = await PackageReader.ReadManifestAsync(zip, cancellationToken).ConfigureAwait(false);
        if (manifest.Agent != AgentKind.Claude)
        {
            throw new PorterException($"Package này là của {manifest.Agent}, không phải Claude Code.");
        }

        ValidateEntries(zip);
        CheckVersions(manifest, request, warnings, blocking);

        var mapper = new PathMapper(request.PathMappings);
        var localProjectPath = mapper.MapOrNull(manifest.SourceProjectPath);
        if (localProjectPath is null)
        {
            throw new PorterException($"Chưa map đường dẫn project nguồn {manifest.SourceProjectPath} sang đường dẫn ở máy này.");
        }

        localProjectPath = PathText.Normalize(localProjectPath);
        var (folder, localProject) = await ResolveLocalFolderAsync(paths, localProjectPath, blocking, cancellationToken).ConfigureAwait(false);
        if (localProject is not null && !string.Equals(localProject.ProjectPath, localProjectPath, StringComparison.Ordinal))
        {
            // Use the spelling Claude already records on this machine (casing, slashes); otherwise every
            // rewritten cwd would differ from the local copy and every session would look diverged.
            localProjectPath = localProject.ProjectPath;
            mapper = new PathMapper([new PathMapping(manifest.SourceProjectPath, localProjectPath), .. request.PathMappings]);
        }

        var bucket = ResolveBucket(paths, request.TargetId, warnings, blocking);
        var bucketEntries = bucket is null ? [] : ClaudeDesktopStore.ReadEntries(bucket, warnings);
        var bucketByCli = bucketEntries.Where(e => e.CliSessionId is not null)
            .ToLookup(e => e.CliSessionId!, StringComparer.OrdinalIgnoreCase);

        var localBefore = new List<LocalTranscriptSnapshot>();
        foreach (var s in localProject?.Sessions ?? [])
        {
            localBefore.Add(await ReadLocalTranscriptAsync(s.SessionId, s.Scan.TranscriptPath, cancellationToken).ConfigureAwait(false));
        }

        var localById = localBefore.ToDictionary(s => s.SessionId, StringComparer.OrdinalIgnoreCase);
        var unmapped = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var writes = new List<PlannedWrite>();
        var actions = new List<PlannedSessionAction>();
        var tracker = new ThrottledProgress(progress);
        var done = 0;

        foreach (var entry in manifest.Sessions)
        {
            cancellationToken.ThrowIfCancellationRequested();
            tracker.Report(new PorterProgress(0, 1, PlanStepLabel, done, manifest.Sessions.Count, entry.Files[0], CanCancel: true));
            actions.Add(await PlanSessionAsync(paths, request, zip, manifest, entry, mapper, folder, localProjectPath, localById, bucket, bucketByCli, writes, unmapped, warnings, blocking, cancellationToken).ConfigureAwait(false));
            done++;
        }

        if (unmapped.Count > 0)
        {
            warnings.Add($"{unmapped.Count} đường dẫn nằm ngoài các map được giữ nguyên (ví dụ: {string.Join("; ", unmapped.Order(StringComparer.OrdinalIgnoreCase).Take(3))}). Thêm map nếu cần.");
        }

        await PlanMemoryAsync(zip, folder, manifest, writes, warnings, cancellationToken).ConfigureAwait(false);
        tracker.Report(new PorterProgress(0, 1, PlanStepLabel, done, manifest.Sessions.Count, null, CanCancel: true));

        var packageIds = new HashSet<string>(manifest.Sessions.Select(s => s.SessionId), StringComparer.OrdinalIgnoreCase);
        var plan = new ImportPlan(
            request,
            manifest,
            localProjectPath,
            actions,
            UntouchedLocalSessions: localBefore.Count(s => !packageIds.Contains(s.SessionId)),
            FilesToBackup: writes.Where(w => w.Overwrites).Select(w => w.TargetPath).ToList(),
            Warnings: warnings,
            BlockingErrors: blocking);
        return new ClaudeImportWork(plan, writes, localBefore, mapper);
    }

    private static async Task<PlannedSessionAction> PlanSessionAsync(
        ClaudePaths paths,
        ImportRequest request,
        ZipArchive zip,
        PackageManifest manifest,
        PackageSessionEntry entry,
        PathMapper mapper,
        string folder,
        string localProjectPath,
        IReadOnlyDictionary<string, LocalTranscriptSnapshot> localById,
        ClaudeDesktopBucket? bucket,
        ILookup<string, ClaudeDesktopEntry> bucketByCli,
        List<PlannedWrite> writes,
        HashSet<string> unmapped,
        List<string> warnings,
        List<string> blocking,
        CancellationToken cancellationToken)
    {
        if (!PackageEntryGuard.IsSafeFileName(entry.SessionId))
        {
            throw new PorterException($"Package chứa session id không hợp lệ: {entry.SessionId}");
        }

        var packed = await ReadEntryAsync(zip, entry.Files[0], cancellationToken).ConfigureAwait(false);
        if (!string.Equals(SharedFileReader.Sha256Hex(packed), entry.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            blocking.Add($"Session “{entry.Title}” trong package bị hỏng (sha256 không khớp).");
        }

        var rewrite = ClaudeJsonRewriter.RewriteTranscript(packed, mapper, null);
        unmapped.UnionWith(rewrite.UnmappedPaths);
        var incoming = rewrite.Bytes;
        var transcriptPath = Path.Combine(folder, entry.SessionId + ".jsonl");
        localById.TryGetValue(entry.SessionId, out var local);

        MergeAction action;
        int? localLines = local is null ? null : SharedFileReader.CountLines(local.Content);
        var packageLines = SharedFileReader.CountLines(incoming);
        string? newId = null;
        string? note;
        var targetId = entry.SessionId;

        if (local is null)
        {
            action = MergeAction.Added;
            note = "Session mới";
            writes.Add(new PlannedWrite(transcriptPath, incoming, File.Exists(transcriptPath), ImportFileKind.Transcript));
        }
        else
        {
            var relation = TranscriptComparer.Compare(local.Content, incoming, out var common);
            switch (relation)
            {
                case TranscriptRelation.Identical:
                    action = MergeAction.Unchanged;
                    note = "Giống hệt";
                    break;
                case TranscriptRelation.IncomingExtendsLocal:
                    action = MergeAction.Extended;
                    note = $"Máy nguồn làm tiếp {packageLines - localLines} dòng · bản máy này được backup";
                    writes.Add(new PlannedWrite(transcriptPath, incoming, Overwrites: true, ImportFileKind.Transcript));
                    if (local.HadPartialTail)
                    {
                        warnings.Add($"Session “{entry.Title}” ở máy này có dòng cuối ghi dở (không phải JSON hoàn chỉnh): dòng đó chỉ còn trong file backup.");
                    }

                    break;
                case TranscriptRelation.LocalExtendsIncoming:
                    action = MergeAction.KeptLocalNewer;
                    note = "Máy này đã làm tiếp, giữ bản máy này";
                    break;
                default:
                    if (request.ConflictMode == ConflictMode.Copy)
                    {
                        // Deterministic id: the same package always maps to the same copy, so re-importing
                        // never piles up duplicates and dry-run and apply agree on the id.
                        newId = DeterministicGuid($"copy:{entry.SessionId}:{entry.Sha256}").ToString();
                        targetId = newId;
                        incoming = ClaudeJsonRewriter.RewriteTranscript(packed, mapper, (entry.SessionId, newId)).Bytes;
                        if (localById.TryGetValue(newId, out var existingCopy))
                        {
                            var copyRelation = TranscriptComparer.Compare(existingCopy.Content, incoming, out _);
                            action = copyRelation == TranscriptRelation.Identical ? MergeAction.Unchanged : MergeAction.ConflictSkipped;
                            note = copyRelation == TranscriptRelation.Identical
                                ? "Bản copy của lần import trước đã có"
                                : "Bản copy của lần import trước đã được sửa ở máy này, giữ nguyên";
                        }
                        else
                        {
                            action = MergeAction.ConflictCopied;
                            note = $"Rẽ nhánh sau dòng {common} · thêm thành session mới";
                            writes.Add(new PlannedWrite(Path.Combine(folder, newId + ".jsonl"), incoming, Overwrites: false, ImportFileKind.Transcript));
                        }
                    }
                    else
                    {
                        action = MergeAction.ConflictSkipped;
                        note = $"Rẽ nhánh sau dòng {common} · giữ bản máy này";
                    }

                    break;
            }
        }

        var idChange = newId is null ? ((string, string)?)null : (entry.SessionId, newId);
        var overwriteAux = action is MergeAction.Extended or MergeAction.ConflictCopied;
        foreach (var file in entry.Files.Skip(1))
        {
            if (file.StartsWith(ClaudePackageExporter.DesktopPrefix, StringComparison.Ordinal))
            {
                continue;
            }

            var target = MapSessionFile(paths, folder, entry.SessionId, targetId, file);
            var content = await ReadEntryAsync(zip, file, cancellationToken).ConfigureAwait(false);
            if (file.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase))
            {
                content = ClaudeJsonRewriter.RewriteTranscript(content, mapper, idChange).Bytes;
            }

            AddIfNeeded(writes, target, content, overwriteAux, ImportFileKind.SessionFile, warnings);
        }

        // Every imported or already-present session gets a sidebar entry in the chosen bucket when it has none
        // (this is what makes a same-machine account switch work).
        if (bucket is not null)
        {
            await PlanDesktopAsync(request, zip, manifest, entry, mapper, localProjectPath, bucket, bucketByCli, targetId, idChange, writes, warnings, cancellationToken).ConfigureAwait(false);
        }

        return new PlannedSessionAction(entry.SessionId, entry.Title, action, localLines, packageLines, newId, note);
    }

    private static async Task PlanDesktopAsync(
        ImportRequest request,
        ZipArchive zip,
        PackageManifest manifest,
        PackageSessionEntry entry,
        PathMapper mapper,
        string localProjectPath,
        ClaudeDesktopBucket bucket,
        ILookup<string, ClaudeDesktopEntry> bucketByCli,
        string targetId,
        (string Old, string New)? idChange,
        List<PlannedWrite> writes,
        List<string> warnings,
        CancellationToken cancellationToken)
    {
        if (bucketByCli[targetId].Any())
        {
            return; // keep the local sidebar entry (title, archive state) untouched
        }

        var desktopFiles = entry.Files.Where(f => f.StartsWith(ClaudePackageExporter.DesktopPrefix, StringComparison.Ordinal)).ToList();
        foreach (var file in desktopFiles)
        {
            var name = Path.GetFileNameWithoutExtension(PackageEntryGuard.SafeRelative(file, ClaudePackageExporter.DesktopPrefix));
            if (!name.StartsWith("local_", StringComparison.Ordinal))
            {
                warnings.Add($"Bỏ qua mục sidebar có tên lạ trong package: {file}");
                continue;
            }

            var localId = idChange is null ? name : "local_" + DeterministicGuid("desktop:" + targetId);
            if (idChange is null && Path.Exists(Path.Combine(bucket.DirectoryPath, "deleted_" + StripLocalPrefix(localId))))
            {
                warnings.Add($"Mục sidebar của “{entry.Title}” đã bị xoá trên máy này trước đó, không tạo lại.");
                continue;
            }

            if (File.Exists(Path.Combine(bucket.DirectoryPath, localId + ".json")))
            {
                // Same file name but another session (no entry for targetId exists, checked above).
                localId = "local_" + DeterministicGuid("desktop-alt:" + targetId);
            }

            var raw = await ReadEntryAsync(zip, file, cancellationToken).ConfigureAwait(false);
            byte[] rewritten;
            try
            {
                rewritten = ClaudeJsonRewriter.RewriteDesktopEntry(raw, mapper, idChange, localId,
                    idChange is null ? null : $" (imported {manifest.SourceMachine})");
            }
            catch (System.Text.Json.JsonException)
            {
                warnings.Add($"Mục sidebar của “{entry.Title}” trong package không đọc được, bỏ qua.");
                continue;
            }

            writes.Add(new PlannedWrite(Path.Combine(bucket.DirectoryPath, localId + ".json"), rewritten, Overwrites: false, ImportFileKind.Desktop));
            return; // one sidebar entry per session is enough
        }

        if (desktopFiles.Count == 0 && request.CreateDesktopEntries)
        {
            var localId = "local_" + DeterministicGuid("desktop:" + targetId);
            var content = ClaudeJsonRewriter.CreateMinimalDesktopEntry(
                localId, targetId, localProjectPath, entry.Title,
                entry.LastActivity, entry.LastActivity, model: null);
            writes.Add(new PlannedWrite(Path.Combine(bucket.DirectoryPath, localId + ".json"), content, Overwrites: false, ImportFileKind.Desktop));
        }
    }

    private static async Task PlanMemoryAsync(ZipArchive zip, string folder, PackageManifest manifest, List<PlannedWrite> writes, List<string> warnings, CancellationToken cancellationToken)
    {
        var prefix = ClaudePackageExporter.ProjectPrefix + "memory/";
        foreach (var e in zip.Entries.Where(e => e.FullName.StartsWith(prefix, StringComparison.Ordinal) && !e.FullName.EndsWith('/')))
        {
            var rel = PackageEntryGuard.SafeRelative(e.FullName, prefix);
            var target = Path.Combine(folder, "memory", rel);
            var content = await ReadEntryAsync(zip, e.FullName, cancellationToken).ConfigureAwait(false);
            if (!File.Exists(target))
            {
                writes.Add(new PlannedWrite(target, content, Overwrites: false, ImportFileKind.Memory));
                continue;
            }

            var local = await SharedFileReader.ReadAllBytesAsync(target, cancellationToken).ConfigureAwait(false);
            if (local.AsSpan().SequenceEqual(content))
            {
                continue;
            }

            // Pick a free "<name>.imported-<machine>-<date>[-n]<ext>" name; never overwrite an earlier imported copy.
            var dir = Path.GetDirectoryName(target)!;
            var stem = $"{Path.GetFileNameWithoutExtension(target)}.imported-{Sanitize(manifest.SourceMachine)}-{manifest.ExportedAt:yyyyMMdd}";
            string? alt = null;
            var alreadyThere = false;
            for (var n = 1; alt is null; n++)
            {
                var candidate = Path.Combine(dir, (n == 1 ? stem : $"{stem}-{n}") + Path.GetExtension(target));
                if (!File.Exists(candidate))
                {
                    alt = candidate;
                }
                else if ((await SharedFileReader.ReadAllBytesAsync(candidate, cancellationToken).ConfigureAwait(false)).AsSpan().SequenceEqual(content))
                {
                    alreadyThere = true;
                    alt = candidate;
                }
            }

            if (alreadyThere)
            {
                continue;
            }

            writes.Add(new PlannedWrite(alt, content, Overwrites: false, ImportFileKind.Memory));
            warnings.Add($"Memory {rel} khác bản máy này: giữ bản máy này, bản từ package lưu thành {Path.GetFileName(alt)} để bạn tự gộp.");
        }
    }

    /// <summary>
    /// Missing → create. Present and different → replace only when the session itself is being extended, and for
    /// <c>.jsonl</c> files only when the local copy is a strict line prefix (never lose local subagent work).
    /// </summary>
    private static void AddIfNeeded(List<PlannedWrite> writes, string target, byte[] content, bool overwriteIfDifferent, ImportFileKind kind, List<string> warnings)
    {
        if (!File.Exists(target))
        {
            writes.Add(new PlannedWrite(target, content, Overwrites: false, kind));
            return;
        }

        if (!overwriteIfDifferent)
        {
            return;
        }

        byte[] local;
        try
        {
            local = File.ReadAllBytes(target);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            warnings.Add($"Không đọc được {target} ({ex.Message}): giữ nguyên file ở máy này.");
            return;
        }

        if (local.AsSpan().SequenceEqual(content))
        {
            return;
        }

        if (target.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase)
            && TranscriptComparer.Compare(local, content, out _) != TranscriptRelation.IncomingExtendsLocal)
        {
            warnings.Add($"{Path.GetFileName(target)} ở máy này khác bản package (không phải nối tiếp): giữ bản máy này.");
            return;
        }

        writes.Add(new PlannedWrite(target, content, Overwrites: true, kind));
    }

    /// <summary>
    /// Local transcript as Claude left it. Claude is closed during import, so an unterminated last line that is
    /// valid JSON is a complete record (only the '\n' is missing) and is kept; real garbage is dropped from the
    /// comparison and flagged.
    /// </summary>
    internal static async Task<LocalTranscriptSnapshot> ReadLocalTranscriptAsync(string sessionId, string path, CancellationToken cancellationToken)
    {
        var bytes = await SharedFileReader.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
        var cut = Array.LastIndexOf(bytes, (byte)'\n') + 1;
        if (cut == bytes.Length)
        {
            return new LocalTranscriptSnapshot(sessionId, path, bytes, HadPartialTail: false);
        }

        try
        {
            using var _ = System.Text.Json.JsonDocument.Parse(bytes.AsMemory(cut));
            return new LocalTranscriptSnapshot(sessionId, path, [.. bytes, (byte)'\n'], HadPartialTail: false);
        }
        catch (System.Text.Json.JsonException)
        {
            return new LocalTranscriptSnapshot(sessionId, path, bytes[..cut], HadPartialTail: true);
        }
    }

    /// <summary>Stable GUID (UUID v5-style, SHA-256 based) from a string.</summary>
    internal static Guid DeterministicGuid(string seed)
    {
        var hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(seed));
        var bytes = hash[..16];
        bytes[6] = (byte)((bytes[6] & 0x0F) | 0x50); // version 5
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80); // RFC 4122 variant
        return new Guid(bytes, bigEndian: true);
    }

    /// <summary>Package path of a session file → local path (session id swapped for a copied session).</summary>
    private static string MapSessionFile(ClaudePaths paths, string folder, string sessionId, string targetId, string entryName)
    {
        var projectPrefix = ClaudePackageExporter.ProjectPrefix + sessionId + "/";
        if (entryName.StartsWith(projectPrefix, StringComparison.Ordinal))
        {
            return Path.Combine(folder, targetId, PackageEntryGuard.SafeRelative(entryName, projectPrefix));
        }

        var historyPrefix = ClaudePackageExporter.FileHistoryPrefix + sessionId + "/";
        if (entryName.StartsWith(historyPrefix, StringComparison.Ordinal))
        {
            return Path.Combine(paths.FileHistoryDir, targetId, PackageEntryGuard.SafeRelative(entryName, historyPrefix));
        }

        throw new PorterException($"Package chứa file không thuộc session {sessionId}: {entryName}");
    }

    private static async Task<(string Folder, ClaudeProjectData? Existing)> ResolveLocalFolderAsync(ClaudePaths paths, string localProjectPath, List<string> blocking, CancellationToken cancellationToken)
    {
        var existing = await ClaudeProjectScanner.FindProjectAsync(paths, localProjectPath, null, cancellationToken).ConfigureAwait(false);
        if (existing is not null)
        {
            return (existing.FolderPath, existing);
        }

        var folder = Path.Combine(paths.ProjectsDir, ClaudePathEncoder.Encode(localProjectPath));
        if (Directory.Exists(folder) && Directory.EnumerateFiles(folder, "*.jsonl").Any())
        {
            var other = await ClaudeProjectScanner.ScanFolderAsync(paths, folder, Enumerable.Empty<ClaudeDesktopEntry>().ToLookup(e => ""), cancellationToken).ConfigureAwait(false);
            blocking.Add($"Folder dữ liệu {Path.GetFileName(folder)} đã thuộc project khác ({other?.ProjectPath}). Không trộn hai project.");
        }

        return (folder, null);
    }

    private static ClaudeDesktopBucket? ResolveBucket(ClaudePaths paths, string? targetId, List<string> warnings, List<string> blocking)
    {
        var buckets = ClaudeDesktopStore.ListBuckets(paths);
        if (targetId is not null)
        {
            var match = buckets.FirstOrDefault(b => string.Equals(b.Id, targetId, StringComparison.OrdinalIgnoreCase));
            if (match is null)
            {
                blocking.Add($"Không tìm thấy tài khoản Claude Desktop {targetId} trên máy này.");
            }

            return match;
        }

        switch (buckets.Count)
        {
            case 0:
                warnings.Add("Không thấy dữ liệu Claude Desktop: chỉ import cho Claude Code CLI (không tạo mục sidebar).");
                return null;
            case 1:
                return buckets[0];
            default:
                blocking.Add($"Máy này có {buckets.Count} tài khoản Claude Desktop. Hãy chọn tài khoản đích.");
                return null;
        }
    }

    private static void CheckVersions(PackageManifest manifest, ImportRequest request, List<string> warnings, List<string> blocking)
    {
        var unknown = ClaudePorter.UntestedVersions(manifest.AgentVersions);
        if (unknown.Count == 0)
        {
            return;
        }

        var message = $"Package tạo bởi Claude Code {string.Join(", ", unknown)}, mới hơn bản đã kiểm thử ({string.Join(", ", ClaudePorter.TestedVersions)}).";
        if (request.AllowUnknownVersion)
        {
            warnings.Add(message);
        }
        else
        {
            blocking.Add(message + " Bật “cho phép version chưa test” nếu vẫn muốn import.");
        }
    }

    private static void ValidateEntries(ZipArchive zip)
    {
        string[] prefixes = [ClaudePackageExporter.ProjectPrefix, ClaudePackageExporter.FileHistoryPrefix, ClaudePackageExporter.DesktopPrefix];
        foreach (var e in zip.Entries)
        {
            if (e.FullName == PackageReader.ManifestEntry || e.FullName.EndsWith('/'))
            {
                continue;
            }

            var prefix = prefixes.FirstOrDefault(p => e.FullName.StartsWith(p, StringComparison.Ordinal))
                ?? throw new PorterException($"Package chứa file lạ: {e.FullName}. Không import package này.");
            PackageEntryGuard.SafeRelative(e.FullName, prefix);
        }
    }

    private static ZipArchive OpenPackage(string path)
    {
        try
        {
            return ZipFile.OpenRead(path);
        }
        catch (FileNotFoundException ex)
        {
            throw new PorterException($"Không tìm thấy file package: {path}", ex);
        }
        catch (InvalidDataException ex)
        {
            throw new PorterException($"File không phải package hợp lệ (zip hỏng): {path}", ex);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            throw new PorterException($"Không mở được file package {path}: {ex.Message}", ex);
        }
    }

    private static async Task<byte[]> ReadEntryAsync(ZipArchive zip, string name, CancellationToken cancellationToken)
    {
        var entry = zip.GetEntry(name) ?? throw new PorterException($"Package thiếu file {name}.");
        try
        {
            await using var s = entry.Open();
            using var ms = new MemoryStream((int)Math.Clamp(entry.Length, 0, 64L << 20)); // header length is untrusted
            await s.CopyToAsync(ms, cancellationToken).ConfigureAwait(false);
            return ms.ToArray();
        }
        catch (InvalidDataException ex)
        {
            throw new PorterException($"File {name} trong package bị hỏng.", ex);
        }
    }

    private static string StripLocalPrefix(string localId) =>
        localId.StartsWith("local_", StringComparison.OrdinalIgnoreCase) ? localId[6..] : localId;

    private static string Sanitize(string s) =>
        string.Concat(s.Select(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' ? c : '_'));
}

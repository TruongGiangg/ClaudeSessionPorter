
using System.Text;
using ClaudeSessionPorter.Core.Shared;
using ClaudeSessionPorter.Core.Shared.Contracts;
using ClaudeSessionPorter.Core.Shared.Packaging;
using Microsoft.Data.Sqlite;

namespace ClaudeSessionPorter.Core.Codex;

internal static class CodexImporter
{
    internal static async Task<ImportResult> ApplyAsync(CodexPaths paths, string backupDirectory, ImportPlan plan,
        TaskIdentity identity, Func<IReadOnlyList<RunningProcessInfo>> findRunningProcesses,
        IProgress<PorterProgress>? progress, CancellationToken ct)
    {
        if (!plan.CanApply)
            throw new PorterException("Kế hoạch import Codex còn lỗi chặn: " + string.Join(" ", plan.BlockingErrors));

        EnsureNotRunning(paths, plan.Request, findRunningProcesses);
        using var importLock = AcquireImportLock(paths);
        var work = await CodexImportPlanner.BuildAsync(paths, plan.Request, null, ct).ConfigureAwait(false);
        if (!work.Plan.CanApply || work.Identity != identity)
            throw new PorterException("Package hoặc dữ liệu Codex đã thay đổi từ lúc dry-run. Hãy lập kế hoạch lại.");

        string? backup = null;
        long backupBytes = 0;
        var tracker = new ThrottledProgress(progress);
        var total = work.Writes.Count + 2;
        var completed = 0;
        void Report(int step, string label, string? file, bool canCancel) =>
            tracker.Report(new PorterProgress(step, 3, label, completed, total, file, canCancel));

        if (work.Writes.Count + work.Rows.Count > 0)
        {
            paths.EnsureOutputOutsideAgentData(backupDirectory);
            foreach (var file in work.Plan.FilesToBackup)
            {
                paths.EnsureSafeTarget(file);
                PackageEntryGuard.SafeRelative(BackupWriter.EntryName(file), "");
            }
            if (work.DatabaseSignature != await CodexImportPlanner.DatabaseSignatureAsync(paths, ct).ConfigureAwait(false))
                throw new PorterException("SQLite Codex đã thay đổi trước khi backup. Hãy lập kế hoạch lại.");
            Report(0, "Backup dữ liệu Codex", null, true);
            (backup, backupBytes) = await BackupWriter.CreateAsync(backupDirectory,
                PathText.LastSegment(work.Plan.LocalProjectPath),
                work.Plan.FilesToBackup, work.Writes.Where(w => w.OriginalStored is null).Select(w => w.Path).ToArray(),
                file => Report(0, "Backup dữ liệu Codex", file, true), ct).ConfigureAwait(false);
            completed++;
            await CheckWritesAsync(paths, work, ct).ConfigureAwait(false);
            if (work.DatabaseSignature != await CodexImportPlanner.DatabaseSignatureAsync(paths, ct).ConfigureAwait(false))
                throw new PorterException("SQLite Codex đã thay đổi trong lúc backup. Hãy lập kế hoạch lại.");

            EnsureNotRunning(paths, plan.Request, findRunningProcesses);
            ct.ThrowIfCancellationRequested();
            Report(1, "Ghi rollout và metadata Codex", null, false);
            await WriteAsync(paths, work, backup,
                () => EnsureNotRunning(paths, plan.Request, findRunningProcesses),
                file => { completed++; Report(1, "Ghi rollout và metadata Codex", file, false); }).ConfigureAwait(false);
        }
        else
        {
            EnsureNotRunning(paths, plan.Request, findRunningProcesses);
            ct.ThrowIfCancellationRequested();
            completed++;
        }

        Report(2, "Kiểm tra dữ liệu sau import Codex", null, false);
        var verification = await VerifyAsync(work).ConfigureAwait(false);
        completed++;
        Report(2, "Đã kiểm tra dữ liệu sau import Codex", null, false);
        return new ImportResult(work.Plan.LocalProjectPath, work.Plan.Sessions, backup, backupBytes, 0, verification);
    }

    private static async Task CheckWritesAsync(CodexPaths paths, CodexImportWork work, CancellationToken ct)
    {
        foreach (var write in work.Writes)
        {
            ct.ThrowIfCancellationRequested();
            paths.EnsureSafeTarget(write.Path);
            var siblingPath = CodexRolloutCodec.IsCompressed(write.Path) ? write.Path[..^4] : write.Path + ".zst";
            if (File.Exists(siblingPath) || File.Exists(write.Path) != (write.OriginalStored is not null))
                throw new PorterException($"Rollout Codex {write.Id} đã thay đổi từ lúc lập kế hoạch.");
            if (write.OriginalStored is not null)
            {
                await using var input = SharedFileReader.OpenRead(write.Path);
                var current = await SharedFileReader.Sha256HexAsync(input, ct).ConfigureAwait(false);
                if (current != SharedFileReader.Sha256Hex(write.OriginalStored))
                    throw new PorterException($"Rollout Codex {write.Id} đã thay đổi từ lúc lập kế hoạch.");
            }
        }

        var written = work.Writes.Select(w => w.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var row in work.Rows.Where(r => !written.Contains(r.Id)))
        {
            var original = work.Local[row.Id];
            var path = original.Thread.RolloutPath!;
            paths.EnsureSafeTarget(path);
            await using var input = SharedFileReader.OpenRead(path);
            if (await SharedFileReader.Sha256HexAsync(input, ct).ConfigureAwait(false) != original.Checksum)
                throw new PorterException($"Rollout Codex {row.Id} đã thay đổi trước khi lưu metadata.");
        }
    }

    private static async Task WriteAsync(CodexPaths paths, CodexImportWork work, string backup, Action checkProcesses, Action<string> onWritten)
    {
        var published = new List<CodexRolloutWrite>();
        try
        {
            using var state = work.Rows.Count + work.Updates.Count + work.Edges.Count > 0
                ? CodexThreadStore.OpenForWrite(paths.StateDb) : null;
            using var stateTransaction = state?.BeginTransaction();
            using var history = work.Invalidations.Count > 0 ? CodexThreadStore.OpenForWrite(paths.HistoryDb) : null;
            using var historyTransaction = history?.BeginTransaction();
            if (state is not null && stateTransaction is not null)
            {
                CodexThreadStore.InsertThreads(state, stateTransaction, work.Rows, work.Edges);
                CodexThreadStore.UpdateExtended(state, stateTransaction, work.Updates);
            }
            if (history is not null && historyTransaction is not null)
            {
                CodexThreadStore.InvalidateHistory(history, historyTransaction, work.Invalidations);
                // A crash after publication must leave no projection tied to old rollout offsets.
                // Erasing this derived cache before publication is safe even if a write fails.
                historyTransaction.Commit();
            }

            foreach (var write in work.Writes)
            {
                await PublishRolloutAsync(paths, write, checkProcesses).ConfigureAwait(false);
                published.Add(write);
                onWritten(write.Path);
            }

            stateTransaction?.Commit();
        }
        catch (Exception ex)
        {
            var recoveryFailures = new List<Exception>();
            foreach (var write in published.AsEnumerable().Reverse())
            {
                try
                {
                    var current = await CodexRolloutCodec.ReadStoredAsync(write.Path, CancellationToken.None).ConfigureAwait(false);
                    if (!current.AsSpan().SequenceEqual(write.Stored))
                        throw new IOException("Rollout đã thay đổi sau khi Porter ghi.");
                    if (write.OriginalStored is null)
                        File.Delete(write.Path);
                    else
                        await AtomicFileWriter.WriteAllBytesAsync(write.Path, write.OriginalStored, allowOverwrite: true,
                            CancellationToken.None).ConfigureAwait(false);
                }
                catch (Exception restoreError) when (restoreError is IOException or UnauthorizedAccessException or PorterException)
                {
                    recoveryFailures.Add(restoreError);
                }
            }

            if (recoveryFailures.Count == 0)
                throw new PorterException($"Import Codex dừng khi ghi. Đã thu hồi các rollout vừa ghi. Backup: {backup}", ex);
            throw new PorterException($"Import Codex dừng và chưa thể thu hồi mọi file. Dùng bản backup tại {backup}.",
                new AggregateException(recoveryFailures.Prepend(ex)));
        }
    }

    private static async Task PublishRolloutAsync(CodexPaths paths, CodexRolloutWrite write, Action checkProcesses)
    {
        checkProcesses();
        EnsurePathAndSibling();
        if (write.OriginalStored is null)
        {
            await AtomicFileWriter.WriteAllBytesAsync(write.Path, write.Stored, allowOverwrite: false,
                CancellationToken.None).ConfigureAwait(false);
            return;
        }

        // Stage and flush the new bytes before checking the live file for the last time.
        var staged = $"{write.Path}.csp-stage-{Guid.NewGuid():N}.tmp";
        try
        {
            await AtomicFileWriter.WriteAllBytesAsync(staged, write.Stored, allowOverwrite: false,
                CancellationToken.None).ConfigureAwait(false);
            checkProcesses();
            EnsurePathAndSibling();
            await using var current = new FileStream(write.Path, FileMode.Open, FileAccess.Read,
                FileShare.Read | FileShare.Delete, 81920, FileOptions.Asynchronous);
            if (await SharedFileReader.Sha256HexAsync(current, CancellationToken.None).ConfigureAwait(false) !=
                SharedFileReader.Sha256Hex(write.OriginalStored))
                throw new PorterException($"Rollout Codex {write.Id} vừa thay đổi, dừng để giữ dữ liệu cục bộ.");

            // ReplaceFile permits the delete-sharing handle and keeps append access denied until publication.
            File.Replace(staged, write.Path, destinationBackupFileName: null);
        }
        finally
        {
            if (File.Exists(staged))
                File.Delete(staged);
        }

        void EnsurePathAndSibling()
        {
            paths.EnsureSafeTarget(write.Path);
            var sibling = CodexRolloutCodec.IsCompressed(write.Path) ? write.Path[..^4] : write.Path + ".zst";
            if (File.Exists(sibling))
                throw new PorterException($"Vừa xuất hiện một rollout khác cho thread Codex {write.Id}.");
        }
    }

    private static async Task<ImportVerification> VerifyAsync(CodexImportWork work)
    {
        var map = new CodexPathMapping(work.Plan.Request.PathMappings);
        int malformed = 0, remaining = 0, intact = 0;
        var writes = work.Writes.ToDictionary(w => w.Id, StringComparer.OrdinalIgnoreCase);
        foreach (var write in writes.Values)
        {
            var stored = await CodexRolloutCodec.ReadStoredAsync(write.Path, CancellationToken.None).ConfigureAwait(false);
            var decoded = await CodexRolloutCodec.DecodeAsync(stored, CodexRolloutCodec.IsCompressed(write.Path),
                CancellationToken.None).ConfigureAwait(false);
            if (!decoded.AsSpan().SequenceEqual(write.Decoded))
                throw new PorterException("Rollout Codex đã ghi không khớp nội dung được duyệt. Kiểm tra bản backup.");
            var inspection = CodexRolloutRewriter.Rewrite(decoded, map, null, CancellationToken.None, inspectOnly: true);
            remaining += inspection.Remaining;
            malformed += inspection.Malformed;
        }

        foreach (var snapshot in work.Local.Values)
        {
            if (writes.TryGetValue(snapshot.Thread.Id, out var write) && write.OriginalDecoded is not null)
            {
                if (write.Decoded.AsSpan().StartsWith(write.OriginalDecoded))
                    intact++;
                continue;
            }
            if (!File.Exists(snapshot.Thread.RolloutPath))
                continue;
            await using var stream = SharedFileReader.OpenRead(snapshot.Thread.RolloutPath!);
            if (await SharedFileReader.Sha256HexAsync(stream, CancellationToken.None).ConfigureAwait(false) == snapshot.Checksum)
                intact++;
        }
        return new ImportVerification(remaining, intact, work.Local.Count, malformed);
    }

    private static FileStream AcquireImportLock(CodexPaths paths)
    {
        var directory = Path.Combine(Path.GetTempPath(), "ClaudeSessionPorter", "codex-locks");
        paths.EnsureOutputOutsideAgentData(directory);
        Directory.CreateDirectory(directory);
        var name = SharedFileReader.Sha256Hex(Encoding.UTF8.GetBytes(CodexPaths.Normalize(paths.Home).ToUpperInvariant()));
        try
        {
            return new FileStream(Path.Combine(directory, name + ".lock"), FileMode.OpenOrCreate,
                FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException ex)
        {
            throw new PorterException("Một lần import khác đang dùng thư mục Codex này hoặc không khóa được sandbox.", ex);
        }
    }

    private static void EnsureNotRunning(CodexPaths paths, ImportRequest request,
        Func<IReadOnlyList<RunningProcessInfo>> findRunningProcesses)
    {
        if (request.IgnoreRunningProcesses)
        {
            if (!paths.CanBypassProcessGuard())
                throw new PorterException("Chỉ được bỏ qua kiểm tra tiến trình trong sandbox Codex bên dưới TEMP.");
            return;
        }
        var processes = findRunningProcesses();
        if (processes.Count > 0)
            throw new PorterException($"Codex đang chạy ({string.Join(", ", processes.Select(p => p.ProcessName + " PID " + p.ProcessId))}). Đóng Codex rồi thử lại.");
    }
}

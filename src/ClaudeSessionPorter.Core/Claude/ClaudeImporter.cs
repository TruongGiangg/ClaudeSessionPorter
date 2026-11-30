using ClaudeSessionPorter.Core.Shared;
using ClaudeSessionPorter.Core.Shared.Contracts;
using ClaudeSessionPorter.Core.Shared.Packaging;

namespace ClaudeSessionPorter.Core.Claude;

/// <summary>
/// Applies a Claude import: re-plans to make sure nothing changed, backs up every file it will overwrite,
/// writes atomically, then verifies. Existing sessions are only ever extended, never deleted.
/// </summary>
internal static class ClaudeImporter
{
    private static readonly string[] StepLabels =
    [
        "Backup file sẽ bị thay",
        "Đổi đường dẫn & ghi session",
        "Ghi mục sidebar Claude Desktop",
        "Verify sau import",
    ];

    public static async Task<ImportResult> ApplyAsync(
        ClaudePaths paths,
        ImportPlan plan,
        string backupDir,
        Func<IReadOnlyList<RunningProcessInfo>> findRunningProcesses,
        IProgress<PorterProgress>? progress,
        CancellationToken cancellationToken)
    {
        if (!plan.CanApply)
        {
            throw new PorterException("Kế hoạch còn lỗi chặn: " + string.Join(" ", plan.BlockingErrors));
        }

        EnsureNotRunning(plan, findRunningProcesses);

        // Re-plan against the current disk state; refuse if the user's data changed since the dry run.
        var work = await ClaudeImportPlanner.BuildAsync(paths, plan.Request, null, cancellationToken).ConfigureAwait(false);
        var before = plan.Sessions.Select(s => (s.SessionId, s.Action, s.NewSessionId));
        var now = work.Plan.Sessions.Select(s => (s.SessionId, s.Action, s.NewSessionId));
        if (!before.SequenceEqual(now) || !work.Plan.CanApply)
        {
            throw new PorterException("Dữ liệu trên máy này đã thay đổi từ lúc xem kế hoạch. Hãy xem lại kế hoạch rồi áp dụng.");
        }

        // Check again right before touching anything: Claude may have been started during the re-plan.
        EnsureNotRunning(plan, findRunningProcesses);

        // Session files first, the main transcript of each session last: if anything fails midway, a re-run still
        // sees the transcript as not-yet-imported and completes the session's other files.
        var writes = work.Writes
            .OrderBy(w => w.Kind switch
            {
                ImportFileKind.SessionFile => 0,
                ImportFileKind.Memory => 1,
                ImportFileKind.Transcript => 2,
                _ => 3,
            })
            .ToList();
        var total = 1 + writes.Count + 1;
        var tracker = new ThrottledProgress(progress);
        var done = 0;
        void Report(int step, string? file, bool canCancel) =>
            tracker.Report(new PorterProgress(step, StepLabels.Length, StepLabels[step], done, total, file, canCancel));

        // Step 0: backup (still cancellable, nothing written yet).
        Report(0, null, canCancel: true);
        string? backupPath = null;
        long backupBytes = 0;
        if (writes.Count > 0)
        {
            (backupPath, backupBytes) = await BackupWriter.CreateAsync(
                backupDir,
                PathText.LastSegment(work.Plan.LocalProjectPath),
                writes.Where(w => w.Overwrites && File.Exists(w.TargetPath)).Select(w => w.TargetPath).ToList(),
                writes.Where(w => !w.Overwrites).Select(w => w.TargetPath).ToList(),
                file => Report(0, file, canCancel: true),
                cancellationToken).ConfigureAwait(false);
        }

        done++;
        cancellationToken.ThrowIfCancellationRequested();

        // Steps 1–2: writing. From here the import runs to the end so data is never left half-imported.
        foreach (var write in writes.Where(w => w.Kind != ImportFileKind.Desktop))
        {
            Report(1, write.TargetPath, canCancel: false);
            await WriteAsync(write).ConfigureAwait(false);
            done++;
        }

        var desktopWrites = writes.Where(w => w.Kind == ImportFileKind.Desktop).ToList();
        foreach (var write in desktopWrites)
        {
            Report(2, write.TargetPath, canCancel: false);
            await WriteAsync(write).ConfigureAwait(false);
            done++;
        }

        // Step 3: verification.
        Report(3, null, canCancel: false);
        var verification = await VerifyAsync(work).ConfigureAwait(false);
        done++;
        Report(3, null, canCancel: false);

        return new ImportResult(
            work.Plan.LocalProjectPath,
            work.Plan.Sessions,
            backupPath,
            backupBytes,
            desktopWrites.Count,
            verification);
    }

    private static void EnsureNotRunning(ImportPlan plan, Func<IReadOnlyList<RunningProcessInfo>> findRunningProcesses)
    {
        if (plan.Request.IgnoreRunningProcesses)
        {
            return;
        }

        var running = findRunningProcesses();
        if (running.Count > 0)
        {
            throw new PorterException(
                $"Claude đang chạy ({string.Join(", ", running.Select(p => $"{p.ProcessName} PID {p.ProcessId}"))}). " +
                "Đóng Claude Desktop và mọi terminal đang chạy claude rồi thử lại.");
        }
    }

    private static async Task WriteAsync(PlannedWrite write)
    {
        try
        {
            await AtomicFileWriter.WriteAllBytesAsync(write.TargetPath, write.Content, write.Overwrites, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new PorterException($"Không ghi được {write.TargetPath}: {ex.Message}. Có thể khôi phục từ file backup.", ex);
        }
    }

    private static async Task<ImportVerification> VerifyAsync(ClaudeImportWork work)
    {
        var remaining = 0;
        foreach (var write in work.Writes)
        {
            var content = await File.ReadAllBytesAsync(write.TargetPath).ConfigureAwait(false);
            if (write.Kind == ImportFileKind.Desktop)
            {
                remaining += ClaudeJsonRewriter.CountRemainingSourcePathsInDesktopEntry(content, work.Mapper);
            }
            else if (write.TargetPath.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase))
            {
                remaining += ClaudeJsonRewriter.CountRemainingSourcePaths(content, work.Mapper);
            }
        }

        var intact = 0;
        foreach (var snapshot in work.LocalBefore)
        {
            // Claude is closed, so the file only changed if this import extended it.
            var current = await ClaudeImportPlanner.ReadLocalTranscriptAsync(snapshot.SessionId, snapshot.Path, CancellationToken.None).ConfigureAwait(false);
            var relation = TranscriptComparer.Compare(snapshot.Content, current.Content, out _);
            if (relation is TranscriptRelation.Identical or TranscriptRelation.IncomingExtendsLocal)
            {
                intact++;
            }
        }

        var malformed = work.Writes
            .Where(w => w.Kind is ImportFileKind.Transcript)
            .Sum(w => ClaudeSessionReader.Scan(w.TargetPath, w.Content).MalformedLines);

        return new ImportVerification(remaining, intact, work.LocalBefore.Count, malformed);
    }
}

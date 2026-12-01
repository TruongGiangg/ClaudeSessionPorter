using System.IO.Compression;
using System.Text;
using System.Text.Json;
using ClaudeSessionPorter.Core.Codex;
using ClaudeSessionPorter.Core.Shared.Contracts;
using ClaudeSessionPorter.Core.Shared.Localization;
using Microsoft.Data.Sqlite;
using static ClaudeSessionPorter.Tests.Codex.CodexFixture;

namespace ClaudeSessionPorter.Tests.Codex;

[Collection("Language")]
public sealed class CodexPorterTests : IDisposable
{
    private readonly CodexFixture _fixture = new();

    public CodexPorterTests() => AppLanguage.Apply("vi");

    public void Dispose() => _fixture.Dispose();

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_EmptyTarget_AddsRolloutAndMapsProject(bool compressed)
    {
        var original = _fixture.AddSourceThread(compressed: compressed);
        var (package, exported) = await _fixture.ExportAsync();
        var plan = await _fixture.PlanAsync(package);

        Assert.True(exported.HashesVerified);
        Assert.True(plan.CanApply, string.Join(Environment.NewLine, plan.BlockingErrors));
        Assert.Equal(TargetProject, plan.LocalProjectPath);
        Assert.Equal(MergeAction.Added, Assert.Single(plan.Sessions).Action);
        Assert.Empty(Directory.EnumerateFileSystemEntries(_fixture.TargetHome));
        Assert.False(Directory.Exists(_fixture.BackupDir));
        var result = await _fixture.Target.ApplyImportAsync(plan, null, CancellationToken.None);

        Assert.Equal(0, result.Verification.RemainingSourcePaths);
        Assert.Equal(0, result.Verification.SkippedMalformedLines);
        var imported = FindRollout(_fixture.TargetHome, ParentId);
        Assert.Equal(Path.GetFileName(original), Path.GetFileName(imported));
        Assert.Equal(RolloutPath(_fixture.TargetHome, ParentId, compressed), imported);
        using var meta = ReadRecord(imported, "session_meta");
        Assert.Equal(TargetProject, meta.RootElement.GetProperty("payload").GetProperty("cwd").GetString());
        var project = Assert.Single(await _fixture.Target.ListProjectsAsync(CancellationToken.None));
        Assert.Equal(AgentKind.Codex, project.Agent);
        Assert.Equal(TargetProject, project.ProjectPath);
        Assert.Equal(ParentId, Assert.Single(project.Sessions).Id);
    }

    [Fact]
    public async Task B_ExistingTargetSessionsAndMetadataSurvive()
    {
        _fixture.AddSourceThread();
        _fixture.AddSourceThread(ChildId);
        _fixture.AddSourceThread(GrandchildId);
        var own = _fixture.AddTargetThread(OwnId);
        var other = _fixture.AddTargetThread(OtherOwnId, compressed: true);
        var ownHash = Hash(own);
        var otherHash = Hash(other);
        var (package, _) = await _fixture.ExportAsync();

        var plan = await _fixture.PlanAsync(package);
        var result = await _fixture.Target.ApplyImportAsync(plan, null, CancellationToken.None);

        Assert.Equal(3, result.Sessions.Count);
        Assert.All(result.Sessions, session => Assert.Equal(MergeAction.Added, session.Action));
        Assert.Equal(2, plan.UntouchedLocalSessions);
        Assert.Equal(2, result.Verification.PreexistingSessionsIntact);
        Assert.Equal(2, result.Verification.PreexistingSessionsTotal);
        Assert.Equal(ownHash, Hash(own));
        Assert.Equal(otherHash, Hash(other));

        using var state = OpenDatabase(Path.Combine(_fixture.TargetHome, "state_5.sqlite"), readOnly: true);
        Assert.Equal(5L, Scalar(state, "SELECT COUNT(*) FROM threads"));
        Assert.Equal(SourceTitle, Scalar(state, "SELECT title FROM threads WHERE id = $id", ("$id", ParentId)));
        Assert.Equal(DBNull.Value, Scalar(state, "SELECT project_id FROM threads WHERE id = $id", ("$id", ParentId)));
        Assert.Equal("fake-project", Scalar(state, "SELECT project_id FROM threads WHERE id = $id", ("$id", OwnId)));
        Assert.Equal(@"\\?\" + TargetProject, Scalar(state, "SELECT cwd FROM threads WHERE id = $id", ("$id", ParentId)));
        var path = Assert.IsType<string>(Scalar(state, "SELECT rollout_path FROM threads WHERE id = $id", ("$id", ParentId)));
        Assert.EndsWith(RolloutPath(_fixture.TargetHome, ParentId), path, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task C_CompressedLocalPrefixExtendsAndBackupContainsOriginalBytes()
    {
        var original = _fixture.AddSourceThread(compressed: true);
        EnsureState(_fixture.TargetHome);
        var (initialPackage, _) = await _fixture.ExportAsync();
        await _fixture.ImportAsync(initialPackage);
        var imported = FindRollout(_fixture.TargetHome, ParentId);
        var before = File.ReadAllBytes(imported);
        AppendMessage(original, "One more turn on machine A");
        var (extendedPackage, _) = await _fixture.ExportAsync();

        var plan = await _fixture.PlanAsync(extendedPackage);
        var result = await _fixture.Target.ApplyImportAsync(plan, null, CancellationToken.None);

        Assert.Contains(imported, plan.FilesToBackup);
        var action = Assert.Single(result.Sessions);
        Assert.Equal(MergeAction.Extended, action.Action);
        Assert.Equal(action.LocalLines + 1, action.PackageLines);
        Assert.Contains("One more turn on machine A", TextOfRollout(imported), StringComparison.Ordinal);
        Assert.NotNull(result.BackupPath);
        using var backup = ZipFile.OpenRead(result.BackupPath);
        var entry = Assert.Single(backup.Entries, e => e.Name == Path.GetFileName(imported));
        Assert.Equal(before, EntryBytes(entry));
    }

    [Fact]
    public async Task ExtendFromCrLfPackageKeepsExistingLfBytesAndAppendsIncomingLine()
    {
        var original = _fixture.AddSourceThread();
        var (firstPackage, _) = await _fixture.ExportAsync();
        await _fixture.ImportAsync(firstPackage);
        var local = FindRollout(_fixture.TargetHome, ParentId);
        var originalLf = TextOfRollout(local).Replace("\r\n", "\n", StringComparison.Ordinal);
        var localBytes = Encoding.UTF8.GetBytes(originalLf);
        WriteRollout(local, localBytes);

        const string newLine = """{"type":"response_item","payload":{"type":"message","role":"user","content":[{"type":"input_text","text":"Another turn"}]}}""";
        var incoming = TextOfRollout(original).Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace("\n", "\r\n", StringComparison.Ordinal);
        WriteRollout(original, Encoding.UTF8.GetBytes(incoming + newLine + "\r\n"));
        var (extension, _) = await _fixture.ExportAsync();

        var result = await _fixture.ImportAsync(extension);

        Assert.Equal(MergeAction.Extended, Assert.Single(result.Sessions).Action);
        Assert.Equal(1, result.Verification.PreexistingSessionsIntact);
        Assert.Equal(1, result.Verification.PreexistingSessionsTotal);
        Assert.Equal<byte>([.. localBytes, .. Encoding.UTF8.GetBytes(newLine + "\r\n")], File.ReadAllBytes(local));
    }

    [Fact]
    public async Task ExtendClearsOnlyItsProjectionAndBacksUpHistoryDatabase()
    {
        var original = _fixture.AddSourceThread();
        _fixture.AddTargetThread(OwnId);
        var (initialPackage, _) = await _fixture.ExportAsync();
        await _fixture.ImportAsync(initialPackage);
        var historyPath = Path.Combine(_fixture.TargetHome, "thread_history_1.sqlite");
        using (var history = OpenDatabase(historyPath))
        {
            Execute(history, ReadAsset("history-schema.sql"));
            AddProjection(history, ParentId);
            AddProjection(history, OwnId);
        }
        AppendMessage(original, "Another committed source turn");
        var (extension, _) = await _fixture.ExportAsync();

        var plan = await _fixture.PlanAsync(extension);
        var result = await _fixture.Target.ApplyImportAsync(plan, null, CancellationToken.None);

        var action = Assert.Single(result.Sessions);
        Assert.Equal(MergeAction.Extended, action.Action);
        Assert.Contains("cache", Assert.IsType<string>(action.Note), StringComparison.OrdinalIgnoreCase);
        Assert.Contains(historyPath, plan.FilesToBackup);
        Assert.NotNull(result.BackupPath);
        using var backup = ZipFile.OpenRead(result.BackupPath);
        var projectionBackup = Assert.Single(backup.Entries, entry => entry.Name == "thread_history_1.sqlite");
        var restored = Path.Combine(_fixture.Root, "restored-history.sqlite");
        projectionBackup.ExtractToFile(restored);
        using var saved = OpenDatabase(restored, readOnly: true);
        using var current = OpenDatabase(historyPath, readOnly: true);
        foreach (var table in new[] { "thread_turns", "thread_items", "thread_history_projection_state", "thread_realtime_items" })
        {
            var countSql = $"SELECT COUNT(*) FROM {table} WHERE thread_id = $id";
            Assert.Equal(1L, Scalar(saved, countSql, ("$id", ParentId)));
            Assert.Equal(1L, Scalar(saved, countSql, ("$id", OwnId)));
            Assert.Equal(0L, Scalar(current, countSql, ("$id", ParentId)));
            Assert.Equal(1L, Scalar(current, countSql, ("$id", OwnId)));
        }
    }

    [Fact]
    public async Task D_LocalNewerPlainRolloutDoesNotGetOverwrittenByCompressedPackage()
    {
        _fixture.AddSourceThread(compressed: true);
        var (package, _) = await _fixture.ExportAsync();
        await _fixture.ImportAsync(package);
        var compressed = FindRollout(_fixture.TargetHome, ParentId);
        var target = compressed[..^4];
        WriteRollout(target, ReadRollout(compressed));
        File.Delete(compressed);
        AppendMessage(target, "An extra user message on machine B");
        var hash = Hash(target);

        var result = await _fixture.ImportAsync(package);

        Assert.Equal(MergeAction.KeptLocalNewer, Assert.Single(result.Sessions).Action);
        Assert.Equal(hash, Hash(target));
        Assert.False(File.Exists(compressed));
        Assert.Null(result.BackupPath);
    }

    [Fact]
    public async Task E_DivergedParent_ConflictCopyClonesClusterWithStableThreadIds()
    {
        var source = _fixture.AddSourceThread();
        _fixture.AddSourceThread(ChildId, @"E:\Worker\independent", compressed: true, parentId: ParentId);
        _fixture.AddSourceThread(GrandchildId, @"E:\Worker\deeper", parentId: ChildId);
        EnsureState(_fixture.TargetHome);
        var (basePackage, _) = await _fixture.ExportAsync();
        await _fixture.ImportAsync(basePackage);
        var local = FindRollout(_fixture.TargetHome, ParentId);
        AppendMessage(local, "Diverged on machine B");
        AppendMessage(source, $"Diverged on machine A (historical text refers to {ParentId})");
        var localHash = Hash(local);
        var (divergedPackage, _) = await _fixture.ExportAsync();

        var skipped = await _fixture.ImportAsync(divergedPackage);

        Assert.Equal(MergeAction.ConflictSkipped, skipped.Sessions.Single(session => session.SessionId == ParentId).Action);
        Assert.Equal(localHash, Hash(local));
        Assert.Null(skipped.BackupPath);

        var plannedCopy = await _fixture.PlanAsync(divergedPackage, ConflictMode.Copy);
        var secondPlan = await _fixture.PlanAsync(divergedPackage, ConflictMode.Copy);
        var result = await _fixture.Target.ApplyImportAsync(plannedCopy, null, CancellationToken.None);
        var ids = new Dictionary<string, string>();
        foreach (var action in result.Sessions)
        {
            Assert.Equal(MergeAction.ConflictCopied, action.Action);
            var copyId = Assert.IsType<string>(action.NewSessionId);
            Assert.True(Guid.TryParseExact(copyId, "D", out _));
            Assert.Equal('5', copyId[14]);
            Assert.NotEqual(action.SessionId, copyId);
            Assert.Equal(plannedCopy.Sessions.Single(s => s.SessionId == action.SessionId).NewSessionId, copyId);
            Assert.Equal(secondPlan.Sessions.Single(s => s.SessionId == action.SessionId).NewSessionId, copyId);
            ids.Add(action.SessionId, copyId);
            var copy = FindRollout(_fixture.TargetHome, copyId);
            using var meta = ReadRecord(copy, "session_meta");
            Assert.Equal(copyId, meta.RootElement.GetProperty("payload").GetProperty("id").GetString());
            Assert.True(File.Exists(FindRollout(_fixture.TargetHome, action.SessionId)));
        }

        Assert.Equal(3, ids.Count);
        Assert.Equal(localHash, Hash(local));
        var parentCopy = FindRollout(_fixture.TargetHome, ids[ParentId]);
        Assert.Contains($"historical text refers to {ParentId}", TextOfRollout(parentCopy), StringComparison.Ordinal);
        var childCopy = FindRollout(_fixture.TargetHome, ids[ChildId]);
        using var childMeta = ReadRecord(childCopy, "session_meta");
        var spawn = childMeta.RootElement.GetProperty("payload").GetProperty("source").GetProperty("subagent").GetProperty("thread_spawn");
        Assert.Equal(ids[ParentId], spawn.GetProperty("parent_thread_id").GetString());

        using (var state = OpenDatabase(Path.Combine(_fixture.TargetHome, "state_5.sqlite"), readOnly: true))
        {
            Assert.Equal(6L, Scalar(state, "SELECT COUNT(*) FROM threads"));
            Assert.Equal(ParentId, Scalar(state, "SELECT parent_thread_id FROM thread_spawn_edges WHERE child_thread_id = $id", ("$id", ChildId)));
            Assert.Equal(ids[ParentId], Scalar(state, "SELECT parent_thread_id FROM thread_spawn_edges WHERE child_thread_id = $id", ("$id", ids[ChildId])));
            Assert.Equal(ids[ChildId], Scalar(state, "SELECT parent_thread_id FROM thread_spawn_edges WHERE child_thread_id = $id", ("$id", ids[GrandchildId])));
            var copiedMetadata = Assert.IsType<string>(Scalar(state, "SELECT source FROM threads WHERE id = $id", ("$id", ids[ChildId])));
            using var copiedSource = JsonDocument.Parse(copiedMetadata);
            var copiedSpawn = copiedSource.RootElement.GetProperty("subagent").GetProperty("thread_spawn");
            Assert.Equal(ids[ParentId], copiedSpawn.GetProperty("parent_thread_id").GetString());
        }

        var retry = await _fixture.ImportAsync(divergedPackage, ConflictMode.Copy);
        Assert.All(retry.Sessions, action => Assert.Equal(MergeAction.Unchanged, action.Action));
        Assert.Null(retry.BackupPath);
    }

    [Fact]
    public async Task F_SecondImportIsUnchangedAndWritesNoFilesOrBackup()
    {
        _fixture.AddSourceThread(compressed: true);
        EnsureState(_fixture.TargetHome);
        var (package, _) = await _fixture.ExportAsync();
        await _fixture.ImportAsync(package);
        var before = HashTree(_fixture.Root);

        var repeated = await _fixture.ImportAsync(package);

        Assert.Equal(MergeAction.Unchanged, Assert.Single(repeated.Sessions).Action);
        Assert.Null(repeated.BackupPath);
        Assert.Equal(before, HashTree(_fixture.Root));
    }

    [Fact]
    public async Task RepeatAfterRolloutOnlyImportAddsMissingMetadataOnce()
    {
        _fixture.AddSourceThread(compressed: true);
        var (package, _) = await _fixture.ExportAsync();
        await _fixture.ImportAsync(package);
        var rollout = FindRollout(_fixture.TargetHome, ParentId);
        var rolloutHash = Hash(rollout);
        var statePath = EnsureState(_fixture.TargetHome);

        var plan = await _fixture.PlanAsync(package);
        var repaired = await _fixture.Target.ApplyImportAsync(plan, null, CancellationToken.None);

        Assert.Equal(MergeAction.Unchanged, Assert.Single(repaired.Sessions).Action);
        Assert.Equal(statePath, Assert.Single(plan.FilesToBackup));
        using (var archive = ZipFile.OpenRead(Assert.IsType<string>(repaired.BackupPath)))
        {
            var stateBackup = Assert.Single(archive.Entries, entry => entry.Name == "state_5.sqlite");
            var restored = Path.Combine(_fixture.Root, "old-empty-state.sqlite");
            stateBackup.ExtractToFile(restored);
            using var oldState = OpenDatabase(restored, readOnly: true);
            Assert.Equal(0L, Scalar(oldState, "SELECT COUNT(*) FROM threads"));
        }
        using (var currentState = OpenDatabase(statePath, readOnly: true))
        {
            Assert.Equal(SourceTitle, Scalar(currentState, "SELECT title FROM threads WHERE id = $id", ("$id", ParentId)));
            var path = Assert.IsType<string>(Scalar(currentState, "SELECT rollout_path FROM threads WHERE id = $id", ("$id", ParentId)));
            Assert.EndsWith(rollout[..^4], path, StringComparison.OrdinalIgnoreCase);
        }
        Assert.Equal(rolloutHash, Hash(rollout));
        var beforeRepeat = HashTree(_fixture.Root);

        var repeat = await _fixture.ImportAsync(package);

        Assert.Equal(MergeAction.Unchanged, Assert.Single(repeat.Sessions).Action);
        Assert.Null(repeat.BackupPath);
        Assert.Equal(beforeRepeat, HashTree(_fixture.Root));
    }

    [Fact]
    public async Task G_ExcludedCodexDataStaysOutOfPackageAndSurvivesImport()
    {
        const string catalog = "sqlite/codex.db";
        string[] excluded = ["memories_1.sqlite", "memories/MEMORY.md", "logs_2.sqlite",
            "config.toml", "auth.json", ".codex-global-state.json"];
        _fixture.AddSourceThread();
        File.WriteAllLines(Path.Combine(_fixture.SourceHome, "session_index.jsonl"), [IndexLine(ParentId)]);
        var targetIndex = Path.Combine(_fixture.TargetHome, "session_index.jsonl");
        File.WriteAllLines(targetIndex, [IndexLine(OwnId)]);
        var indexHash = Hash(targetIndex);
        foreach (var path in excluded)
        {
            WriteMarker(_fixture.SourceHome, path, "source marker");
            WriteMarker(_fixture.TargetHome, path, "target marker");
        }
        foreach (var home in new[] { _fixture.SourceHome, _fixture.TargetHome })
        {
            var catalogPath = Path.Combine(home, catalog);
            Directory.CreateDirectory(Path.Combine(home, "sqlite"));
            using var database = OpenDatabase(catalogPath);
            Execute(database, "CREATE TABLE fixture_marker (id TEXT PRIMARY KEY); INSERT INTO fixture_marker VALUES ('keep');");
        }
        var catalogHash = Hash(Path.Combine(_fixture.TargetHome, catalog));
        var (package, _) = await _fixture.ExportAsync();

        using (var archive = ZipFile.OpenRead(package))
        {
            Assert.All(archive.Entries, entry => Assert.True(
                entry.FullName is "manifest.json" or "codex/session_index.jsonl"
                || entry.FullName.StartsWith("codex/rollouts/", StringComparison.Ordinal)
                || entry.FullName.StartsWith("codex/threads/", StringComparison.Ordinal),
                $"Unexpected package entry: {entry.FullName}"));
        }
        await _fixture.ImportAsync(package);

        Assert.All(excluded, path => Assert.Equal("target marker", File.ReadAllText(Path.Combine(_fixture.TargetHome, path))));
        Assert.Equal(catalogHash, Hash(Path.Combine(_fixture.TargetHome, catalog)));
        Assert.Equal(indexHash, Hash(targetIndex));
    }

    [Fact]
    public async Task H_SeparateCodexHomeWithSameProjectPathImportsUsingOnlyLocalTarget()
    {
        _fixture.AddSourceThread();
        EnsureState(_fixture.TargetHome);
        var (package, _) = await _fixture.ExportAsync();
        var target = Assert.Single(await _fixture.Target.ListImportTargetsAsync(CancellationToken.None));
        var request = Request(package, targetId: target.Id) with { PathMappings = [new PathMapping(SourceProject, SourceProject)] };

        var plan = await _fixture.Target.PlanImportAsync(request, null, CancellationToken.None);
        var result = await _fixture.Target.ApplyImportAsync(plan, null, CancellationToken.None);

        Assert.Equal("local", target.Id);
        Assert.Equal(SourceProject, result.LocalProjectPath);
        Assert.Equal(0, result.DesktopEntriesCreated);
        Assert.Equal(MergeAction.Added, Assert.Single(result.Sessions).Action);
        Assert.Equal(File.ReadAllBytes(RolloutPath(_fixture.SourceHome, ParentId)),
            File.ReadAllBytes(FindRollout(_fixture.TargetHome, ParentId)));
    }

    [Fact]
    public async Task DifferentTargetPathCasingPreservesExistingProjectSpellingAndMerge()
    {
        _fixture.AddSourceThread();
        EnsureState(_fixture.TargetHome);
        var (package, _) = await _fixture.ExportAsync();
        await _fixture.ImportAsync(package);
        var before = HashTree(_fixture.Root);
        var request = Request(package) with { PathMappings = [new PathMapping(SourceProject, TargetProject.ToUpperInvariant())] };

        var plan = await _fixture.Target.PlanImportAsync(request, null, CancellationToken.None);
        var repeated = await _fixture.Target.ApplyImportAsync(plan, null, CancellationToken.None);

        Assert.Equal(TargetProject, plan.LocalProjectPath);
        Assert.Equal(MergeAction.Unchanged, Assert.Single(repeated.Sessions).Action);
        Assert.Null(repeated.BackupPath);
        Assert.Equal(before, HashTree(_fixture.Root));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task I_CodexProcessAtEitherApplyCheckBlocksWrites(int firstRunningCheck)
    {
        _fixture.AddSourceThread();
        EnsureState(_fixture.TargetHome);
        var (package, _) = await _fixture.ExportAsync();
        var apply = false;
        var checks = 0;
        var target = new CodexPorter(_fixture.TargetHome, _fixture.BackupDir,
            () => apply && ++checks >= firstRunningCheck ? [new RunningProcessInfo("codex", 4242)] : []);
        var before = HashTree(_fixture.TargetHome);
        var plan = await target.PlanImportAsync(Request(package) with { IgnoreRunningProcesses = false }, null, CancellationToken.None);

        apply = true;
        var failure = await Assert.ThrowsAsync<PorterException>(() => target.ApplyImportAsync(plan, null, CancellationToken.None));

        Assert.Contains("4242", failure.Message, StringComparison.Ordinal);
        Assert.Equal(firstRunningCheck, checks);
        Assert.Equal(before, HashTree(_fixture.TargetHome));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CancellationStopsBackupAndLetsAnAlreadyStartedWriteFinish(bool cancelDuringBackup)
    {
        _fixture.AddSourceThread();
        EnsureState(_fixture.TargetHome);
        var (package, _) = await _fixture.ExportAsync();
        var plan = await _fixture.PlanAsync(package);
        var before = HashTree(_fixture.TargetHome);
        using var cancellation = new CancellationTokenSource();
        var progress = new ImportProgress(snapshot =>
        {
            if (snapshot.CanCancel == cancelDuringBackup)
            {
                cancellation.Cancel();
            }
        });

        var apply = _fixture.Target.ApplyImportAsync(plan, progress, cancellation.Token);
        if (cancelDuringBackup)
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => apply);
            Assert.Equal(before, HashTree(_fixture.TargetHome));
        }
        else
        {
            var result = await apply;
            Assert.Equal(MergeAction.Added, Assert.Single(result.Sessions).Action);
            Assert.True(File.Exists(FindRollout(_fixture.TargetHome, ParentId)));
        }
        Assert.True(cancellation.IsCancellationRequested);
    }

    [Fact]
    public async Task FailedSecondRolloutPublicationRestoresFirstRolloutAndRollsBackMetadata()
    {
        var source = _fixture.AddSourceThread();
        var statePath = EnsureState(_fixture.TargetHome);
        var (basePackage, _) = await _fixture.ExportAsync();
        await _fixture.ImportAsync(basePackage);
        var existing = FindRollout(_fixture.TargetHome, ParentId);
        var existingBytes = File.ReadAllBytes(existing);
        AppendMessage(source, "Extend first rollout");
        _fixture.AddSourceThread(ChildId);
        var (extension, _) = await _fixture.ExportAsync();
        var plan = await _fixture.PlanAsync(extension);
        Assert.Collection(plan.Sessions,
            session => Assert.Equal((ParentId, MergeAction.Extended), (session.SessionId, session.Action)),
            session => Assert.Equal((ChildId, MergeAction.Added), (session.SessionId, session.Action)));
        var blockedDestination = RolloutPath(_fixture.TargetHome, ChildId);
        var blocked = false;
        var progress = new ImportProgress(snapshot =>
        {
            if (snapshot.CanCancel || blocked)
                return;
            // Simulate a filesystem change after the pre-write check. The move to this destination must fail.
            Directory.CreateDirectory(blockedDestination);
            blocked = true;
        });

        await Assert.ThrowsAsync<PorterException>(() => _fixture.Target.ApplyImportAsync(plan, progress, CancellationToken.None));

        Assert.True(blocked);
        Assert.Equal(existingBytes, File.ReadAllBytes(existing));
        Assert.False(File.Exists(blockedDestination));
        Assert.Empty(Directory.EnumerateFiles(_fixture.TargetHome, "*.tmp", SearchOption.AllDirectories));
        using var state = OpenDatabase(statePath, readOnly: true);
        Assert.Equal(0L, Scalar(state, "SELECT COUNT(*) FROM threads WHERE id = $id", ("$id", ChildId)));
    }

    [Fact]
    public async Task LocalAppendAfterBackupPreventsRolloutOverwrite()
    {
        var source = _fixture.AddSourceThread();
        var (initial, _) = await _fixture.ExportAsync();
        await _fixture.ImportAsync(initial);
        var local = FindRollout(_fixture.TargetHome, ParentId);
        var localPrefix = File.ReadAllBytes(local);
        const string lateAppend = "{\"type\":\"response_item\",\"payload\":{\"type\":\"message\",\"role\":\"user\",\"content\":[{\"type\":\"input_text\",\"text\":\"Local turn added after backup\"}]}}\n";
        AppendMessage(source, "Source extension");
        var (extension, _) = await _fixture.ExportAsync();
        var plan = await _fixture.PlanAsync(extension);
        Assert.Equal(MergeAction.Extended, Assert.Single(plan.Sessions).Action);
        var appended = false;
        var progress = new ImportProgress(snapshot =>
        {
            if (snapshot.CanCancel || appended)
                return;
            File.AppendAllText(local, lateAppend);
            appended = true;
        });

        await Assert.ThrowsAsync<PorterException>(() => _fixture.Target.ApplyImportAsync(plan, progress, CancellationToken.None));

        Assert.True(appended);
        Assert.Equal<byte>([.. localPrefix, .. Encoding.UTF8.GetBytes(lateAppend)], File.ReadAllBytes(local));
    }

    [Fact]
    public async Task J_MapsOnlyMatchingPathBoundariesAndKeepsHistoricalBytes()
    {
        var original = _fixture.AddSourceThread();
        var (package, _) = await _fixture.ExportAsync();

        await _fixture.ImportAsync(package);

        var imported = FindRollout(_fixture.TargetHome, ParentId);
        var originalLines = TextOfRollout(original).Split('\n');
        var importedLines = TextOfRollout(imported).Split('\n');
        using var meta = ReadRecord(imported, "session_meta");
        using var context = ReadRecord(imported, "turn_context");
        using var world = ReadRecord(imported, "world_state");
        using var threadSettings = ReadRecord(imported, "event_msg");
        var contextPayload = context.RootElement.GetProperty("payload");
        var runtimeRoots = meta.RootElement.GetProperty("payload").GetProperty("runtime_workspace_roots");
        var workspaceRoots = contextPayload.GetProperty("workspace_roots");
        var state = world.RootElement.GetProperty("payload").GetProperty("state");
        var local = state.GetProperty("environments").GetProperty("environments").GetProperty("local");
        var settings = threadSettings.RootElement.GetProperty("payload").GetProperty("thread_settings");
        Assert.Equal(TargetProject, runtimeRoots[0].GetString());
        Assert.Equal(@"E:\Prima2\project", runtimeRoots[1].GetString());
        Assert.Equal(TargetProject, contextPayload.GetProperty("cwd").GetString());
        Assert.Equal(TargetProject + @"\tests", workspaceRoots[0].GetString());
        Assert.Equal(@"E:\Prima\project2", workspaceRoots[1].GetString());
        Assert.Equal(@"E:\Prima2\project", workspaceRoots[2].GetString());
        Assert.Equal(TargetProject, local.GetProperty("cwd").GetString());
        Assert.Equal(SourceProject, local.GetProperty("filesystem").GetString());
        Assert.Equal(SourceProject, state.GetProperty("permissions").GetProperty("approved_command_prefixes")[0][0].GetString());
        Assert.Equal(TargetProject, settings.GetProperty("cwd").GetString());
        Assert.Equal(TargetProject, settings.GetProperty("runtime_workspace_roots")[0].GetString());
        Assert.Equal(originalLines[4], importedLines[4]);
        Assert.Contains(@"🚀 \u001b[0m a\/b \u0078", importedLines[4], StringComparison.Ordinal);
        Assert.Contains("\"type\" : \"turn_context\"", importedLines[1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task LiteralDottedAndBracketedKeysAreNotInterpretedAsMetadataFields()
    {
        var original = _fixture.AddSourceThread();
        const string record = """
            {"type":"event_msg","payload":{"thread_settings.cwd":"E:\\Prima\\project","thread_settings":{"cwd":"E:\\Prima\\project","runtime_workspace_roots[]":"E:\\Prima\\project","runtime_workspace_roots":["E:\\Prima\\project"]}}}
            """;
        AppendLine(original, record);
        var (package, _) = await _fixture.ExportAsync();

        await _fixture.ImportAsync(package);

        var imported = FindRollout(_fixture.TargetHome, ParentId);
        const string expected = """
            {"type":"event_msg","payload":{"thread_settings.cwd":"E:\\Prima\\project","thread_settings":{"cwd":"D:\\Work\\migrated","runtime_workspace_roots[]":"E:\\Prima\\project","runtime_workspace_roots":["D:\\Work\\migrated"]}}}
            """;
        Assert.EndsWith(expected + "\n", TextOfRollout(imported), StringComparison.Ordinal);
    }

    [Fact]
    public async Task ExportIncludesRecursiveChildrenAndStoresOriginalCompressedBytes()
    {
        var parent = _fixture.AddSourceThread();
        var child = _fixture.AddSourceThread(ChildId, @"E:\Worker\external", compressed: true, parentId: ParentId);
        _fixture.AddSourceThread(GrandchildId, @"E:\Worker\grandchild", parentId: ChildId);
        _fixture.AddSourceThread(OwnId, SourceProject + @"\nested", title: "Independent nested thread");
        _fixture.AddSourceThread(OtherOwnId, SourceProject + "2", title: "Sibling project");
        File.WriteAllLines(Path.Combine(_fixture.SourceHome, "session_index.jsonl"),
            [IndexLine(ParentId), IndexLine(ChildId), IndexLine(OtherOwnId)]);
        var source = _fixture.Source;
        var projects = await source.ListProjectsAsync(CancellationToken.None);
        var listing = projects.Single(project => project.ProjectPath == SourceProject);
        var thread = Assert.Single(listing.Sessions);
        Assert.Equal(SourceTitle, thread.Title);
        Assert.Equal(2, thread.ChildCount);
        Assert.DoesNotContain(projects.SelectMany(project => project.Sessions), session => session.Id is ChildId or GrandchildId);

        var (package, report) = await _fixture.ExportAsync();
        var (selectedPackage, _) = await _fixture.ExportAsync([ParentId]);
        await Assert.ThrowsAsync<PorterException>(() => _fixture.ExportAsync([ChildId]));

        Assert.Equal(4, report.SessionCount);
        var manifest = await source.ReadManifestAsync(package, CancellationToken.None);
        Assert.Equal(AgentKind.Codex, manifest.Agent);
        Assert.Equal(SourceProject, manifest.SourceProjectPath);
        Assert.Contains(TestedCliVersion, manifest.AgentVersions);
        Assert.Equal(new[] { ParentId, ChildId, GrandchildId, OwnId }, manifest.Sessions.Select(session => session.SessionId).Order());
        Assert.Equal(3, (await source.ReadManifestAsync(selectedPackage, CancellationToken.None)).Sessions.Count);
        using var archive = ZipFile.OpenRead(package);
        Assert.Equal(File.ReadAllBytes(parent), EntryBytes(RequireEntry(archive, $"codex/rollouts/{ParentId}.jsonl")));
        Assert.Equal(File.ReadAllBytes(child), EntryBytes(RequireEntry(archive, $"codex/rollouts/{ChildId}.jsonl.zst")));
        Assert.NotNull(archive.GetEntry($"codex/threads/{ParentId}.json"));
        using var index = new StreamReader(RequireEntry(archive, "codex/session_index.jsonl").Open());
        var indexText = await index.ReadToEndAsync();
        Assert.Contains(ParentId, indexText, StringComparison.Ordinal);
        Assert.Contains(ChildId, indexText, StringComparison.Ordinal);
        Assert.DoesNotContain(OtherOwnId, indexText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ScanGroupsEquivalentWindowsPathsRegardlessOfCase()
    {
        _fixture.AddSourceThread();
        _fixture.AddSourceThread(OwnId, SourceProject.ToUpperInvariant());

        var project = Assert.Single(await _fixture.Source.ListProjectsAsync(CancellationToken.None));

        Assert.Equal(SourceProject, project.ProjectPath, ignoreCase: true);
        Assert.Equal(new[] { ParentId, OwnId }, project.Sessions.Select(session => session.Id).Order());
    }

    [Fact]
    public async Task RolloutOnlyTargetStillGroupsChildrenUsingSessionMeta()
    {
        _fixture.AddSourceThread();
        _fixture.AddSourceThread(ChildId, @"E:\Worker\external", parentId: ParentId);
        var (package, _) = await _fixture.ExportAsync();

        var result = await _fixture.ImportAsync(package);

        Assert.Equal(2, result.Sessions.Count);
        Assert.All(result.Sessions, session => Assert.Equal(MergeAction.Added, session.Action));
        Assert.False(File.Exists(Path.Combine(_fixture.TargetHome, "state_5.sqlite")));
        Assert.True(File.Exists(FindRollout(_fixture.TargetHome, ChildId)));
        var project = Assert.Single(await _fixture.Target.ListProjectsAsync(CancellationToken.None));
        var parent = Assert.Single(project.Sessions);
        Assert.Equal(ParentId, parent.Id);
        Assert.Equal(1, parent.ChildCount);
    }

    [Fact]
    public async Task ChildSqliteMetadataWaitsWhenParentExistsOnlyAsRollout()
    {
        _fixture.AddSourceThread(withState: false);
        _fixture.AddSourceThread(ChildId, @"E:\Worker\external", parentId: ParentId);
        var statePath = EnsureState(_fixture.TargetHome);
        var (package, _) = await _fixture.ExportAsync();

        var result = await _fixture.ImportAsync(package);

        Assert.Equal(2, result.Sessions.Count);
        Assert.All(result.Sessions, session => Assert.Equal(MergeAction.Added, session.Action));
        Assert.True(File.Exists(FindRollout(_fixture.TargetHome, ParentId)));
        Assert.True(File.Exists(FindRollout(_fixture.TargetHome, ChildId)));
        using var state = OpenDatabase(statePath, readOnly: true);
        Assert.Equal(0L, Scalar(state, "SELECT COUNT(*) FROM threads"));
        Assert.Equal(0L, Scalar(state, "SELECT COUNT(*) FROM thread_spawn_edges"));
        var project = Assert.Single(await _fixture.Target.ListProjectsAsync(CancellationToken.None));
        var parent = Assert.Single(project.Sessions);
        Assert.Equal(ParentId, parent.Id);
        Assert.Equal(1, parent.ChildCount);
    }

    [Fact]
    public async Task RoundTrip_AtoBtoA_IsUnchanged()
    {
        _fixture.AddSourceThread(compressed: true);
        EnsureState(_fixture.TargetHome);
        var (package, _) = await _fixture.ExportAsync();
        await _fixture.ImportAsync(package);
        var (backPackage, _) = await _fixture.ExportAsync(project: TargetProject, porter: _fixture.Target);
        var request = Request(backPackage) with { PathMappings = [new PathMapping(TargetProject, SourceProject)] };

        var plan = await _fixture.Source.PlanImportAsync(request, null, CancellationToken.None);
        var result = await _fixture.Source.ApplyImportAsync(plan, null, CancellationToken.None);

        Assert.Equal(MergeAction.Unchanged, Assert.Single(result.Sessions).Action);
        Assert.Null(result.BackupPath);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UnknownSchemaVersionBlocksUnlessExplicitlyAllowed(bool historyDatabase)
    {
        _fixture.AddSourceThread();
        var statePath = EnsureState(_fixture.TargetHome);
        var versionPath = historyDatabase ? Path.Combine(_fixture.TargetHome, "thread_history_1.sqlite") : statePath;
        using (var database = OpenDatabase(versionPath))
        {
            if (historyDatabase)
            {
                Execute(database, ReadAsset("history-schema.sql"));
            }
            Execute(database, "UPDATE _sqlx_migrations SET version = 999");
        }
        var (package, _) = await _fixture.ExportAsync();
        var blocked = await _fixture.PlanAsync(package);
        var before = HashTree(_fixture.TargetHome);

        Assert.False(blocked.CanApply);
        await Assert.ThrowsAsync<PorterException>(() => _fixture.Target.ApplyImportAsync(blocked, null, CancellationToken.None));
        Assert.Equal(before, HashTree(_fixture.TargetHome));

        var allowed = await _fixture.Target.PlanImportAsync(Request(package) with { AllowUnknownVersion = true }, null, CancellationToken.None);
        Assert.True(allowed.CanApply, string.Join(Environment.NewLine, allowed.BlockingErrors));
        Assert.Contains(allowed.Warnings, warning => warning.Contains("999", StringComparison.Ordinal));
        var result = await _fixture.Target.ApplyImportAsync(allowed, null, CancellationToken.None);
        Assert.Equal(MergeAction.Added, Assert.Single(result.Sessions).Action);
    }

    [Fact]
    public async Task ZipSlipIsRejectedBeforeWritingTarget()
    {
        _fixture.AddSourceThread();
        var (package, _) = await _fixture.ExportAsync();
        using (var archive = ZipFile.Open(package, ZipArchiveMode.Update))
        {
            archive.CreateEntry("codex/rollouts/../../outside.txt");
        }

        await Assert.ThrowsAsync<PorterException>(() => _fixture.PlanAsync(package));

        Assert.Empty(Directory.EnumerateFileSystemEntries(_fixture.TargetHome));
        Assert.False(File.Exists(Path.Combine(_fixture.Root, "outside.txt")));
    }

    [Fact]
    public async Task AlteredRolloutFailsManifestHashAndDoesNotGetImported()
    {
        _fixture.AddSourceThread();
        var (package, _) = await _fixture.ExportAsync();
        var rolloutEntryName = $"codex/rollouts/{ParentId}.jsonl";
        using (var archive = ZipFile.Open(package, ZipArchiveMode.Update))
        {
            var entry = RequireEntry(archive, rolloutEntryName);
            var valid = EntryBytes(entry);
            var needle = "Example"u8.ToArray();
            var location = valid.AsSpan().IndexOf(needle);
            Assert.True(location >= 0);
            valid[location] = (byte)'e';
            entry.Delete();
            using var stream = archive.CreateEntry(rolloutEntryName).Open();
            stream.Write(valid);
        }

        await Assert.ThrowsAsync<PorterException>(() => _fixture.PlanAsync(package));

        Assert.Empty(Directory.EnumerateFileSystemEntries(_fixture.TargetHome));
    }

    [Fact]
    public async Task TargetChangedAfterDryRun_ApplyRefusesAndPreservesLocalData()
    {
        _fixture.AddSourceThread();
        var (package, _) = await _fixture.ExportAsync();
        var plan = await _fixture.PlanAsync(package);
        var local = _fixture.AddTargetThread(ParentId, withState: false);
        AppendMessage(local, "Arrived between plan and apply");
        var hash = Hash(local);

        await Assert.ThrowsAsync<PorterException>(() => _fixture.Target.ApplyImportAsync(plan, null, CancellationToken.None));

        Assert.Equal(hash, Hash(local));
        Assert.False(Directory.Exists(_fixture.BackupDir));
    }

    [Fact]
    public async Task MalformedHistoricalLineIsRetainedWithItsOriginalBytes()
    {
        var original = _fixture.AddSourceThread();
        const string malformed = "{\"type\":\"turn_context\", \"payload\":{\"cwd\":\"E:\\\\Prima\\\\project\", \"text\":\"🚀 a\\/b\"}";
        AppendLine(original, malformed);
        var (package, _) = await _fixture.ExportAsync();

        var result = await _fixture.ImportAsync(package);

        var imported = FindRollout(_fixture.TargetHome, ParentId);
        Assert.Equal(1, result.Verification.SkippedMalformedLines);
        Assert.EndsWith(malformed + "\n", Encoding.UTF8.GetString(ReadRollout(imported)), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AlreadyResumedLocalRollout_IsDivergedEvenWhenSourceIsAPrefix(bool sourceContinued)
    {
        var original = _fixture.AddSourceThread();
        var (basePackage, _) = await _fixture.ExportAsync();
        await _fixture.ImportAsync(basePackage);
        var local = FindRollout(_fixture.TargetHome, ParentId);
        AppendLine(local, """
            {"timestamp":"2026-11-28T16:00:00Z","type":"event_msg","payload":{"type":"thread_settings_applied","thread_settings":{"cwd":"D:\\Work\\migrated"}}}
            """);
        var localHash = Hash(local);
        var importPackage = basePackage;
        if (sourceContinued)
        {
            AppendMessage(original, "Continued in source workspace");
            (importPackage, _) = await _fixture.ExportAsync();
        }

        var result = await _fixture.ImportAsync(importPackage);

        Assert.Equal(MergeAction.ConflictSkipped, Assert.Single(result.Sessions).Action);
        Assert.Equal(localHash, Hash(local));
        Assert.Null(result.BackupPath);
    }

    private static JsonDocument ReadRecord(string path, string type)
    {
        foreach (var line in TextOfRollout(path).Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var record = JsonDocument.Parse(line);
            if (record.RootElement.GetProperty("type").GetString() == type)
            {
                return record;
            }
            record.Dispose();
        }
        throw new InvalidDataException($"Rollout does not contain {type}.");
    }

    private static ZipArchiveEntry RequireEntry(ZipArchive archive, string name) =>
        archive.GetEntry(name) ?? throw new InvalidDataException($"Package entry missing: {name}");

    private static string[] HashTree(string root) =>
        Directory.GetFiles(root, "*", SearchOption.AllDirectories)
            .Order(StringComparer.Ordinal).Select(path => $"{Path.GetRelativePath(root, path)}={Hash(path)}").ToArray();

    private static void WriteMarker(string home, string relativePath, string text)
    {
        var path = Path.Combine(home, relativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path) ?? throw new InvalidOperationException("Marker folder is required."));
        File.WriteAllText(path, text);
    }

    private static string IndexLine(string id) =>
        JsonSerializer.Serialize(new { id, thread_name = SourceTitle, updated_at = "2026-11-28T15:31:40.000Z" });

    private static void AddProjection(SqliteConnection history, string threadId) =>
        Execute(history, """
            INSERT INTO thread_history_projection_state VALUES ($thread, 1024, 5);
            INSERT INTO thread_turns (thread_id, turn_id, rollout_ordinal, status, rollout_byte_offset, rollout_end_byte_offset)
            VALUES ($thread, 'turn-1', 0, 'completed', 0, 1024);
            INSERT INTO thread_items (thread_id, turn_id, item_id, rollout_ordinal, created_at_ms, item_json)
            VALUES ($thread, 'turn-1', 'item-1', 1, 1795879900000, '{}');
            INSERT INTO thread_realtime_items (thread_id, item_id, rollout_ordinal, created_at_ms, item_type, item_json)
            VALUES ($thread, 'item-2', 2, 1795879900001, 'message', '{}');
            """, ("$thread", threadId));

    private sealed class ImportProgress(Action<PorterProgress> onProgress) : IProgress<PorterProgress>
    {
        public void Report(PorterProgress value) => onProgress(value);
    }
}

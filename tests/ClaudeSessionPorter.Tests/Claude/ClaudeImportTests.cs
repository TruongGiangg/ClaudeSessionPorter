using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using ClaudeSessionPorter.Core.Claude;
using ClaudeSessionPorter.Core.Shared.Contracts;

namespace ClaudeSessionPorter.Tests.Claude;

/// <summary>
/// Merge rules of phase-02 end to end: machine A (<see cref="ClaudeFixture"/>) exports, machine B imports
/// into <c>D:\Work\demo_project</c>. Both machines live in temp folders.
/// </summary>
[Collection("Language")]
public class ClaudeImportTests : IDisposable
{
    private const string TargetProject = @"D:\Work\demo_project";

    private readonly ClaudeFixture _a = new();
    private readonly string _bRoot;
    private readonly ClaudePaths _bPaths;
    private readonly string _bBucket;
    private readonly string _backupDir;

    public ClaudeImportTests()
    {
        _bRoot = Path.Combine(_a.Root, "machineB");
        _bPaths = ClaudePaths.Detect(Path.Combine(_bRoot, ".claude"), Path.Combine(_bRoot, "claude-code-sessions"));
        _bBucket = Path.Combine(_bRoot, "claude-code-sessions", "accB", "orgB");
        Directory.CreateDirectory(_bBucket);
        Directory.CreateDirectory(_bPaths.ProjectsDir);
        _backupDir = Path.Combine(_bRoot, "backups");
    }

    private string BFolder => Path.Combine(_bPaths.ProjectsDir, ClaudePathEncoder.Encode(TargetProject));

    public void Dispose() => _a.Dispose();

    [Fact]
    public async Task A_EmptyTarget_AddsEverything_AndRewritesOnlyPathFields()
    {
        var result = await ImportAsync(await ExportAsync());

        Assert.All(result.Sessions, s => Assert.Equal(MergeAction.Added, s.Action));
        Assert.Equal(0, result.Verification.RemainingSourcePaths);
        Assert.Equal(1, result.DesktopEntriesCreated);
        Assert.True(Directory.Exists(BFolder));

        var text = await File.ReadAllTextAsync(Path.Combine(BFolder, ClaudeFixture.SessionA + ".jsonl"));
        Assert.Contains("\"cwd\":\"D:\\\\Work\\\\demo_project\"", text, StringComparison.Ordinal);
        Assert.Contains("Mở file E:\\\\Fake\\\\Source\\\\demo_project\\\\a.cs", text, StringComparison.Ordinal); // chat content untouched
        Assert.DoesNotContain("\"cwd\":\"E:\\\\Fake", text, StringComparison.Ordinal);

        var b = await File.ReadAllTextAsync(Path.Combine(BFolder, ClaudeFixture.SessionB + ".jsonl"));
        Assert.Contains("\"relocatedCwd\":\"D:\\\\Work\\\\demo_project\"", b, StringComparison.Ordinal);
        Assert.Contains("not json at all", b, StringComparison.Ordinal);                 // malformed line kept
        Assert.Contains("C:\\\\Temp\\\\scratch-old", b, StringComparison.Ordinal);     // unmapped path kept

        var desktop = await File.ReadAllTextAsync(Path.Combine(_bBucket, ClaudeFixture.LocalIdA + ".json"));
        Assert.Contains("D:\\\\Work\\\\demo_project", desktop, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(BFolder, ClaudeFixture.SessionA, "subagents", "agent-a01.jsonl")));
        Assert.True(File.Exists(Path.Combine(_bPaths.FileHistoryDir, ClaudeFixture.SessionA, "abc123@v1")));
        Assert.True(File.Exists(Path.Combine(BFolder, "memory", "MEMORY.md")));

        var listed = Assert.Single(await new ClaudePorter(_bPaths).ListProjectsAsync(CancellationToken.None));
        Assert.Equal(TargetProject, listed.ProjectPath);
    }

    [Fact]
    public async Task B_ExistingProjectWithOwnSessions_KeepsThemUntouched()
    {
        var own = Path.Combine(BFolder, "33333333-cccc-4ccc-8ccc-000000000003.jsonl");
        Directory.CreateDirectory(BFolder);
        await File.WriteAllTextAsync(own, "{\"type\":\"user\",\"cwd\":\"D:\\\\Work\\\\demo_project\",\"timestamp\":\"2026-11-22T00:00:00Z\"}\n");
        var hash = Hash(own);

        var plan = await PlanAsync(await ExportAsync());
        var result = await ApplyAsync(plan);

        Assert.Equal(1, plan.UntouchedLocalSessions);
        Assert.All(result.Sessions, s => Assert.Equal(MergeAction.Added, s.Action));
        Assert.Equal(hash, Hash(own));
        Assert.Equal(1, result.Verification.PreexistingSessionsIntact);
        Assert.Equal(1, result.Verification.PreexistingSessionsTotal);
    }

    [Fact]
    public async Task C_SourceContinued_Extends_WithBackup()
    {
        await ImportAsync(await ExportAsync());
        var target = Path.Combine(BFolder, ClaudeFixture.SessionA + ".jsonl");
        var oldBytes = await File.ReadAllBytesAsync(target);

        _a.AppendLines(ClaudeFixture.SessionA, "more-1", "more-2");
        var result = await ImportAsync(await ExportAsync());

        var a = result.Sessions.Single(s => s.SessionId == ClaudeFixture.SessionA);
        Assert.Equal(MergeAction.Extended, a.Action);
        Assert.Equal(a.LocalLines + 2, a.PackageLines);
        Assert.Contains("more-2", await File.ReadAllTextAsync(target), StringComparison.Ordinal);
        Assert.NotNull(result.BackupPath);
        using var backup = ZipFile.OpenRead(result.BackupPath!);
        var entry = backup.Entries.Single(e => e.FullName.EndsWith(ClaudeFixture.SessionA + ".jsonl", StringComparison.Ordinal));
        using var s = entry.Open();
        using var ms = new MemoryStream();
        await s.CopyToAsync(ms);
        Assert.Equal(oldBytes, ms.ToArray());
    }

    [Fact]
    public async Task D_TargetContinued_KeepsLocal()
    {
        var package = await ExportAsync();
        await ImportAsync(package);
        var target = Path.Combine(BFolder, ClaudeFixture.SessionA + ".jsonl");
        await File.AppendAllTextAsync(target, "{\"type\":\"user\",\"note\":\"done on B\"}\n");
        var hash = Hash(target);

        var result = await ImportAsync(package);

        Assert.Equal(MergeAction.KeptLocalNewer, result.Sessions.Single(s => s.SessionId == ClaudeFixture.SessionA).Action);
        Assert.Equal(hash, Hash(target));
    }

    [Fact]
    public async Task E_Diverged_SkipKeepsLocal_CopyAddsNewSession()
    {
        await ImportAsync(await ExportAsync());
        var target = Path.Combine(BFolder, ClaudeFixture.SessionA + ".jsonl");
        await File.AppendAllTextAsync(target, "{\"type\":\"user\",\"note\":\"done on B\"}\n");
        var hash = Hash(target);
        _a.AppendLines(ClaudeFixture.SessionA, "done on A");
        var package = await ExportAsync();

        var skipped = await ImportAsync(package);
        Assert.Equal(MergeAction.ConflictSkipped, skipped.Sessions.Single(s => s.SessionId == ClaudeFixture.SessionA).Action);
        Assert.Equal(hash, Hash(target));

        var copied = await ImportAsync(package, ConflictMode.Copy);
        var a = copied.Sessions.Single(s => s.SessionId == ClaudeFixture.SessionA);
        Assert.Equal(MergeAction.ConflictCopied, a.Action);
        Assert.Equal(hash, Hash(target));
        var copyText = await File.ReadAllTextAsync(Path.Combine(BFolder, a.NewSessionId + ".jsonl"));
        Assert.Contains(a.NewSessionId!, copyText, StringComparison.Ordinal);
        Assert.DoesNotContain(ClaudeFixture.SessionA, copyText, StringComparison.Ordinal);
        Assert.Contains("done on A", copyText, StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(BFolder, a.NewSessionId!, "subagents", "agent-a01.jsonl")));
        var sidebar = Directory.GetFiles(_bBucket, "local_*.json").Select(File.ReadAllText).Single(t => t.Contains(a.NewSessionId!, StringComparison.Ordinal));
        Assert.Contains("(imported ", sidebar, StringComparison.Ordinal);
    }

    [Fact]
    public async Task F_ImportTwice_IsIdempotent()
    {
        var package = await ExportAsync();
        await ImportAsync(package);
        var before = HashTree(_bPaths.CliRoot);

        var again = await ImportAsync(package);

        Assert.All(again.Sessions, s => Assert.Equal(MergeAction.Unchanged, s.Action));
        Assert.Null(again.BackupPath);
        Assert.Equal(before, HashTree(_bPaths.CliRoot));
    }

    [Fact]
    public async Task G_DifferentMemory_KeepsLocal_AndSavesIncomingBeside()
    {
        Directory.CreateDirectory(Path.Combine(BFolder, "memory"));
        var local = Path.Combine(BFolder, "memory", "rule.md");
        await File.WriteAllTextAsync(local, "local memory\n");

        var plan = await PlanAsync(await ExportAsync());
        await ApplyAsync(plan);

        Assert.Equal("local memory\n", await File.ReadAllTextAsync(local));
        var imported = Assert.Single(Directory.GetFiles(Path.Combine(BFolder, "memory"), "rule.imported-*.md"));
        Assert.Equal("fake memory\n", await File.ReadAllTextAsync(imported));
        Assert.Contains(plan.Warnings, w => w.Contains("rule.md", StringComparison.Ordinal));
    }

    [Fact]
    public async Task H_AccountSwitchSameMachine_IdentityMapping_AddsSidebarEntryToOtherBucket()
    {
        // Same paths, different Desktop bucket on machine A itself.
        var otherBucket = Path.Combine(_a.DesktopRoot, "acc2", "org2");
        Directory.CreateDirectory(otherBucket);
        var porter = new ClaudePorter(_a.Paths, _backupDir);
        var package = await ExportAsync();
        var request = new ImportRequest(package, [new PathMapping(ClaudeFixture.ProjectPath, ClaudeFixture.ProjectPath)], "acc2/org2",
            ConflictMode.Skip, CreateDesktopEntries: false, AllowUnknownVersion: false, IgnoreRunningProcesses: true);

        var plan = await porter.PlanImportAsync(request, null, CancellationToken.None);
        var result = await porter.ApplyImportAsync(plan, null, CancellationToken.None);

        Assert.All(result.Sessions, s => Assert.Equal(MergeAction.Unchanged, s.Action));
        var entry = Assert.Single(Directory.GetFiles(otherBucket)); // session A had a sidebar entry; B is CLI-only
        Assert.Contains(ClaudeFixture.SessionA, await File.ReadAllTextAsync(entry), StringComparison.Ordinal);
        Assert.Equal(1, result.DesktopEntriesCreated);

        var again = await porter.ApplyImportAsync(await porter.PlanImportAsync(request, null, CancellationToken.None), null, CancellationToken.None);
        Assert.Equal(0, again.DesktopEntriesCreated);
    }

    [Fact]
    public async Task RoundTrip_AtoBtoA_IsUnchanged_AndChatBytesSurvive()
    {
        // Content that a full JSON re-serialization would alter: emoji, control-char escape, escaped slash.
        var special = "{\"type\":\"user\",\"cwd\":\"E:\\\\Fake\\\\Source\\\\demo_project\",\"message\":{\"content\":\"🚀 \\u001b[0m a\\/b\"},\"sessionId\":\"" + ClaudeFixture.SessionA + "\"}\n";
        var transcript = _a.TranscriptPath(ClaudeFixture.SessionA);
        var bytes = await File.ReadAllBytesAsync(transcript);
        var cut = Array.LastIndexOf(bytes, (byte)'\n') + 1;
        await File.WriteAllBytesAsync(transcript, [.. bytes[..cut], .. Encoding.UTF8.GetBytes(special)]);
        await ImportAsync(await ExportAsync());

        Assert.Contains("🚀 \\u001b[0m a\\/b", await File.ReadAllTextAsync(Path.Combine(BFolder, ClaudeFixture.SessionA + ".jsonl")), StringComparison.Ordinal);

        // Export from B, import back into A.
        var back = Path.Combine(_bRoot, "back.cspkg.zip");
        await new ClaudePorter(_bPaths).ExportAsync(new ExportRequest(TargetProject, null, back), null, CancellationToken.None);
        var porterA = new ClaudePorter(_a.Paths, _backupDir);
        var request = new ImportRequest(back, [new PathMapping(TargetProject, ClaudeFixture.ProjectPath)], null, ConflictMode.Skip, false, false, IgnoreRunningProcesses: true);
        var plan = await porterA.PlanImportAsync(request, null, CancellationToken.None);

        Assert.Equal(MergeAction.Unchanged, plan.Sessions.Single(s => s.SessionId == ClaudeFixture.SessionA).Action);
        Assert.Equal(MergeAction.Unchanged, plan.Sessions.Single(s => s.SessionId == ClaudeFixture.SessionB).Action);
    }

    [Fact]
    public async Task LocalLastLineWithoutNewline_IsNotLost()
    {
        var package = await ExportAsync();
        await ImportAsync(package);
        var target = Path.Combine(BFolder, ClaudeFixture.SessionA + ".jsonl");
        var bytes = await File.ReadAllBytesAsync(target);
        await File.WriteAllBytesAsync(target, bytes[..^1]); // valid JSON record, just no trailing '\n'

        var plan = await PlanAsync(package);

        Assert.Equal(MergeAction.Unchanged, plan.Sessions.Single(s => s.SessionId == ClaudeFixture.SessionA).Action);
    }

    [Fact]
    public async Task LoneSurrogateLine_DoesNotBreakImport_AndIsKept()
    {
        await File.AppendAllTextAsync(_a.TranscriptPath(ClaudeFixture.SessionB), "{\"type\":\"user\",\"cwd\":\"E:\\\\Fake\\\\Source\\\\demo_project\",\"x\":\"\\ud83d\"}\n");

        var result = await ImportAsync(await ExportAsync());

        Assert.All(result.Sessions, s => Assert.Equal(MergeAction.Added, s.Action));
        Assert.Contains("\\ud83d", await File.ReadAllTextAsync(Path.Combine(BFolder, ClaudeFixture.SessionB + ".jsonl")), StringComparison.Ordinal);
    }

    [Fact]
    public async Task CopyMode_IsIdempotent_AndPlanIdMatchesApply()
    {
        await ImportAsync(await ExportAsync());
        await File.AppendAllTextAsync(Path.Combine(BFolder, ClaudeFixture.SessionA + ".jsonl"), "{\"type\":\"user\",\"note\":\"B\"}\n");
        _a.AppendLines(ClaudeFixture.SessionA, "A");
        var package = await ExportAsync();

        var plan = await PlanAsync(package, ConflictMode.Copy);
        var first = await ApplyAsync(plan);
        var second = await ImportAsync(package, ConflictMode.Copy);

        var planned = plan.Sessions.Single(s => s.SessionId == ClaudeFixture.SessionA).NewSessionId;
        Assert.Equal(planned, first.Sessions.Single(s => s.SessionId == ClaudeFixture.SessionA).NewSessionId);
        Assert.Equal(MergeAction.Unchanged, second.Sessions.Single(s => s.SessionId == ClaudeFixture.SessionA).Action);
        Assert.Equal(3, Directory.GetFiles(BFolder, "*.jsonl").Length); // A, B, one copy
    }

    [Fact]
    public async Task MemoryConflict_SecondPackage_DoesNotOverwriteEarlierImportedCopy()
    {
        Directory.CreateDirectory(Path.Combine(BFolder, "memory"));
        await File.WriteAllTextAsync(Path.Combine(BFolder, "memory", "rule.md"), "local memory\n");
        await ImportAsync(await ExportAsync());
        await File.WriteAllTextAsync(Path.Combine(_a.ProjectFolder, "memory", "rule.md"), "changed on A\n");

        await ImportAsync(await ExportAsync());

        var copies = Directory.GetFiles(Path.Combine(BFolder, "memory"), "rule.imported-*.md").Select(File.ReadAllText).Order().ToArray();
        Assert.Equal(["changed on A\n", "fake memory\n"], copies);
    }

    [Fact]
    public async Task TargetTypedWithDifferentCase_UsesExistingProjectSpelling()
    {
        var package = await ExportAsync();
        await ImportAsync(package);
        var request = Request(package) with { PathMappings = [new PathMapping(ClaudeFixture.ProjectPath, TargetProject.ToUpperInvariant())] };

        var plan = await new ClaudePorter(_bPaths, _backupDir).PlanImportAsync(request, null, CancellationToken.None);

        Assert.Equal(TargetProject, plan.LocalProjectPath);
        Assert.All(plan.Sessions, s => Assert.Equal(MergeAction.Unchanged, s.Action));
    }

    [Fact]
    public async Task Extend_KeepsLocalSubagentThatDivergedFromPackage()
    {
        await ImportAsync(await ExportAsync());
        var localSub = Path.Combine(BFolder, ClaudeFixture.SessionA, "subagents", "agent-a01.jsonl");
        await File.AppendAllTextAsync(localSub, "{\"type\":\"assistant\",\"note\":\"B only\"}\n");
        var hash = Hash(localSub);
        _a.AppendLines(ClaudeFixture.SessionA, "A more");
        await File.AppendAllTextAsync(Path.Combine(_a.ProjectFolder, ClaudeFixture.SessionA, "subagents", "agent-a01.jsonl"), "{\"type\":\"assistant\",\"note\":\"A only\"}\n");

        var plan = await PlanAsync(await ExportAsync());
        var result = await ApplyAsync(plan);

        Assert.Equal(MergeAction.Extended, result.Sessions.Single(s => s.SessionId == ClaudeFixture.SessionA).Action);
        Assert.Equal(hash, Hash(localSub));
        Assert.Contains(plan.Warnings, w => w.Contains("agent-a01.jsonl", StringComparison.Ordinal));
    }

    [Fact]
    public async Task I_RunningAgent_BlocksApply()
    {
        var plan = await PlanAsync(await ExportAsync(), ignoreRunning: false);

        var ex = await Assert.ThrowsAsync<PorterException>(() => ClaudeImporter.ApplyAsync(
            _bPaths, plan, _backupDir, () => [new RunningProcessInfo("claude.exe", 4242)], null, CancellationToken.None));

        Assert.Contains("4242", ex.Message, StringComparison.Ordinal);
        Assert.False(Directory.Exists(BFolder));
    }

    [Fact]
    public async Task DataChangedSincePlan_IsRefused()
    {
        var package = await ExportAsync();
        var plan = await PlanAsync(package);
        Directory.CreateDirectory(BFolder);
        await File.WriteAllTextAsync(Path.Combine(BFolder, ClaudeFixture.SessionA + ".jsonl"), "{\"type\":\"user\",\"cwd\":\"D:\\\\Work\\\\demo_project\"}\n");

        await Assert.ThrowsAsync<PorterException>(() => ApplyAsync(plan));
    }

    [Fact]
    public async Task MultipleBuckets_WithoutTarget_Blocks()
    {
        Directory.CreateDirectory(Path.Combine(_bRoot, "claude-code-sessions", "acc2", "org2"));

        var plan = await PlanAsync(await ExportAsync());

        Assert.False(plan.CanApply);
        await Assert.ThrowsAsync<PorterException>(() => ApplyAsync(plan));
    }

    [Fact]
    public async Task UnknownClaudeVersion_BlocksUnlessAllowed()
    {
        var package = await ExportAsync();
        RewriteManifest(package, json => json.Replace("\"2.1.330\"", "\"9.9.9\"", StringComparison.Ordinal));

        var blocked = await PlanAsync(package);
        var allowed = await new ClaudePorter(_bPaths, _backupDir).PlanImportAsync(Request(package) with { AllowUnknownVersion = true }, null, CancellationToken.None);

        Assert.False(blocked.CanApply);
        Assert.True(allowed.CanApply);
        Assert.Contains(allowed.Warnings, w => w.Contains("9.9.9", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ZipSlipEntry_IsRejected()
    {
        var package = await ExportAsync();
        using (var zip = ZipFile.Open(package, ZipArchiveMode.Update))
        {
            zip.CreateEntry("claude/project/../../evil.txt");
        }

        await Assert.ThrowsAsync<PorterException>(() => PlanAsync(package));
    }

    [Fact]
    public async Task MissingProjectMapping_IsRefused()
    {
        var package = await ExportAsync();
        var request = Request(package) with { PathMappings = [new PathMapping(@"E:\Other", @"D:\Other")] };

        await Assert.ThrowsAsync<PorterException>(() => new ClaudePorter(_bPaths, _backupDir).PlanImportAsync(request, null, CancellationToken.None));
    }

    private async Task<string> ExportAsync()
    {
        var output = _a.NewOutputPath();
        await new ClaudePorter(_a.Paths).ExportAsync(new ExportRequest(ClaudeFixture.ProjectPath, null, output), null, CancellationToken.None);
        return output;
    }

    private ImportRequest Request(string package, ConflictMode mode = ConflictMode.Skip, bool ignoreRunning = true) =>
        new(package, [new PathMapping(ClaudeFixture.ProjectPath, TargetProject)], null, mode,
            CreateDesktopEntries: false, AllowUnknownVersion: false, IgnoreRunningProcesses: ignoreRunning);

    private Task<ImportPlan> PlanAsync(string package, ConflictMode mode = ConflictMode.Skip, bool ignoreRunning = true) =>
        new ClaudePorter(_bPaths, _backupDir).PlanImportAsync(Request(package, mode, ignoreRunning), null, CancellationToken.None);

    private Task<ImportResult> ApplyAsync(ImportPlan plan) =>
        new ClaudePorter(_bPaths, _backupDir).ApplyImportAsync(plan, null, CancellationToken.None);

    private async Task<ImportResult> ImportAsync(string package, ConflictMode mode = ConflictMode.Skip) =>
        await ApplyAsync(await PlanAsync(package, mode));

    private static void RewriteManifest(string package, Func<string, string> edit)
    {
        using var zip = ZipFile.Open(package, ZipArchiveMode.Update);
        var entry = zip.GetEntry("manifest.json")!;
        string json;
        using (var r = new StreamReader(entry.Open()))
        {
            json = r.ReadToEnd();
        }

        entry.Delete();
        using var w = new StreamWriter(zip.CreateEntry("manifest.json").Open(), new UTF8Encoding(false));
        w.Write(edit(json));
    }

    private static string Hash(string file) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file)));

    private static Dictionary<string, string> HashTree(string root) =>
        Directory.GetFiles(root, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal).ToDictionary(f => f, Hash);
}

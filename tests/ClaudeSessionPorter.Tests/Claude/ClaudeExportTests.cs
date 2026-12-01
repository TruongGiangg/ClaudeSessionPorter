using System.IO.Compression;
using System.Text;
using ClaudeSessionPorter.Core.Claude;
using ClaudeSessionPorter.Core.Shared;
using ClaudeSessionPorter.Core.Shared.Contracts;
using ClaudeSessionPorter.Core.Shared.Packaging;

namespace ClaudeSessionPorter.Tests.Claude;

[Collection("Language")]
public class ClaudeExportTests : IDisposable
{
    private readonly ClaudeFixture _fx = new();

    public void Dispose() => _fx.Dispose();

    [Fact]
    public async Task Export_WritesAllFilesAndManifest()
    {
        var porter = new ClaudePorter(_fx.Paths);
        var output = _fx.NewOutputPath();

        var result = await porter.ExportAsync(new ExportRequest(ClaudeFixture.ProjectPath, null, output), null, CancellationToken.None);

        Assert.True(result.HashesVerified);
        Assert.Equal(2, result.SessionCount);
        Assert.False(File.Exists(output + ".partial"));

        using var zip = ZipFile.OpenRead(output);
        var names = zip.Entries.Select(e => e.FullName).ToHashSet();
        string[] expected =
        [
            "manifest.json",
            $"claude/project/{ClaudeFixture.SessionA}.jsonl",
            $"claude/project/{ClaudeFixture.SessionA}/custom-title.json",
            $"claude/project/{ClaudeFixture.SessionA}/subagents/agent-a01.jsonl",
            $"claude/file-history/{ClaudeFixture.SessionA}/abc123@v1",
            $"claude/project/{ClaudeFixture.SessionB}.jsonl",
            "claude/project/memory/MEMORY.md",
            "claude/project/memory/rule.md",
            $"claude/desktop/{ClaudeFixture.LocalIdA}.json",
        ];
        Assert.Equal(expected.Order(), names.Order());

        var manifest = await PackageReader.ReadManifestAsync(zip, CancellationToken.None);
        Assert.Equal(AgentKind.Claude, manifest.Agent);
        Assert.Equal(ClaudeFixture.ProjectPath, manifest.SourceProjectPath);
        Assert.Equal(["2.1.330"], manifest.AgentVersions);
        Assert.Equal("1", manifest.AgentData[ClaudePackageExporter.KeyDroppedPartialLines]);
        Assert.Equal($"{ClaudeFixture.AccountId}/{ClaudeFixture.OrgId}", manifest.AgentData[ClaudePackageExporter.KeyBuckets]);

        var a = manifest.Sessions.Single(s => s.SessionId == ClaudeFixture.SessionA);
        Assert.Equal(4, a.LineCount);
        Assert.Equal($"claude/project/{ClaudeFixture.SessionA}.jsonl", a.Files[0]);
        Assert.Contains($"claude/desktop/{ClaudeFixture.LocalIdA}.json", a.Files);
    }

    [Fact]
    public async Task Export_CutsTranscriptAtLastCompleteLine_AndCopiesOtherFilesByteIdentical()
    {
        var output = _fx.NewOutputPath();
        await new ClaudePorter(_fx.Paths).ExportAsync(new ExportRequest(ClaudeFixture.ProjectPath, null, output), null, CancellationToken.None);

        using var zip = ZipFile.OpenRead(output);
        var source = await File.ReadAllBytesAsync(_fx.TranscriptPath(ClaudeFixture.SessionA));
        var packed = ReadEntry(zip, $"claude/project/{ClaudeFixture.SessionA}.jsonl");
        var cut = Array.LastIndexOf(source, (byte)'\n') + 1;
        Assert.Equal(source[..cut], packed);

        var sourceB = await File.ReadAllBytesAsync(_fx.TranscriptPath(ClaudeFixture.SessionB));
        Assert.Equal(sourceB, ReadEntry(zip, $"claude/project/{ClaudeFixture.SessionB}.jsonl"));
        Assert.Equal(
            await File.ReadAllBytesAsync(Path.Combine(_fx.ProjectFolder, "memory", "MEMORY.md")),
            ReadEntry(zip, "claude/project/memory/MEMORY.md"));
    }

    [Fact]
    public async Task Export_SelectedSessionOnly()
    {
        var output = _fx.NewOutputPath();

        var result = await new ClaudePorter(_fx.Paths).ExportAsync(
            new ExportRequest(ClaudeFixture.ProjectPath, [ClaudeFixture.SessionB], output), null, CancellationToken.None);

        Assert.Equal(1, result.SessionCount);
        using var zip = ZipFile.OpenRead(output);
        Assert.DoesNotContain(zip.Entries, e => e.FullName.Contains(ClaudeFixture.SessionA, StringComparison.Ordinal));
        Assert.DoesNotContain(zip.Entries, e => e.FullName.StartsWith("claude/desktop/", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Export_UnknownSession_Throws()
    {
        var ex = await Assert.ThrowsAsync<PorterException>(() => new ClaudePorter(_fx.Paths).ExportAsync(
            new ExportRequest(ClaudeFixture.ProjectPath, ["no-such-id"], _fx.NewOutputPath()), null, CancellationToken.None));
        Assert.Contains("no-such-id", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Export_RefusesToOverwrite()
    {
        var output = _fx.NewOutputPath();
        Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        await File.WriteAllTextAsync(output, "existing");

        await Assert.ThrowsAsync<PorterException>(() => new ClaudePorter(_fx.Paths).ExportAsync(
            new ExportRequest(ClaudeFixture.ProjectPath, null, output), null, CancellationToken.None));
        Assert.Equal("existing", await File.ReadAllTextAsync(output));
    }

    [Fact]
    public async Task Export_Cancelled_LeavesNoFiles()
    {
        var output = _fx.NewOutputPath();
        using var cts = new CancellationTokenSource();
        var progress = new SyncProgress(p =>
        {
            if (p.DoneFiles >= 2)
            {
                cts.Cancel();
            }
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new ClaudePorter(_fx.Paths).ExportAsync(
            new ExportRequest(ClaudeFixture.ProjectPath, null, output), progress, cts.Token));

        Assert.False(File.Exists(output));
        Assert.False(File.Exists(output + ".partial"));
    }

    [Fact]
    public async Task Export_ReportsProgressThroughAllSteps()
    {
        var reports = new List<PorterProgress>();

        await new ClaudePorter(_fx.Paths).ExportAsync(
            new ExportRequest(ClaudeFixture.ProjectPath, null, _fx.NewOutputPath()), new SyncProgress(reports.Add), CancellationToken.None);

        Assert.Equal([0, 1, 2, 3], reports.Select(r => r.StepIndex).Distinct().ToArray());
        var last = reports[^1];
        Assert.Equal(last.TotalFiles, last.DoneFiles);
        Assert.Equal(100, last.Percent);
        Assert.False(last.CanCancel);
    }

    [Fact]
    public async Task ReadManifest_RejectsNewerFormat()
    {
        var path = Path.Combine(_fx.Root, "future.cspkg.zip");
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            var entry = zip.CreateEntry("manifest.json");
            await using var s = entry.Open();
            await s.WriteAsync(Encoding.UTF8.GetBytes("""{"formatVersion":99,"agent":"claude"}"""));
        }

        var ex = await Assert.ThrowsAsync<PorterException>(() => PackageReader.ReadManifestAsync(path, CancellationToken.None));
        Assert.Contains("99", ex.Message, StringComparison.Ordinal);
    }

    private static byte[] ReadEntry(ZipArchive zip, string name)
    {
        using var s = zip.GetEntry(name)!.Open();
        using var ms = new MemoryStream();
        s.CopyTo(ms);
        return ms.ToArray();
    }

    /// <summary>Synchronous IProgress (Progress&lt;T&gt; posts asynchronously, which makes tests racy).</summary>
    private sealed class SyncProgress(Action<PorterProgress> onReport) : IProgress<PorterProgress>
    {
        public void Report(PorterProgress value) => onReport(value);
    }
}

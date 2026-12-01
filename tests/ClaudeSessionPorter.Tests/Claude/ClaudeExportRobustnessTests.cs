using ClaudeSessionPorter.Core.Shared.Localization;
using System.IO.Compression;
using System.Security.Cryptography;
using ClaudeSessionPorter.Core.Claude;
using ClaudeSessionPorter.Core.Shared.Contracts;
using ClaudeSessionPorter.Core.Shared.Packaging;

namespace ClaudeSessionPorter.Tests.Claude;

/// <summary>Regression tests for review findings I1–I5 (plans/reports/review-251130-phase01-export.md).</summary>
[Collection("Language")]
public class ClaudeExportRobustnessTests : IDisposable
{
    private readonly ClaudeFixture _fx = new();

    public void Dispose() => _fx.Dispose();

    [Fact]
    public async Task Export_NeverChangesSourceData()
    {
        var before = HashTree(_fx.Root);

        await new ClaudePorter(_fx.Paths).ExportAsync(new ExportRequest(ClaudeFixture.ProjectPath, null, _fx.NewOutputPath()), null, CancellationToken.None);

        var after = HashTree(_fx.Root).Where(kv => !kv.Key.Contains(Path.DirectorySeparatorChar + "out" + Path.DirectorySeparatorChar, StringComparison.Ordinal));
        Assert.Equal(before.OrderBy(kv => kv.Key), after.OrderBy(kv => kv.Key));
    }

    [Theory]
    [InlineData(".claude")]
    [InlineData("claude-code-sessions")]
    public async Task Export_RefusesOutputInsideClaudeData(string folder)
    {
        AppLanguage.Apply("en");
        var output = Path.Combine(_fx.Root, folder, "x.cspkg.zip");

        var ex = await Assert.ThrowsAsync<PorterException>(() => new ClaudePorter(_fx.Paths).ExportAsync(
            new ExportRequest(ClaudeFixture.ProjectPath, null, output), null, CancellationToken.None));

        Assert.Contains("data folder", ex.Message, StringComparison.Ordinal);
        Assert.False(File.Exists(output));
    }

    [Fact]
    public async Task Export_CutsPartialLineInSubagentTranscripts()
    {
        var subagent = Path.Combine(_fx.ProjectFolder, ClaudeFixture.SessionA, "subagents", "agent-a01.jsonl");
        await File.AppendAllTextAsync(subagent, "{\"type\":\"assistant\",\"PARTIAL_TAIL");
        var output = _fx.NewOutputPath();

        await new ClaudePorter(_fx.Paths).ExportAsync(new ExportRequest(ClaudeFixture.ProjectPath, null, output), null, CancellationToken.None);

        using var zip = ZipFile.OpenRead(output);
        using var reader = new StreamReader(zip.GetEntry($"claude/project/{ClaudeFixture.SessionA}/subagents/agent-a01.jsonl")!.Open());
        var text = await reader.ReadToEndAsync();
        Assert.EndsWith("\n", text, StringComparison.Ordinal);
        Assert.DoesNotContain("PARTIAL_TAIL", text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Export_SkipsFilesThatVanishedAfterScan_WithWarning()
    {
        var project = await ClaudeProjectScanner.FindProjectAsync(_fx.Paths, ClaudeFixture.ProjectPath, null, CancellationToken.None);
        File.Delete(Path.Combine(_fx.ProjectFolder, ClaudeFixture.SessionA, "custom-title.json"));
        var output = _fx.NewOutputPath();

        var result = await ClaudePackageExporter.ExportAsync(project!, null, output, null, CancellationToken.None);

        Assert.Contains(result.Warnings!, w => w.Contains("custom-title.json", StringComparison.Ordinal));
        using var zip = ZipFile.OpenRead(output);
        var manifest = await PackageReader.ReadManifestAsync(zip, CancellationToken.None);
        var a = manifest.Sessions.Single(s => s.SessionId == ClaudeFixture.SessionA);
        Assert.DoesNotContain(a.Files, f => f.EndsWith("custom-title.json", StringComparison.Ordinal));
        Assert.All(manifest.Sessions.SelectMany(s => s.Files), f => Assert.NotNull(zip.GetEntry(f)));
    }

    [Fact]
    public async Task Export_VanishedTranscript_IsUserFacingError_AndLeavesNoFiles()
    {
        var project = await ClaudeProjectScanner.FindProjectAsync(_fx.Paths, ClaudeFixture.ProjectPath, null, CancellationToken.None);
        File.Delete(_fx.TranscriptPath(ClaudeFixture.SessionB));
        var output = _fx.NewOutputPath();

        await Assert.ThrowsAsync<PorterException>(() => ClaudePackageExporter.ExportAsync(project!, null, output, null, CancellationToken.None));

        Assert.False(File.Exists(output));
        Assert.False(File.Exists(output + ".partial"));
    }

    [Fact]
    public async Task Export_AcceptsFileTimestampsOutsideZipRange()
    {
        File.SetLastWriteTime(Path.Combine(_fx.ProjectFolder, "memory", "rule.md"), new DateTime(1970, 1, 2));

        var result = await new ClaudePorter(_fx.Paths).ExportAsync(
            new ExportRequest(ClaudeFixture.ProjectPath, null, _fx.NewOutputPath()), null, CancellationToken.None);

        Assert.True(result.HashesVerified);
    }

    [Theory]
    [InlineData("null")]
    [InlineData("[1,2]")]
    [InlineData("""{"sessionId":"local_x","cliSessionId":"y","lastActivityAt":99999999999999999}""")]
    public async Task MalformedSidebarEntry_DoesNotBreakListing(string json)
    {
        var bucket = Path.Combine(_fx.DesktopRoot, ClaudeFixture.AccountId, ClaudeFixture.OrgId);
        await File.WriteAllTextAsync(Path.Combine(bucket, "local_weird.json"), json);

        var projects = await new ClaudePorter(_fx.Paths).ListProjectsAsync(CancellationToken.None);
        var targets = await new ClaudePorter(_fx.Paths).ListImportTargetsAsync(CancellationToken.None);

        Assert.Single(projects);
        Assert.Single(targets);
    }

    [Fact]
    public async Task Export_InvalidOutputPath_IsUserFacingError()
    {
        await Assert.ThrowsAsync<PorterException>(() => new ClaudePorter(_fx.Paths).ExportAsync(
            new ExportRequest(ClaudeFixture.ProjectPath, null, "C:\\bad\0name.zip"), null, CancellationToken.None));
    }

    private static Dictionary<string, string> HashTree(string root) =>
        Directory.GetFiles(root, "*", SearchOption.AllDirectories)
            .ToDictionary(f => f, f => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f))));
}

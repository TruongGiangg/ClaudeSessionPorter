using ClaudeSessionPorter.Core.Claude;

namespace ClaudeSessionPorter.Tests.Claude;

[Collection("Language")]
public class ClaudeScannerTests : IDisposable
{
    private readonly ClaudeFixture _fx = new();

    public void Dispose() => _fx.Dispose();

    [Theory]
    [InlineData(@"E:\Prima\SourceCode\02_scaffolding", "E--Prima-SourceCode-02-scaffolding")]
    [InlineData(@"C:\Users\giang\.claude", "C--Users-giang--claude")]
    [InlineData(@"\\?\E:\Work\SourceForDev\MeetNote\", "E--Work-SourceForDev-MeetNote")]
    public void PathEncoder_MatchesClaudeFolderNames(string path, string expected) =>
        Assert.Equal(expected, ClaudePathEncoder.Encode(path));

    [Fact]
    public async Task ScanAll_FindsProjectWithRealPathAndSessions()
    {
        var issues = new List<string>();

        var projects = await ClaudeProjectScanner.ScanAllAsync(_fx.Paths, issues, CancellationToken.None);

        var project = Assert.Single(projects);
        Assert.Equal(ClaudeFixture.ProjectPath, project.ProjectPath);
        Assert.True(project.FolderMatchesPath);
        Assert.Equal(2, project.Sessions.Count);
        Assert.Equal(2, project.MemoryFiles.Count);
        Assert.Single(issues); // local_broken.json
    }

    [Fact]
    public async Task ScanAll_OrdersSessionsNewestFirst_AndResolvesTitles()
    {
        var project = Assert.Single(await ClaudeProjectScanner.ScanAllAsync(_fx.Paths, null, CancellationToken.None));

        var b = project.Sessions[0];
        var a = project.Sessions[1];
        Assert.Equal(ClaudeFixture.SessionB, b.SessionId);
        Assert.Equal("Sửa lỗi build shared project", b.Title); // last-prompt, whitespace collapsed
        Assert.Equal("Sidebar title A", a.Title);              // desktop title wins over custom title
        Assert.Equal("Dựng khung demo", a.Scan.CustomTitle);
    }

    [Fact]
    public async Task Scan_IgnoresPartialTail_CountsMalformed_AndReadsMetadata()
    {
        var project = Assert.Single(await ClaudeProjectScanner.ScanAllAsync(_fx.Paths, null, CancellationToken.None));
        var a = project.Sessions.Single(s => s.SessionId == ClaudeFixture.SessionA);
        var b = project.Sessions.Single(s => s.SessionId == ClaudeFixture.SessionB);

        Assert.Equal(4, a.Scan.LineCount);
        Assert.Equal(0, a.Scan.MalformedLines);
        Assert.Equal("claude-opus-5-5", a.Scan.Model);
        Assert.Equal(["2.1.330"], a.Scan.Versions);
        Assert.Equal(1, a.SubagentCount);
        Assert.Single(a.FileHistoryFiles);
        Assert.Single(a.DesktopEntries);

        Assert.Equal(1, b.Scan.MalformedLines);
        Assert.Equal(ClaudeFixture.ProjectPath, b.Scan.ProjectPathCandidates[^1]);
        Assert.Empty(b.DesktopEntries);
    }

    [Fact]
    public async Task ClaudePorter_ListProjects_MapsToContract()
    {
        var porter = new ClaudePorter(_fx.Paths);

        var info = Assert.Single(await porter.ListProjectsAsync(CancellationToken.None));

        Assert.Equal("demo_project", info.Name);
        Assert.True(info.TotalBytes > 0);
        Assert.Equal(new bool?[] { false, true }, info.Sessions.Select(s => s.HasDesktopEntry).ToArray());
    }

    [Fact]
    public async Task ClaudePorter_ListImportTargets_ReturnsBuckets()
    {
        var porter = new ClaudePorter(_fx.Paths);

        var target = Assert.Single(await porter.ListImportTargetsAsync(CancellationToken.None));

        Assert.Equal($"{ClaudeFixture.AccountId}/{ClaudeFixture.OrgId}", target.Id);
        Assert.Equal(1, target.SessionCount);
    }

    [Fact]
    public async Task FindProject_ReturnsNull_ForUnknownPath()
    {
        Assert.Null(await ClaudeProjectScanner.FindProjectAsync(_fx.Paths, @"E:\Nope", null, CancellationToken.None));
    }
}

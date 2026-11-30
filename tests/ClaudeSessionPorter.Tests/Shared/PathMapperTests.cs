using ClaudeSessionPorter.Core.Shared;
using ClaudeSessionPorter.Core.Shared.Contracts;

namespace ClaudeSessionPorter.Tests.Shared;

public class PathMapperTests
{
    private static readonly PathMapper Mapper = new([
        new PathMapping(@"E:\Prima", @"D:\Work\Prima"),
        new PathMapping(@"E:\Prima\SourceCode\02_scaffolding", @"D:\Scaffold"),
    ]);

    [Theory]
    [InlineData(@"E:\Prima\a.cs", @"D:\Work\Prima\a.cs")]
    [InlineData(@"e:\prima", @"D:\Work\Prima")]
    [InlineData(@"\\?\E:\Prima\x", @"\\?\D:\Work\Prima\x")]
    [InlineData("E:/Prima/x/y", "D:/Work/Prima/x/y")]
    [InlineData(@"E:\Prima\SourceCode\02_scaffolding\src", @"D:\Scaffold\src")] // longest prefix wins
    [InlineData(@"E:\Prima\dir\", @"D:\Work\Prima\dir\")]
    public void Maps(string input, string expected)
    {
        Assert.True(Mapper.TryMap(input, out var mapped));
        Assert.Equal(expected, mapped);
    }

    [Fact]
    public void DriveRootTarget_AndTargetInsideSource()
    {
        var toRoot = new PathMapper([new PathMapping(@"E:\A", @"D:\")]);
        Assert.True(toRoot.TryMap(@"E:\A\", out var m1));
        Assert.Equal(@"D:\", m1);
        Assert.True(toRoot.TryMap(@"E:\A\x", out var m2));
        Assert.Equal(@"D:\x", m2);

        var nested = new PathMapper([new PathMapping(@"E:\A", @"E:\A\new")]);
        Assert.False(nested.IsUnderSource(@"E:\A\new\x"));
        Assert.True(nested.IsUnderSource(@"E:\A\old"));
    }

    [Theory]
    [InlineData(@"E:\Prima2\a.cs")]
    [InlineData(@"C:\Temp")]
    [InlineData("hello")]
    [InlineData("")]
    public void LeavesOthersAlone(string input) => Assert.False(Mapper.TryMap(input, out _));

    [Fact]
    public void IdentityMapping_IsNotReportedAsRemainingSource()
    {
        var identity = new PathMapper([new PathMapping(@"E:\Prima", @"E:\Prima")]);

        Assert.NotNull(identity.MapOrNull(@"E:\Prima\a"));
        Assert.False(identity.IsUnderSource(@"E:\Prima\a"));
        Assert.True(Mapper.IsUnderSource(@"E:\Prima\a"));
    }

    [Theory]
    [InlineData("2.1.321", false)]
    [InlineData("2.1.330", false)]
    [InlineData("2.1.331", true)]
    [InlineData("3.0", true)]
    [InlineData("nightly", true)]
    public void ClaudeVersionPolicy_OnlyNewerThanTestedIsUntested(string version, bool untested) =>
        Assert.Equal(untested, Core.Claude.ClaudePorter.UntestedVersions([version]).Count == 1);

    [Theory]
    [InlineData("a\nb\n", "a\nb\n", TranscriptRelation.Identical)]
    [InlineData("a\n", "a\nb\n", TranscriptRelation.IncomingExtendsLocal)]
    [InlineData("a\nb\n", "a\n", TranscriptRelation.LocalExtendsIncoming)]
    [InlineData("a\nb\n", "a\nc\n", TranscriptRelation.Diverged)]
    [InlineData("a\r\nb\r\n", "a\nb\n", TranscriptRelation.Identical)]
    [InlineData("a\nb\npartial", "a\nb\n", TranscriptRelation.Identical)]
    public void TranscriptComparer_Relations(string local, string incoming, TranscriptRelation expected) =>
        Assert.Equal(expected, TranscriptComparer.Compare(
            System.Text.Encoding.UTF8.GetBytes(local), System.Text.Encoding.UTF8.GetBytes(incoming), out _));
}

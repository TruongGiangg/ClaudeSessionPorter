using ClaudeSessionPorter.Core.Shared.Contracts;

namespace ClaudeSessionPorter.Tests.Shared;

public class PorterProgressTests
{
    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(3, 12, 25)]
    [InlineData(12, 12, 100)]
    [InlineData(15, 12, 100)]
    public void Percent_IsFileCountBasedAndClamped(int done, int total, double expected)
    {
        var progress = new PorterProgress(0, 4, "Backup", done, total, null, CanCancel: true);

        Assert.Equal(expected, progress.Percent);
    }
}

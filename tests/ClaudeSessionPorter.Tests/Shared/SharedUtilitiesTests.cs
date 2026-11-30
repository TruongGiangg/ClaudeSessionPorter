using ClaudeSessionPorter.Core.Shared;
using ClaudeSessionPorter.Core.Shared.Contracts;

namespace ClaudeSessionPorter.Tests.Shared;

public class SharedUtilitiesTests
{
    [Theory]
    [InlineData(@"\\?\E:\Prima\x\", @"E:\Prima\x")]
    [InlineData("E:/Prima/x", @"E:\Prima\x")]
    [InlineData(@"C:\", @"C:\")]
    public void Normalize(string input, string expected) => Assert.Equal(expected, PathText.Normalize(input));

    [Theory]
    [InlineData(@"E:\Prima", @"E:\Prima", true)]
    [InlineData(@"e:\prima\sub\file.cs", @"E:\Prima", true)]
    [InlineData(@"\\?\E:\Prima\sub", @"E:\Prima\", true)]
    [InlineData(@"E:\Prima2", @"E:\Prima", false)]
    [InlineData(@"E:\Pri", @"E:\Prima", false)]
    public void IsSameOrUnder_IsBoundaryAware(string path, string root, bool expected) =>
        Assert.Equal(expected, PathText.IsSameOrUnder(path, root));

    [Fact]
    public async Task ReadCompleteLines_DropsUnterminatedTail()
    {
        var file = Path.GetTempFileName();
        try
        {
            await File.WriteAllTextAsync(file, "{\"a\":1}\n{\"b\":2}\n{\"c\":");

            var result = await SharedFileReader.ReadCompleteLinesAsync(file, CancellationToken.None);

            Assert.Equal("{\"a\":1}\n{\"b\":2}\n", System.Text.Encoding.UTF8.GetString(result.Bytes));
            Assert.Equal(5, result.DroppedTailBytes);
            Assert.Equal(2, SharedFileReader.CountLines(result.Bytes));
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public void ThrottledProgress_SkipsBurstsButKeepsStepChangesAndFinal()
    {
        var sent = new List<PorterProgress>();
        long now = 0;
        var throttled = new ThrottledProgress(new Sink(sent.Add), intervalMs: 100, nowMs: () => now);

        throttled.Report(P(0, 0));   // first → sent
        now = 10; throttled.Report(P(0, 1));  // burst → skipped
        now = 20; throttled.Report(P(1, 2));  // step change → sent
        now = 50; throttled.Report(P(1, 3));  // burst → skipped
        now = 130; throttled.Report(P(1, 4)); // interval elapsed → sent
        now = 131; throttled.Report(P(1, 10)); // final → sent

        Assert.Equal([0, 2, 4, 10], sent.Select(p => p.DoneFiles).ToArray());

        static PorterProgress P(int step, int done) => new(step, 2, "s", done, 10, null, true);
    }

    private sealed class Sink(Action<PorterProgress> onReport) : IProgress<PorterProgress>
    {
        public void Report(PorterProgress value) => onReport(value);
    }
}

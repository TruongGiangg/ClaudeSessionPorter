using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ClaudeSessionPorter.Core.Claude;
using ClaudeSessionPorter.Core.Markdown;
using ClaudeSessionPorter.Core.Shared.Contracts;
using ClaudeSessionPorter.Core.Shared.Localization;
using ZstdSharp;

namespace ClaudeSessionPorter.Tests.Markdown;

[Collection("Language")]
public sealed class MarkdownExportTests : IDisposable
{
    private const string ProjectPath = @"E:\Fixture\markdown-demo";
    private const string ClaudeId = "11111111-abcd-4abc-8abc-000000000001";
    private const string CodexId = "22222222-abcd-7abc-8abc-000000000002";
    private const string ClaudeTitle = "Hội thoại fixture Claude";
    private const string RepeatedCodexQuestion = "Câu hỏi Codex lặp hợp lệ — 日本語 🚀";
    private const string ToolOutputEnd = "TOOL_OUTPUT_END";
    private const string TailSentinel = "UNTERMINATED_TAIL_SENTINEL";
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
    private readonly string _root = Directory.CreateTempSubdirectory("csp-markdown-tests-").FullName;

    private string ClaudeHome => Path.Combine(_root, "claude-home");
    private string ClaudeDesktop => Path.Combine(_root, "claude-desktop");
    private string CodexHome => Path.Combine(_root, "codex-home");
    private string ClaudeProject => Path.Combine(ClaudeHome, "projects", ClaudePathEncoder.Encode(ProjectPath));
    private string ClaudeTranscript => Path.Combine(ClaudeProject, ClaudeId + ".jsonl");
    private IConversationMarkdownExporter Claude => new ClaudeMarkdownExporter(new ClaudePaths(ClaudeHome, [ClaudeDesktop]));
    private IConversationMarkdownExporter Codex => new CodexMarkdownExporter(CodexHome);

    // Document labels follow the app language; these tests assert the Vietnamese labels.
    public MarkdownExportTests() => AppLanguage.Apply("vi");

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public async Task ClaudeExportsChatBlocksAndWarnsOnMalformedAndIncompleteLines()
    {
        InstallClaudeFixture();
        var original = File.ReadAllBytes(ClaudeTranscript);

        var (result, markdown) = await ExportAsync(Claude, ClaudeId);

        Assert.Equal(AgentKind.Claude, Claude.Source);
        Assert.StartsWith("# " + ClaudeTitle, markdown, StringComparison.Ordinal);
        Assert.Contains("Claude Code", markdown, StringComparison.Ordinal);
        Assert.Contains("fixture-claude-model", markdown, StringComparison.Ordinal);
        Assert.Contains("Câu hỏi fixture Claude — 日本語 🚀", markdown, StringComparison.Ordinal);
        Assert.Contains("Trả lời fixture Claude", markdown, StringComparison.Ordinal);
        Assert.Contains("Hoàn tất lượt đầu.", markdown, StringComparison.Ordinal);
        Assert.Contains("Câu hỏi thứ hai", markdown, StringComparison.Ordinal);
        Assert.Contains("Trả lời thứ hai", markdown, StringComparison.Ordinal);
        Assert.Contains("[ảnh", markdown, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Edit", markdown, StringComparison.Ordinal);
        Assert.Contains("src/fixture.cs", markdown, StringComparison.Ordinal);
        Assert.Contains("TOOL_OUTPUT_BEGIN", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain(ToolOutputEnd, markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("CLAUDE_THINKING_SENTINEL", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("IMAGE_BASE64_SENTINEL", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("INLINE_SIDECHAIN_SENTINEL", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("TECHNICAL_RECORD_SENTINEL", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain(TailSentinel, markdown, StringComparison.Ordinal);
        Assert.Equal(2, result.Turns);
        Assert.Contains(result.Warnings, warning =>
            warning.Contains("JSON", StringComparison.OrdinalIgnoreCase) || warning.Contains("hỏng", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(result.Warnings, warning => warning.Contains("cuối", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(original, File.ReadAllBytes(ClaudeTranscript));
    }

    [Fact]
    public async Task ClaudeIncludesExtendedToolOutputOnlyWhenEnabled()
    {
        InstallClaudeFixture();

        var (_, markdown) = await ExportAsync(Claude, ClaudeId, new MarkdownOptions(IncludeTools: true));

        Assert.Contains(ToolOutputEnd, markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("CLAUDE_THINKING_SENTINEL", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ClaudeCanIncludeSidechainAndSubagentTranscript()
    {
        InstallClaudeFixture();
        var child = Path.Combine(ClaudeProject, ClaudeId, "subagents", "agent-fixture-child.jsonl");
        Write(child, ClaudeRecord("assistant", "SUBAGENT_FILE_SENTINEL", sidechain: true) + "\n");
        var before = File.ReadAllBytes(child);

        var (_, defaultMarkdown) = await ExportAsync(Claude, ClaudeId);
        var (_, withChildren) = await ExportAsync(Claude, ClaudeId, new MarkdownOptions(IncludeSubagents: true));

        Assert.DoesNotContain("SUBAGENT_FILE_SENTINEL", defaultMarkdown, StringComparison.Ordinal);
        Assert.Contains("INLINE_SIDECHAIN_SENTINEL", withChildren, StringComparison.Ordinal);
        Assert.Contains("SUBAGENT_FILE_SENTINEL", withChildren, StringComparison.Ordinal);
        Assert.Equal(before, File.ReadAllBytes(child));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CodexDeduplicatesRepresentationsWithinTurnsButKeepsRepeatedQuestions(bool compressed)
    {
        var rollout = InstallCodexFixture(compressed);
        var original = File.ReadAllBytes(rollout);
        var exporter = Codex;

        var (result, markdown) = await ExportAsync(exporter, CodexId);

        Assert.Equal(AgentKind.Codex, exporter.Source);
        Assert.Contains("fixture-codex-model", markdown, StringComparison.Ordinal);
        var conversation = ConversationPart(markdown);
        Assert.Equal(2, Count(conversation, RepeatedCodexQuestion));
        Assert.Equal(1, Count(conversation, "Trả lời Codex cặp thứ nhất"));
        Assert.Equal(1, Count(conversation, "Trả lời Codex chỉ có event"));
        Assert.Contains("shell_command", markdown, StringComparison.Ordinal);
        Assert.Contains("echo fixture", markdown, StringComparison.Ordinal);
        Assert.Contains("TOOL_OUTPUT_BEGIN", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain(ToolOutputEnd, markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("CODEX_REASONING_SENTINEL", markdown, StringComparison.Ordinal);
        Assert.Equal(2, result.Turns);
        Assert.Equal(original, File.ReadAllBytes(rollout));
    }

    [Fact]
    public async Task CodexPlainAndCompressedRolloutsHaveSameConversation()
    {
        var plain = InstallCodexFixture();
        var (_, plainMarkdown) = await ExportAsync(Codex, CodexId, new MarkdownOptions(IncludeTools: true));
        File.Delete(plain);
        InstallCodexFixture(compressed: true);

        var (_, compressedMarkdown) = await ExportAsync(Codex, CodexId, new MarkdownOptions(IncludeTools: true));

        Assert.Contains(ToolOutputEnd, compressedMarkdown, StringComparison.Ordinal);
        Assert.Equal(ConversationPart(plainMarkdown), ConversationPart(compressedMarkdown));
    }

    [Fact]
    public async Task CodexModernCompletedItemsKeepImageAndFileChangeWithoutMirroredMessages()
    {
        InstallCodexFixture(asset: "codex-items.jsonl");

        var (result, markdown) = await ExportAsync(Codex, CodexId);

        Assert.Equal(1, result.Turns);
        Assert.Equal(1, Count(ConversationPart(markdown), "Câu hỏi dạng item hiện tại"));
        Assert.Equal(1, Count(ConversationPart(markdown), "Trả lời dạng item hiện tại"));
        Assert.Contains("[ảnh", markdown, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("diagram.png", markdown, StringComparison.Ordinal);
        Assert.Contains("src/fixture-current.cs", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CodexKeepsNativeOnlyToolsAlongsideOneCopyOfMatchingShellAliases()
    {
        var rollout = InstallCodexFixture(asset: "codex-items.jsonl");
        var records = File.ReadLines(rollout).ToList();
        var insertAt = records.FindIndex(record => record.Contains("\"type\":\"FileChange\"", StringComparison.Ordinal));
        Assert.True(insertAt >= 0);
        records.InsertRange(insertAt,
            [
                """{"type":"event_msg","payload":{"type":"item_completed","item":{"type":"CommandExecution","command":"echo TOOL_ALIAS_SENTINEL","aggregated_output":"TOOL_ALIAS_RESULT"}}}""",
                """{"type":"response_item","payload":{"type":"function_call","name":"shell_command","arguments":"{\"command\":\"echo TOOL_ALIAS_SENTINEL\"}","call_id":"fixture-shell"}}""",
                """{"type":"response_item","payload":{"type":"function_call_output","call_id":"fixture-shell","output":"TOOL_ALIAS_RESULT"}}""",
                """{"type":"event_msg","payload":{"type":"item_completed","item":{"type":"WebSearch","query":"NATIVE_ONLY_WEB_QUERY","results":"NATIVE_ONLY_WEB_RESULT"}}}""",
            ]);
        Write(rollout, string.Join("\n", records) + "\n");

        var (_, markdown) = await ExportAsync(Codex, CodexId);

        var conversation = ConversationPart(markdown);
        Assert.Equal(1, Count(conversation, "TOOL_ALIAS_SENTINEL"));
        Assert.Equal(1, Count(conversation, "TOOL_ALIAS_RESULT"));
        Assert.Equal(1, Count(conversation, "NATIVE_ONLY_WEB_QUERY"));
        Assert.Equal(1, Count(conversation, "NATIVE_ONLY_WEB_RESULT"));
        Assert.Equal(1, Count(conversation, "src/fixture-current.cs"));
    }

    [Fact]
    public async Task MarkdownKeepsUnicodeAndUsesFenceLongerThanNestedBackticks()
    {
        var content = $"Unicode Việt — 日本語 🚀\n{new string((char)96, 3)}text\nnội dung mẫu\n{new string((char)96, 5)}\n";
        Write(ClaudeTranscript, ClaudeRecord("user", content) + "\n");

        var (result, markdown) = await ExportAsync(Claude, ClaudeId);

        Assert.Contains("Unicode Việt — 日本語 🚀", markdown, StringComparison.Ordinal);
        Assert.Contains("nội dung mẫu", markdown, StringComparison.Ordinal);
        Assert.Matches(@"(?m)^" + new string((char)96, 6) + @"(?:[^\r\n]*)\r?$", markdown);
        Assert.False(File.ReadAllBytes(result.OutputPath).AsSpan().StartsWith("\uFEFF"u8));
    }

    [Fact]
    public async Task UnmatchedTildeFenceDoesNotConsumeTheFollowingAssistantHeading()
    {
        const string userBody = "Mở ví dụ Markdown\n~~~text\nDòng chưa đóng fence";
        Write(ClaudeTranscript, ClaudeRecord("user", userBody) + "\n" + ClaudeRecord("assistant", "Câu trả lời sau fence") + "\n");

        var (_, markdown) = await ExportAsync(Claude, ClaudeId);

        var fence = $"(?<fence>{new string((char)96, 3)}+)";
        Assert.Matches($"(?m)^{fence}\n{Regex.Escape(userBody)}\n\\k<fence>\n\n### \\[1\\] Trợ lý", markdown);
        Assert.Contains("Câu trả lời sau fence", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public async Task MaxCharsRetainsTheHeadAndRecentTurnsWithAnOmissionNotice()
    {
        InstallClaudeTurns(14, messagePadding: 160);

        var (_, markdown) = await ExportAsync(Claude, ClaudeId, new MarkdownOptions(MaxChars: 1_700));

        Assert.True(markdown.Length <= 1_700, $"Markdown length was {markdown.Length}.");
        Assert.Contains("TURN_01_QUESTION", markdown, StringComparison.Ordinal);
        Assert.Contains("TURN_14_QUESTION", markdown, StringComparison.Ordinal);
        Assert.Contains("TURN_14_ANSWER", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("TURN_07_QUESTION", markdown, StringComparison.Ordinal);
        Assert.Contains("lược", markdown, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task TurnSelectionKeepsOnlyRequestedTurns(bool useFromTurn)
    {
        InstallClaudeTurns(5);
        var options = useFromTurn ? new MarkdownOptions(FromTurn: 4) : new MarkdownOptions(LastTurns: 2);

        var (result, markdown) = await ExportAsync(Claude, ClaudeId, options);

        Assert.Equal(2, result.Turns);
        Assert.DoesNotContain("TURN_01_QUESTION", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("TURN_03_QUESTION", markdown, StringComparison.Ordinal);
        Assert.Contains("TURN_04_QUESTION", markdown, StringComparison.Ordinal);
        Assert.Contains("TURN_05_ANSWER", markdown, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(4, null)]
    [InlineData(null, 2)]
    [InlineData(2, 2)]
    public async Task StockTitleFallbackCannotExposeTextFromAnExcludedTurn(int? fromTurn, int? lastTurns)
    {
        InstallClaudeTurns(5, withCustomTitle: false);

        var (result, markdown) = await ExportAsync(Claude, ClaudeId,
            new MarkdownOptions(FromTurn: fromTurn, LastTurns: lastTurns));

        Assert.Equal(2, result.Turns);
        Assert.DoesNotContain("TURN_01_QUESTION", markdown, StringComparison.Ordinal);
        Assert.DoesNotContain("TURN_03_QUESTION", markdown, StringComparison.Ordinal);
        Assert.Contains("TURN_04_QUESTION", ConversationPart(markdown), StringComparison.Ordinal);
        Assert.Contains("TURN_05_ANSWER", ConversationPart(markdown), StringComparison.Ordinal);
    }

    [Fact]
    public async Task OptionalSummaryListsEditedFileBeforeConversation()
    {
        InstallClaudeFixture();
        var (_, plain) = await ExportAsync(Claude, ClaudeId);

        var (_, markdown) = await ExportAsync(Claude, ClaudeId, new MarkdownOptions(Summary: true));

        Assert.DoesNotContain("## Tóm tắt nhanh", plain, StringComparison.Ordinal);
        var summaryStart = markdown.IndexOf("## Tóm tắt nhanh", StringComparison.Ordinal);
        var conversationStart = markdown.IndexOf("## Hội thoại", StringComparison.Ordinal);
        Assert.True(summaryStart >= 0 && summaryStart < conversationStart);
        Assert.Contains("src/fixture.cs", markdown[summaryStart..conversationStart], StringComparison.Ordinal);
    }

    [Fact]
    public async Task RedactHidesTokenShapesAndHomePathsAndLeavesOtherText()
    {
        const string fakeToken = "sk-proj-fixtureonly1234567890ABCDEFGHIJKLMNOPQRSTUVWXYZ";
        const string fakeHome = @"C:\Users\FixtureOnly\Documents\private.txt";
        const string safeText = "Visibility marker";
        Write(ClaudeTranscript, ClaudeRecord("user", $"{safeText} {fakeToken} {fakeHome}") + "\n");
        var (_, plain) = await ExportAsync(Claude, ClaudeId);

        var (_, redacted) = await ExportAsync(Claude, ClaudeId, new MarkdownOptions(Redact: true));

        Assert.Contains(fakeToken, plain, StringComparison.Ordinal);
        Assert.Contains(fakeHome, plain, StringComparison.Ordinal);
        Assert.DoesNotContain(fakeToken, redacted, StringComparison.Ordinal);
        Assert.DoesNotContain("FixtureOnly", redacted, StringComparison.Ordinal);
        Assert.Contains("***", redacted, StringComparison.Ordinal);
        Assert.Contains(safeText, redacted, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(AgentKind.Claude)]
    [InlineData(AgentKind.Codex)]
    public async Task ExportRefusesExistingDestinationAndPreservesBothFiles(AgentKind agent)
    {
        var (exporter, id, transcript) = InstallFixture(agent);
        var original = File.ReadAllBytes(transcript);
        var destination = Path.Combine(_root, "existing.md");
        Write(destination, "Existing Markdown chosen by the user.");
        var oldOutput = File.ReadAllBytes(destination);

        await Assert.ThrowsAsync<PorterException>(() =>
            exporter.ExportAsync(Request(id, destination), null, CancellationToken.None));

        Assert.Equal(oldOutput, File.ReadAllBytes(destination));
        Assert.Equal(original, File.ReadAllBytes(transcript));
        Assert.Empty(Directory.EnumerateFiles(_root, "*.partial", SearchOption.AllDirectories));
    }

    [Theory]
    [InlineData(AgentKind.Claude)]
    [InlineData(AgentKind.Codex)]
    public async Task ExportRefusesOutputInsideSourceData(AgentKind agent)
    {
        var (exporter, id, transcript) = InstallFixture(agent);
        var original = File.ReadAllBytes(transcript);
        var destination = Path.Combine(Path.GetDirectoryName(transcript)!, "new-output.md");

        await Assert.ThrowsAsync<PorterException>(() =>
            exporter.ExportAsync(Request(id, destination), null, CancellationToken.None));

        Assert.False(File.Exists(destination));
        Assert.Equal(original, File.ReadAllBytes(transcript));
        Assert.Empty(Directory.EnumerateFiles(_root, "*.partial", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task ExportRefusesWindowsDirectoryAliasWithTrailingSpace()
    {
        if (!OperatingSystem.IsWindows())
            return;

        InstallClaudeFixture();
        var destination = Path.Combine(ClaudeHome + " ", "aliased-output.md");

        await Assert.ThrowsAsync<PorterException>(() =>
            Claude.ExportAsync(Request(ClaudeId, destination), null, CancellationToken.None));

        Assert.False(File.Exists(Path.Combine(ClaudeHome, "aliased-output.md")));
    }

    [Fact]
    public async Task ClaudeOutputGuardIncludesConfiguredDesktopRoots()
    {
        InstallClaudeFixture();
        Directory.CreateDirectory(ClaudeDesktop);
        var destination = Path.Combine(ClaudeDesktop, "new-output.md");

        await Assert.ThrowsAsync<PorterException>(() =>
            Claude.ExportAsync(Request(ClaudeId, destination), null, CancellationToken.None));

        Assert.Empty(Directory.EnumerateFileSystemEntries(ClaudeDesktop));
    }

    [Fact]
    public async Task ExportRemovesItsPartialAndDoesNotReplaceACompetingDestination()
    {
        var rollout = InstallCodexFixture();
        var original = File.ReadAllBytes(rollout);
        const string competingContent = "File created by someone else after staging.";
        var destination = Path.Combine(_root, "race.md");
        var competitorCreated = false;
        var progress = new ExportProgress(_ =>
        {
            if (!competitorCreated && File.Exists(destination + ".partial"))
            {
                Write(destination, competingContent);
                competitorCreated = true;
            }
        });

        await Assert.ThrowsAsync<PorterException>(() =>
            Codex.ExportAsync(Request(CodexId, destination), progress, CancellationToken.None));

        Assert.True(competitorCreated);
        Assert.Equal(competingContent, File.ReadAllText(destination));
        Assert.False(File.Exists(destination + ".partial"));
        Assert.Equal(original, File.ReadAllBytes(rollout));
    }

    [Fact]
    public async Task ExportDoesNotRemoveAStagingFileItDoesNotOwn()
    {
        InstallClaudeFixture();
        var destination = Path.Combine(_root, "staged.md");
        const string pending = "Another exporter owns this staging file.";
        Write(destination + ".partial", pending);

        await Assert.ThrowsAsync<PorterException>(() =>
            Claude.ExportAsync(Request(ClaudeId, destination), null, CancellationToken.None));

        Assert.False(File.Exists(destination));
        Assert.Equal(pending, File.ReadAllText(destination + ".partial"));
    }

    [Theory]
    [InlineData(AgentKind.Claude)]
    [InlineData(AgentKind.Codex)]
    public async Task CancelAfterStagingRemovesPartialOutputAndLeavesSourceUnchanged(AgentKind agent)
    {
        var (exporter, id, transcript) = InstallFixture(agent);
        var original = File.ReadAllBytes(transcript);
        var destination = Path.Combine(_root, "cancelled.md");
        var sawPartial = false;
        using var cancellation = new CancellationTokenSource();
        var progress = new ExportProgress(snapshot =>
        {
            if (snapshot.CanCancel && Directory.EnumerateFiles(_root, "*.partial", SearchOption.TopDirectoryOnly).Any())
            {
                sawPartial = true;
                cancellation.Cancel();
            }
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            exporter.ExportAsync(Request(id, destination), progress, cancellation.Token));

        Assert.True(sawPartial, "Progress did not expose the cancellable staging boundary.");
        Assert.False(File.Exists(destination));
        Assert.Empty(Directory.EnumerateFiles(_root, "*.partial", SearchOption.AllDirectories));
        Assert.Equal(original, File.ReadAllBytes(transcript));
    }

    private async Task<(MarkdownExportResult Result, string Markdown)> ExportAsync(
        IConversationMarkdownExporter exporter, string id, MarkdownOptions? options = null)
    {
        var destination = Path.Combine(_root, Guid.NewGuid().ToString("N") + ".md");
        var result = await exporter.ExportAsync(Request(id, destination, options), null, CancellationToken.None);
        Assert.Equal(destination, result.OutputPath);
        var text = Utf8.GetString(File.ReadAllBytes(destination));
        Assert.Equal(text.Length, result.Characters);
        Assert.Contains("## Hướng dẫn cho agent nhận ngữ cảnh", text, StringComparison.Ordinal);
        Assert.Contains("## Hội thoại", text, StringComparison.Ordinal);
        return (result, text);
    }

    private static MarkdownExportRequest Request(string id, string destination, MarkdownOptions? options = null) =>
        new(ProjectPath, id, destination, options ?? new MarkdownOptions());

    private (IConversationMarkdownExporter Exporter, string Id, string Transcript) InstallFixture(AgentKind agent)
    {
        if (agent == AgentKind.Codex)
        {
            return (Codex, CodexId, InstallCodexFixture());
        }

        InstallClaudeFixture();
        return (Claude, ClaudeId, ClaudeTranscript);
    }

    private void InstallClaudeFixture()
    {
        var contents = Asset("claude-transcript.jsonl") +
            "{\"type\":\"user\",\"message\":{\"content\":\"" + TailSentinel;
        Write(ClaudeTranscript, contents);
    }

    private string InstallCodexFixture(bool compressed = false, string asset = "codex-rollout.jsonl")
    {
        var folder = Path.Combine(CodexHome, "sessions", "2026", "11", "28");
        var file = Path.Combine(folder, $"rollout-2026-11-28T08-00-00-{CodexId}.jsonl" + (compressed ? ".zst" : ""));
        var content = Asset(asset);
        if (compressed)
        {
            Directory.CreateDirectory(folder);
            using var compressor = new Compressor();
            File.WriteAllBytes(file, compressor.Wrap(Utf8.GetBytes(content)).ToArray());
        }
        else
        {
            Write(file, content);
        }
        return file;
    }

    private void InstallClaudeTurns(int count, int messagePadding = 0, bool withCustomTitle = true)
    {
        var contents = new StringBuilder();
        if (withCustomTitle)
        {
            contents.AppendLine(JsonSerializer.Serialize(new { type = "custom-title", customTitle = ClaudeTitle, sessionId = ClaudeId }));
        }
        for (var turn = 1; turn <= count; turn++)
        {
            contents.AppendLine(ClaudeRecord("user", $"TURN_{turn:D2}_QUESTION " + new string('Q', messagePadding)));
            contents.AppendLine(ClaudeRecord("assistant", $"TURN_{turn:D2}_ANSWER " + new string('A', messagePadding)));
        }
        Write(ClaudeTranscript, contents.ToString());
    }

    private static string ClaudeRecord(string role, string content, bool sidechain = false) =>
        JsonSerializer.Serialize(new
        {
            type = role,
            cwd = ProjectPath,
            timestamp = "2026-11-28T08:00:00.000Z",
            sessionId = ClaudeId,
            isSidechain = sidechain,
            message = new { role, content }
        });

    private static string Asset(string name)
    {
        for (DirectoryInfo? directory = new(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var file = Path.Combine(directory.FullName, "tests", "fixtures", "markdown", name);
            if (File.Exists(file))
            {
                return File.ReadAllText(file).TrimEnd('\r', '\n').Replace("@@LONG_OUTPUT@@", new string('X', 900), StringComparison.Ordinal) + "\n";
            }
        }
        throw new FileNotFoundException($"Markdown fixture is missing: {name}");
    }

    private static void Write(string path, string contents)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, contents, Utf8);
    }

    private static int Count(string text, string phrase) => Regex.Matches(text, Regex.Escape(phrase)).Count;

    private static string ConversationPart(string markdown) =>
        markdown[markdown.IndexOf("## Hội thoại", StringComparison.Ordinal)..];

    private sealed class ExportProgress(Action<PorterProgress> onReport) : IProgress<PorterProgress>
    {
        public void Report(PorterProgress value) => onReport(value);
    }
}

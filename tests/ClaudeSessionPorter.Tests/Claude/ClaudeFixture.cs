using System.Text;
using ClaudeSessionPorter.Core.Claude;

namespace ClaudeSessionPorter.Tests.Claude;

/// <summary>
/// Builds an anonymized fake Claude data tree in a temp folder, shaped like Claude Code 2.1.330 data:
/// <c>.claude\projects\&lt;encoded&gt;\&lt;id&gt;.jsonl</c>, session dir, memory, file-history, Desktop buckets.
/// </summary>
public sealed class ClaudeFixture : IDisposable
{
    public const string ProjectPath = @"E:\Fake\Source\demo_project";
    public const string SessionA = "11111111-aaaa-4aaa-8aaa-000000000001";
    public const string SessionB = "22222222-bbbb-4bbb-8bbb-000000000002";
    public const string AccountId = "acc00000-0000-0000-0000-000000000001";
    public const string OrgId = "org00000-0000-0000-0000-000000000001";
    public const string LocalIdA = "local_aaaaaaaa-0000-0000-0000-000000000001";

    public ClaudeFixture()
    {
        Root = Path.Combine(Path.GetTempPath(), "csp-tests", Guid.NewGuid().ToString("N"));
        CliRoot = Path.Combine(Root, ".claude");
        DesktopRoot = Path.Combine(Root, "claude-code-sessions");
        ProjectFolder = Path.Combine(CliRoot, "projects", ClaudePathEncoder.Encode(ProjectPath));
        Directory.CreateDirectory(ProjectFolder);

        // Session A: custom title, subagent, file history, desktop entry, trailing partial line.
        WriteTranscript(SessionA,
            [
                Line("user", "2026-11-20T01:00:00.000Z", ProjectPath),
                // Chat content that mentions the project path must never be rewritten.
                """{"type":"user","timestamp":"2026-11-20T01:01:00.000Z","cwd":"E:\\Fake\\Source\\demo_project","message":{"content":"Mở file E:\\Fake\\Source\\demo_project\\a.cs"},"sessionId":"11111111-aaaa-4aaa-8aaa-000000000001","version":"2.1.330"}""",
                """{"type":"custom-title","customTitle":"Dựng khung demo","sessionId":"11111111-aaaa-4aaa-8aaa-000000000001"}""",
                Line("assistant", "2026-11-20T01:05:00.000Z", ProjectPath, model: "claude-opus-5-5"),
            ],
            partialTail: """{"type":"user","timestamp":"2026-11-20T01:06""");
        Write(Path.Combine(ProjectFolder, SessionA, "custom-title.json"), """{"customTitle":"Dựng khung demo"}""");
        Write(Path.Combine(ProjectFolder, SessionA, "subagents", "agent-a01.jsonl"), Line("assistant", "2026-11-20T01:03:00.000Z", ProjectPath) + "\n");
        Write(Path.Combine(CliRoot, "file-history", SessionA, "abc123@v1"), "old file content");

        // Session B: no title records → falls back to last-prompt; relocated record.
        WriteTranscript(SessionB,
            [
                Line("user", "2026-11-21T08:00:00.000Z", @"C:\Temp\scratch-old"),
                """{"type":"relocated","relocatedCwd":"E:\\Fake\\Source\\demo_project","sessionId":"22222222-bbbb-4bbb-8bbb-000000000002"}""",
                Line("user", "2026-11-21T09:30:00.000Z", ProjectPath),
                """{"type":"last-prompt","lastPrompt":"Sửa lỗi build\n  shared project","sessionId":"22222222-bbbb-4bbb-8bbb-000000000002"}""",
                "not json at all",
            ]);

        Write(Path.Combine(ProjectFolder, "memory", "MEMORY.md"), "- [Rule](rule.md)\n");
        Write(Path.Combine(ProjectFolder, "memory", "rule.md"), "fake memory\n");

        var bucket = Path.Combine(DesktopRoot, AccountId, OrgId);
        Write(Path.Combine(bucket, LocalIdA + ".json"),
            $$"""{"sessionId":"{{LocalIdA}}","cliSessionId":"{{SessionA}}","cwd":"E:\\Fake\\Source\\demo_project","title":"Sidebar title A","lastActivityAt":1795000000000,"isArchived":false}""");
        Write(Path.Combine(bucket, "local_broken.json"), "{ not valid");
    }

    public string Root { get; }

    public string CliRoot { get; }

    public string DesktopRoot { get; }

    public string ProjectFolder { get; }

    public ClaudePaths Paths => ClaudePaths.Detect(CliRoot, DesktopRoot);

    public string TranscriptPath(string sessionId) => Path.Combine(ProjectFolder, sessionId + ".jsonl");

    public string NewOutputPath() => Path.Combine(Root, "out", Guid.NewGuid().ToString("N") + ".cspkg.zip");

    /// <summary>Simulates more work in a session on this machine.</summary>
    public void AppendLines(string sessionId, params string[] texts)
    {
        var path = TranscriptPath(sessionId);
        var bytes = File.ReadAllBytes(path);
        var cut = Array.LastIndexOf(bytes, (byte)'\n') + 1; // drop the fixture's partial tail first
        var sb = new StringBuilder(Encoding.UTF8.GetString(bytes, 0, cut));
        foreach (var t in texts)
        {
            sb.Append(Line("user", "2026-11-25T10:00:00.000Z", ProjectPath).Replace("\"version\"", $"\"note\":\"{t}\",\"version\"", StringComparison.Ordinal)).Append('\n');
        }

        Write(path, sb.ToString());
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(Root, recursive: true);
        }
        catch (IOException)
        {
            // Best effort cleanup of a temp folder; a locked file must not fail the test run.
        }
    }

    private static string Line(string type, string timestamp, string cwd, string? model = null)
    {
        var cwdJson = cwd.Replace("\\", "\\\\");
        var message = model is null ? "" : $$""","message":{"model":"{{model}}","content":"fake"}""";
        return $$"""{"type":"{{type}}","timestamp":"{{timestamp}}","cwd":"{{cwdJson}}","version":"2.1.330","sessionId":"x"{{message}}}""";
    }

    private void WriteTranscript(string sessionId, IEnumerable<string> lines, string? partialTail = null)
    {
        var sb = new StringBuilder();
        foreach (var line in lines)
        {
            sb.Append(line).Append('\n');
        }

        sb.Append(partialTail);
        Write(TranscriptPath(sessionId), sb.ToString());
    }

    private static void Write(string path, string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }
}


using System.Text;
using ClaudeSessionPorter.Core.Codex;
using ClaudeSessionPorter.Core.Shared;
using ClaudeSessionPorter.Core.Shared.Contracts;
using ZstdSharp;

namespace ClaudeSessionPorter.Core.Markdown;

internal static class ConversationMarkdownExport
{
    internal static async Task<MarkdownExportResult> ExportAsync(AgentKind agent, MarkdownExportRequest request,
        Func<CancellationToken, Task<MarkdownSource>> resolve, IEnumerable<string> protectedRoots,
        IProgress<PorterProgress>? progress, CancellationToken ct)
    {
        string? partial = null;
        var ownedPartial = false;
        try
        {
            ct.ThrowIfCancellationRequested();
            Validate(request);
            var output = CodexPaths.ResolveDirectory(request.OutputPath);
            partial = output + ".partial";
            EnsureOutput(output, protectedRoots);
            if (File.Exists(partial) || Directory.Exists(partial))
                throw new PorterException("File tạm Markdown đã tồn tại. Hãy chọn tên xuất khác.");

            var tracker = new ThrottledProgress(progress);
            const int total = 1000;
            void Report(int step, string label, int done, string? file = null, bool canCancel = true) =>
                tracker.Report(new PorterProgress(step, 3, label, done, total, file, canCancel));

            var scratch = CodexPaths.ResolveDirectory(Path.Combine(Path.GetTempPath(), $"csp-markdown-{Guid.NewGuid():N}.tmp"));
            EnsureOutput(scratch, protectedRoots);
            Report(0, "Tìm hội thoại", 0);
            var source = await resolve(ct).ConfigureAwait(false);
            if (source.Transcripts.Count == 0)
                throw new PorterException("Session đã chọn không có transcript để xuất.");

            // Spool rendered turns to a private temporary file. Keep only offsets and short previews in memory.
            await using var spool = new FileStream(scratch, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None,
                65536, FileOptions.Asynchronous | FileOptions.DeleteOnClose);
            var writer = new MarkdownWriter(spool, request.Options);
            var sizes = source.Transcripts.Select(t => new FileInfo(t.Path).Length).ToArray();
            var inputBytes = Math.Max(1, sizes.Sum());
            long previous = 0;
            int malformed = 0, partialTails = 0;
            for (int i = 0; i < source.Transcripts.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var transcript = source.Transcripts[i];
                var name = Path.GetFileName(transcript.Path);
                await writer.StartTranscriptAsync(transcript.SubagentName, ct).ConfigureAwait(false);
                var size = sizes[i];
                var stats = await MarkdownJsonLines.ReadAsync(transcript,
                    entries => writer.AppendAsync(entries, ct), read =>
                        Report(1, "Đọc hội thoại", (int)(900 * (previous + Math.Min(read, size)) / (double)inputBytes), name),
                    ct).ConfigureAwait(false);
                malformed += stats.Malformed;
                if (stats.PartialTail)
                    partialTails++;
                previous += size;
            }
            await writer.FlushTurnAsync(ct).ConfigureAwait(false);
            if (writer.Turns.Count == 0)
                throw new PorterException("Transcript không chứa lượt hội thoại nhận diện được.");

            var document = MarkdownDocument.Prepare(agent, source, writer, request.Options, ct);
            var warnings = new List<string>();
            if (malformed > 0)
                warnings.Add($"Đã bỏ {malformed} dòng JSON hỏng.");
            if (partialTails > 0)
                warnings.Add($"Đã bỏ {partialTails} dòng cuối chưa kết thúc.");
            if (document.Omitted > 0)
                warnings.Add($"Đã lược {document.Omitted} lượt do giới hạn ký tự.");
            if (document.Shortened)
                warnings.Add("Một phần nội dung được rút gọn để vừa giới hạn ký tự.");
            if (request.Options.Redact)
                warnings.Add("Đã che mẫu khóa/token, giá trị sau nhãn thông dụng và đường dẫn home. Quy tắc theo mẫu có thể bỏ sót dữ liệu nhạy cảm.");

            Directory.CreateDirectory(Path.GetDirectoryName(output)!);
            EnsureOutput(output, protectedRoots);
            await using (var file = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                65536, FileOptions.Asynchronous))
            {
                ownedPartial = true;
                Report(2, "Ghi file Markdown", 900);
                ct.ThrowIfCancellationRequested();
                await MarkdownDocument.WriteAsync(document, spool, file, ct).ConfigureAwait(false);
                await file.FlushAsync(ct).ConfigureAwait(false);
            }

            ct.ThrowIfCancellationRequested();
            // A competing exporter must not replace a document created in the meantime.
            EnsureOutput(output, protectedRoots);
            File.Move(partial, output, overwrite: false);
            ownedPartial = false;
            Report(2, "Đã xuất Markdown", total, canCancel: false);
            return new MarkdownExportResult(output, document.Turns.Count, document.Characters, warnings);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or
            NotSupportedException or InvalidDataException or ZstdException)
        {
            throw new PorterException("Không xuất được hội thoại Markdown. Kiểm tra transcript, thư mục đích hoặc file đã tồn tại.", error);
        }
        finally
        {
            if (ownedPartial && partial is not null && !CodexPaths.HasReparsePoint(partial))
                File.Delete(partial);
        }
    }

    private static void Validate(MarkdownExportRequest request)
    {
        if (!CodexPaths.IsAbsolute(request.ProjectPath) || string.IsNullOrWhiteSpace(request.SessionId))
            throw new PorterException("Cần đường dẫn project tuyệt đối và ID session.");
        if (string.IsNullOrWhiteSpace(request.OutputPath) ||
            !Path.GetExtension(request.OutputPath).Equals(".md", StringComparison.OrdinalIgnoreCase))
            throw new PorterException("Chọn file đầu ra có đuôi .md.");
        if (request.Options is null || request.Options.MaxChars is <= 0 || request.Options.FromTurn is <= 0 ||
            request.Options.LastTurns is <= 0 || (request.Options.Summary && request.Options.SummaryTurns <= 0))
            throw new PorterException("Giới hạn ký tự và số lượt phải lớn hơn 0.");
    }

    private static void EnsureOutput(string output, IEnumerable<string> configured)
    {
        // Win32 can open an existing directory through a component ending in a dot or space.
        if (OperatingSystem.IsWindows() && output.Split('\\', '/').Any(segment => segment.EndsWith(' ') || segment.EndsWith('.')))
            throw new PorterException("Tên file hoặc thư mục đích không được kết thúc bằng dấu cách hoặc dấu chấm.");

        var user = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string?[] defaults =
        [
            Path.Combine(user, ".claude"), Path.Combine(user, ".codex"), Path.Combine(local, "Claude-Data"),
            Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR"), Environment.GetEnvironmentVariable("CODEX_HOME"),
            Environment.GetEnvironmentVariable("CODEX_SQLITE_HOME"),
        ];
        foreach (var root in configured.Concat(defaults))
        {
            if (string.IsNullOrWhiteSpace(root))
                continue;
            var absolute = Path.GetFullPath(CodexPaths.OrdinaryPath(root));
            if (OperatingSystem.IsWindows())
                absolute = string.Join('\\', absolute.Split('\\').Select(segment => segment.TrimEnd(' ', '.')));
            if (CodexPaths.Under(output, absolute))
                throw new PorterException("Hãy xuất Markdown ra ngoài thư mục dữ liệu Claude và Codex.");
        }

        if (CodexPaths.HasReparsePoint(output))
            throw new PorterException("Đường dẫn xuất Markdown không được đi qua liên kết tệp hoặc thư mục.");
        if (File.Exists(output) || Directory.Exists(output))
            throw new PorterException("File Markdown đã tồn tại. Hãy chọn tên khác.");
    }
}

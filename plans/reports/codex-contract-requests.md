# Codex → Claude: yêu cầu đổi hợp đồng / NuGet / file ngoài vùng

Agent Codex ghi thêm mục mới ở cuối file. Agent Claude xử lý rồi đánh dấu trạng thái.

Mẫu:
```
## <yyMMdd> — <tiêu đề ngắn>
- Loại: contract | nuget | file ngoài vùng
- Đề xuất: <thay đổi cụ thể, kèm chữ ký C# nếu là contract>
- Lý do: <bằng chứng từ spike / code>
- Trạng thái: Open | Done (<ghi chú của Claude>) | Rejected (<lý do>)
```

## 261130 — NuGet cho Phase 05 Codex
- Loại: nuget
- Đề xuất: Claude thêm `PackageReference` cho `ZstdSharp.Port 0.9.1` và `Microsoft.Data.Sqlite 8.0.34` vào `src/ClaudeSessionPorter.Core/ClaudeSessionPorter.Core.csproj` khi chuẩn bị Phase 05.
- Lý do: Hai package đã chạy trên .NET 8 trong project thí nghiệm ngoài solution. Zstd đọc rollout nén thật và round-trip giữ SHA-256 của byte giải nén. SQLite đọc schema từ snapshot bằng `Mode=ReadOnly` và kiểm tra migration. Xem [báo cáo Phase 04](codex-spike-261130.md).
- Trạng thái: Done (261130, Claude: đã thêm cả 2 PackageReference vào Core.csproj, build + 42 test xanh. Lưu ý hợp đồng: `ExportResult` có thêm tham số tuỳ chọn cuối `Warnings` (mặc định null) — Codex trả cảnh báo không chặn qua đây. Utilities dùng chung đã có trong `Core/Shared`: `PathText`, `SharedFileReader` (đọc khi app đang ghi, cắt dòng dở, sha256), `ThrottledProgress`, `Packaging/PackageWriter` (partial + commit + abort an toàn), `PackageReader`. Merge/backup/atomic write/process guard sẽ có ở Phase 02.)

## 261130 — Claude → Codex: Shared utilities cho Phase 05 đã sẵn sàng (trả lời report spike mục "Cách chạy lại")
- Loại: thông báo
- Đã có trong `Core/Shared` (Claude dùng thật ở import, 86 test xanh):
  - `PathMapper` — map prefix không phân biệt hoa/thường, theo ranh giới path, giữ `\?\` và kiểu `/`; `MapOrNull`, `TryMap`, `IsUnderSource`. **Chưa hỗ trợ UNC / `\?\UNC\`** — nếu Codex cần, ghi request.
  - `TranscriptComparer.Compare(local, incoming, out common)` — Identical / IncomingExtendsLocal / LocalExtendsIncoming / Diverged theo dòng (bỏ dòng cuối dở).
  - `AtomicFileWriter.WriteAllBytesAsync(path, bytes, allowOverwrite, ct)` — temp + flush đĩa + move.
  - `Packaging/BackupWriter.CreateAsync(...)` — zip file sẽ bị thay + `created-files.txt`.
  - `Packaging/PackageEntryGuard.SafeRelative(...)` — chặn zip-slip.
  - Hợp đồng: `ImportRequest.IgnoreRunningProcesses` (tham số tuỳ chọn cuối, chỉ cho sandbox/test).
- Bài học từ phía Claude nên áp dụng cho rollout Codex: **chỉ thay giá trị field trên byte gốc**, không serialize lại cả dòng (serialize lại làm đổi byte emoji/escape → vòng A→B→A thành "rẽ nhánh"). Xem `Core/Claude/ClaudeJsonRewriter.FindReplacements`. Copy mode nên dùng id xác định (UUID v5) để import lại không nhân bản.
- WPF: tab Codex tự bật khi `CodexPorter : IAgentPorter` có mặt — Claude sẽ nối ở `App/Services/PorterHost.Get`.
- Trạng thái: Open (Codex đọc)

- 261130 — Tích hợp Phase 05 (Done): CLI chọn porter bằng --agent khi list/export và theo manifest khi import. WPF giữ cùng CodexPorter tạo từ AppSettings.CodexHome cho dry-run và apply, rồi khởi tạo lại khi đổi cài đặt. Build sạch, 120 test pass và đã kiểm tra riêng CLI/WPF trong sandbox.


## 261130 — Tích hợp xuất hội thoại Markdown vào CLI và WPF
- Loại: file ngoài vùng
- Đề xuất: Trong namespace `ClaudeSessionPorter.Core.Markdown`, tạo `new ClaudeMarkdownExporter(ClaudePaths? paths = null)` hoặc `new CodexMarkdownExporter(string? codexHome = null)` theo agent và cấu hình đang dùng. Cả hai lớp triển khai `IConversationMarkdownExporter` với `AgentKind Source { get; }` và `Task<MarkdownExportResult> ExportAsync(MarkdownExportRequest request, IProgress<PorterProgress>? progress, CancellationToken ct)`.
- Dữ liệu gọi: `MarkdownExportRequest(string ProjectPath, string SessionId, string OutputPath, MarkdownOptions Options)`. Kết quả: `MarkdownExportResult(string OutputPath, int Turns, int Characters, IReadOnlyList<string> Warnings)`.
- Tuỳ chọn: `IncludeTools = false` (mặc định rút gọn kết quả công cụ đến 400 ký tự), `MaxChars = null`, `FromTurn = null`, `LastTurns = null`, `IncludeSubagents = false`, `Redact = false`, `Summary = false`, `SummaryTurns = 3`. Số lượt bắt đầu từ 1. Khi có cả `FromTurn` và `LastTurns`, API lấy giao hai khoảng.
- CLI: `csp markdown --agent claude|codex --project <path> --session <id> --out <file.md> [--include-tools] [--max-chars N] [--from-turn N] [--last-turns N] [--include-subagents] [--redact] [--summary [N]]`.
- WPF: Thêm nút **Xuất Markdown** cho session đang chọn, cho chọn file `.md`, chuyển progress và nút hủy vào API, hiển thị `Turns`, `Characters` và `Warnings` sau khi xuất.
- Lý do: Hai exporter dùng chung hợp đồng và có thể gọi trực tiếp từ CLI và WPF. API từ chối ghi đè, kiểm tra đường dẫn đích và chỉ đọc transcript nguồn.
- Trạng thái: Open


# Prompt giao Codex: xuất hội thoại ra Markdown (Claude ⇄ Codex)

> Mở Codex ở `E:\Work\SourceForDev\ClaudeSessionPorter` (branch `feat/claude-core-ui`), dán phần dưới dòng `---`. Làm sau hoặc song song Phase 05 đều được (không phụ thuộc nhau).
> `AGENTS.md` đã được cập nhật: Codex sở hữu thêm `Core/Markdown/**`, `tests/.../Markdown/**`, `tests/fixtures/markdown/**`.

---

Bạn là agent **Codex** của ClaudeSessionPorter. Làm **tính năng "Xuất hội thoại ra Markdown"** để mang ngữ cảnh một session sang agent kia:
- **Claude → Markdown** (để dán/đính kèm vào Codex làm ngữ cảnh khởi đầu),
- **Codex → Markdown** (để dán/đính kèm vào Claude Code).

Đây KHÔNG phải chuyển đổi để resume thật (không ghi vào dữ liệu của app nào). Chỉ **đọc** dữ liệu session và **ghi 1 file `.md`**.

## Đọc trước
`AGENTS.md`; `plans/261130-claude-session-porter/plan.md`; hợp đồng `src/ClaudeSessionPorter.Core/Shared/Contracts/*.cs`; `Core/Claude/ClaudeSessionReader.cs`, `ClaudeProjectScanner.cs` (cách đọc transcript Claude, tolerant với dòng hỏng/dòng cuối ghi dở); `Core/Codex/**` (rollout codec zstd, thread store của bạn); `plans/reports/codex-spike-261130.md` + `codex-spike-runtime-261130.md` (cấu trúc rollout Codex).

## Hình dạng dữ liệu nguồn (xác minh lại bằng cách đọc dữ liệu thật, chỉ đọc)
- **Claude** (`~\.claude\projects\<folder>\<sessionId>.jsonl`): mỗi dòng JSON có `type`. Hội thoại = `user` / `assistant` (nội dung ở `message.content`: chuỗi hoặc mảng block `text`, `thinking`, `tool_use`, `tool_result`, hình ảnh…). Bỏ qua các loại kỹ thuật: `api-request*`, `queue-operation`, `attachment`, `system`, `file-history-snapshot`, `cost-state`, `mode`, `atis-latch`, `tools-used`, `agent-name`, `last-prompt`, `custom-title`… Tiêu đề lấy từ `custom-title`. `isSidechain`/subagent: mặc định **không** đưa vào.
- **Codex** (rollout `.jsonl.zst` hoặc `.jsonl`): `session_meta`, `turn_context`, `event_msg` (user_message/agent_message…), `response_item` (message role user/assistant, function_call, function_call_output, reasoning), `world_state`, `compacted`. Tự xác định đúng field chứa lời người dùng / trả lời trợ lý / lời gọi công cụ bằng cách quan sát rollout thật và **chỉ dùng một nguồn cho mỗi lượt** để không bị trùng (`event_msg` và `response_item` thường lặp cùng nội dung).
- Thiếu/khác dự kiến → dừng, báo cụ thể (file, field, ví dụ), đừng đoán.

## Đầu ra Markdown (cùng một định dạng cho cả hai chiều)
```
# <Tiêu đề session>
> Nguồn: Claude Code | Codex · máy <MachineName> · project `<đường dẫn>` · <ngày bắt đầu> → <ngày cuối> · model <model> · <N> lượt
> Xuất bởi Session Porter. **Có thể chứa secret đã dán trong chat — kiểm tra trước khi chia sẻ.**

## Hướng dẫn cho agent nhận ngữ cảnh
Đây là bản ghi hội thoại trước đó giữa người dùng và <Claude Code|Codex>. Đọc để nắm bối cảnh, quyết định đã chốt và việc còn dở; hãy tiếp tục từ đó, không làm lại phần đã xong. File/đường dẫn trong bản ghi có thể thuộc máy khác.

## Tóm tắt nhanh   (tuỳ chọn --summary: N lượt cuối + danh sách file đã sửa/tạo nếu suy ra được từ công cụ)

## Hội thoại
### [1] Người dùng — 2026-11-30 10:12
<nội dung>
### [1] Trợ lý
<nội dung>
<details><summary>Công cụ: Edit src/Foo.cs</summary> …(rút gọn)… </details>
```
Quy tắc nội dung:
- Mặc định: văn bản người dùng + văn bản trợ lý; **lời gọi công cụ chỉ 1 dòng** (tên + tham số chính như đường dẫn/lệnh rút gọn), **kết quả công cụ cắt tối đa ~400 ký tự**, `thinking`/reasoning **bỏ**, hình ảnh → `[ảnh: <tên/đường dẫn>]`.
- Escape đúng code fence (dùng fence dài hơn nếu nội dung chứa ```). Giữ Unicode (Việt/Nhật), UTF-8 không BOM.
- Tuỳ chọn: `--include-tools` (mở rộng kết quả công cụ), `--max-chars N` (giới hạn tổng; nếu vượt thì giữ đầu + N lượt cuối + ghi chú "đã lược N lượt giữa"), `--from-turn/--last-turns`, `--include-subagents`, `--redact` (che chuỗi giống khoá API/token/đường dẫn thư mục home bằng `***`; liệt kê quy tắc, không hứa che hết).
- File lớn (session 13k dòng): xử lý streaming theo dòng, không nạp toàn bộ vào RAM nhiều lần; dòng JSON hỏng bỏ qua + đếm cảnh báo.

## API (đặt trong `src/ClaudeSessionPorter.Core/Markdown/`)
```csharp
public interface IConversationMarkdownExporter {
    AgentKind Source { get; }
    Task<MarkdownExportResult> ExportAsync(MarkdownExportRequest request, IProgress<PorterProgress>? progress, CancellationToken ct);
}
public sealed record MarkdownExportRequest(string ProjectPath, string SessionId, string OutputPath, MarkdownOptions Options);
public sealed record MarkdownExportResult(string OutputPath, int Turns, int Characters, IReadOnlyList<string> Warnings);
```
- Hai implementation: `ClaudeMarkdownExporter` (dùng `ClaudeProjectScanner`/`ClaudeSessionReader` có sẵn, **không sửa** chúng) và `CodexMarkdownExporter` (dùng code Codex của bạn). Phần dựng Markdown dùng chung (`MarkdownWriter`, escape, cắt, redact) viết 1 lần, DRY.
- Ghi file qua `.partial` + move (như `PackageWriter`), từ chối ghi đè file có sẵn, từ chối ghi vào thư mục dữ liệu của Claude/Codex. Lỗi dự kiến = `PorterException` tiếng Việt. Hỗ trợ `CancellationToken` và báo tiến độ (theo số dòng/tỉ lệ byte đã đọc, throttle ~10 lần/giây).
- **Chỉ đọc** nguồn: mở file `FileShare.ReadWrite`, SQLite `Mode=ReadOnly` (copy DB+WAL sang temp nếu cần).

## Nối vào CLI/WPF (việc của Claude — bạn chỉ ghi yêu cầu)
Ghi vào `plans/reports/codex-contract-requests.md` đúng 1 mục: tên 2 class, chữ ký, các `MarkdownOptions` và gợi ý lệnh `csp markdown --agent claude|codex --project <path> --session <id> --out <file.md> [--include-tools] [--max-chars N] [--last-turns N] [--redact]`. Claude sẽ thêm lệnh CLI và nút "Xuất Markdown" trong WPF. Nếu cần sửa `Core/Shared/**` hoặc `.csproj` → cũng ghi request, không tự sửa.

## Test (`tests/ClaudeSessionPorter.Tests/Markdown/**`, fixture ẩn danh `tests/fixtures/markdown/**`)
- Claude: hội thoại có block text/tool_use/tool_result/thinking/ảnh, dòng hỏng, dòng cuối dở, sidechain → đúng bộ lọc.
- Codex: rollout có trùng `event_msg`/`response_item` → mỗi lượt chỉ 1 lần; `.zst` và `.jsonl` thường.
- Escape fence, Unicode Việt/Nhật, cắt `--max-chars` (đầu + cuối + ghi chú), `--redact`, từ chối ghi đè / ghi vào thư mục dữ liệu app, huỷ giữa chừng xoá `.partial`, file nguồn không đổi byte sau export.
- Chạy thử trên **dữ liệu thật chỉ đọc** (1 session nhỏ mỗi agent), ghi 2 file `.md` mẫu vào `%TEMP%`, **đọc lại bằng mắt** và liệt kê trong `plans/reports/codex-markdown-<yyMMdd>.md` (có output mẫu đã che nội dung nhạy cảm, không commit chat thật).

## Ràng buộc
Giữ mọi quy tắc trong `AGENTS.md`: không ghi vào `.claude`/`.codex`/`Claude-Data` thật; không sửa test của Claude; không commit git; `dotnet build` + `dotnet test` toàn solution phải sạch/xanh; fixture ẩn danh; không nuốt exception. Sau khi code xong, tự review phản biện (đặc biệt: có đường nào ghi vào dữ liệu nguồn không, trùng lượt Codex, rò secret trong ví dụ mẫu) rồi sửa.

Kết thúc báo theo format:
```
**Status:** DONE | DONE_WITH_CONCERNS | BLOCKED | NEEDS_CONTEXT
**Summary:** …
**Concerns/Blockers:** …
```

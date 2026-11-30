# Prompt giao cho agent Codex (Phase 4–5)

> Mở Codex ở folder `E:\Work\SourceForDev\ClaudeSessionPorter`, dán phần dưới. Codex tự đọc `AGENTS.md` ở gốc repo.

---

Bạn phụ trách **phần Codex** của tool C# ClaudeSessionPorter: chuyển project + thread Codex giữa các máy (không làm đổi tài khoản). Agent Claude làm song song phần Claude, Shared, CLI và WPF trên cùng repo.

**Đọc trước:** `AGENTS.md`, `plans/261130-claude-session-porter/plan.md` (mục "Phân vai"), `phase-04-codex-storage-spike.md`, `phase-05-codex-export-import.md`, và hợp đồng chung `src/ClaudeSessionPorter.Core/Shared/Contracts/*.cs`.

**Vùng được sửa (duy nhất):**
- `src/ClaudeSessionPorter.Core/Codex/**`
- `tests/ClaudeSessionPorter.Tests/Codex/**`, `tests/fixtures/codex/**`
- `plans/reports/codex-*.md`; checkbox/Status trong `phase-04-*.md`, `phase-05-*.md`

Cần đổi hợp đồng chung, thêm NuGet (`ZstdSharp.Port`, `Microsoft.Data.Sqlite`) hay sửa file ngoài vùng → ghi vào `plans/reports/codex-contract-requests.md` (lý do + đề xuất cụ thể), **không tự sửa**.

**Bước 1 — Phase 04 (spike), làm ngay:**
- Không bao giờ ghi vào `C:\Users\giang\.codex` thật. Chỉ đọc (SQLite `Mode=ReadOnly`, file mở `FileShare.ReadWrite`) để khảo sát/tạo sandbox `%TEMP%\codex-sandbox`.
- Kiểm tra `CODEX_HOME` có được `codex.exe` đi kèm app (`C:\Program Files\WindowsApps\OpenAI.Codex_*\app\resources\codex.exe`) và app Desktop đọc không. Không được → dừng, báo, chờ Giang quyết.
- Code thí nghiệm để trong `src/ClaudeSessionPorter.Core/Codex/Spike/` hoặc tests; giải nén rollout bằng thư viện zstd (nếu chưa có trong csproj thì ghi request, tạm dùng tool ngoài repo để khảo sát).
- Trả lời đủ 7 câu hỏi spike, ghi `plans/reports/codex-spike-<yyMMdd>.md` kèm bằng chứng (lệnh đã chạy, kết quả).
- Kết thúc bước 1 với Status `NEEDS_CONTEXT` + đề xuất "tập ghi tối thiểu" để Giang duyệt.

**Bước 2 — Phase 05 (chỉ khi Giang đã duyệt report và Shared utilities của Claude đã có):**
- Implement `CodexPorter : IAgentPorter` trong `Core/Codex/`. Dùng lại `Core/Shared` (PathMapper, merge prefix, backup, atomic write, process guard, package zip) thay vì viết lại.
- Ràng buộc: merge chỉ thêm/nối tiếp (bảng quy tắc phase-02), dry-run mặc định, backup trước khi ghi, ghi atomic, process guard (`codex*`), version guard theo `_sqlx_migrations` + `cli_version`, báo tiến độ qua `IProgress<PorterProgress>` + `CancellationToken`.
- Fixture đưa vào repo phải ẩn danh.

**Xong khi:** `dotnet build` toàn solution sạch, `dotnet test` xanh (kể cả test của Claude — không sửa/xoá test của Claude), report cập nhật. Không commit git trừ khi Giang yêu cầu.

Kết thúc báo theo format:
```
**Status:** DONE | DONE_WITH_CONCERNS | BLOCKED | NEEDS_CONTEXT
**Summary:** …
**Concerns/Blockers:** …
```

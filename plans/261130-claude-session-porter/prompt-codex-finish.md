# Prompt giao Codex làm nốt toàn bộ phần còn lại

> Mở Codex ở `E:\Work\SourceForDev\ClaudeSessionPorter` (branch `feat/claude-core-ui`), dán phần dưới. Codex tự đọc `AGENTS.md`.
> Trước khi chạy: **đóng Claude Desktop/CLI** nếu muốn test import thật; Codex Desktop chỉ cần đóng khi test trên dữ liệu thật (sandbox thì không).

---

Bạn là agent **Codex** của dự án ClaudeSessionPorter. Hãy làm nốt **toàn bộ phần Codex còn lại**: Phase 05 (export/import Codex) và nối nó vào CLI + WPF. Claude đã xong Phase 0–3 (phần Claude) và Phase 6 (WPF phần Claude).

## Đọc trước (bắt buộc)
1. `AGENTS.md` (vùng file được sửa, quy tắc an toàn, lệnh verify).
2. `plans/261130-claude-session-porter/plan.md`, `phase-05-codex-export-import.md`, `phase-04-codex-storage-spike.md` (mục "Kết quả runtime").
3. **Bằng chứng spike:** `plans/reports/codex-spike-261130.md` và `plans/reports/codex-spike-runtime-261130.md`. Tập ghi tối thiểu đã được chứng minh ở đó — không tự đoán thêm.
4. Hợp đồng chung `src/ClaudeSessionPorter.Core/Shared/Contracts/*.cs` và mẫu hoàn chỉnh `Core/Claude/ClaudePorter.cs`, `ClaudeImportPlanner.cs`, `ClaudeImporter.cs`, `ClaudeJsonRewriter.cs` (cách làm đã qua 2 vòng review: đọc nguyên mẫu này trước khi viết).
5. `plans/reports/review-251130-phase01-export.md`, `review-251130-phase02-import.md` — các lỗi đã gặp ở phía Claude, **đừng lặp lại**.
6. `plans/reports/codex-contract-requests.md` (Shared utilities có sẵn).

## Việc phải làm
**A. `CodexPorter : IAgentPorter`** trong `src/ClaudeSessionPorter.Core/Codex/` (tách file theo trách nhiệm: paths, rollout codec, thread store, scanner, exporter, planner, importer):
- **Scan/List:** project = nhóm thread theo `cwd` (bỏ `\\?\`, không phân biệt hoa/thường); thread con (subagent) gom vào thread cha qua `thread_spawn_edges`, hiển thị ở `ChildCount`.
- **Export:** thread có `cwd` bằng/nằm dưới project **cộng mọi thread con (đệ quy), kể cả khi cwd khác**. Package theo phase-05 (`manifest.agent = codex`; rollout nguyên bản byte-identical + metadata dòng `threads`). Không export history DB, catalog, global-state, auth, config, logs, memories.
- **Import (theo bằng chứng runtime):**
  - Rewrite rollout **chỉ thay giá trị field trên byte gốc** (như `ClaudeJsonRewriter`, KHÔNG serialize lại cả dòng). Field phải map: `session_meta.cwd` + `runtime_workspace_roots`, `turn_context.cwd` + `workspace_roots`, **`event_msg.thread_settings.cwd` + `runtime_workspace_roots`**, `world_state…environments.local.cwd` (và các field khác spike liệt kê nếu thấy cần; giữ nguyên nội dung lịch sử, không mở rộng quyền/`approved_command_prefixes`).
  - Chỉ rollout là bắt buộc; Codex tự tạo dòng `threads`. Chèn dòng `threads` (đổi `cwd`, `rollout_path`, `project_id = NULL`) **chỉ** để giữ title/metadata, trong 1 transaction, `INSERT` không `REPLACE`, kiểm `_sqlx_migrations` (state 64, history 9; version lạ → từ chối ghi, cho `--allow-unknown-version`).
  - Quy tắc merge giống phase-02 (ADDED / UNCHANGED / EXTENDED / KEPT_LOCAL_NEWER / CONFLICT; không xoá thread cục bộ). So sánh trên nội dung **đã giải nén + đã rewrite**.
  - EXTENDED hoặc thay rollout đã dựng projection: **xoá rows của đúng thread** trong `thread_turns`, `thread_items`, `thread_history_projection_state`, `thread_realtime_items` (cache, ghi rõ trong report của lệnh) — rồi để Codex dựng lại. Backup trước.
  - Thread subagent import cùng thread cha (không import lẻ). `--conflict copy`: id xác định UUIDv5, đổi id trong rollout + tên file + dòng DB + `thread_spawn_edges`.
  - Lưu ý runtime: resume làm Codex nối event và đổi `.zst`→`.jsonl`, nên không dùng sha256 sau khi mở để kết luận "đã đổi"; offset lệch khi nối tiếp lên bản Codex đã sửa → nếu rollout đích đã bị Codex nối thêm event sau khi export, coi là Diverged, không EXTENDED mù.
  - Process guard: tên `codex*` + `codex-windows-sandbox-service`/`ChatGPT.exe` nếu giữ file; kiểm 2 lần (trước re-plan và ngay trước ghi); backup (zip các DB/rollout bị thay, dùng SQLite Backup API khi cần), ghi atomic, `IgnoreRunningProcesses` chỉ cho sandbox.
  - Tiến độ `IProgress<PorterProgress>` + `CancellationToken` đúng hợp đồng (huỷ được tới hết bước backup).
- Dùng lại `Core/Shared` (PathMapper, TranscriptComparer, AtomicFileWriter, BackupWriter, PackageEntryGuard, PackageWriter/Reader, ThrottledProgress). Thiếu gì (ví dụ UNC trong `PathMapper`, tiện ích dùng chung mới) → ghi `plans/reports/codex-contract-requests.md`, Claude sẽ làm.

**B. Test** (`tests/ClaudeSessionPorter.Tests/Codex/**`, fixture ẩn danh trong `tests/fixtures/codex/**`): đủ các kịch bản A–J của phase-03 phiên bản Codex, thêm: thread con đi cùng cha, rewrite giữ nguyên byte emoji/escape, vòng A→B→A = Unchanged, xoá projection đúng thread khi EXTENDED, version guard, zip-slip. Test ghi chỉ chạy trên sandbox dưới `%TEMP%`. Không sửa/xoá test của Claude.

**C. Xác minh runtime bằng app-server (sandbox `CODEX_HOME`, không mở Desktop):** có công cụ mẫu ở `%TEMP%`/scratchpad của phiên Claude (`codexlab`: `prepare`, `rpc`, `sql`); tự viết lại trong `tests/` hoặc script nếu cần. Với package export từ dữ liệu thật → import vào sandbox → `thread/list`, `thread/read`, `thread/resume` đều thấy đúng thread, `cwd` đã map. Ghi `plans/reports/codex-import-runtime-<yyMMdd>.md` (lệnh + kết quả).

**D. Nối vào app:** trong `src/ClaudeSessionPorter.App/Services/PorterHost.cs`, hàm `Get(AgentKind.Codex)` đang trả `null` — đây là file của Claude, nên **ghi đề xuất đúng 1 dòng vào `codex-contract-requests.md`** (`CodexPorter` constructor + cách khởi tạo từ `AppSettings.CodexHome`); Claude sẽ nối. CLI cũng vậy (`Program.cs` hiện chỉ tạo `ClaudePorter`).

## Ràng buộc
- Chỉ sửa trong vùng của Codex (xem `AGENTS.md`). Cần đổi contract / NuGet / file ngoài vùng → ghi request, không tự sửa.
- **Không bao giờ ghi vào** `C:\Users\giang\.codex`, `.claude`, `Claude-Data` thật. Đọc thì được (`FileShare.ReadWrite`, SQLite `Mode=ReadOnly`; muốn query thì copy DB+WAL sang temp). Mọi ghi chạy trong sandbox `%TEMP%`.
- Merge chỉ thêm/nối tiếp; dry-run mặc định; backup trước khi ghi; ghi atomic; expected failure = `PorterException` thông báo tiếng Việt; không nuốt exception; fixture ẩn danh; không commit git (Giang quyết).
- Sau mỗi phần: `dotnet build ClaudeSessionPorter.sln` sạch và `dotnet test ClaudeSessionPorter.sln` xanh (hiện 86 test của Claude phải vẫn xanh).
- Sau khi code xong, tự review bằng một lượt đọc phản biện (đặc biệt: đường nào có thể ghi đè/mất thread cục bộ, rewrite có đổi byte ngoài field không, projection xoá đúng thread không) rồi sửa.

## Việc còn lại sau bạn (không làm, chỉ liệt kê trong report)
Giang tự test GUI: sidebar/nhóm project Codex Desktop, `local_thread_catalog`, tên thread từ `session_index.jsonl`, resume + gửi turn thật sau import.

Kết thúc báo theo format:
```
**Status:** DONE | DONE_WITH_CONCERNS | BLOCKED | NEEDS_CONTEXT
**Summary:** …
**Concerns/Blockers:** …
```

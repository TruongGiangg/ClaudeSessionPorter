# Phase 04 — Codex: spike xác minh cách lưu trữ

## Overview
- Priority: cao (là điều kiện để làm Phase 05)
- Status: Đã chốt tập ghi cho app-server trên sandbox. GUI Desktop chờ Giang kiểm tra.
- Codex lưu dữ liệu phức tạp hơn Claude nhiều: có file rollout nén, 3 database SQLite và một file state 1.4 MB của app Desktop. Phase này chỉ **thí nghiệm trên sandbox**, để chốt tool phải ghi vào đâu là tối thiểu mà Codex vẫn hiện và resume được thread. Chưa viết code import.
- Phạm vi: **chuyển giữa các máy**. Việc đổi tài khoản Codex tự xử lý được (Giang đã xác nhận), nên không làm.

## Key Insights (đã khảo sát trên máy Giang, 2026-11-30)
Phiên bản đã thấy: app Codex Desktop (MS Store) `OpenAI.Codex_26.1120.6357.0`, `codex.exe` đi kèm app, `cli_version` trong DB là `0.167.0-alpha.4.1`. **Không** có `codex` trên PATH.

### File nguồn (source of truth): rollout
- `~/.codex/sessions/YYYY/MM/DD/rollout-<ISO-time>-<threadId>.jsonl.zst`, gồm 198 file, **tất cả đều nén zstd**.
- Trong DB, `threads.rollout_path` ghi đuôi `.jsonl` và có tiền tố `\\?\`, ví dụ `\\?\C:\Users\giang\.codex\sessions\2026\11\14\rollout-…jsonl`. Trên đĩa không có file `.jsonl` thường, chỉ có `.jsonl.zst`. ⇒ Codex tự tìm bản `.zst`.
- ⚠ Chưa xác minh (vì chưa giải nén được, máy không có thư viện zstd): theo kiến thức chung, dòng đầu là `{"type":"session_meta","payload":{"id","cwd","originator","cli_version","git":{…}}}`, các dòng `turn_context` sau đó cũng có `cwd`. **Spike phải xác nhận việc này.**

### Index / cache (dữ liệu dẫn xuất từ rollout)
| File | Bảng / khoá | Có đường dẫn? | Ghi chú |
|---|---|---|---|
| `state_5.sqlite` | `threads` (198 dòng) | `rollout_path`, `cwd` (có `\\?\`) | Chứa title, name, model, git, `creator_account_id`… `project_id` **NULL ở cả 198 dòng** |
| | `projects` + `project_roots` (11) | `project_roots.path` (không có `\\?\`) | Project trong Codex app |
| | `thread_spawn_edges` (142) | — | Quan hệ cha→con của subagent |
| | `thread_dynamic_tools`, `thread_attachments`, `thread_read_receipts` | ? | Theo thread |
| | `backfill_state` = `complete`, `rollout_migration_state` = `legacy_to_paginated_v1` | — | Codex có cơ chế backfill/migrate từ rollout |
| `thread_history_1.sqlite` (260 MB) | `thread_turns`, `thread_items` (44k), `thread_history_projection_state` | — | Bản chiếu nội dung, có **byte offset vào rollout**, nên sẽ lệch nếu rollout thay đổi |
| `sqlite/codex.db` | `local_thread_catalog` (164) | `cwd` (không `\\?\`) | Catalog của app; hosts: `local` và `chatgpt:<account>:<user>` |
| `session_index.jsonl` | `{id, thread_name, updated_at}` | — | Danh sách tên thread |
| `.codex-global-state.json` (1.4 MB, có `.bak`, ghi liên tục) | `local-projects{rootPaths}`, `thread-project-assignments`, `project-order`, `electron-owner-value:*-workspace-roots:<hash>` | có | State của app Electron. Key có hậu tố hash `102eb316…`, chưa rõ là hash của gì |
| `.codex-global-state.sqlite` | `settings(scope,key,value)` (266) | ? | |

Codex gắn thread vào project theo `cwd`, không dùng `project_id`. Do đó một "project" khi export = tập thread có `cwd` bằng (hoặc nằm dưới) đường dẫn project.

## Câu hỏi spike phải trả lời (ghi kết quả vào `plans/reports/codex-spike-<yyMMdd>.md`)
1. Giải nén rollout bằng `ZstdSharp.Port` trong .NET 8: xác nhận cấu trúc dòng, liệt kê **mọi field chứa đường dẫn tuyệt đối** (`session_meta.payload.cwd`, `turn_context.cwd`, các field khác nếu có).
2. **Thí nghiệm A — chỉ chép rollout:** chép 1 rollout (đã đổi `cwd`) vào `sessions/…` trong sandbox, không động vào DB. Mở Codex thì thread có hiện ra không? Backfill có tự index lại không? (Có thể phải xoá `backfill_state` trong **sandbox** để ép chạy lại.)
3. **Thí nghiệm B — rollout + dòng `threads`:** thêm dòng `threads` (đã đổi `rollout_path` và `cwd`). Thread có hiện ra, mở được nội dung, resume chat được không? `thread_history_1` và `local_thread_catalog` có tự dựng lại không?
4. **Thí nghiệm C — thread đã có, rollout dài thêm:** nếu thay rollout bằng bản dài hơn thì app có hiện các turn mới không, hay phải xoá `thread_history_projection_state` / `thread_items` của thread đó?
5. Thread có tự vào đúng project trên sidebar theo `cwd` không, hay phải thêm `projects`/`project_roots` hoặc `local-projects` trong global-state?
6. File rollout ghi lại có cần nén `.zst` không, hay `.jsonl` thường cũng được đọc?
7. `\\?\`: so sánh path phải bỏ tiền tố này, và giữ nguyên dạng gốc của từng field khi ghi lại.

## Cách làm sandbox (bắt buộc)
- **Không** chạy thí nghiệm trên `C:\Users\giang\.codex` thật. App Codex Desktop là bản MS Store, có thể không đọc biến `CODEX_HOME`. Spike phải kiểm tra điều này trước:
  - Nếu app/`codex.exe` đi kèm đọc được `CODEX_HOME` thì dùng `%TEMP%\codex-sandbox`, chạy `codex.exe` đi kèm app (`C:\Program Files\WindowsApps\OpenAI.Codex_…\app\resources\codex.exe`), ví dụ `codex resume`.
  - Nếu không đọc được thì **dừng, báo Giang**. Phương án dự phòng do Giang quyết: Giang tự tạo backup đầy đủ `~/.codex` (lúc đóng app), rồi mới thí nghiệm trên dữ liệu thật.
- Đóng mọi process `codex*` trước khi ghi (app Desktop, extension VS Code, app-server).
- Mở SQLite bằng `Microsoft.Data.Sqlite`; khi chỉ đọc thì dùng `Mode=ReadOnly`.

## Todo
- [x] Rollout codec (ZstdSharp.Port), liệt kê field có path
- [x] Xác định CODEX_HOME có dùng được không
- [x] Thí nghiệm A, B, C
- [ ] Trả lời câu 5–7
- [x] Report: chốt "tập ghi tối thiểu" cho import

## Success Criteria
- Report nêu rõ: với mỗi file/bảng thì tool **phải ghi**, **không cần ghi** (Codex tự dựng lại) hay **phải xoá cache của riêng thread đó**. Mỗi kết luận kèm bằng chứng từ thí nghiệm.

## Risk
- Codex cập nhật rất nhanh (bản alpha, đã có 64 migration). Tool phải đọc `_sqlx_migrations` lớn nhất của từng DB và so với danh sách đã test. Version lạ thì từ chối ghi, chỉ cho export.
- `thread_history_1.sqlite` nặng 260 MB: không đưa vào package mà để Codex tự dựng lại (nếu spike xác nhận được).

## Kết quả runtime (2026-11-30) — xem `plans/reports/codex-spike-runtime-261130.md`
- Status: Done phần CLI app-server (sandbox `CODEX_HOME`). **Chưa test GUI Desktop** (sidebar/nhóm project, `local_thread_catalog`, tên từ `session_index.jsonl`).
- Tập ghi tối thiểu (đã chứng minh): chỉ **rollout** với đủ field cwd được map: `session_meta`, `turn_context`, **`event_msg.thread_settings.cwd` + `runtime_workspace_roots`**, `world_state…environments.local.cwd`. Codex tự tạo dòng `threads`; `thread/resume` dựng `thread_history_1`.
- Thay rollout đã dựng projection ⇒ phải xoá rows của đúng thread trong `thread_turns`, `thread_items`, `thread_history_projection_state`, `thread_realtime_items`, rồi resume.
- Thread subagent không import độc lập được (không vào list, resume lỗi) ⇒ import cả cặp cha–con.
- Resume làm Codex nối event vào rollout và đổi `.zst` → `.jsonl` ⇒ không giữ nguyên byte, không so sha256 sau khi mở.

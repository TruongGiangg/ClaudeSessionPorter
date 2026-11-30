# Phase 04 — Thí nghiệm runtime A, B, C (CLI app-server, sandbox)

Ngày 2026-11-30. Chạy bằng `codex.exe app-server` (codex-cli 0.171.0-alpha.13.2) với `CODEX_HOME` dưới `%TEMP%\codex-lab\<ca>`. Không chạm `C:\Users\giang\.codex` (chỉ đọc/copy sang temp). Không khởi động Desktop. Không có auth nên không gửi turn nào, không gọi model.

Mức xác minh: runtime thực trên app-server CLI. **Sidebar/nhóm project của Desktop: CHƯA test** (cần GUI).

## Sửa lỗi lab trước khi chạy

- Lỗi "không đổi cwd": (1) lệnh đầu chạy từ Git Bash làm hỏng đối số đường dẫn `\`; (2) quan trọng hơn, lab chỉ đổi `session_meta` và `turn_context`. DB lấy `cwd` từ `event_msg.payload.thread_settings.cwd` (bản ghi cuối) nên vẫn ra `E:\Prima\...`. Sau khi đổi thêm `thread_settings.cwd`, `thread_settings.runtime_workspace_roots[]` và `world_state.state.environments.environments.local.cwd`, `cwd` ở DB, list, read đều đúng. Dùng `scan` thấy chỉ còn path cũ trong text lịch sử (`aggregated_output`, `stdout`, `content[].text`, `environments.filesystem`).
- Lab crash trên home rỗng: do pipe đóng; đã bắt `IOException`. Lần chạy lại A2 không crash.
- Ca thử nghiệm A1/A2 cũ dùng thread **subagent** (`source.subagent.thread_spawn`), làm lệch kết luận (xem Q1). Các ca mới dùng thread thường `01a139da-15af-7952-82f2-53b213a83bda` (2 turn, `source=vscode`, `thread_source=user`), map `E:\Prima\SourceCode\14_hokichi_ai` sang `%TEMP%\codex-lab\proj`.

## Trả lời câu hỏi

**Q1. Vì sao `thread/list` = 0 dù có dòng `threads`?**
Nguyên nhân là thread subagent (A1/A2 cũ), không phải cwd hay backfill. Ca `S1` (rollout subagent, home mới): list mặc định 0, list với `sourceKinds` `subAgent/subAgentThreadSpawn/subAgentOther` vẫn 0, `useStateDbOnly` 0; `thread/read` thấy thread nhưng `turns=0`; `thread/resume` lỗi: `cannot resume an unloaded multi-agent v2 sub-agent through its parent; resume the parent first, or use thread/read`. Thread thường `T1`: list thấy ngay (1 thread), cả khi file được thêm sau lúc home đã khởi tạo (`T3`, backfill đã chạy) và khi cwd không tồn tại (`T4`, `Z:\NoSuchDrive\Proj`). Lọc `cwd` đúng (so khớp chính xác) cũng trả thread. Hệ quả: Porter nên bỏ qua hoặc xử lý riêng thread subagent (cần import cha trước và các bảng `thread_spawn_edges`); chưa thử cặp cha–con.

**Q2. Vì sao `turns=0` khi read?**
`thread/read includeTurns=true` không dựng projection lịch sử; `thread/turns/list` cũng trả 0 trước khi resume. `thread/resume` (không cần model) dựng `thread_history_1.sqlite` (`thread_turns`, `thread_items`, `thread_history_projection_state`); sau đó read ra `turns=2`, và process mới đọc vẫn thấy `turns=2` (projection được lưu). `.zst` và `.jsonl` thường cho kết quả giống hệt (T1 vs T2). Quan sát phụ khi resume: (a) `.jsonl.zst` bị thay bằng `.jsonl` thường (933748 byte); (b) Codex **nối thêm** một dòng `event_msg/thread_settings_applied` (ordinal 188, cwd mới; +2183 byte) vào rollout; (c) `threads.rollout_path` được ghi lại thành dạng `\\?\...\*.jsonl`.

**Q3. A vs B (chèn dòng `threads` từ bản sao state thật)?**
Cùng hành vi: list thấy, read `turns=0` trước resume, `turns=2` sau resume. Khác biệt chỉ ở metadata: B giữ `title` (tên người dùng đặt) và các trường khác; A để Codex tự lấy `title` từ tin nhắn đầu (`# Files mentioned by the user...`). Cả hai đều `project_id` NULL, `has_user_event=0`. Codex tự tạo dòng `threads` cho A (backfill/read repair khi list), nên A đủ để thấy thread; B chỉ cần nếu muốn giữ title, tên, thời gian, git, pin... Lưu ý trong B, `rollout_path` do lab đặt ban đầu là dạng thường, Codex tự chuẩn hóa khi resume.

**Q4. C — import cắt 1 turn rồi thay bằng bản đủ 2 turn?**
Cắt ở dòng `task_started` thứ 2 (cut = 508372 byte), resume tạo projection 1 turn (`next_rollout_byte_offset=510554`, ordinal 51 gồm dòng Codex nối thêm). Sau đó:

| Cách thay | Kết quả |
| --- | --- |
| Ghi đè bằng bản đủ, process mới `read` | `turns=1` (stale, không tự cập nhật) |
| Nối phần còn lại sau file Codex đã sửa, process mới `read` | `turns=1` (stale) |
| Ghi đè bằng bản đủ rồi `resume` lại, không xóa projection | `turns=2`, nhưng turn 2 có offset 930214–931565 thay vì 508372–931565, vì Codex chỉ ingest từ offset đã lưu (510554) trong file có byte khác. Số item có đủ 10+44 nhưng offset sai |
| Nối phần còn lại sau bản Codex sửa (có dòng `thread_settings_applied` ở giữa), resume, kể cả sau khi xóa projection | `turns=2`, 10+44 item, nhưng offset turn 2 = 932396–933747 (lệch); nghi do ordinal trùng/không đơn điệu; chưa xác minh nguyên nhân |
| **Ghi đè bằng bản đủ + xóa các dòng của thread ở `thread_turns`, `thread_items`, `thread_history_projection_state`, `thread_realtime_items`, rồi resume** | `turns=2`, offset 19239–501936 và 508372–931565, 10+44 item, giống hệt import một lần (T1) |

Kết luận: Codex không tự nhận file đã đổi (không có làm mới khi `read`; `resume` chỉ đọc tiếp từ offset đã lưu). Khi Porter gộp/mở rộng một rollout mà Codex đã dựng projection, phải **xóa projection của đúng thread** rồi để Codex dựng lại. Không nên nối vào file mà Codex đã nối thêm event.

**Q5. Tập ghi tối thiểu**

| Thành phần | Codex tự tạo? | Porter phải ghi? |
| --- | --- | --- |
| `sessions/YYYY/MM/DD/rollout-<ts>-<id>.jsonl(.zst)` với `cwd` và roots đã map | Không | **Có** (bắt buộc duy nhất). Map: `session_meta.cwd` và `runtime_workspace_roots`, `turn_context.cwd` và `workspace_roots`, `event_msg.thread_settings.cwd` và `runtime_workspace_roots`, `world_state...environments.local.cwd` |
| `state_5.sqlite` → `threads` | Có (list/backfill tự tạo khi thấy rollout, kể cả sau khi backfill hoàn tất). `cwd` lấy từ bản ghi `thread_settings` cuối, có `\\?\` | Không bắt buộc. Chỉ chèn row nếu muốn giữ title/metadata gốc (B); khi đó đặt `project_id` NULL và map `cwd` |
| `thread_history_1.sqlite` (turns/items/projection) | Có, chỉ khi `thread/resume`; read không dựng | Không. Chỉ cần xóa rows theo thread_id khi ghi đè một rollout đã được dựng |
| `sqlite/codex.db` (`local_thread_catalog`), `session_index.jsonl`, `projects`, `.codex-global-state.*` | Không tạo trong CLI (không thấy file) | Chưa kiểm chứng, thuộc Desktop/GUI; chưa test |
| `logs_2`, `goals_1`, `memories_1`, `queue_1`, `installation_id`, `skills/.system`, `.sandbox*`, `thread-writer-locks` | Có | Không |

Version guard vẫn cần ghi nhận (migration `state_5` 64, history 9). Dùng hệ thống file/DB của Codex đang đóng khi ghi.

## Giới hạn và rủi ro chưa kiểm chứng

- Sidebar/nhóm project, `local_thread_catalog`, tên thread từ `session_index.jsonl` của Desktop: **chưa test** (cần GUI).
- Thread subagent và quan hệ cha–con (`thread_spawn_edges`): chưa import được; chưa thử import cả cặp.
- Resume trên máy thực: Codex sẽ nối event vào rollout và chuyển `.zst` sang `.jsonl` (hành vi quan sát được). Porter không nên giả định rollout giữ nguyên byte sau khi người dùng mở lại.
- Cảnh báo "Refusing to create helper binaries under temporary dir" xuất hiện vì home nằm dưới `%TEMP%`; không ảnh hưởng list/read/resume. `thread_settings_applied` ghi model `gpt-6-sol`, `approval_policy=never`, `permission_profile=disabled` do mặc định bản Codex này khi resume với home trống, chưa kiểm tra quyền lịch sử trên home thật.
- Chưa gửi turn mới nên chưa xác minh tiếp tục hội thoại với model.
- Nguyên nhân offset lệch ở ca nối sau bản Codex sửa chưa xác định (chỉ nghi ordinal).

Dọn dẹp: đã xóa `%TEMP%\codex-lab` và các bản sao `codexlab-src-*.sqlite` (chứa bản sao state thật). Lab nằm ở scratchpad, không sửa `src/`, `tests/`.

**Status:** DONE_WITH_CONCERNS
**Summary:** Chạy xong A, B, C trên CLI app-server với CODEX_HOME sandbox. Rollout chép vào được index tự động, `thread/resume` dựng projection, và ghi đè rollout đã dựng phải xóa projection của đúng thread.
**Concerns/Blockers:** Sidebar/project/catalog Desktop chưa test; subagent thread không import được độc lập; offset lệch khi nối sau bản Codex sửa chưa rõ nguyên nhân.

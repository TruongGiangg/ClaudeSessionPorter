# Phase 04 — Spike lưu trữ Codex

Ngày khảo sát 2026-11-30 (Asia/Saigon). Kế hoạch ở [plan.md](../261130-claude-session-porter/plan.md).

Đã xác nhận cấu trúc rollout, schema SQLite và việc `codex.exe` đi kèm đọc cấu hình trong `CODEX_HOME`. Bundle Desktop có mã nhận biến này. Phiên Desktop đang chạy chứa chat thực hiện spike, nên chưa khởi động Desktop với hồ sơ khác và chưa chạy A–C. Tập ghi bên dưới là đề xuất để thử nghiệm và duyệt.

## Môi trường và cách đọc nguồn

- MS Store Desktop `OpenAI.Codex 26.1120.6357.0`. Lệnh `codex.exe --version` trên binary trong `app/resources` trả `codex-cli 0.171.0-alpha.13.2`. Rollout có 23 phiên bản `cli_version`, từ `0.133.0-alpha.1` đến `0.171.0-alpha.13.2`.
- Mở file gốc bằng `FileAccess.Read` và `FileShare.ReadWrite`. Sao chép SQLite và WAL có sẵn vào thư mục phân tích riêng dưới `%TEMP%\codex-sandbox`. Kiểm tra size/mtime trước và sau copy rồi dùng `Microsoft.Data.Sqlite 8.0.34`, `Mode=ReadOnly`, `Pooling=False`. Bản sao qua `PRAGMA quick_check(1)` và đã được dọn. Cách này dùng để khảo sát schema khi app chạy.
- Mọi lệnh khảo sát chỉ đọc `%USERPROFILE%\.codex`. Repo chứa mã probe và kết quả tổng hợp, không chứa nội dung chat hay giá trị đường dẫn thật từ rollout.

## 1. Cấu trúc rollout và đường dẫn tuyệt đối

Dùng .NET `8.0.421` và `ZstdSharp.Port 0.9.1` trong project console tạm. [Probe C#](../../src/ClaudeSessionPorter.Core/Codex/Spike/InspectRolloutSchema.csx) đọc được 197 rollout `.jsonl.zst` và 2 rollout `.jsonl`. Lần quét cuối có 178.090 dòng, 0 dòng JSON lỗi và cả 199 file đều bắt đầu bằng `session_meta` với ID khớp tên file. SHA-256 của byte giải nén giữ nguyên qua một vòng giải nén → nén → giải nén trên một rollout thật.

Mỗi dòng có `type` và `payload`. Các loại quan sát được gồm `session_meta`, `turn_context`, `event_msg`, `response_item`, `world_state`, `compacted`, `token_usage_record` và `inter_agent_communication_metadata`. `session_meta.payload` có `id`, `cwd`, `cli_version` và `originator` ở cả 199 file, `git` ở 170 file và `runtime_workspace_roots` ở 164 file.

### Field môi trường và trạng thái

| Field | Giá trị tuyệt đối quan sát được |
| --- | ---: |
| `session_meta.payload.cwd` | 199 |
| `session_meta.payload.runtime_workspace_roots[]` | 301 |
| `turn_context.payload.cwd` | 1.563 |
| `turn_context.payload.workspace_roots[]` | 1.306 |
| `turn_context.payload.permission_profile.file_system.entries[].path.path` | 303 |
| `turn_context.payload.file_system_sandbox_policy.entries[].path.path` | 303 |
| `turn_context.payload.sandbox_policy.writable_roots[]` | 32 |
| `event_msg.payload.thread_settings.cwd` | 1.180 |
| `event_msg.payload.thread_settings.runtime_workspace_roots[]` | 1.209 |
| `event_msg.payload.thread_settings.permission_profile.file_system.entries[].path.path` | 340 |
| `world_state.payload.state.agents_md.directory` | 141 |
| `world_state.payload.state.environments.environments.local.cwd` | 275 |
| `world_state.payload.state.host_skills.roots.r0` đến `r9` | 188–207 mỗi key |
| `world_state.payload.state.permissions.approved_command_prefixes[][]` | 1.285 |

### Field lịch sử có đường dẫn hoặc chuỗi bắt đầu bằng đường dẫn

- Dưới `event_msg.payload.item`, các field `cwd` và `path` dùng `file://`. Có dạng ổ đĩa ở `command[]`, `content[].path`, `inputImages[].path`, `parsed_cmd[].path`, `savedPath`, `changes.<path-key>` (key JSON là path) và `changes.<path-key>.move_path`.
- Dưới `event_msg.payload.item.arguments` có `output_path`, `path`, `target.path`, `target.url` và các key dưới `data` gồm `activePath`, `assembly`, `assemblyPath`, `bin`, `bundle`, `capture`, `copy`, `copyPath`, `dlls`, `empty`, `expected`, `families`, `family`, `familyFolder`, `folder`, `image`, `jsonPath`, `legacy`, `logPath`, `modelPath`, `original`, `path`, `preview`, `resource`, `root` và `wakugumi`.
- Field kết quả có chuỗi bắt đầu bằng path hoặc dấu `/` gồm `event_msg.payload.item.result.content[].{data,text}`, `event_msg.payload.item.results[].{snippet,title}` và `response_item.payload.output[].text`.
- Probe quét JSON scalar và object key theo cú pháp. Các field tên `agent_path`, `author`, `recipient` và `initiating_agent_path` có giá trị bắt đầu bằng `/` nhưng biểu diễn agent hoặc bên gửi/nhận. Đường dẫn nhúng giữa câu, trong command hoặc trong JSON mã hóa thành chuỗi nằm ngoài phép đếm.
- Đề xuất trong A/B map `cwd` và workspace roots thuộc source project. Giữ nguyên nội dung lịch sử. Xác minh cách Desktop dùng `world_state` và quyền lịch sử khi resume trước khi chọn field map bổ sung. Đổi path không được mở rộng quyền hay chuyển danh sách lệnh đã duyệt sang máy đích.

## 2. Thí nghiệm A — Chỉ chép rollout

**Chưa chạy Desktop A.** Trong dữ liệu thật, `backfill_state.status=complete`, có 199 dòng `threads` và mỗi dòng khớp một rollout trên đĩa. Các số này chưa cho biết liệu một rollout chép vào có tự được index khi backfill đã hoàn tất hay không. Mã nguồn OpenAI có cơ chế backfill và read repair để làm cơ sở thiết kế phép thử. [Codex rollout state DB](https://github.com/openai/codex/blob/main/codex-rs/rollout/src/state_db.rs)

Dùng hai sandbox riêng. Ca A1 tạo home mới có một rollout đã đổi `cwd`. Ca A2 chép cùng rollout khi app đang tắt vào một home đã khởi tạo với `backfill_state=complete`. Kiểm tra `thread/list`, dòng `threads` và sidebar khi mở lại. Chỉ thử reset backfill trên bản sao khác nếu A2 chưa index.

## 3. Thí nghiệm B — Rollout và một dòng threads

**Chưa chạy Desktop B.** Dữ liệu thật có 199 hàng `threads`, 199 hàng projection và 165 hàng `local_thread_catalog`. Khả năng tự dựng projection và catalog sau khi chép thủ công một dòng còn chờ thử.

Dùng sandbox đã khởi tạo, chép rollout rồi thêm đúng một dòng `threads` đã đổi `cwd` và `rollout_path`. Kiểm tra `thread/list`, `thread/read` với `includeTurns=true`, `thread/resume`, nội dung trong Desktop và việc gửi một turn tiếp theo. Đối chiếu history projection và catalog trước/sau. [OpenAI App Server](https://learn.chatgpt.com/docs/app-server)

## 4. Thí nghiệm C — Nối thêm rollout

**Chưa chạy Desktop C.** `thread_turns` có `rollout_byte_offset` và `rollout_end_byte_offset`. `thread_history_projection_state` có `next_rollout_byte_offset` và `next_rollout_ordinal`. Chưa biết app tự nhận phần nối thêm hay phải làm mới projection.

Mở history trước để có projection, tắt app, nối một turn với phần byte cũ giống hệt rồi kiểm tra số turn ở API và UI khi mở lại. Nếu thiếu turn, lặp trên bản sao riêng để kiểm tra vô hiệu hóa cache của đúng thread.

## 5. Gán project trong sidebar

**Chưa xác nhận trên Desktop.** Main DB có 199/199 `threads.project_id IS NULL`, 12 `projects` và 12 `project_roots`. Catalog có `cwd`. Desktop JSON có `local-projects` và `thread-project-assignments` dạng object, `project-order` dạng array và hai key workspace roots theo owner. Vai trò của `cwd` đối với sidebar còn cần kiểm chứng.

Trong B, thử đích đã có project và đích chưa có project, mở project đích trong UI nếu cần rồi quan sát thread vào đúng nhóm hay phải gán. Thử riêng vai trò `session_index.jsonl` đối với tên thread. Snapshot có 58 dòng đủ `id`, `thread_name`, `updated_at` trên 199 thread trong main DB.

## 6. Rollout có bắt buộc nén không

Main DB ghi `.jsonl` trong cả 199 `rollout_path`. Trên đĩa có 197 dòng chỉ có file kèm `.zst`, 2 dòng chỉ có `.jsonl` thường và 0 dòng thiếu cả hai. Store đang dùng có index cho file plain. Khả năng mở lạnh và resume từ file plain do Porter tạo vẫn cần B xác nhận với hai định dạng. Giữ định dạng nguồn trong phép thử chính.

## 7. Tiền tố Windows `\\?\`

Main DB có 199/199 `cwd` và 58/199 `rollout_path` mang tiền tố này. `session_meta.payload.cwd` và `turn_context.payload.cwd` quan sát được dùng dạng ổ đĩa thường.

Probe .NET trên path giả xác nhận so sánh case-insensitive sau khi bỏ tiền tố theo từng loại. Hai cặp drive và UNC khác casing được nhận là bằng nhau. Thư mục con được nhận đúng. `Destination` không bị tính là con của `Dest`. Ba ca ghi lại giữ đúng dạng `\\?\E:\...\`, `\\?\UNC\other\share\...\` và dạng thường. Với field dạng `file://`, dùng URI nếu có quyết định map.

## Kiểm tra CODEX_HOME

| Thành phần | Bằng chứng |
| --- | --- |
| CLI đi kèm | Chạy `app-server --print-startup-config` với `CODEX_HOME` là thư mục không tồn tại. Lệnh trả lỗi liên quan `CODEX_HOME` và không tạo thư mục. Chạy lại với thư mục có `config.toml` cố tình thiếu `]`. JSON lỗi `configLoad` ghi đúng file sandbox và cột 20 với `unclosed table`. Cảnh báo đi kèm cho biết binary từ chối tạo PATH helper aliases dưới `%TEMP%`. Đây là phép thử cấu hình, chưa khởi động app-server. |
| Desktop MS Store | Đọc `app/resources/app.asar`. Chunk `early-bootstrap-35-*` chuẩn hóa `process.env.CODEX_HOME` và giữ override khi có `CODEX_ELECTRON_USER_DATA_PATH`. Chunk `early-bootstrap-719-*` đặt Electron `userData` theo biến thứ hai trước khi gọi single-instance lock. Chunk `app-server-host.js` dùng `CODEX_HOME` khi xác định home cục bộ. |
| Desktop runtime | Chưa khởi động với hai biến. Tại thời điểm khảo sát có `ChatGPT.exe` main, `codex.exe app-server`, thêm một `codex.exe` và Windows sandbox service. Phase 04 yêu cầu đóng các process Codex trước thí nghiệm ghi. Dừng phiên Desktop hiện tại sẽ ngắt chat này. |

Dùng môi trường Windows độc lập có cùng bản Desktop để thử. Đặt `CODEX_HOME` và `CODEX_ELECTRON_USER_DATA_PATH` trong môi trường tiến trình, trỏ vào hai thư mục khác nhau dưới sandbox. Xác nhận app-server mở SQLite và Desktop ghi state đúng chỗ trước khi chạy A–C. Ghi nhận ảnh hưởng của cảnh báo helper aliases khi thử resume. [OpenAI Advanced Configuration](https://learn.chatgpt.com/docs/config-file/config-advanced)

## Đề xuất tập ghi tối thiểu để duyệt

| File hoặc bảng | Đề xuất cho lần thử tiếp theo |
| --- | --- |
| `sessions/YYYY/MM/DD/rollout-*.jsonl.zst` hoặc `.jsonl` | Có trong mọi ca. Giữ tên có timestamp và ID, map workspace đã chọn. Giữ checksum phần prefix khi thử nối tiếp. |
| Main `state_5.sqlite` → `threads` | So sánh A và B. Giữ metadata và tên khi cần chép row. Sau baseline B, thử riêng các bảng con theo ID, gồm `thread_spawn_edges`, `thread_dynamic_tools` và `thread_attachments`. |
| `session_index.jsonl` | Thử riêng khả năng giữ tên. Khi có bằng chứng cần, chỉ thêm dòng ID chưa có. |
| `thread_history_1.sqlite` | Để Codex dựng trong B/C. Chỉ xem xét vô hiệu hóa cache của đúng thread nếu C chứng minh cần. |
| `sqlite/codex.db` → `local_thread_catalog` | Để Desktop dựng trong B. Nếu thiếu, xác định điều kiện reconcile trước khi đề xuất ghi trực tiếp. |
| `projects`, `project_roots`, `.codex-global-state.*` | Giữ nguyên trong thí nghiệm nền. Nếu ca sidebar thất bại, thử bổ sung đúng project hoặc assignment trên bản sao tiếp theo. |
| `sqlite/state_5.sqlite` | Snapshot này có migration 35 và 3 thread. Main DB có migration 64 và 199 thread. Chọn DB theo đường dẫn tuyệt đối và schema. |

Version guard nên ghi nhận `_sqlx_migrations` của main state (64) và history (9), cùng đỉnh chuỗi `codex_schema_migrations` của catalog (40 migration, tip `20261117234500_create_catalog_history_coverage`). Catalog dùng quan hệ `predecessor_id`, nên lấy đỉnh chuỗi thay cho `MAX(id)` theo kiểu chuỗi. Danh sách cho phép ghi còn chờ A–C trên phiên bản tương ứng.

## Cách chạy lại và kiểm tra repo

- Probe rollout được build bằng project console tạm `net8.0`, `EnableDefaultCompileItems=false`, `ImplicitUsings=enable`, `Nullable=enable` và `TreatWarningsAsErrors=true`. Thêm `Compile Include` trỏ tới `InspectRolloutSchema.csx` và `PackageReference` cho `ZstdSharp.Port 0.9.1`. Chạy `dotnet build <project-tạm>` rồi `dotnet <RolloutProbe.dll> <đường-dẫn-sessions>`. [ZstdSharp](https://github.com/oleg-st/ZstdSharp)
- Query chính trên bản sao gồm `PRAGMA quick_check(1)`, `SELECT MAX(version), COUNT(*) FROM _sqlx_migrations`, `SELECT status FROM backfill_state` và `SELECT COUNT(*), SUM(project_id IS NULL) FROM threads`. Xác nhận offset bằng `pragma_table_info`. Với catalog, tìm row `id` không được row nào trỏ tới bằng `predecessor_id`. [Microsoft.Data.Sqlite connection strings](https://learn.microsoft.com/en-us/dotnet/standard/data/sqlite/connection-strings)
- `dotnet build ClaudeSessionPorter.sln --nologo` qua với 0 warning và 0 error. `dotnet test ClaudeSessionPorter.sln --nologo` qua 31/31 test hiện có. Probe Zstd được build và chạy riêng.
- [Yêu cầu NuGet](codex-contract-requests.md) đã ghi cho agent Claude. Tại thời điểm kiểm tra, Shared đã có hợp đồng, tiện ích đọc, progress và package. PathMapper, merge prefix, backup, atomic write và process guard theo Phase 05 chưa đủ.

**Status:** NEEDS_CONTEXT  
**Summary:** Đã xác nhận cấu trúc rollout, path, schema SQLite và `CODEX_HOME` của CLI. Đã xác định nhánh cấu hình trong bundle Desktop và đề xuất tập ghi để thử trong sandbox.  
**Concerns/Blockers:** Cần xác nhận Desktop runtime và hoàn tất A–C cùng phép thử sidebar, khi các tiến trình Codex đang dùng đã đóng hoặc trên môi trường Windows độc lập. Phase 05 đợi Giang duyệt tập ghi và Shared utilities hoàn tất.

# Phase 02 — Import: path rewrite + merge không xoá

## Overview
- Priority: cao (đây là phần rủi ro mất dữ liệu)
- Status: Done (2026-11-30). Review `plans/reports/review-251130-phase02-import.md`: đã sửa C1, I1–I9 và các minor về PathMapper (drive root, target nằm trong source), `--conflict` sai giá trị, ghi atomic (flush đĩa, không ghi đè file phải tạo mới), giới hạn cấp phát khi đọc entry zip. Thêm 8 test hồi quy → 86 test xanh. Còn mở: RAM (giữ mọi write trong bộ nhớ), đường dẫn UNC chưa map, chưa kiểm tra version Claude ở máy đích.
- Sửa quan trọng sau review:
  - **Rewrite tại chỗ trên byte** (Utf8JsonReader, chỉ thay đúng giá trị string của 4 trường top-level). Trước đó cả dòng bị serialize lại → emoji/escape trong chat đổi byte, vòng A→B→A thành "rẽ nhánh". Đã kiểm thật: package 02_scaffolding A→sandbox→A dry-run = 6/6 Unchanged.
  - Dòng cuối local là JSON hợp lệ nhưng thiếu `\n` được coi là record hoàn chỉnh.
  - Copy mode dùng id xác định (UUID v5 từ id + sha256 package) → import lại không nhân bản; dry-run và apply cùng id.
  - Mục sidebar được tạo cho mọi session (kể cả Unchanged) khi bucket đích chưa có → đổi tài khoản cùng máy hoạt động.
  - Ghi file phụ trước, transcript sau cùng; subagent `.jsonl` chỉ bị thay khi là nối tiếp.
  - Dò Claude đang chạy thêm qua `<CliRoot>\sessions\<pid>.json` (+ kiểm tra thời điểm start) để bắt CLI chạy dưới `node.exe` (suy luận, chưa kiểm với bản npm). Kiểm tra lần 2 ngay trước khi ghi.
- Đã triển khai: `Shared/PathMapper`, `TranscriptComparer`, `AtomicFileWriter`, `Packaging/BackupWriter`, `Packaging/PackageEntryGuard` (chặn zip-slip); `Claude/ClaudeJsonRewriter`, `ClaudeImportPlanner` (dry-run, giữ mọi write trong RAM), `ClaudeImporter` (re-plan → backup → ghi atomic → verify). CLI `csp import` (dry-run mặc định, `--apply`, `--force` chỉ cho sandbox). 78 test xanh.
- Quyết định khi làm (khác bản thiết kế):
  - **Version:** chỉ chặn version Claude **mới hơn** bản đã test. Session dài tự nhiên chứa dòng của version cũ hơn (package thật 02_scaffolding có 2.1.321→2.1.330).
  - **Mục sidebar:** đổi **mọi** chuỗi bắt đầu bằng đường dẫn đã map (thấy 15 loại trường path: shellFolders, writtenBranches, sessionPermissionUpdates…), vì file sidebar chỉ chứa metadata. Transcript vẫn chỉ đổi 4 trường top-level.
  - **Backup** chỉ gồm file bị thay + `created-files.txt` (danh sách file mới tạo), không zip cả folder project (project thật tới 169 MB).
  - Marker xoá của sidebar có dạng `deleted_<uuid>` với uuid = local id bỏ tiền tố `local_` (suy luận: 0/6 marker khớp entry còn tồn tại).
  - `ImportRequest.IgnoreRunningProcesses` (tham số tuỳ chọn mới) cho sandbox/test; CLI chỉ cho `--force` khi có `--claude-dir`.
- Chạy thật trên sandbox (`%TEMP%\csp-sandbox\machineB`): import package 02_scaffolding (6 session, 63.6 MB) vào `D:\Work\Prima\02_scaffolding` ≈ 4 s, 6 mục sidebar, 0 `cwd` còn trỏ `E:\Prima`; import lần 2 → toàn `Unchanged`, không tạo backup.
- Import package vào máy đích, đổi đường dẫn, merge với project/session đã có. **Không bao giờ xoá hay ghi đè mất dữ liệu.**

## Path rewrite
- Input: `--map "<old>=><new>"` (cho phép nhiều map; mặc định 1 map = `sourceProjectPath => --target`).
- So khớp **prefix theo ranh giới đường dẫn**, không phân biệt hoa/thường (Windows), chuẩn hoá `/` ↔ `\`, bỏ `\` cuối.
  `E:\Prima` khớp `E:\Prima\x`, **không** khớp `E:\Prima2`.
- Chỉ rewrite trường metadata:
  - jsonl (mọi file `.jsonl` kể cả subagents): field top-level `cwd`, `relocatedCwd`, `trackingPath`, `path` (xem phase-01 Key Insights).
  - desktop `local_*.json`: `cwd`, `originCwd`, `gitAnchors[].gitRoot`, `gitAnchors[].commonDir`, `folderPlace.cwd`, `folderPlace.realPath`, các phần tử string trong `shellFolders` (nếu là path).
- **Không** đụng nội dung message/tool output.
- Dòng không có thay đổi → ghi lại **nguyên byte** (không re-serialize). Dòng có thay đổi → re-serialize bằng `JsonNode` với encoder không escape Unicode (`JavaScriptEncoder.UnsafeRelaxedJsonEscaping`), giữ thứ tự field.
- Ghi UTF-8 không BOM, giữ kiểu xuống dòng của file gốc.
- Sau rewrite, nếu còn `cwd` nào không khớp map → liệt kê trong report (không fail).

## Xác định folder project đích
1. Quét `projects\*` tìm folder có jsonl với `cwd` == target path → dùng folder đó (máy nhà đã có project).
2. Không có → tạo `projects\<PathEncoder.Encode(target)>`.
3. Folder encode đã tồn tại nhưng `cwd` khác target → dừng, báo lỗi (tránh trộn 2 project).

## Quy tắc merge (cốt lõi — theo yêu cầu "chỉ thêm, không xoá")
So sánh **sau khi rewrite** package-session với file đích cùng `cliSessionId`:

| Trường hợp | Hành động | Report |
|---|---|---|
| Đích chưa có session | Copy vào | `ADDED` |
| Giống hệt (sha256) | Bỏ qua | `UNCHANGED` |
| Nội dung đích là **prefix** của package (máy kia làm tiếp session này) | Backup file đích rồi ghi bản package | `EXTENDED (+N dòng)` |
| Package là prefix của đích (máy đích đã làm tiếp) | Giữ đích | `KEPT_LOCAL_NEWER` |
| Hai bên rẽ nhánh (cả hai cùng làm tiếp) | Mặc định giữ đích, không import (`--conflict skip`). `--conflict copy`: import thành session mới (UUID mới) | `CONFLICT_SKIPPED` / `CONFLICT_COPIED` |
| Session có ở đích nhưng không có trong package | **Không động tới** | (không liệt kê) |

- So sánh prefix theo **dòng** (sau khi chuẩn hoá xuống dòng), bỏ qua dòng cuối dở dang của file đích nếu không parse được.
- `--conflict copy`: sinh UUID mới, thay `sessionId` trong mọi dòng jsonl + đổi tên file/folder session + subagents + file-history; desktop entry mới có `cliSessionId` mới, title thêm hậu tố ` (imported <machine>)`.
- File phụ của session (`custom-title.json`, `subagents\*`, `tool-results\*`, `file-history\<id>\*`): thiếu → copy; có rồi và giống → bỏ qua; có rồi và khác → làm theo quyết định của file jsonl chính (EXTENDED thì ghi đè sau backup, còn lại giữ đích).
- `memory\`: thiếu → copy; giống → bỏ qua; khác → giữ file đích, ghi bản package thành `<name>.imported-<machine>-<yyyyMMdd>.md` và báo user tự gộp (không tự sửa `MEMORY.md`).

## Desktop entries
- Bucket đích: `--bucket <idA/idB>`; nếu chỉ có 1 bucket thì dùng luôn; nhiều bucket mà không chỉ định → dừng, in danh sách (`list-buckets`).
- Với mỗi session đã ADDED/EXTENDED/CONFLICT_COPIED:
  - Bucket đích đã có `local_*.json` với cùng `cliSessionId` → **không sửa** (giữ title, trạng thái archive ở máy đích).
  - Chưa có → ghi `local_*.json` từ package (đã rewrite path). Giữ `sessionId` local nếu chưa trùng file, trùng thì sinh `local_<uuid mới>`.
  - Có marker `deleted_<uuid>` khớp localId → bỏ qua và báo (user đã xoá ở máy này).
  - Session trong package **không có** desktop entry (tạo từ CLI): chỉ tạo entry khi có `--create-desktop-entries` (thực nghiệm): các trường tối thiểu `sessionId, cliSessionId, cwd, originCwd, title, createdAt, lastActivityAt, isArchived=false, model`. Phase 3 phải xác minh app nhận entry tối thiểu này.
- Không sửa `archived-sessions.idx`, `scheduled-tasks.json`.

## An toàn
- Mặc định **dry-run**: in bảng kế hoạch (session, hành động, số dòng, file sẽ ghi). Chỉ ghi khi `--apply`.
- Trước khi ghi: kiểm tra process `claude.exe` / `Claude.exe` → có thì dừng (trừ `--force`). Lý do: app Desktop có thể đang giữ list session trong bộ nhớ và ghi đè lên.
- Backup: zip mọi file **sẽ bị ghi đè** + folder project đích + các `local_*.json` liên quan vào `%LOCALAPPDATA%\ClaudeSessionPorter\backups\<yyyyMMdd-HHmmss>-<project>.zip`. Backup lỗi → không ghi gì.
- Ghi file: ghi ra `*.tmp` rồi `File.Move(overwrite)` để không bỏ dở nửa file.
- Kiểm tra version: `formatVersion` > hỗ trợ → từ chối. `claudeVersions` trong package hoặc trên máy đích ngoài danh sách đã test (`KnownClaudeVersions` trong code, khởi đầu `2.1.330`) → cảnh báo, cần `--allow-unknown-version`.
- Import 2 lần cùng package → lần 2 toàn `UNCHANGED` (idempotent).
- API async có tiến độ (cho WPF, Phase 06): `PlanImportAsync` và `ApplyImportAsync(plan, IProgress<PorterProgress>?, CancellationToken)`. Thứ tự bước: backup (`CanCancel=true`), ghi session, ghi mục sidebar, verify (`CanCancel=false`). Token chỉ được kiểm tra trước khi bắt đầu ghi; đã ghi thì chạy tới hết.

## Related Code Files (tạo mới)
- `Core/Import/PathMapper.cs`, `JsonlPathRewriter.cs`, `DesktopEntryRewriter.cs`
- `Core/Import/SessionMergePlanner.cs` (chỉ lập kế hoạch, không ghi) + `MergeAction` enum
- `Core/Import/ImportExecutor.cs` (backup + ghi atomic)
- `Core/Import/SessionIdReassigner.cs` (cho `--conflict copy`)
- `Core/Safety/ClaudeProcessGuard.cs`, `BackupWriter.cs`

## Todo
- [ ] PathMapper + test ranh giới (`E:\Prima` vs `E:\Prima2`, khác hoa thường, `/`)
- [ ] JsonlPathRewriter (byte-identical khi không đổi) + test
- [ ] SessionMergePlanner + test đủ 5 trường hợp bảng trên
- [ ] Desktop entry: tạo mới / không sửa entry có sẵn / deleted marker
- [ ] Memory conflict → file `.imported-…`
- [ ] Backup + atomic write + process guard
- [ ] SessionIdReassigner
- [ ] Test idempotent

## Success Criteria
- Mọi session có sẵn ở đích trước import vẫn còn nguyên (sha256 không đổi), trừ trường hợp EXTENDED (bản mới chứa toàn bộ bản cũ làm prefix).
- Không có `cwd` nào còn trỏ về path nguồn sau import (trừ khi ngoài map, có liệt kê).

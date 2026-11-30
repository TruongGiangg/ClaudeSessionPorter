# Phase 01 — Core: discovery + export package

## Overview
- Priority: cao (nền cho Phase 2/3)
- Status: Done (2026-11-30). Review: `plans/reports/review-251130-phase01-export.md` — đã sửa I1–I5, M3, M4, M5, M8 (+11 test hồi quy, 42 test xanh). Còn mở: M1 (transcript lớn ~3× RAM, file >2 GB), M2 (transcript 0 dòng vẫn export), M6 (2 folder encode trùng bị gộp), M7 (zip-slip: Phase 02 import phải chặn), cảnh báo của `ListProjects` chưa hiện lên UI.
- Đọc dữ liệu Claude trên máy, liệt kê project/session, đóng gói 1 project thành package `.zip`.

## Key Insights (đã xác minh trên máy Giang, Claude Code `2.1.330`)

### Lớp CLI — `%CLAUDE_CONFIG_DIR%` hoặc `%USERPROFILE%\.claude`
```
projects\<EncodedPath>\
  <cliSessionId>.jsonl                 # hội thoại, 1 JSON / dòng
  <cliSessionId>\custom-title.json
  <cliSessionId>\subagents\agent-*.jsonl
  <cliSessionId>\tool-results\...      # có thể có
  memory\*.md, memory\MEMORY.md        # memory theo project
file-history\<cliSessionId>\<hash>@vN  # snapshot cho rewind
```
- `EncodedPath`: mọi ký tự không phải `[A-Za-z0-9]` → `-`.
  Ví dụ đã thấy: `E:\Prima\SourceCode\02_scaffolding` → `E--Prima-SourceCode-02-scaffolding`, `C:\Users\giang\.claude` → `C--Users-giang--claude`.
  ⚠ Suy luận: đường dẫn rất dài có thể bị cắt/hash → **không chỉ dựa vào encode**; khi tìm project phải quét trường `cwd` trong jsonl.
- Mỗi dòng jsonl có trường `type`. Các type đã gặp: `user, assistant, attachment, system, api-request, api-request-shape, api-request-blob, queue-operation, last-prompt, custom-title, agent-name, file-history-snapshot, atis-latch, tools-used, cost-state, mode`.
- Các dòng `user/assistant/attachment/system/api-request*` có `cwd`, `sessionId`, `version`, `gitBranch`.
- **Trường đường dẫn top-level (quét toàn bộ 24 project, 2026-11-30):** `cwd` (38k dòng), `relocatedCwd` (type `relocated`, 1.8k), `trackingPath` (type `file-history-delta`, đường dẫn file được theo dõi), `path` (type `frame-link`, file artifact). Phase 02 phải rewrite cả 4 (chỉ khi khớp prefix map).
- Type `relocated` = Claude tự ghi khi session chuyển folder (`relocatedCwd`). Vì vậy 1 transcript có thể chứa nhiều `cwd` khác nhau (ví dụ session này: cwd scratch → `E:\Work\SourceForDev\ClaudeSessionPorter`).
- Tên folder project **không phải lúc nào cũng = encode(cwd)**: 2/24 project lệch (session bị chuyển folder; folder bị đổi tên). Scanner chọn đường dẫn nào encode ra đúng tên folder, nếu không có thì lấy cwd mới nhất và đánh dấu `FolderMatchesPath = false`.

### Lớp Desktop — `%LOCALAPPDATA%\Claude-Data\claude_*\claude-code-sessions\<idA>\<idB>\`
- `local_<uuid>.json`: 1 file / session của sidebar app. Trường quan trọng:
  `sessionId` (local_…), `cliSessionId` (→ file jsonl), `cwd`, `originCwd`, `gitAnchors[].gitRoot`, `gitAnchors[].commonDir`, `folderPlace.cwd`, `folderPlace.realPath`, `shellFolders`, `title`, `createdAt`, `lastActivityAt`, `isArchived`, `model`, …
- Cùng folder còn có: `archived-sessions.idx` (`{"v":1,"archived":[...]}`), `deleted_<uuid>` (marker session đã xoá), `scheduled-tasks.json`, `waiting-input\`.
- `<idA>\<idB>` gọi là **bucket**. Máy Giang có 2 bucket: `1b035ac6…\255e8d3a…` và `3a676e05…\255e8d3a…`. ⚠ Suy luận (chưa xác minh): idA = account, idB = org. Tool không tự đoán — cho user chọn bucket.

## Requirements
- `ClaudePaths`: xác định CLI root (env `CLAUDE_CONFIG_DIR` > `%USERPROFILE%\.claude`) và danh sách Desktop root (`%LOCALAPPDATA%\Claude-Data\claude_*\claude-code-sessions`). Cho override bằng tham số.
- `ProjectScanner`: liệt kê project → `{ EncodedFolder, ProjectPath (lấy từ cwd phổ biến nhất trong jsonl), Sessions[] }`.
  Session: `{ CliSessionId, Title (custom-title.json hoặc dòng custom-title cuối), FirstTimestamp, LastTimestamp, LineCount, ClaudeVersions, HasSubfolder, HasFileHistory, DesktopEntries[] (bucket + localId) }`.
- `BucketScanner`: liệt kê bucket Desktop, số session, lastActivity mới nhất.
- `PackageExporter`: export 1 project (tất cả session hoặc `--sessions` chọn lọc).
- API async có báo tiến độ để WPF (Phase 06) không bị treo: `ExportAsync(req, IProgress<PorterProgress>?, CancellationToken)`. Báo theo số file, throttle khoảng 10 lần/giây. Khi huỷ thì xoá file zip đang tạo dở. Định nghĩa `PorterProgress` ở phase-06.

## Package format (`formatVersion: 1`) — đã triển khai
```
manifest.json
claude/project/<cliSessionId>.jsonl     # cắt ở dòng hoàn chỉnh cuối (bỏ dòng đang ghi dở)
claude/project/<cliSessionId>/...       # custom-title, subagents, tool-results (byte-identical)
claude/project/memory/...
claude/file-history/<cliSessionId>/...
claude/desktop/<localId>.json           # local_*.json trỏ tới session trong package
```
Manifest thật = `PackageManifest` trong `Core/Shared/Contracts` (chung cho Claude/Codex); dữ liệu riêng Claude nằm trong `agentData`: `sourceEncodedFolder`, `sourceBuckets`, `droppedPartialLines`. Mỗi session có `files[]` (file đầu = transcript) + `sha256` của transcript. Ví dụ JSON bên dưới là bản thiết kế ban đầu, giữ để tham khảo.
`manifest.json`:
```json
{
  "formatVersion": 1,
  "toolVersion": "1.0.0",
  "exportedAt": "2026-11-30T10:00:00Z",
  "sourceMachine": "<MachineName>",
  "sourceProjectPath": "E:\\Prima\\SourceCode\\02_scaffolding",
  "sourceEncodedFolder": "E--Prima-SourceCode-02-scaffolding",
  "sourceBucket": "1b035ac6-…/255e8d3a-…",
  "claudeVersions": ["2.1.330"],
  "sessions": [
    { "cliSessionId": "…", "title": "…", "lastTimestamp": "…", "lineCount": 255,
      "sha256": "<hash file jsonl>", "desktopLocalIds": ["local_…"] }
  ]
}
```

## Implementation Steps
1. Tạo solution + 3 project (.NET 8, `Nullable` enable cấp project).
2. `ClaudePaths`, `PathEncoder.Encode(string)` (+ test với 2 ví dụ thật ở trên).
3. `JsonlReader`: đọc từng dòng, parse `JsonNode`, dòng hỏng → giữ nguyên + đếm warning (không throw).
4. `ProjectScanner`, `BucketScanner`.
5. `PackageExporter`: copy file thô (byte-identical, **không** rewrite khi export), tính sha256, ghi manifest.
6. Export phải đọc được khi Claude đang chạy: mở file `FileShare.ReadWrite`.

## Todo
- [x] Solution + projects (Phase 0)
- [x] ClaudePaths + ClaudePathEncoder + test
- [x] ClaudeSessionReader (thay cho JsonlReader: dùng JsonDocument từng dòng, dòng hỏng đếm `MalformedLines`)
- [x] ClaudeProjectScanner / ClaudeDesktopStore (bucket)
- [x] ClaudePackageExporter + manifest + verify sha256 + progress 4 bước + huỷ xoá file dở
- [x] Test export với fixture ẩn danh (31 test xanh)
- [x] Chạy thật (chỉ đọc): `csp list` 24 project ~4.4 s, titles khớp sidebar; export `sniplite` (7 file, 612 KB) và session đang ghi (53 file) → sha256 khớp

## Success Criteria
- `list` hiện đúng project/session như sidebar (đối chiếu bằng mắt với 1–2 project thật).
- Export → giải nén → mọi file byte-identical với nguồn (so sha256).

## Risk
- Format Claude đổi → ghi `claudeVersions` vào manifest; scanner chỉ cần `cwd`/`sessionId`, bỏ qua field lạ.
- File đang được ghi khi export → dòng cuối có thể dở; reader bỏ dòng cuối không parse được và cảnh báo.

## Security
- Package chứa toàn bộ hội thoại (có thể có secret dán vào chat). Không upload đi đâu; cảnh báo user khi export.
- Không đọc/copy `.credentials.json`, `.claude.json`, `settings.json`.

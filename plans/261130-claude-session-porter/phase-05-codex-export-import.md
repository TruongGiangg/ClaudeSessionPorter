# Phase 05 — Codex: export / import

## Overview
- Priority: trung bình
- Status: Core, CLI và WPF đã tích hợp và xác minh qua sandbox. GUI Codex Desktop chờ Giang kiểm tra.
- Thêm Codex vào cùng tool, tái dùng Core của Claude (package, PathMapper, merge planner, backup, process guard, CLI).

## Kiến trúc (tái dùng, không làm song song)
```
Core/
  Shared/     PathMapper (hỗ trợ thêm tiền tố \\?\), JsonlLineMerger (so prefix theo dòng),
              BackupWriter, AtomicFileWriter, ProcessGuard, PackageZip, Manifest
  Claude/     (Phase 1–2)
  Codex/      CodexPaths, RolloutCodec (zstd), CodexThreadStore (SQLite),
              CodexScanner, CodexExporter, CodexImporter
```
- `Shared/` có từ Phase 0 (Claude sở hữu). Codex chỉ viết trong `Core/Codex/` và implement `IAgentPorter`.
- Manifest thêm `"agent": "claude" | "codex"`, cùng `formatVersion`. Một package chỉ chứa 1 agent.
- NuGet thêm: `ZstdSharp.Port`, `Microsoft.Data.Sqlite`.

## Package Codex
```
manifest.json            # agent=codex, sourceProjectPath, codexAppVersion, cliVersions, dbMigrationVersions{state,history,catalog}
codex/rollouts/<threadId>.jsonl.zst       # nguyên bản, không rewrite khi export
codex/threads/<threadId>.json             # dòng threads + dòng con (spawn_edges, dynamic_tools, attachments) dạng JSON
codex/session_index.jsonl                 # các dòng của những thread được export
```
- Export = thread có `cwd` (đã bỏ `\\?\`, so không phân biệt hoa thường) **bằng hoặc nằm dưới** project path, **cộng với mọi thread con** theo `thread_spawn_edges` (đệ quy), kể cả khi `cwd` của thread con khác.
- Không export `thread_history_1`, `codex.db`, `.codex-global-state.*`, `auth.json`, `config.toml`, `logs_*`, `memories*`.

## Import (chi tiết cuối cùng theo report Phase 04)
- CLI: `csp import --package x.zip …` tự nhận agent từ manifest. Có thêm `--codex-home <path>` (mặc định `CODEX_HOME` hoặc `%USERPROFILE%\.codex`).
- Rewrite path: các field rollout mà Phase 04 đã liệt kê, `threads.cwd`, `threads.rollout_path` (đổi sang `sessions/YYYY/MM/DD/` của máy đích, giữ ngày theo tên file), và giữ dạng `\\?\` của từng field.
- Merge theo `threadId`, **cùng bảng quy tắc Phase 02** (ADDED / UNCHANGED / EXTENDED / KEPT_LOCAL_NEWER / CONFLICT). So sánh trên nội dung rollout **đã giải nén và đã rewrite**.
  - Thread có ở máy đích nhưng không có trong package: không động tới.
  - EXTENDED: thay rollout (sau khi backup). Nếu Phase 04 kết luận cần, xoá cache projection của **chính thread đó** để Codex dựng lại. Đây là cache, không phải dữ liệu người dùng, và phải ghi rõ trong report của lệnh.
  - `--conflict copy`: thread id mới (UUIDv7 giống định dạng Codex), đổi id trong rollout, tên file và các dòng DB; `name` thêm ` (imported <machine>)`.
- Ghi SQLite: một transaction cho mỗi DB, `INSERT` (không `INSERT OR REPLACE` cho dòng đã có, trừ EXTENDED cập nhật `updated_at*`/`tokens_used`). Trước khi ghi phải kiểm tra phiên bản `_sqlx_migrations` có nằm trong danh sách đã test.
- `session_index.jsonl`: thêm dòng mới, không sửa dòng cũ.
- `.codex-global-state.json`: **không ghi**, trừ khi Phase 04 chứng minh là bắt buộc. Nếu bắt buộc thì chỉ thêm key, ghi atomic, và giữ `.bak`.
- Backup trước khi ghi: các file DB (dùng SQLite Online Backup API, kèm `-wal`/`-shm` nếu có), các rollout sẽ bị thay và `session_index.jsonl`.
- ProcessGuard: dừng nếu có process tên `codex*` đang chạy (gồm app Desktop, app-server của extension VS Code, `codex-windows-sandbox-service` nếu Phase 04 thấy nó giữ file).

## Todo
- [x] `CodexPorter : IAgentPorter` (hợp đồng ở `Core/Shared/Contracts`, do Claude sở hữu — cần đổi thì ghi `plans/reports/codex-contract-requests.md`); dùng lại utilities trong `Core/Shared` (Claude làm ở Phase 1–2)
- [x] RolloutCodec + test round-trip (giải nén → nén → giải nén giống nhau)
- [x] CodexScanner (`list --agent codex`): project = nhóm theo `cwd`, đếm thread và thread con
- [x] CodexExporter + thu thập thread con theo spawn_edges
- [x] CodexImporter theo tập ghi tối thiểu của Phase 04
- [x] Test kịch bản A–G, J của Phase 03 phiên bản Codex trên sandbox
- [ ] Test runtime thật: export ở máy công ty, import ở máy nhà, mở Codex app, thread hiện đúng project và resume được

## Success Criteria
- Giống Phase 02/03: thread có sẵn ở máy đích giữ nguyên, import 2 lần cho kết quả giống nhau, không còn path nguồn trong các field đã map.
- Codex app ở máy đích hiện thread trong đúng project, mở được lịch sử và chat tiếp được (Giang test tay).

## Risk
- Codex là bản alpha, thay đổi schema thường xuyên → giới hạn version, từ chối ghi khi gặp version lạ.
- App MS Store có thể không đọc được sandbox → phần test runtime chỉ làm được trên dữ liệu thật, sau khi đã backup đầy đủ (Giang quyết).

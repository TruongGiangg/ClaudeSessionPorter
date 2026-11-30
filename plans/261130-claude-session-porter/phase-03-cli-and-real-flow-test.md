# Phase 03 — CLI + test luồng thật

## Overview
- Priority: cao
- Status: Pending
- Bọc Core thành CLI, test bằng dữ liệu thật trên **bản sao** (không đụng `.claude` thật cho tới bước cuối).

## Lệnh CLI
```
csp list [--claude-dir <path>]
csp list-buckets [--desktop-dir <path>]
csp export --project <path> [--sessions id1,id2] --out <file.zip>
csp import --package <file.zip> --target <project path mới>
           [--map "<old>=><new>"]... [--bucket idA/idB]
           [--conflict skip|copy] [--create-desktop-entries]
           [--apply] [--force] [--allow-unknown-version]
           [--claude-dir <path>] [--desktop-dir <path>]
csp verify --project <path>     # mọi cwd / desktop entry trỏ đúng folder tồn tại
```
- Không cần thư viện parse tham số ngoài; nếu dùng thì `System.CommandLine`.
- Exit code: 0 ok, 1 lỗi người dùng/dữ liệu, 2 lỗi không mong đợi (log stack trace vào `%LOCALAPPDATA%\ClaudeSessionPorter\logs`).
- Output dry-run / apply: bảng `Session | Title | Action | Lines(local→pkg)`.

## Kịch bản test (bắt buộc pass trước khi dùng thật)
Chuẩn bị: copy `%USERPROFILE%\.claude\projects\<1 project nhỏ>` + `file-history` liên quan + `claude-code-sessions` vào `%TEMP%\csp-sandbox\machineA` / `machineB`, chạy với `--claude-dir` / `--desktop-dir` trỏ vào sandbox.

| # | Kịch bản | Kỳ vọng |
|---|---|---|
| A | Máy B chưa có project; import với `--target D:\X` | Tất cả `ADDED`; folder encode đúng; `verify` sạch |
| B | Máy B đã có project + 2 session riêng; import package có 3 session khác | 3 `ADDED`, 2 session cũ sha256 không đổi |
| C | Session S có ở cả 2; máy A làm tiếp thêm dòng | `EXTENDED`, có backup |
| D | Session S có ở cả 2; máy B làm tiếp | `KEPT_LOCAL_NEWER`, file B không đổi |
| E | S rẽ nhánh 2 bên | `skip`: B không đổi. `copy`: có session mới UUID mới, sessionId mọi dòng đã đổi |
| F | Import lại cùng package | Toàn `UNCHANGED`, không tạo backup mới cần thiết |
| G | Memory khác nhau | File `.imported-…md` xuất hiện, file gốc không đổi |
| H | Đổi tài khoản cùng máy: export bucket 1, import `--bucket` 2, không map path | Entry Desktop mới ở bucket 2 |
| I | Claude đang chạy + `--apply` | Từ chối, exit 1 |
| J | Path ranh giới `E:\Prima` vs `E:\Prima2` | Chỉ cái đúng bị đổi |

## Test runtime thật (Giang làm tay, sau khi A–J pass)
1. Máy công ty: `csp export` 1 project nhỏ.
2. Máy nhà: **đóng Claude**, `csp import … ` (dry-run) → xem bảng → `--apply`.
3. Mở app Claude Desktop: session có trong sidebar, mở được, resume chat tiếp được. Thử thêm `claude --resume` trong terminal ở folder project.
4. Thử `--create-desktop-entries` với 1 session tạo từ CLI → app có hiện không. Nếu không → ghi lại, tính năng này tắt.
5. Ghi kết quả vào `plans/reports/` (version Claude lúc test).

## Todo
- [ ] CLI commands + help
- [ ] Logging + exit codes
- [ ] Sandbox script tạo machineA/machineB từ dữ liệu thật
- [ ] Integration test A–J
- [ ] Test runtime thật (manual) + report

## Success Criteria
- `dotnet build` sạch, `dotnet test` xanh.
- Kịch bản A–J pass trên sandbox.
- Bước runtime thật 1–3 thành công ít nhất 1 project.

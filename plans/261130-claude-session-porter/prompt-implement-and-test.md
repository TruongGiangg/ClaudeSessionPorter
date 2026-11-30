# Prompt giao cho session triển khai

> Dành cho agent **Claude** (Phase 0–3, 6). Phân vai và vùng file sở hữu: xem `plan.md` mục "Phân vai".

---

Triển khai tool C# **ClaudeSessionPorter** theo plan có sẵn trong `plans/261130-claude-session-porter/`:
- `plan.md`: tổng quan + quyết định đã chốt
- `phase-01-core-discovery-and-export.md`
- `phase-02-import-merge-and-path-rewrite.md`
- `phase-03-cli-and-real-flow-test.md`

Đọc hết 4 file trước khi code. Làm tuần tự Phase 1 → 2 → 3, xong phase nào thì build + test phase đó, cập nhật checkbox Todo và Status trong file phase.

**Ràng buộc bắt buộc**
1. **Không bao giờ ghi/xoá trong `%USERPROFILE%\.claude` hoặc `%LOCALAPPDATA%\Claude-Data` thật.** Mọi test chạy trên sandbox `%TEMP%\csp-sandbox\` qua `--claude-dir` / `--desktop-dir`. Được phép **đọc** dữ liệu thật để tạo sandbox/fixture.
2. Merge **chỉ thêm / nối tiếp**, không xoá session có sẵn ở đích. Bảng quy tắc ở phase-02 là spec, phải có test cho từng dòng.
3. Rewrite đường dẫn chỉ ở các trường metadata đã liệt kê; dòng jsonl không đổi phải giữ nguyên byte.
4. Mặc định dry-run; ghi chỉ khi `--apply`; backup trước khi ghi; ghi atomic (`.tmp` + move).
5. .NET 8, `Nullable` enable, System.Text.Json; không thêm thư viện ngoài, trừ xUnit, (tuỳ chọn) System.CommandLine, CommunityToolkit.Mvvm (WPF) và các package Codex yêu cầu qua `codex-contract-requests.md`.
6. Fixture đưa vào repo phải được ẩn danh (thay nội dung message bằng text giả, giữ cấu trúc/field). Không commit dữ liệu chat thật.
7. Nếu gặp dữ liệu khác với mô tả trong phase-01 (field lạ, cấu trúc folder khác, version khác `2.1.330`): **dừng lại, báo cụ thể** (file, field, ví dụ) rồi đề xuất cách xử lý, không tự đoán.
8. Không tự commit git.

**Xong khi**
- `dotnet build` sạch, `dotnet test` xanh.
- Kịch bản A–J trong phase-03 pass trên sandbox; ghi kết quả vào `plans/reports/test-<yyMMdd>-flow.md` (gồm version Claude Code đang cài, output dry-run mẫu của kịch bản B và E).
- Liệt kê rõ phần nào mới chỉ verify trên sandbox, phần nào cần mình test runtime tay (mục "Test runtime thật" trong phase-03).

**Phạm vi:** Phase 0–3 rồi Phase 6 (Claude). Phase 4–5 do agent Codex làm song song — chỉ sửa file trong vùng sở hữu của Claude.
Core phải có sẵn API async + `IProgress<PorterProgress>` + `CancellationToken` theo hợp đồng trong `phase-06-wpf-desktop-app.md` (WPF sẽ dùng để hiện ProgressBar); CLI dùng cùng API và in tiến độ ra console.

Kết thúc báo theo format:
```
**Status:** DONE | DONE_WITH_CONCERNS | BLOCKED | NEEDS_CONTEXT
**Summary:** …
**Concerns/Blockers:** …
```

---

Phần Codex (Phase 4–5) giao cho agent Codex: xem [prompt-codex-agent.md](prompt-codex-agent.md) và `AGENTS.md` ở gốc repo.

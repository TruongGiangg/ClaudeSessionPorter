# Phase 07 — Xuất hội thoại ra Markdown (Claude ⇄ Codex)

- Status: Done (2026-11-30). Lõi + test + kiểm dữ liệu thật: Codex (`Core/Markdown/**`, báo cáo `plans/reports/codex-markdown-261130.md`). Tích hợp CLI + WPF: Claude.
- Mục đích: mang **ngữ cảnh** một session sang agent kia (dán/đính kèm file `.md`). Không phải chuyển session để resume, không ghi vào dữ liệu app nào.
- CLI: `csp markdown --agent claude|codex --project <path> --session <id> --out <file.md> [--include-tools] [--max-chars N] [--from-turn N] [--last-turns N] [--include-subagents] [--redact] [--summary [N]]`. Từ chối ghi đè file có sẵn. Đã chạy thật: session sniplite → 3 lượt, ~10 k ký tự, có cảnh báo che theo mẫu.
- WPF: trang Project & Export → bấm một dòng session → nút **Xuất Markdown…** (FlatButton cạnh nút Export chính) → hộp tuỳ chọn (che secret bật sẵn, tóm tắt bật sẵn, kết quả công cụ đầy đủ, N lượt cuối, giới hạn ký tự) → chọn nơi lưu → dialog tiến độ (huỷ được) → thông báo xanh kèm "Mở thư mục". Chạy thật hộp tuỳ chọn bằng app; chưa chạy hết luồng lưu file trong GUI.
- Hạn chế: che secret chỉ theo mẫu nên có thể sót; thinking/reasoning bị bỏ; kết quả công cụ cắt ~400 ký tự (trừ khi bật giữ đầy đủ).

# Claude Session Porter — Plan

Tool C# chuyển project + toàn bộ session Claude Code giữa các máy / tài khoản, **merge không xoá** session đã có ở máy đích.

## Mục tiêu
- Export 1 project (đường dẫn source) → 1 file `.zip` (package).
- Import package ở máy khác: map đường dẫn cũ → mới, ghi vào `~/.claude/projects` + danh sách session của app Desktop.
- Đổi tài khoản trên cùng máy: import vào "bucket" Desktop của tài khoản khác.
- Máy đích đã có project + session đang làm dở → **chỉ thêm / nối tiếp, không bao giờ xoá**.

## Quyết định đã chốt
| Mục | Chọn |
|---|---|
| Ngôn ngữ / runtime | C#, .NET 8 (Windows), System.Text.Json, System.IO.Compression |
| Giao diện | CLI trước (Phase 1–3) để test Core; sau đó WPF (Phase 6), cả hai dùng chung Core |
| UI không treo | Core API async + `IProgress<PorterProgress>` + `CancellationToken`; WPF hiện ProgressBar khi export/import |
| Định dạng Claude không có tài liệu | Chạy theo version: package có `formatVersion`; kiểm tra `version` Claude trong jsonl, version lạ → cảnh báo, cần `--allow-unknown-version` |
| Ngoài phạm vi | Source code, artifact/remote session/connector trên server, `history.jsonl` (lịch sử phím ↑), `.claude.json` trust |
| An toàn | Mặc định dry-run; chỉ ghi khi `--apply`; backup trước khi ghi; từ chối chạy khi Claude đang mở (trừ `--force`) |

## Phases
| # | Phase | Trạng thái |
|---|---|---|
| # | Phase | Người làm | Trạng thái |
|---|---|---|---|
| 0 | Scaffold solution + hợp đồng chung (`Core/Shared/Contracts`) | Claude | Done (2026-11-30) |
| 1 | [Core: discovery + export package](phase-01-core-discovery-and-export.md) | Claude | Done (2026-11-30) |
| 2 | [Import: path rewrite + merge không xoá](phase-02-import-merge-and-path-rewrite.md) | Claude | Done (2026-11-30) |
| 3 | [CLI + test luồng thật](phase-03-cli-and-real-flow-test.md) | Claude | Pending |
| 4 | [Codex: spike xác minh lưu trữ](phase-04-codex-storage-spike.md) | **Codex** | Pending — làm được ngay sau Phase 0 (độc lập) |
| 5 | [Codex: export / import](phase-05-codex-export-import.md) | **Codex** | Pending — sau report Phase 4 được Giang duyệt **và** Shared utilities (Phase 1–2) xong |
| 6 | [WPF desktop app](phase-06-wpf-desktop-app.md) (ProgressBar export/import, UI không treo) | Claude | Done phần Claude (2026-11-30) — chờ test tay; tab Codex mở khoá khi Phase 5 xong |

| 7 | [Xuất Markdown Claude ⇄ Codex](phase-07-markdown-handoff.md) | Codex (lõi) + Claude (CLI/WPF) | Done (2026-11-30) |

Mockup đã duyệt: `docs/session-porter/mockups/session-porter-main-window.html`; design: `docs/DESIGN.md` (chỉ theme VCI green).

## Phân vai (2 agent làm song song trên cùng repo)
| Agent | Sở hữu (chỉ agent này được sửa) | Prompt |
|---|---|---|
| **Claude** (Claude Code) | `src/ClaudeSessionPorter.Core/Shared/**`, `Core/Claude/**`, `src/ClaudeSessionPorter.Cli/**`, `src/ClaudeSessionPorter.App/**`, `tests/**/Shared/**`, `tests/**/Claude/**`, `docs/**`, các file solution/props, `plans/**` (trừ report Codex) | [prompt-implement-and-test.md](prompt-implement-and-test.md) |
| **Codex** (OpenAI Codex) | `src/ClaudeSessionPorter.Core/Codex/**`, `tests/ClaudeSessionPorter.Tests/Codex/**`, `tests/fixtures/codex/**`, `plans/reports/codex-*.md`, checkbox/Status trong phase-04/05 | [prompt-codex-agent.md](prompt-codex-agent.md) + `AGENTS.md` |

Quy tắc phối hợp:
- **Hợp đồng chung** = `Core/Shared/Contracts/*` (interface `IAgentPorter`, model, `PorterProgress`, `MergeAction`, `PackageManifest`). Claude sở hữu. Codex cần đổi → ghi đề xuất vào `plans/reports/codex-contract-requests.md`, không tự sửa.
- CLI/WPF chỉ gọi qua `IAgentPorter`; Codex chỉ cần implement `CodexPorter : IAgentPorter` là UI/CLI tự có tab Codex.
- Package NuGet riêng của Codex (`ZstdSharp.Port`, `Microsoft.Data.Sqlite`): Codex ghi yêu cầu, Claude thêm vào `Core.csproj` (tránh 2 bên cùng sửa csproj).
- Mỗi bên build + test toàn solution trước khi báo xong; không sửa/xoá test của bên kia.
- Git: Giang quyết định thời điểm commit; đề xuất mỗi agent làm trên branch riêng (`feat/claude-core-ui`, `feat/codex-porter`).

Codex (dữ liệu): chỉ chuyển giữa các máy (Codex tự xử lý đổi tài khoản). Dữ liệu Codex = rollout `.jsonl.zst` + 3 SQLite + state JSON của app → cần spike trước khi code import.

## Cấu trúc solution
```
ClaudeSessionPorter/
├── ClaudeSessionPorter.sln
├── src/ClaudeSessionPorter.Core/     # class library
│   ├── Shared/Contracts/             # IAgentPorter + model chung (Claude sở hữu)
│   ├── Shared/                       # PathMapper, merge prefix, backup, atomic write, process guard, package zip
│   ├── Claude/                       # ClaudePorter (Claude)
│   └── Codex/                        # CodexPorter (Codex)
├── src/ClaudeSessionPorter.Cli/      # console app: commands list/export/import/list-buckets/verify
├── src/ClaudeSessionPorter.App/      # WPF (Phase 6), MVVM, theme VciDesignSystem
└── tests/ClaudeSessionPorter.Tests/  # xUnit: Shared/, Claude/, Codex/ (+ tests/fixtures/<agent>/ ẩn danh)
```

## Dữ liệu nguồn (đã khảo sát thực tế 2026-11-30, Claude Code 2.1.330)
Xem chi tiết trong phase-01, mục "Key Insights".

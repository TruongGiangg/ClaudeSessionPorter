# Session Porter

[English](README.md) · **Tiếng Việt**

Công cụ Windows (C# / .NET 8) để **chuyển project và toàn bộ session của Claude Code / Codex** giữa các máy và giữa các tài khoản. Chuyển xong, session hiện trong Claude Desktop / CLI (và Codex) ở máy đích như đã làm tại chỗ.

![Cửa sổ chính](docs/images/main-window.vi.png)

- **Không bao giờ xoá session có sẵn.** Import chỉ thêm hoặc nối dài session; session local mới hơn luôn được giữ.
- **Dry-run mặc định**, backup trước khi ghi, ghi nguyên tử (`.tmp` + move), từ chối chạy khi Claude/Codex đang mở.
- Không gửi gì qua mạng, mọi thứ nằm trên đĩa của bạn.
- Chỉ chuyển dữ liệu chat/metadata. **Không** chuyển source code, artifact, remote session hay connector (nằm trên server).
- Nội dung chat không bị sửa đường dẫn; chỉ metadata (đường dẫn project, sidebar) được map sang máy mới.

## Cài đặt

Tải `SessionPorter-<version>-win-x64.msi` ở trang [Releases](https://github.com/TruongGiangg/ClaudeSessionPorter/releases) (self-contained, không cần cài .NET). Bộ cài có:

| File | Vai trò |
|---|---|
| `SessionPorter.exe` | Ứng dụng WPF |
| `csp.exe` | Công cụ dòng lệnh |

## Dùng giao diện

1. **Project & Export**: chọn tab Claude Code hoặc Codex, chọn project, tích các session muốn mang đi, bấm **Export** để tạo package `.cspkg.zip`.
2. **Import** (3 bước: *Chọn gói & đích → Xem trước → Kết quả*): chọn package, map đường dẫn project sang máy này và chọn tài khoản Claude Desktop đích, xem bảng kế hoạch dry-run (ADDED / UNCHANGED / EXTENDED / KEPT_LOCAL_NEWER / CONFLICT), rồi áp dụng. Có progress bar, huỷ được.
3. **Xuất Markdown…**: bấm một dòng session rồi bấm nút này để lấy ngữ cảnh chat dạng `.md` cho agent khác (Claude → Codex hoặc ngược lại). Chỉ là file ngữ cảnh, không resume được session.
4. **Cài đặt**: thư mục dữ liệu và backup của Claude Code, Claude Desktop, Codex (có báo đã tìm thấy hay chưa), ngôn ngữ giao diện, và thông tin phiên bản/tương thích.

![Cài đặt](docs/images/settings.vi.png)

> Package và file Markdown chứa toàn bộ nội dung chat, có thể có secret bạn từng dán. Không gửi lên dịch vụ công khai. Tuỳ chọn "Che khoá API / token" chỉ che theo mẫu nên có thể sót; hãy đọc lại trước khi chia sẻ.

## Dùng dòng lệnh

```powershell
csp list   [--agent claude|codex]
csp export [--agent claude|codex] --project <đường dẫn project> --out <file.cspkg.zip> [--sessions id1,id2]
csp import --package <file.cspkg.zip> --target <đường dẫn project ở máy này>
           [--map "<cũ>=><mới>"] [--conflict skip|copy] [--allow-unknown-version]
           [--backup-dir <path>] [--apply]
csp markdown --agent claude|codex --project <đường dẫn> --session <id> --out <file.md>
           [--include-tools] [--max-chars N] [--from-turn N] [--last-turns N]
           [--include-subagents] [--redact] [--summary [N]]
```

Import mặc định chỉ là dry-run; thêm `--apply` để ghi. Ví dụ chuyển một project từ máy công ty về nhà:

```powershell
# Máy công ty
csp export --project E:\Work\MyProject --out MyProject.cspkg.zip

# Máy nhà (xem trước, rồi áp dụng)
csp import --package MyProject.cspkg.zip --target D:\Dev\MyProject
csp import --package MyProject.cspkg.zip --target D:\Dev\MyProject --apply
```

## Phiên bản được hỗ trợ

- Claude Code: đã kiểm thử với 2.1.330; package từ bản mới hơn sẽ cảnh báo và cần `--allow-unknown-version`.
- Codex: kiểm tra phiên bản schema SQLite trước khi ghi.

## Phát triển

Yêu cầu: .NET SDK 8.0.421 (`global.json`).

```powershell
dotnet build ClaudeSessionPorter.sln
dotnet test  ClaudeSessionPorter.sln
```

Bộ cài MSI build bằng Advanced Installer: chạy `build-installer.cmd` (kết quả ở `installer/bin/`).

Cấu trúc:

```
src/ClaudeSessionPorter.Core   Logic: Shared, Claude, Codex, Markdown
src/ClaudeSessionPorter.Cli    csp.exe
src/ClaudeSessionPorter.App    WPF (theme VciDesignSystem)
tests/                         xUnit + fixture đã ẩn danh
docs/DESIGN.md                 Design system và mockup
plans/                         Kế hoạch, báo cáo review
```

Test ghi dữ liệu chỉ chạy trong sandbox dưới `%TEMP%`, không bao giờ ghi vào `~\.claude` hay `~\.codex` thật.

## Giấy phép

[MIT](LICENSE)

# Reddit drafts

Use the English or Vietnamese draft according to the community. Check that the community permits project posts before submitting.

Chọn bản tiếng Anh hoặc tiếng Việt phù hợp với cộng đồng. Đọc quy định về bài giới thiệu dự án trước khi đăng.

## r/ClaudeAI

### English

**Title** — I built a Windows tool to bring local Claude Code sessions to another PC

When you change PCs, you can clone the repo again and still need the old Claude Code discussion to pick up the work. I made a small desktop tool that exports selected sessions and previews the import against a different project path. It backs up the target before it writes and preserves newer local sessions.

The scope is local Claude Code sessions, with Codex support as well. Claude Code 2.1.330 is the tested version, and both agents use undocumented local formats. It's Windows x64 only, MIT licensed and independent. If you've moved PCs, what session details did you need to carry over?

https://github.com/TruongGiangg/ClaudeSessionPorter

### Tiếng Việt

**Tiêu đề** — Mình viết công cụ Windows để mang các phiên Claude Code sang máy khác

Sau khi đổi máy, bạn có thể clone lại repo ngay và vẫn cần cuộc trao đổi cũ để làm tiếp. Mình viết công cụ desktop giúp chọn phiên, xuất gói rồi xem trước kết quả import theo đường dẫn project ở máy đích. Công cụ sao lưu trước khi ghi và giữ phiên mới hơn ở đích.

Phạm vi là phiên Claude Code cục bộ, có thêm hỗ trợ Codex. Mình đã thử với Claude Code 2.1.330. Hai công cụ đều dùng định dạng cục bộ chưa có tài liệu chính thức. Dự án độc lập, giấy phép MIT, chạy trên Windows x64. Khi đổi máy, bạn thường cần mang theo phần nào của lịch sử phiên?

https://github.com/TruongGiangg/ClaudeSessionPorter

## r/ClaudeCode

### English

**Title** — Export selected Claude Code sessions and map them to a new Windows path

I built Session Porter to pick up work when the same repo is checked out in a different directory on another PC. Export the Claude Code sessions you need, set the destination project path, and preview which sessions will be added, extended or kept before applying. The CLI defaults to a dry run.

I've tested Claude Code 2.1.330. A newer storage layout may require an update because the format is undocumented. The tool is an independent Windows x64 project under MIT. If you report a format change, a version and a synthetic record are enough to start.

https://github.com/TruongGiangg/ClaudeSessionPorter

### Tiếng Việt

**Tiêu đề** — Xuất các phiên Claude Code cần dùng và chuyển sang đường dẫn mới trên Windows

Mình làm Session Porter để tiếp tục công việc khi cùng một repo nằm ở thư mục khác trên máy đích. Bạn xuất những phiên cần dùng, đặt đường dẫn project mới rồi xem trước phiên nào được thêm, nối dài hoặc giữ lại. CLI mặc định chỉ chạy xem trước.

Mình đã thử Claude Code 2.1.330. Khi cấu trúc lưu trữ thay đổi, công cụ có thể cần cập nhật vì định dạng này chưa có tài liệu chính thức. Đây là dự án độc lập cho Windows x64, giấy phép MIT. Nếu gặp thay đổi định dạng, bạn có thể gửi phiên bản và một bản ghi giả lập tối thiểu.

https://github.com/TruongGiangg/ClaudeSessionPorter

## r/dotnet

### English

**Title** — A .NET 8 WPF app and CLI for migrating local coding-agent sessions

I maintain Session Porter, a small Windows tool that packages local Claude Code and Codex session data. The WPF app and CLI share a C# core, which previews the merge, takes a backup and writes session files atomically. Codex also requires validating its SQLite schema. The build tests the file flows in temp directories with fixtures.

The project is Windows x64 and MIT licensed. Both formats are undocumented. The compatibility checks cover Claude Code 2.1.330 and a Codex app-server round trip with CLI 0.171.0-alpha.13.2 in a sandbox. I'd welcome feedback on showing merge conflicts clearly in both a CLI and a desktop UI.

https://github.com/TruongGiangg/ClaudeSessionPorter

### Tiếng Việt

**Tiêu đề** — Một app WPF và CLI .NET 8 để chuyển phiên coding agent cục bộ

Mình duy trì Session Porter, công cụ Windows đóng gói phiên Claude Code và Codex cục bộ. App WPF và CLI dùng chung phần xử lý C# để lập kế hoạch merge, sao lưu và ghi file phiên bằng thao tác thay thế nguyên tử. Với Codex, công cụ còn kiểm tra schema SQLite. Bộ test kiểm tra các luồng đọc và ghi bằng fixture trong thư mục tạm.

Dự án chạy trên Windows x64, giấy phép MIT. Cả hai định dạng đều chưa có tài liệu chính thức. Mình đã thử Claude Code 2.1.330 và chạy thử luồng Codex app-server với CLI 0.171.0-alpha.13.2 trong sandbox. Mình muốn nghe góp ý về cách trình bày xung đột merge để dễ hiểu trên cả CLI lẫn desktop.

https://github.com/TruongGiangg/ClaudeSessionPorter

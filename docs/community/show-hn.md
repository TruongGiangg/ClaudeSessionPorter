# Show HN drafts

## English

**Title** — Show HN: Session Porter – move local Claude Code and Codex sessions on Windows

**Link** — https://github.com/TruongGiangg/ClaudeSessionPorter

Cloning a repo on a new PC gets you the source. The local coding conversations you need to continue the work can still be on the old machine. I built Session Porter for that situation.

Pick a project and the local sessions you want to move, export a ZIP, then map the project to its path on the destination PC. The import previews what it will change and backs up existing session data before writing. It keeps newer local sessions. The same tool can also export a Markdown handoff for the other agent.

It's an independent MIT project built with .NET 8. The desktop app and CLI run on Windows x64. Source code, cloud sessions and connectors stay where they are. The tool reads undocumented formats. I tested Claude Code 2.1.330 and exercised Codex list, read and resume through app-server with Codex CLI 0.171.0-alpha.13.2 in a sandbox.

I'd like to hear which part of the dry-run output you'd want to inspect before applying an import.

## Tiếng Việt

**Tiêu đề** — Show HN: Session Porter – chuyển phiên Claude Code và Codex cục bộ trên Windows

**Link** — https://github.com/TruongGiangg/ClaudeSessionPorter

Khi đổi máy, bạn có thể clone lại repo, còn các cuộc trao đổi cục bộ cần dùng để làm tiếp có thể vẫn nằm ở máy cũ. Mình viết Session Porter cho tình huống đó.

Bạn chọn project và các phiên cục bộ cần chuyển, xuất ZIP rồi ánh xạ đường dẫn project trên máy đích. Công cụ cho xem trước thay đổi và sao lưu trước khi ghi. Phiên mới hơn trên máy đích được giữ lại. Bạn cũng có thể xuất một file Markdown để chuyển ngữ cảnh sang agent kia.

Đây là dự án độc lập, mã nguồn mở MIT, viết bằng .NET 8 cho Windows x64. Mã nguồn, phiên trên máy chủ và connector nằm ngoài phạm vi chuyển. Công cụ đọc định dạng nội bộ chưa có tài liệu chính thức. Mình đã thử Claude Code 2.1.330 và chạy luồng liệt kê, đọc, tiếp tục phiên Codex bằng app-server của Codex CLI 0.171.0-alpha.13.2 trong sandbox.

Mình muốn biết bạn cần thấy thông tin nào ở bước xem trước để quyết định áp dụng import.

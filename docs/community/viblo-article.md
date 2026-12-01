# Mất session Claude khi đổi máy – mình đã giải quyết thế nào

Khi chuyển sang máy khác, bạn có thể clone lại repo và mở project như cũ. Nếu phiên Claude Code đang làm dở vẫn nằm trên máy trước, bạn còn cần mang theo ngữ cảnh đã trao đổi, các hướng đã thử và lý do chọn cách triển khai hiện tại. Đó là bài toán mình giải quyết bằng Session Porter.

## Vì sao mình thêm bước xem trước

Đường dẫn project có thể đổi giữa hai máy. Máy đích cũng có thể đã chứa một bản của cùng phiên, thậm chí có thêm lượt trao đổi mới. Nếu chỉ chép đè các file, mình khó biết sẽ ảnh hưởng tới phiên nào.

Trong Session Porter, mình chọn project và đánh dấu các phiên cần chuyển để xuất gói `.cspkg.zip`. Ở máy đích, mình chọn thư mục project mới rồi xem trước kết quả gộp. Một phiên có thể được thêm, nối dài, giữ nguyên hoặc báo xung đột. Khi mình xác nhận áp dụng, công cụ sao lưu trước khi ghi và giữ lại phiên cục bộ nếu nó mới hơn.

## Phạm vi sử dụng

Dự án độc lập này chạy trên Windows x64 và dùng giấy phép MIT. Công cụ chuyển dữ liệu phiên cục bộ. Mã nguồn, phiên trên máy chủ và connector được quản lý riêng. Nếu chỉ muốn mang ngữ cảnh từ Claude Code sang Codex hoặc ngược lại, có thể xuất Markdown để đọc hoặc dán vào phiên mới.

Claude Code và Codex dùng định dạng lưu trữ nội bộ chưa có tài liệu chính thức. Mình đã thử Claude Code 2.1.330 và kiểm tra luồng liệt kê, đọc, tiếp tục phiên bằng app-server của Codex CLI 0.171.0-alpha.13.2 trong sandbox. Sau khi nâng cấp agent, hãy xem trước trên máy đích và đọc cảnh báo tương thích. Gói export có thể chứa cả thông tin nhạy cảm từng dán vào chat, nên giữ gói ở nơi riêng tư.

Mã nguồn và hướng dẫn sử dụng nằm trong [repo Session Porter](https://github.com/TruongGiangg/ClaudeSessionPorter).

# How I recovered my Claude Code session after switching PCs

After switching PCs, you can clone the repository and reopen the project. If the in-progress Claude Code session still lives on the old PC, the decisions, failed approaches and working context can stay there too. I built Session Porter to carry that local context to the new machine.

## Why I added an import preview

The project can live at a different path on the new machine. The destination may also have a copy of the same session with newer messages. Copying files over the destination gives me little visibility into which conversations will change.

With Session Porter, I select a project and export the sessions I need as a `.cspkg.zip`. On the destination PC, I choose the new project folder and preview the merge. The tool reports added, extended, unchanged and conflicting sessions. When I apply the plan, it backs up the target before writing and keeps newer local sessions.

## Where it works

Session Porter is an independent MIT project for Windows x64. It moves local session data. Source code, cloud sessions and connectors are managed separately. For handoff between Claude Code and Codex, it can export Markdown that I can read or paste into a new session.

Both agents use undocumented storage formats. I tested Claude Code 2.1.330 and checked list, read and resume through the app-server bundled with Codex CLI 0.171.0-alpha.13.2 in a sandbox. After updating an agent, review the destination preview and any compatibility warnings. Exported packages can include sensitive material pasted into chats, so keep them private.

The code and usage guide are in the [Session Porter repository](https://github.com/TruongGiangg/ClaudeSessionPorter).

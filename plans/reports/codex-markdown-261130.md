# Kiểm chứng xuất hội thoại ra Markdown

Chạy ngày 2026-11-30 trên bản build cuối với .NET SDK 8.0.421 trên Windows. Một trình kiểm tra tạm gọi `ClaudeMarkdownExporter` và `CodexMarkdownExporter` qua `IConversationMarkdownExporter`, với `MarkdownOptions(Redact: true, Summary: true)`. Trình kiểm tra đọc transcript nguồn bằng `FileAccess.Read` và `FileShare.ReadWrite | FileShare.Delete`, rồi so sánh SHA-256 của byte gốc trước và sau export.

## Dữ liệu nguồn đã xem

- Claude Code có một transcript JSONL 137 dòng. `message.content` có cả chuỗi và mảng. Mẫu có 2 lời người dùng, 6 block văn bản trợ lý, 6 block `thinking`, 19 cặp `tool_use`/`tool_result` và bản ghi `custom-title`.
- Codex có một rollout Zstandard 188 dòng. `event_msg.item_completed` chứa 2 `UserMessage` và 6 `AgentMessage`. Cả 8 đoạn văn bản này cũng hiện diện trong `response_item`. Ngoài ra `response_item` có văn bản ngữ cảnh gắn vai trò user và có 20 cặp `custom_tool_call`/`custom_tool_call_output`.

## Kết quả chạy thật

| Kiểm tra | Claude Code | Codex |
| --- | ---: | ---: |
| Lượt xuất | 2 | 2 |
| Kích thước | 15.196 byte | 20.939 byte |
| Ký tự do API báo, khớp file đọc lại | 13.880 | 19.480 |
| Khối kết quả công cụ đóng mở đủ, có code fence | 19 | 22 |
| Kết quả công cụ dài nhất sau rút gọn | 400 ký tự | 400 ký tự |
| Cảnh báo API | 1 | 1 |
| SHA-256 nguồn giữ nguyên | Đạt | Đạt |

Cả hai file đọc được dưới dạng UTF-8 không BOM, có tiêu đề, hướng dẫn chuyển ngữ cảnh, tóm tắt và hội thoại. Hai file đều có đúng hai tiêu đề người dùng và hai tiêu đề trợ lý. Trong phần hội thoại Codex, cả 6 đoạn trợ lý xuất hiện đúng một lần. File Codex có 8 dấu che `***`. Kiểm tra chuỗi đường dẫn home thực theo dạng Windows, dấu gạch chéo thuận và JSON escape đều cho kết quả vắng mặt trong hai file. Một cảnh báo mỗi file ghi rõ phạm vi các quy tắc che dữ liệu theo mẫu.

Mẫu Codex có 22 khối kết quả công cụ trên bản build cuối, tăng từ 20 khối sau khi parser giữ thêm những loại công cụ chỉ xuất hiện trong sự kiện gốc.

Đã chạy lại cả hai ca sau khi bổ sung kiểm tra thành phần đường dẫn có dấu cách cuối trên Windows. SHA-256 của hai file Markdown mới khớp với file mẫu được liên kết bên dưới. Hai file tạo trong lần chạy lại đã được dọn.

## File Markdown mẫu

- [claude-redacted-summary.md](C:/Users/giang/AppData/Local/Temp/csp-markdown-samples-xfkqdgwz.kby/claude-redacted-summary.md)
- [codex-redacted-summary.md](C:/Users/giang/AppData/Local/Temp/csp-markdown-samples-xfkqdgwz.kby/codex-redacted-summary.md)

Thư mục đầu ra có hai file Markdown và 0 file `.partial`. Mẫu dưới đây giữ các tiêu đề đã đọc lại từ đầu ra và dùng đoạn thay thế cho toàn bộ nội dung riêng tư.

```markdown
# [tiêu đề đã ẩn]
> Nguồn: [Claude Code hoặc Codex] · máy [đã ẩn] · project [đã ẩn]

## Hướng dẫn cho agent nhận ngữ cảnh
[nội dung đã ẩn]

## Tóm tắt nhanh
[nội dung đã ẩn]

## Hội thoại
### [1] Người dùng
[nội dung đã ẩn]

### [1] Trợ lý
[nội dung đã ẩn]

- Công cụ: [đã ẩn]
<details><summary>Kết quả công cụ: [đã ẩn]</summary>[kết quả đã ẩn]</details>
```

**Status:** DONE  
**Summary:** 2/2 ca runtime pass với transcript thật, đã đọc lại hai file Markdown và đối chiếu hash nguồn.  
**Concerns/Blockers:** `Redact` che theo mẫu khóa/token, nhãn thường gặp và đường dẫn home. File mẫu nằm trong thư mục tạm của máy và vẫn chứa nội dung hội thoại.

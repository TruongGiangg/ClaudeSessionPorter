# Xác minh import Codex bằng app-server

Chạy ngày 2026-11-30 với .NET SDK 8.0.421 và binary đi kèm Codex Desktop, `codex-cli 0.171.0-alpha.13.2`. Test gọi `CodexPorter` qua hợp đồng `IAgentPorter` và chạy app-server qua stdio với `CODEX_HOME` và `CODEX_SQLITE_HOME` riêng dưới `%TEMP%`. Dùng hai mẫu thật có rollout nén Zstandard gồm một thread độc lập và một cụm cha–con cùng workspace.

## Lệnh chạy lại

```powershell
$env:CSP_CODEX_RUNTIME = '1'
$env:CSP_CODEX_RUNTIME_EXECUTABLE = (Get-Command codex).Source
dotnet test tests/ClaudeSessionPorter.Tests/ClaudeSessionPorter.Tests.csproj --filter 'FullyQualifiedName~CodexRuntimeTests' --logger 'console;verbosity=detailed' --nologo
```

Mặc định test chọn một thread nhỏ trong `%USERPROFILE%\.codex`. Có thể đặt `CSP_CODEX_RUNTIME_SOURCE` trỏ vào bản sao nguồn, `CSP_CODEX_RUNTIME_THREAD` để chọn thread cha và `CSP_CODEX_RUNTIME_EXPECTED_TURNS` nếu biết số turn của thread đó. Để chạy ca cha–con, chọn thread có các con cùng workspace, rồi đặt `CSP_CODEX_RUNTIME_EXPECTED_CHILDREN` bằng số thread con trong cây. Bộ test mặc định bỏ qua ca này. [Test runtime](../../tests/ClaudeSessionPorter.Tests/Codex/CodexRuntimeTests.cs)

## Export và import thật trong sandbox

Ở lần chạy đầu, export từ home đang hoạt động dừng vì SQLite thay đổi trong khi chụp snapshot. Cả hai ca pass với bản sao tạm. Sau khi bổ sung khả năng chụp tiền tố WAL hợp lệ trong lúc Codex tiếp tục nối WAL, cả hai ca đều pass trực tiếp từ home thật đang hoạt động. Mọi thao tác với nguồn thật là đọc. [Đọc snapshot SQLite](../../src/ClaudeSessionPorter.Core/Codex/CodexThreadStore.cs)

Đã chạy lại cả hai ca với `--no-build` trên bản build cuối sau khi sửa thay thế rollout nguyên tử trên Windows. Hai ca đều pass và cho kết quả như bảng dưới.

| Kiểm tra | Thread độc lập | Cụm cha–con |
| --- | --- | --- |
| Export | 1 thread, 188 dòng rollout, package 275.336 byte. | 2 thread, 695 dòng rollout, package 1.616.993 byte. |
| SHA-256 các entry | Khớp. | Khớp. |
| Dry-run | `ADDED`. Một cảnh báo có workspace ngoài mapping. | Cả hai `ADDED`. Hai cảnh báo có workspace ngoài mapping. |
| Kiểm tra ghi sau dry-run | Danh sách file và SHA-256 trong home đích giữ nguyên. | Danh sách file và SHA-256 trong home đích giữ nguyên. |
| Apply | `ADDED`, tạo backup theo kế hoạch gồm ba file. | Cả hai `ADDED`, tạo backup theo kế hoạch gồm ba file. |
| Kiểm tra metadata sau apply | 0 trường cần map còn trỏ vào project nguồn. | 0 trường cần map còn trỏ vào project nguồn. |
| Dry-run lần hai | `UNCHANGED`. | Cả hai `UNCHANGED`. |

Dry-run lần hai diễn ra trước khi app-server mở và cập nhật rollout.

## App-server

| RPC | Thread độc lập | Cụm cha–con |
| --- | --- | --- |
| `thread/list` | Lọc theo `cwd` đích trả đúng thread. | Lọc theo `cwd` đích trả đúng thread cha. |
| `thread/read` trước resume | Đúng ID và `cwd`, 0 turn đã dựng. | Đúng ID và `cwd` của thread cha, 0 turn đã dựng. |
| `thread/resume` | Đúng ID và `cwd`, trả đủ 2 turn. | Đúng ID và `cwd` của thread cha, trả đủ 8 turn. |
| `thread/read` sau resume | Đọc đủ 2 turn. | Đọc đủ 8 turn của cha. Đọc thread con thấy đúng ID, `cwd` đích và liên kết cha trong cụm đã import. |
| `thread/read` sau khi khởi động lại app-server | Đọc đủ 2 turn. | Đọc đủ 8 turn của cha. |

Test chỉ gửi RPC cục bộ kể trên. Bản sao nguồn, home đích, package và backup chứa dữ liệu thật đều được dọn sau khi chạy.

**Status:** DONE  
**Summary:** Cả hai lần chạy runtime opt-in trực tiếp từ home thật đều pass. Thread độc lập và cụm cha–con đi qua export, dry-run và import. App-server resume được thread chính ở workspace đã map, đọc được lịch sử sau khi khởi động lại và nhận ra liên kết cha của thread con.  
**Concerns/Blockers:** Phần kiểm tra thủ công của Giang gồm sidebar, nhóm dự án, tên Desktop từ `session_index.jsonl`, `local_thread_catalog`, và resume rồi gửi turn thật.

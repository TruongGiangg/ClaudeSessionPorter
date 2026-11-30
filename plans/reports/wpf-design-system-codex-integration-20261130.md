# Kiểm tra tích hợp WPF Codex

Ngày 2026-11-30. Áp dụng [DESIGN.md](../../docs/DESIGN.md) cho các binding và trạng thái được sửa trong tab Project, Import và Cài đặt.

| Hạng mục | Kết quả | Bằng chứng |
| --- | --- | --- |
| Style và tài nguyên | PASS | Cảnh báo tiến trình dùng Alert hiện có. Trạng thái Cài đặt dùng Pill hiện có với tag từ ViewModel. Các binding dùng BoolToVisibility của App.xaml. [Import bước 2](../../src/ClaudeSessionPorter.App/Views/ImportStep2View.xaml) · [Cài đặt](../../src/ClaudeSessionPorter.App/Views/SettingsView.xaml) |
| Hiển thị theo agent và MVVM | PASS | Binding hiển thị đích của Codex và ẩn tùy chọn sidebar của Claude. Guard khóa Apply theo agent trong manifest. [ImportViewModel](../../src/ClaudeSessionPorter.App/ViewModels/ImportViewModel.cs) |
| Cấu hình và phiên làm việc | PASS | Host trả lại cùng porter cho dry-run và apply. Reload thay porter khi đổi đường dẫn. Cài đặt lỗi hiển thị trạng thái để người dùng sửa và vẫn mở được khu vực Claude. [PorterHost](../../src/ClaudeSessionPorter.App/Services/PorterHost.cs) |
| Kiểm tra WPF ngoài màn hình | PASS | 38 kiểm tra STA với dữ liệu ẩn danh trong TEMP, gồm project và footer, đích local, process guard, dry-run, apply, backup, kết quả và khôi phục sau CodexHome sai. Không có lỗi binding. |
| Build và test solution | PASS | 0 cảnh báo, 0 lỗi build. 120 test pass. Ca runtime opt-in giữ chế độ chạy riêng. |

Kiểm tra trên cửa sổ tương tác, sidebar Codex Desktop và gửi turn mới thuộc lượt thử GUI đã ghi trong Phase 05.

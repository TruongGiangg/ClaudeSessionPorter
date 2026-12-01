# Rà soát WPF cho Cài đặt và Import

Ngày 2026-12-01. Đối chiếu [DESIGN.md](../../docs/DESIGN.md) và mockup Cài đặt / Import đã được duyệt.

| Hạng mục | Kết quả | Bằng chứng |
| --- | --- | --- |
| Màu, chữ và khoảng cách | PASS | Các view dùng chung palette xanh, thang chữ Segoe UI và tài nguyên cho card, nút, viền và khoảng cách. [Theme WPF](../../src/ClaudeSessionPorter.App/Themes/VciDesignSystem.xaml#L612) |
| Bố cục Cài đặt | PASS | Bốn đường dẫn nằm cùng một cột, trạng thái trên từng dòng, ngôn ngữ và tương thích ở cột phải. Lưu chỉ khả dụng khi có thay đổi. [View](../../src/ClaudeSessionPorter.App/Views/SettingsView.xaml#L47) · [ViewModel](../../src/ClaudeSessionPorter.App/ViewModels/SettingsViewModel.cs#L54) |
| Bố cục Import | PASS | Tóm tắt gói ở đầu, hai cột ánh xạ và tùy chọn, rồi xem trước và kết quả. Mỗi bước có một nút chính ở chân trang. [Khung Import](../../src/ClaudeSessionPorter.App/Views/ImportView.xaml#L11) · [Chọn gói](../../src/ClaudeSessionPorter.App/Views/ImportStep1View.xaml#L10) |
| Trạng thái nhập | PASS | Có trạng thái trống, đang tải, gói lỗi, khóa khi agent đang chạy, lọc theo kết quả, thông báo sao lưu và cảnh báo nếu kiểm tra sau nhập cần chú ý. [Xem trước](../../src/ClaudeSessionPorter.App/Views/ImportStep2View.xaml#L10) · [Kết quả](../../src/ClaudeSessionPorter.App/Views/ImportStep3View.xaml#L10) |
| Bàn phím và bản dịch | PASS | Các điều khiển chọn và lọc được bổ sung chỉ báo focus và tên có thể đọc qua UI Automation. 79 khóa dùng trong năm view có đủ tiếng Anh và tiếng Việt. [Style focus](../../src/ClaudeSessionPorter.App/Themes/VciDesignSystem.xaml#L655) |
| Render và binding | PASS | 74 kiểm tra WPF STA ở hai ngôn ngữ bằng dữ liệu mẫu dưới `%TEMP%`. Đã xem ảnh render của hai tab, gồm cả đường dẫn dài, bảng xem trước và trạng thái kết quả. Vùng nội dung 922 × 615 DIP. Không có cảnh báo binding. |
| Build và test | PASS | Build Debug có 0 cảnh báo, 0 lỗi. `dotnet test ClaudeSessionPorter.sln --no-build` có 163 đạt, 0 lỗi, 1 bỏ qua. |

**Status:** DONE  
**Summary:** Đã triển khai mockup Cài đặt và Import vào ứng dụng WPF.  
**Concerns/Blockers:** Bài kiểm thử dùng phiên Codex thật là opt-in. Kiểm tra giao diện dùng host WPF ngoài màn hình và dữ liệu mẫu.

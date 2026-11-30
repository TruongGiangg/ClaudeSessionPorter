# Kiểm tra icon WPF và bộ cài

Ngày 2026-11-30. Áp dụng [DESIGN.md](../../docs/DESIGN.md) cho thay đổi icon của cửa sổ chính.

| Hạng mục | Kết quả | Bằng chứng |
| --- | --- | --- |
| Tài nguyên WPF | PASS | Cửa sổ dùng Pack URI đến ICO, không thêm thuộc tính màu, font hoặc spacing. [MainWindow.xaml](../../src/ClaudeSessionPorter.App/Views/MainWindow.xaml) |
| Icon Windows | PASS | ICO giữ alpha ở viền và có 9 kích thước từ 16 đến 256 px. Hai bản publish đều chứa các frame ICO. [ICO](../../assets/session-porter.ico) · [PNG](../../assets/session-porter.png) |
| Chỉnh ảnh | PASS | Dùng ImageGen tích hợp để sửa vùng tối trên nền xanh. Năm mẫu màu trong tile sau khi sửa có kênh xanh lá từ 77 đến 78 trên thang 255. |
| Bộ cài | PASS | Advanced Installer 21.2 build MSI x64 per-user, ProductVersion khớp AssemblyVersion. Hai luật nâng cấp được kiểm tra trong bảng MSI. Thử với MSI sandbox cho cả cài đè cùng phiên bản và nâng cấp lên bản mới. [Project Advanced Installer](../../installer/session-porter.aip) |
| Build headless | PASS | File CMD chạy được từ thư mục ngoài repo và thay MSI trùng version. Administrative extraction đối chiếu SHA-256 của EXE và DLL với payload publish. CLI đã giải nén chạy lệnh help thành công. [Build CMD](../../build-installer.cmd) |
| Solution | PASS | Build 0 lỗi, 0 cảnh báo. 120 test pass, 1 ca runtime opt-in chạy riêng. |

## Prompt chỉnh icon cuối

> Edit the attached original Session Porter icon as a targeted cleanup. Keep the exact same centered layout, deep forest-green rounded-square silhouette, white two overlapping chat bubbles and mint transfer arrow, crisp edges, relative scale, and genuinely transparent alpha outside the rounded square. Correct the unwanted black/dark blotch in the upper-right of the green tile and all mottled shading: replace the entire green tile fill, under the unchanged white symbols and mint arrow, with a single strictly uniform flat solid #0A5036. The top-right quadrant inside the rounded-square tile must have exactly the same uniform green as the top-left and bottom corners. No gradients, bloom, spots, shadows, texture, reflections, glow, rough edges, additions, logos, text, or watermark. Pixel-clean flat vector appearance suitable for a Windows icon at 16 px.

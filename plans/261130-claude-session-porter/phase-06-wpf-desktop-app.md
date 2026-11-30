# Phase 06 — WPF desktop app

## Context Links
- Mockup đã duyệt: [docs/session-porter/mockups/session-porter-main-window.html](../../docs/session-porter/mockups/session-porter-main-window.html)
- Design system: [docs/DESIGN.md](../../docs/DESIGN.md), chỉ một theme VciDesignSystem (green)
- Core API: phase-01, phase-02 (Claude); phase-05 (Codex)

## Overview
- Priority: cao (giao diện chính Giang dùng hằng ngày)
- Status: Done phần Claude (2026-11-30), chờ Giang test tay luồng Export/Import trong app. Tab Codex hiện "đang phát triển" cho tới khi `CodexPorter` có (nối ở `Services/PorterHost.Get`).
- Đã làm: `src/ClaudeSessionPorter.App` (exe `SessionPorter.exe`), theme `Themes/VciDesignSystem.xaml` theo DESIGN.md, MainWindow + 3 trang + ProgressDialog + ExportDoneDialog, Services (AppSettings, PorterHost, DialogService, AppLog, Format).
- Kiểm tra: build sạch; chạy app thật (đọc 24 project thật) và chụp 4 màn ở 150 % DPI; không có log lỗi. **Chưa chạy tại runtime:** dialog tiến độ, dialog export xong, Import bước 2–3 (không tự động hoá được hộp thoại chọn file của Windows).
- Review `plans/reports/review-251130-phase06-wpf.md`: đã sửa I1–I7 (checkbox chọn tất cả, khôi phục mặc định, timer dò process không bật hộp lỗi, khoá bước 1 khi đang dry-run — chặn import nhầm package, IsLoading kẹt khi đổi tab, lỗi IO lúc khởi động thành thông báo thân thiện, lưu Settings tải lại cả trang Import) + "Kiểm tra lại" dò process ngay, "Mở" backup dùng thư mục đang dùng. Còn mở (minor): dry-run chưa huỷ được, CTS chưa dispose, app chưa có test tự động.
- Báo cáo tuân thủ DESIGN.md: `plans/reports/wpf-design-system-session-porter-app-20261130.md` (21 PASS · 0 FAIL · 4 ASSUMPTION).
- WPF chỉ là lớp giao diện mỏng bọc Core. **Không** viết lại logic export/import/merge. CLI và WPF gọi cùng một Core.

## Key Insights
- Export/import đọc-ghi nhiều file (session có thể vài chục MB, Codex còn phải giải nén zstd). Nếu chạy trên UI thread thì cửa sổ bị "Not Responding". Mọi thao tác nặng chạy trên background Task, UI chỉ nhận báo cáo tiến độ.
- Giang yêu cầu có **ProgressBar khi import và export** để giao diện không bị treo (2026-11-30).

## Requirements
### Chức năng (theo mockup)
1. **Project & Export:** chọn Claude Code hoặc Codex, tìm kiếm, danh sách project, bảng session có checkbox (header là ô chọn tất cả 3 trạng thái), 4 ô số liệu. Nút `Export N session…` mở SaveFileDialog, sau đó mở **dialog tiến độ**, xong thì mở dialog "Đã tạo package".
2. **Import** theo 3 bước:
   - Bước 1: chọn package, xem manifest, chọn bucket, chọn cách xử lý rẽ nhánh, toggle tạo mục sidebar (thử nghiệm), map đường dẫn.
   - Bước 2: dry-run, gồm 5 ô số liệu bấm để lọc và bảng kế hoạch. Khoá nút Áp dụng khi Claude/Codex đang chạy.
   - Bấm Áp dụng thì mở **dialog tiến độ** (backup, ghi session, ghi mục sidebar, verify), xong chuyển sang bước 3.
   - Bước 3: kết quả, verify, đường dẫn backup.
3. **Cài đặt:** các thư mục dữ liệu, thư mục backup, toggle luôn dry-run, card **Phiên bản** (app, package format, version Claude/Codex đã test).
4. **Header:** chip trạng thái process Claude/Codex và nút kiểm tra lại. Tự làm mới mỗi 3 giây bằng `DispatcherTimer`; mỗi lần kiểm tra là một lệnh `Process.GetProcessesByName` nhẹ.
5. Danh sách project trống thì hiện empty state; đổi project thì hiện trạng thái đang tải của bảng; lỗi thì hiện Alert.

### Không chức năng
- **UI không bao giờ bị treo:** mọi lệnh gọi Core đều `await Task.Run(...)` hoặc dùng API async của Core. Cấm `.Result`/`.Wait()`.
- Tiến độ: Core báo qua `IProgress<PorterProgress>`. `Progress<T>` tạo trên UI thread nên tự marshal về Dispatcher. Core báo **tối đa khoảng 10 lần/giây** (throttle) để không làm nghẽn Dispatcher.
- Huỷ: `CancellationToken` truyền xuyên suốt.
  - Export: huỷ lúc nào cũng được, xoá file package đang tạo dở.
  - Import: chỉ huỷ được trong bước backup; khi đã bắt đầu ghi thì nút Huỷ bị vô hiệu hoá (tránh để dữ liệu dở dang).
- Đang chạy tác vụ thì khoá thanh điều hướng và nút footer, không cho chạy 2 tác vụ cùng lúc.
- Dùng đúng DESIGN.md: một file `Themes/VciDesignSystem.xaml`, không viết cứng hex/cỡ chữ/bo góc trong view. Build view bằng skill `wpf-design-system`.

## Architecture
```
src/ClaudeSessionPorter.App/            # WPF, net8.0-windows, <UseWPF>true</UseWPF>
├── App.xaml(.cs)                       # merge Themes/VciDesignSystem.xaml, khởi tạo services
├── Themes/VciDesignSystem.xaml         # tokens + styles theo DESIGN.md
├── Views/
│   ├── MainWindow.xaml                 # shell: header, nav rail, page host, footer
│   ├── ProjectsPage.xaml
│   ├── ImportPage.xaml                 # stepper + 3 bước
│   ├── SettingsPage.xaml
│   ├── ProgressDialog.xaml             # dialog tiến độ dùng chung cho export/import
│   └── ExportDoneDialog.xaml
├── ViewModels/
│   ├── MainViewModel.cs                # điều hướng, trạng thái process, IsBusy
│   ├── ProjectsViewModel.cs
│   ├── ImportViewModel.cs
│   ├── SettingsViewModel.cs
│   └── ProgressViewModel.cs            # Percent, StepLabel, CurrentFile, Steps, CanCancel
└── Services/
    ├── DialogService.cs                # Open/Save file, folder picker, show dialog
    └── ProcessMonitor.cs               # DispatcherTimer + ProcessGuard (Core)
```
- MVVM: `CommunityToolkit.Mvvm` (`ObservableObject`, `[RelayCommand]`, `AsyncRelayCommand` có sẵn `CancellationToken`).
- Cài đặt lưu ở `%LOCALAPPDATA%\ClaudeSessionPorter\settings.json`.

### Hợp đồng tiến độ với Core (Phase 01/02/05 phải cung cấp)
```csharp
public sealed record PorterProgress(
    int StepIndex, int StepCount, string StepLabel,
    int DoneFiles, int TotalFiles, string? CurrentFile,
    bool CanCancel);

Task<ExportResult> ExportAsync(ExportRequest req, IProgress<PorterProgress>? progress, CancellationToken ct);
Task<ImportPlan>   PlanImportAsync(ImportRequest req, IProgress<PorterProgress>? progress, CancellationToken ct);
Task<ImportResult> ApplyImportAsync(ImportPlan plan, IProgress<PorterProgress>? progress, CancellationToken ct);
```
- Các bước export: đọc session + sha256, chép memory + mục sidebar, nén zip, kiểm tra sha256.
- Các bước import: backup (`CanCancel = true`), đổi đường dẫn + ghi session, ghi mục sidebar, verify (`CanCancel = false`).
- Dry-run (`PlanImportAsync`) cũng chạy nền. Nhanh thì chỉ hiện ProgressBar dạng chạy liên tục ngay trong trang, không mở dialog.
- CLI dùng cùng API: in tiến độ ra console (`[2/4] Ghi session 3/8`).

## Related Code Files
- Tạo: `src/ClaudeSessionPorter.App/**` như cây trên, thêm vào `ClaudeSessionPorter.sln`.
- Sửa: Core thêm `PorterProgress` + các overload async có `IProgress`/`CancellationToken`, nếu Phase 01–02 chưa có.
- Không đụng: logic merge/rewrite trong Core.

## Implementation Steps
1. Tạo project WPF, reference Core, thêm CommunityToolkit.Mvvm.
2. Dựng `Themes/VciDesignSystem.xaml` từ DESIGN.md: Color, Brush, các brush màu nhạt tính sẵn, style cho mọi component trong DESIGN.md §5, gồm ProgressBar và step list.
3. MainWindow shell + điều hướng + ProcessMonitor.
4. ProjectsPage + ViewModel (load project bằng `Task.Run`, trạng thái đang tải / trống / lỗi).
5. ProgressDialog + ProgressViewModel dùng chung, nối vào Export.
6. ImportPage 3 bước + dry-run + Apply có dialog tiến độ.
7. SettingsPage + card Phiên bản (đọc từ assembly version + `KnownClaudeVersions`/Codex).
8. So từng màn với mockup (9 màn + 2 màn tiến độ) và chạy checklist của `wpf-design-system`.

## Todo
- [ ] Project App + theme dictionary
- [ ] Shell + điều hướng + ProcessMonitor
- [ ] ProjectsPage
- [ ] ProgressDialog (export/import)
- [ ] ImportPage 3 bước
- [ ] SettingsPage + Phiên bản
- [ ] Test thủ công trên sandbox (`--claude-dir` tương đương trong Settings)
- [ ] Report so sánh với mockup + checklist DESIGN.md

## Success Criteria
- Export 1 project khoảng 50 MB và import lại: cửa sổ vẫn kéo, di chuyển được, ProgressBar chạy đều, không có "Not Responding".
- Huỷ export xoá file dở. Huỷ import trong bước backup thì không ghi gì.
- Mọi màn khớp mockup và DESIGN.md (Giang duyệt bằng mắt).

## Risk Assessment
- Báo cáo tiến độ quá dày làm nghẽn UI → throttle trong Core.
- Đọc file khi Claude đang ghi → Core đã mở file với `FileShare.ReadWrite` (Phase 01).
- Exception trong Task nền → bắt ở ViewModel, hiện Alert thân thiện, ghi log đầy đủ vào `%LOCALAPPDATA%\ClaudeSessionPorter\logs`.

## Security Considerations
- Không hiện nội dung chat trong UI, chỉ hiện tiêu đề và metadata.
- Cảnh báo ở footer Export: package có thể chứa secret.

## Next Steps
- Sau khi xong Phase 05 thì mở khoá Import Codex trong UI.
- Đóng gói: self-contained single-file publish (`dotnet publish -r win-x64 -p:PublishSingleFile=true`).

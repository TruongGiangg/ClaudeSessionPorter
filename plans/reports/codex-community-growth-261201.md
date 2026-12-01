# Community growth phases 09–12

Ngày 2026-12-01. Thay đổi theo thứ tự trong [kế hoạch community growth](../261201-community-growth/plan.md).

| Pha | Thay đổi |
| --- | --- |
| 09 | [CI Windows](../../.github/workflows/ci.yml) build và test với SDK từ `global.json`. [Workflow release](../../.github/workflows/release.yml) đóng gói App và CLI self-contained theo tag ổn định `vMAJOR.MINOR.PATCH`, chuyển artifact theo ID và đính kèm ZIP vào GitHub Release. MSI vẫn được build và upload thủ công. |
| 10 | [CONTRIBUTING](../../CONTRIBUTING.md), [SECURITY](../../SECURITY.md), [CHANGELOG](../../CHANGELOG.md), ba [issue form](../../.github/ISSUE_TEMPLATE/) và các badge CI, release, MIT. Source công khai sớm nhất mang phiên bản 0.1.1, nên mục 0.1.0 ghi nhận giới hạn của lịch sử. |
| 11 | [Hướng dẫn cài](../../packaging/README.md), badge dẫn tới hướng dẫn portable, WinGet MSI, mẫu Scoop và script làm mới version, URL, SHA-256. ZIP chứa `SessionPorter.exe` ở gốc và `cli/csp.exe` trong thư mục riêng để giữ đầy đủ runtime và tài nguyên cho từng ứng dụng. |
| 12 | [Bản nháp song ngữ](../../docs/community/) cho Show HN, ba subreddit, X, LinkedIn, Viblo/blog, phản hồi issue Claude Code và kịch bản GIF 30 giây. |

## Workflow YAML và issue forms

Actionlint 1.7.12 kiểm tra cả hai workflow thành công. PyYAML đọc được cả ba issue form và kiểm tra cấu trúc trường bắt buộc. Review độc lập đã rà luồng phát hành lại, bản dịch CLI, yêu cầu schema WinGet và fixture dùng trong demo.

## Build và test

Bản Debug và Release đều build thành công với 0 warning và 0 error. Cả hai lượt `dotnet test` ghi nhận 148 pass, 0 fail và 1 skip. Test Codex runtime cần bật riêng nên được bỏ qua.

## Publish portable ZIP

Chạy bước PowerShell trong workflow với tag thử `v0.1.3` và thư mục runner dưới `%TEMP%`. Cả hai lệnh `dotnet publish` thành công. ZIP tạo ra có đúng tên và layout, đã giải nén, kiểm tra các file runtime và chạy `cli/csp.exe --help` với mã thoát 0.

## WinGet

`winget validate --manifest packaging/winget` pass với WinGet 1.30.310 và schema 1.28.0. Đã tải MSI công khai của `v0.1.3` để đối chiếu SHA-256. Chạy script lấy dữ liệu release ra thư mục tạm cho kết quả giống bộ YAML trong repo. Khi yêu cầu cả hai gói trên release hiện tại, script báo thiếu ZIP và dừng trước khi ghi.

## Scoop JSON và cài sandbox

JSON hợp lệ theo schema của Scoop 0.6.0. Đã chạy `scoop install` với bản manifest tạm trỏ tới ZIP vừa build qua loopback. Scoop kiểm tra SHA-256, giải nén, tạo shortcut và shim. Chạy shim `csp --help` trả mã 0. Lượt thử đầu thêm một mục PATH trỏ vào sandbox, và mục đó đã được gỡ. Lượt kiểm tra cuối chuyển shortcut vào thư mục tạm và chỉ đổi PATH của process Scoop.

## Luồng demo

Chạy kịch bản với CLI portable và fixture Claude đã ẩn danh. Xuất được một phiên, dry-run cho kết quả `Added` mà chưa ghi dữ liệu, sau đó áp dụng vào thư mục tạm và thấy đúng một phiên ở đích. Do Claude đang chạy, lượt thử apply dùng `--force` với cả hai thư mục data nằm dưới `%TEMP%`. Kịch bản quay yêu cầu đóng Claude trước.

**Status:** DONE_WITH_CONCERNS  
**Summary:** Hoàn thành các thay đổi trong repo cho pha 09–12. Đã xác minh local workflow, build/test, ZIP, WinGet, Scoop và luồng demo.  
**Concerns/Blockers:** Chưa có lượt CI GitHub trên PR và release thử từ tag trên fork. Bản công khai `v0.1.3` mới có MSI, nên [manifest Scoop](../../packaging/scoop/session-porter.json) cần refresh khi ZIP được đăng. WinGet mới chạy validate. Thử cài MSI bằng WinGet trong môi trường dùng một lần và gửi PR upstream thuộc bước phát hành. Các bài truyền thông vẫn là bản nháp.

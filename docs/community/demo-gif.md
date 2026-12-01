# 30-second Session Porter GIF

## Prepare off camera / Chuẩn bị ngoài khung hình

Use PowerShell 7 from the repository root. Set `$csp` to the full path of `csp.exe` from a release. This copies the anonymized [Claude transcript fixture](../../tests/fixtures/markdown/claude-transcript.jsonl) to an isolated source and uses a separate destination. Close Claude Code and Claude Desktop before recording.

Dùng PowerShell 7 ở thư mục gốc repo. Gán `$csp` bằng đường dẫn đầy đủ tới `csp.exe` trong bản phát hành. Bước này chép fixture Claude đã ẩn danh vào nguồn riêng và dùng một đích riêng. Đóng Claude Code và Claude Desktop trước khi quay.

```powershell
$demo = Join-Path $env:TEMP ('session-porter-demo-' + [guid]::NewGuid().ToString('N'))
$sourceProject = Join-Path $demo 'Demo-Source'
$targetProject = Join-Path $demo 'Demo-Target'
$sourceClaude = Join-Path $demo 'source-claude'
$targetClaude = Join-Path $demo 'target-claude'
$desktop = Join-Path $demo 'empty-desktop'
$package = Join-Path $demo 'demo.cspkg.zip'
$encoded = $sourceProject -creplace '[^A-Za-z0-9]', '-'
$transcripts = Join-Path $sourceClaude "projects/$encoded"
New-Item -ItemType Directory -Path $transcripts, $targetClaude, $desktop, $sourceProject, $targetProject | Out-Null

Get-Content tests/fixtures/markdown/claude-transcript.jsonl | Where-Object { $_.StartsWith('{') } | ForEach-Object {
    $record = $_ | ConvertFrom-Json
    if ($record.PSObject.Properties['cwd']) {
        $record.cwd = $sourceProject
        $record | Add-Member -NotePropertyName version -NotePropertyValue '2.1.330' -Force
    }
    $record | ConvertTo-Json -Depth 20 -Compress
} | Set-Content -Encoding utf8NoBOM (Join-Path $transcripts '11111111-abcd-4abc-8abc-000000000001.jsonl')

$exportArgs = @('--agent', 'claude', '--project', $sourceProject, '--out', $package,
    '--claude-dir', $sourceClaude, '--desktop-dir', $desktop)
$importArgs = @('--package', $package, '--target', $targetProject, '--claude-dir', $targetClaude,
    '--desktop-dir', $desktop, '--backup-dir', (Join-Path $demo 'backups'))
$listArgs = @('--agent', 'claude', '--claude-dir', $targetClaude, '--desktop-dir', $desktop)
```

## Record / Quay

Frame the terminal output closely. Hide the shell prompt, computer name and identifying paths. Add one language's captions to the GIF. Show the genuine command output after each cut.

Cắt khung hình sát phần kết quả. Che prompt, tên máy và các đường dẫn có thể nhận diện người dùng. Chọn phụ đề một ngôn ngữ rồi giữ kết quả thật của từng lệnh.

| Time / Thời gian | Command / Lệnh | English caption | Phụ đề tiếng Việt |
| --- | --- | --- | --- |
| 0–6s | `& $csp export @exportArgs` | Export one local session | Xuất một phiên cục bộ |
| 6–14s | `& $csp import @importArgs` | Preview the merge at the new path | Xem trước khi gộp vào đường dẫn mới |
| 14–23s | `& $csp import @importArgs --apply` | Apply the reviewed import | Áp dụng phương án vừa kiểm tra |
| 23–30s | `& $csp list @listArgs` | One session at the destination · Windows x64 | Một phiên ở máy đích · Windows x64 |

Caption for sharing / Mô tả khi chia sẻ

> Demonstration using an anonymized Claude Code fixture. Claude Code 2.1.330 was tested. Session Porter reads undocumented formats and runs on Windows x64.

> Bản demo dùng fixture Claude Code đã ẩn danh. Đã thử với Claude Code 2.1.330. Session Porter đọc định dạng nội bộ chưa có tài liệu chính thức và chạy trên Windows x64.

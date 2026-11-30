using System.IO;
using System.Reflection;
using ClaudeSessionPorter.App.Services;
using ClaudeSessionPorter.Core.Claude;
using ClaudeSessionPorter.Core.Shared.Contracts;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ClaudeSessionPorter.App.ViewModels;

/// <summary>Settings page: data folders, backup folder, tested versions.</summary>
public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly PorterHost _host;
    private readonly DialogService _dialogs;
    private readonly Func<Task> _onSaved;

    public SettingsViewModel(PorterHost host, DialogService dialogs, Func<Task> onSaved)
    {
        _host = host;
        _dialogs = dialogs;
        _onSaved = onSaved;
        LoadFromSettings();
    }

    [ObservableProperty]
    private string _claudeCliDir = "";

    [ObservableProperty]
    private string _claudeDesktopDir = "";

    [ObservableProperty]
    private string _codexHome = "";

    [ObservableProperty]
    private string _backupDir = "";

    [ObservableProperty]
    private string _cliStatus = "";

    [ObservableProperty]
    private string _cliStatusTag = "neutral";

    [ObservableProperty]
    private string _desktopStatus = "";

    [ObservableProperty]
    private string _desktopStatusTag = "neutral";

    [ObservableProperty]
    private string _claudeObserved = "";

    [ObservableProperty]
    private string _claudeImportText = "";

    [ObservableProperty]
    private string _claudeImportTag = "neutral";

    [ObservableProperty]
    private string? _message;

    public string AppVersion =>
        typeof(SettingsViewModel).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "0.0.0";

    public string PackageFormat => PackageManifest.CurrentFormatVersion.ToString();

    public string ClaudeTested => string.Join(", ", ClaudePorter.TestedVersions);

    [ObservableProperty]
    private string _codexStatus = "";

    [ObservableProperty]
    private string _codexStatusTag = "neutral";

    [ObservableProperty]
    private string? _codexStatusDetail;

    public async Task RefreshStatusAsync()
    {
        var paths = _host.Claude.Paths;
        try
        {
            // Same rule as the project list: a folder counts once it holds at least one transcript.
            var (projectCount, buckets) = await Task.Run(() => (
                Directory.Exists(paths.ProjectsDir)
                    ? Directory.EnumerateDirectories(paths.ProjectsDir).Count(d => Directory.EnumerateFiles(d, "*.jsonl").Any())
                    : -1,
                ClaudeDesktopStore.ListBuckets(paths).Count));
            CliStatus = projectCount < 0 ? "không tìm thấy" : $"tìm thấy · {projectCount} project";
            CliStatusTag = projectCount < 0 ? "error" : "added";
            DesktopStatus = buckets == 0 ? "không có bucket" : $"{buckets} tài khoản";
            DesktopStatusTag = buckets == 0 ? "conflict" : "added";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            CliStatus = DesktopStatus = "không đọc được";
            CliStatusTag = DesktopStatusTag = "error";
            AppLog.Error("Đọc trạng thái thư mục Claude", ex);
        }

        try
        {
            var status = await Task.Run(() => _host.Claude.GetEnvironmentStatusAsync(CancellationToken.None));
            ClaudeObserved = status.ObservedVersions.Count == 0 ? "—" : string.Join(", ", status.ObservedVersions);
            ClaudeImportText = status.ImportSupported ? "đã test · cho phép import" : status.Note ?? "chưa test";
            ClaudeImportTag = status.ImportSupported ? "added" : "conflict";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PorterException)
        {
            ClaudeObserved = "không đọc được";
            AppLog.Error("Đọc version Claude", ex);
        }

        if (_host.Codex is not { } porter)
        {
            (CodexStatus, CodexStatusTag) = ("cấu hình không hợp lệ", "error");
            CodexStatusDetail = _host.CodexConfigurationError;
            return;
        }

        try
        {
            var status = await porter.GetEnvironmentStatusAsync(CancellationToken.None);
            CodexStatusDetail = status.Note;
            (CodexStatus, CodexStatusTag) = status switch
            {
                { DataRootExists: false } => ("chưa có dữ liệu", "neutral"),
                { ImportSupported: true } => ("sẵn sàng", "added"),
                _ => ("cần kiểm tra phiên bản", "conflict"),
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PorterException)
        {
            (CodexStatus, CodexStatusTag) = ("không đọc được", "error");
            CodexStatusDetail = ex.Message;
            AppLog.Error("Đọc trạng thái Codex", ex);
        }
    }

    [RelayCommand]
    private void BrowseCli() => ClaudeCliDir = _dialogs.PickFolder("Thư mục Claude Code (.claude)", ClaudeCliDir) ?? ClaudeCliDir;

    [RelayCommand]
    private void BrowseDesktop() => ClaudeDesktopDir = _dialogs.PickFolder("Thư mục claude-code-sessions của Claude Desktop", ClaudeDesktopDir) ?? ClaudeDesktopDir;

    [RelayCommand]
    private void BrowseCodex() => CodexHome = _dialogs.PickFolder("CODEX_HOME", CodexHome) ?? CodexHome;

    [RelayCommand]
    private void BrowseBackup() => BackupDir = _dialogs.PickFolder("Thư mục backup", BackupDir) ?? BackupDir;

    [RelayCommand]
    private void OpenBackup()
    {
        // Open the folder in use (saved setting), not unsaved text from the box.
        var dir = _host.Claude.BackupDir;
        try
        {
            Directory.CreateDirectory(dir);
            DialogService.Reveal(dir);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Message = $"Không mở được thư mục backup: {ex.Message}";
        }
    }

    [RelayCommand]
    private Task SaveAsync() => SaveSettingsAsync(() =>
    {
        var detected = ClaudePaths.Detect();
        return new AppSettings
        {
            ClaudeCliDir = Same(ClaudeCliDir, detected.CliRoot) ? null : ClaudeCliDir,
            ClaudeDesktopDir = detected.DesktopSessionRoots.Any(r => Same(ClaudeDesktopDir, r)) ? null : ClaudeDesktopDir,
            CodexHome = Same(CodexHome, DefaultCodexHome) ? null : CodexHome,
            BackupDir = Same(BackupDir, Core.Shared.Packaging.BackupWriter.DefaultBackupDir) ? null : BackupDir,
        };
    });

    [RelayCommand]
    private Task ResetAsync() => SaveSettingsAsync(() => new AppSettings());

    private async Task SaveSettingsAsync(Func<AppSettings> getSettings)
    {
        try
        {
            _host.Save(getSettings());
            LoadFromSettings();
            Message = "Đã lưu. Danh sách project được tải lại.";
            await _onSaved();
            await RefreshStatusAsync();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PorterException)
        {
            Message = $"Không lưu được cài đặt: {ex.Message}";
            AppLog.Error("Lưu settings", ex);
        }
    }

    private void LoadFromSettings()
    {
        var paths = _host.Claude.Paths;
        ClaudeCliDir = paths.CliRoot;
        ClaudeDesktopDir = paths.DesktopSessionRoots.FirstOrDefault() ?? "";
        CodexHome = _host.CodexDataRoot;
        BackupDir = _host.Claude.BackupDir;
    }

    private static string DefaultCodexHome =>
        Environment.GetEnvironmentVariable("CODEX_HOME") is { } env && !string.IsNullOrWhiteSpace(env)
            ? env
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex");

    private static bool Same(string a, string b) => Core.Shared.PathText.AreEqual(a, b);
}

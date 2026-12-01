using System.IO;
using System.Reflection;
using ClaudeSessionPorter.App.Services;
using ClaudeSessionPorter.Core.Claude;
using ClaudeSessionPorter.Core.Shared.Contracts;
using ClaudeSessionPorter.Core.Shared.Localization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ClaudeSessionPorter.App.ViewModels;

/// <summary>One entry of the language picker; <see cref="Code"/> is the value stored in settings.</summary>
public sealed record LanguageOption(string Code, string Name);

/// <summary>Settings page: data folders, backup folder, language, tested versions.</summary>
public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly PorterHost _host;
    private readonly DialogService _dialogs;
    private readonly Func<Task> _onSaved;
    private (string Cli, string Desktop, string Codex, string Backup, LanguageOption Language) _savedValues;

    public SettingsViewModel(PorterHost host, DialogService dialogs, Func<Task> onSaved)
    {
        _host = host;
        _dialogs = dialogs;
        _onSaved = onSaved;
        LoadFromSettings();
    }

    /// <summary>Language choices; names are not translated except "Auto". Applied at the next app start.</summary>
    public IReadOnlyList<LanguageOption> Languages { get; } =
    [
        new(AppLanguage.Auto, AppText.Get("Settings_LanguageAuto")),
        new(AppLanguage.English, "English"),
        new(AppLanguage.Vietnamese, "Tiếng Việt"),
    ];

    [ObservableProperty]
    private LanguageOption _selectedLanguage = null!;

    [ObservableProperty]
    private string _claudeCliDir = "";

    [ObservableProperty]
    private string _claudeDesktopDir = "";

    [ObservableProperty]
    private string _codexHome = "";

    [ObservableProperty]
    private string _backupDir = "";

    private bool HasUnsavedChanges => (ClaudeCliDir, ClaudeDesktopDir, CodexHome, BackupDir, SelectedLanguage) != _savedValues;

    partial void OnSelectedLanguageChanged(LanguageOption value) => RefreshUnsavedChanges();

    partial void OnClaudeCliDirChanged(string value) => RefreshUnsavedChanges();

    partial void OnClaudeDesktopDirChanged(string value) => RefreshUnsavedChanges();

    partial void OnCodexHomeChanged(string value) => RefreshUnsavedChanges();

    partial void OnBackupDirChanged(string value) => RefreshUnsavedChanges();

    private void RefreshUnsavedChanges()
    {
        Message = HasUnsavedChanges ? AppText.Get("Settings_Pending") : null;
        SaveCommand.NotifyCanExecuteChanged();
    }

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
            CliStatus = projectCount < 0 ? AppText.Get("Settings_NotFound") : AppText.FormatCount("Settings_FoundProjects", projectCount);
            CliStatusTag = projectCount < 0 ? "error" : "added";
            DesktopStatus = buckets == 0 ? AppText.Get("Settings_NoBuckets") : AppText.FormatCount("Settings_Accounts", buckets);
            DesktopStatusTag = buckets == 0 ? "conflict" : "added";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            CliStatus = DesktopStatus = AppText.Get("Settings_Unreadable");
            CliStatusTag = DesktopStatusTag = "error";
            AppLog.Error("Read Claude folder status", ex);
        }

        try
        {
            var status = await Task.Run(() => _host.Claude.GetEnvironmentStatusAsync(CancellationToken.None));
            ClaudeObserved = status.ObservedVersions.Count == 0 ? "—" : string.Join(", ", status.ObservedVersions);
            ClaudeImportText = status.ImportSupported ? AppText.Get("Settings_TestedImportAllowed") : status.Note ?? AppText.Get("Settings_NotTested");
            ClaudeImportTag = status.ImportSupported ? "added" : "conflict";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PorterException)
        {
            ClaudeObserved = AppText.Get("Settings_Unreadable");
            AppLog.Error("Read Claude version", ex);
        }

        if (_host.Codex is not { } porter)
        {
            (CodexStatus, CodexStatusTag) = (AppText.Get("Settings_InvalidConfig"), "error");
            CodexStatusDetail = _host.CodexConfigurationError;
            return;
        }

        try
        {
            var status = await porter.GetEnvironmentStatusAsync(CancellationToken.None);
            CodexStatusDetail = status.Note;
            (CodexStatus, CodexStatusTag) = status switch
            {
                { DataRootExists: false } => (AppText.Get("Settings_NoData"), "neutral"),
                { ImportSupported: true } => (AppText.Get("Settings_Ready"), "added"),
                _ => (AppText.Get("Settings_CheckVersion"), "conflict"),
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PorterException)
        {
            (CodexStatus, CodexStatusTag) = (AppText.Get("Settings_Unreadable"), "error");
            CodexStatusDetail = ex.Message;
            AppLog.Error("Read Codex status", ex);
        }
    }

    [RelayCommand]
    private void BrowseCli() => ClaudeCliDir = _dialogs.PickFolder(AppText.Get("Settings_PickCliTitle"), ClaudeCliDir) ?? ClaudeCliDir;

    [RelayCommand]
    private void BrowseDesktop() => ClaudeDesktopDir = _dialogs.PickFolder(AppText.Get("Settings_PickDesktopTitle"), ClaudeDesktopDir) ?? ClaudeDesktopDir;

    [RelayCommand]
    private void BrowseCodex() => CodexHome = _dialogs.PickFolder("CODEX_HOME", CodexHome) ?? CodexHome;

    [RelayCommand]
    private void BrowseBackup() => BackupDir = _dialogs.PickFolder(AppText.Get("Settings_PickBackupTitle"), BackupDir) ?? BackupDir;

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
            Message = AppText.Format("Settings_OpenBackupFailed", ex.Message);
        }
    }

    [RelayCommand(CanExecute = nameof(HasUnsavedChanges))]
    private Task SaveAsync() => SaveSettingsAsync(() =>
    {
        var detected = ClaudePaths.Detect();
        return new AppSettings
        {
            ClaudeCliDir = Same(ClaudeCliDir, detected.CliRoot) ? null : ClaudeCliDir,
            ClaudeDesktopDir = Same(ClaudeDesktopDir, _savedValues.Desktop) ? _host.Settings.ClaudeDesktopDir : ClaudeDesktopDir,
            CodexHome = Same(CodexHome, DefaultCodexHome) ? null : CodexHome,
            BackupDir = Same(BackupDir, Core.Shared.Packaging.BackupWriter.DefaultBackupDir) ? null : BackupDir,
            Language = SelectedLanguage.Code == AppLanguage.Auto ? null : SelectedLanguage.Code,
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
            Message = AppText.Get("Settings_Saved");
            await _onSaved();
            await RefreshStatusAsync();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PorterException)
        {
            Message = AppText.Format("Settings_SaveFailed", ex.Message);
            AppLog.Error("Save settings", ex);
        }
    }

    private void LoadFromSettings()
    {
        var paths = _host.Claude.Paths;
        var language = Languages.FirstOrDefault(l => l.Code == _host.Settings.Language?.Trim().ToLowerInvariant()) ?? Languages[0];
        _savedValues = (paths.CliRoot, paths.DesktopSessionRoots.FirstOrDefault() ?? "", _host.CodexDataRoot, _host.Claude.BackupDir, language);
        (ClaudeCliDir, ClaudeDesktopDir, CodexHome, BackupDir, SelectedLanguage) = _savedValues;
        RefreshUnsavedChanges();
    }

    private static string DefaultCodexHome =>
        Environment.GetEnvironmentVariable("CODEX_HOME") is { } env && !string.IsNullOrWhiteSpace(env)
            ? env
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex");

    private static bool Same(string a, string b) => Core.Shared.PathText.AreEqual(a, b);
}

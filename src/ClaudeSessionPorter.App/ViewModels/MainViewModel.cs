using System.Windows.Threading;
using ClaudeSessionPorter.App.Services;
using ClaudeSessionPorter.Core.Shared.Contracts;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ClaudeSessionPorter.App.ViewModels;

/// <summary>Pages of the nav rail.</summary>
public enum AppPage
{
    Projects,
    Import,
    Settings,
}

/// <summary>Shell: navigation, running-agent chips, busy lock.</summary>
public sealed partial class MainViewModel : ObservableObject
{
    private readonly PorterHost _host;
    private readonly DispatcherTimer _processTimer;
    private int _busyCount;
    private bool _probing;

    public MainViewModel(PorterHost host, DialogService dialogs)
    {
        _host = host;
        Projects = new ProjectsViewModel(host, dialogs, BeginBusy);
        // "Recheck" probes the processes right now instead of reading the last timer value.
        Import = new ImportViewModel(host, dialogs, BeginBusy, RefreshImportAgent);
        Settings = new SettingsViewModel(host, dialogs, ReloadAfterSettingsAsync);
        _processTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        _processTimer.Tick += async (_, _) => await RefreshProcessesAsync();
    }

    public ProjectsViewModel Projects { get; }

    public ImportViewModel Import { get; }

    public SettingsViewModel Settings { get; }

    public string MachineName => Environment.MachineName;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsProjectsPage), nameof(IsImportPage), nameof(IsSettingsPage), nameof(CurrentPage))]
    private AppPage _page = AppPage.Projects;

    public object CurrentPage => Page switch
    {
        AppPage.Import => Import,
        AppPage.Settings => Settings,
        _ => Projects,
    };

    public bool IsProjectsPage
    {
        get => Page == AppPage.Projects;
        set
        {
            if (value)
            {
                Page = AppPage.Projects;
            }
        }
    }

    public bool IsImportPage
    {
        get => Page == AppPage.Import;
        set
        {
            if (value)
            {
                Page = AppPage.Import;
            }
        }
    }

    public bool IsSettingsPage
    {
        get => Page == AppPage.Settings;
        set
        {
            if (value)
            {
                Page = AppPage.Settings;
            }
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ClaudeChipTag), nameof(ClaudeChipText))]
    private bool _claudeRunning;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CodexChipTag), nameof(CodexChipText))]
    private bool _codexRunning;

    public string ClaudeChipTag => ClaudeRunning ? "on" : "off";

    public string ClaudeChipText => AppText.Get(ClaudeRunning ? "Chip_Running" : "Chip_Stopped");

    public string CodexChipTag => CodexRunning ? "on" : "off";

    public string CodexChipText => AppText.Get(CodexRunning ? "Chip_Running" : "Chip_Stopped");

    /// <summary>True while an export/import runs: navigation is locked.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanNavigate))]
    private bool _isBusy;

    public bool CanNavigate => !IsBusy;

    public async Task StartAsync()
    {
        await RefreshProcessesAsync();
        _processTimer.Start();
        await Task.WhenAll(Projects.LoadAsync(), Settings.RefreshStatusAsync(), Import.InitializeAsync());
    }

    [RelayCommand]
    private async Task RefreshProcessesAsync()
    {
        if (_probing)
        {
            return; // previous tick still running
        }

        _probing = true;
        try
        {
            var (claude, codex) = await Task.Run(() =>
                (_host.Claude.FindRunningProcesses().Count > 0, _host.Codex?.FindRunningProcesses().Count > 0));
            ClaudeRunning = claude;
            CodexRunning = codex;
            if (Import.IsStep2)
            {
                Import.AgentRunning = Import.Manifest?.Agent == AgentKind.Codex ? codex : claude;
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception
            or System.IO.IOException or UnauthorizedAccessException)
        {
            AppLog.Error("Process probe", ex); // a failed probe must never pop a dialog every 3 s
        }
        finally
        {
            _probing = false;
        }
    }

    private bool RefreshImportAgent(AgentKind agent)
    {
        var running = _host.Get(agent)?.FindRunningProcesses().Count > 0;
        if (agent == AgentKind.Codex)
        {
            CodexRunning = running;
        }
        else
        {
            ClaudeRunning = running;
        }

        return running;
    }

    /// <summary>After Settings saved: everything that cached paths or buckets reloads.</summary>
    private async Task ReloadAfterSettingsAsync()
    {
        if (Import.ResetCommand.CanExecute(null))
        {
            Import.ResetCommand.Execute(null);
        }

        await Task.WhenAll(Projects.LoadAsync(), Import.InitializeAsync());
    }

    private IDisposable BeginBusy()
    {
        _busyCount++;
        IsBusy = true;
        return new BusyToken(() =>
        {
            _busyCount--;
            IsBusy = _busyCount > 0;
        });
    }

    private sealed class BusyToken(Action release) : IDisposable
    {
        private Action? _release = release;

        public void Dispose()
        {
            _release?.Invoke();
            _release = null;
        }
    }
}

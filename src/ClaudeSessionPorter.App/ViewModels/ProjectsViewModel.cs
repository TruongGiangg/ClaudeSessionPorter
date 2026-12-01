using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows.Data;
using ClaudeSessionPorter.App.Services;
using ClaudeSessionPorter.Core.Markdown;
using ClaudeSessionPorter.Core.Shared;
using ClaudeSessionPorter.Core.Shared.Contracts;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ClaudeSessionPorter.App.ViewModels;

/// <summary>Project list entry.</summary>
public sealed class ProjectItemViewModel(ProjectInfo info, string unit)
{
    public ProjectInfo Info { get; } = info;

    public string Name => Info.Name;

    public string Path => Info.ProjectPath;

    public string Meta => $"{Format.Units(Info.Sessions.Count, unit)} · {Format.Ago(Info.LastActivity)}";
}

/// <summary>Session row with its export checkbox.</summary>
public sealed partial class SessionRowViewModel(SessionInfo info, AgentKind agent) : ObservableObject
{
    public SessionInfo Info { get; } = info;

    [ObservableProperty]
    private bool _isChecked = true;

    public string Title => Info.Title;

    public string Updated => Format.DateTime(Info.LastActivity);

    public string Lines => Format.Number(Info.LineCount);

    public string Children => Info.ChildCount == 0 ? "—" : Info.ChildCount.ToString();

    public bool HasChildren => Info.ChildCount > 0;

    /// <summary>Claude: sidebar pill; Codex: model name.</summary>
    public string LastColumnText => agent == AgentKind.Claude ? (Info.HasDesktopEntry == true ? AppText.Get("Projects_SidebarYes") : AppText.Get("Projects_CliOnly")) : string.IsNullOrWhiteSpace(Info.Model) ? "—" : Info.Model;

    public string LastColumnTag => agent == AgentKind.Claude ? (Info.HasDesktopEntry == true ? "added" : "unchanged") : "neutral";
}

/// <summary>KPI tile (label + value).</summary>
public sealed record KpiItem(string Label, string Value);

/// <summary>"Project &amp; Export" page: list projects of one agent, pick sessions, export with progress.</summary>
public sealed partial class ProjectsViewModel : ObservableObject
{
    private readonly PorterHost _host;
    private readonly DialogService _dialogs;
    private readonly Func<IDisposable> _busyScope;
    private CancellationTokenSource? _loadCts;

    public ProjectsViewModel(PorterHost host, DialogService dialogs, Func<IDisposable> busyScope)
    {
        _host = host;
        _dialogs = dialogs;
        _busyScope = busyScope;
        ProjectsView = CollectionViewSource.GetDefaultView(Projects);
        ProjectsView.Filter = o => o is ProjectItemViewModel p && Matches(p);
    }

    public ObservableCollection<ProjectItemViewModel> Projects { get; } = [];

    public ICollectionView ProjectsView { get; }

    public ObservableCollection<SessionRowViewModel> Sessions { get; } = [];

    public ObservableCollection<KpiItem> Kpis { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCodex), nameof(IsClaude), nameof(Unit), nameof(ChildColumnHeader), nameof(LastColumnHeader), nameof(SelectionBucket))]
    private AgentKind _agent = AgentKind.Claude;

    public bool IsCodex
    {
        get => Agent == AgentKind.Codex;
        set
        {
            if (value)
            {
                Agent = AgentKind.Codex;
            }
        }
    }

    public bool IsClaude
    {
        get => Agent == AgentKind.Claude;
        set
        {
            if (value)
            {
                Agent = AgentKind.Claude;
            }
        }
    }

    public string Unit => Agent == AgentKind.Claude ? "session" : "thread";

    public string ChildColumnHeader => Agent == AgentKind.Claude ? "Subagent" : AppText.Get("Projects_ChildThreads");

    public string LastColumnHeader => Agent == AgentKind.Claude ? "Sidebar app" : "Model";

    [ObservableProperty]
    private string _searchText = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection), nameof(SelectionBucket))]
    private ProjectItemViewModel? _selectedProject;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowContent))]
    private bool _isLoading;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowContent), nameof(IsEmpty))]
    private string? _emptyMessage;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string? _errorMessage;

    public bool IsEmpty => EmptyMessage is not null;

    public bool HasError => ErrorMessage is not null;

    [ObservableProperty]
    private string _listFooter = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ExportCommand))]
    private string _exportText = "Export…";

    public bool HasSelection => SelectedProject is not null;

    public bool ShowContent => !IsLoading && EmptyMessage is null;

    public string SelectionBucket => Agent == AgentKind.Claude ? "Claude Code" : "Codex · host local";

    /// <summary>Header checkbox: true = all, false = none, null = some.</summary>
    public bool? AllChecked
    {
        get => Sessions.Count == 0 ? false : Sessions.All(s => s.IsChecked) ? true : Sessions.Any(s => s.IsChecked) ? null : false;
        set
        {
            // Not three-state for the user: a click on "some" (null) or "none" checks all, on "all" clears all.
            var check = value == true;
            foreach (var s in Sessions)
            {
                s.IsChecked = check;
            }
        }
    }

    partial void OnSearchTextChanged(string value) => ProjectsView.Refresh();

    partial void OnAgentChanged(AgentKind value) => _ = LoadAsync();

    partial void OnSelectedProjectChanged(ProjectItemViewModel? value) => ShowSessions(value);

    [RelayCommand]
    public async Task LoadAsync()
    {
        _loadCts?.Cancel();
        _loadCts = new CancellationTokenSource();
        var ct = _loadCts.Token;
        ErrorMessage = null;
        EmptyMessage = null;
        Projects.Clear();
        ShowSessions(null);

        var porter = _host.Get(Agent);
        if (porter is null)
        {
            IsLoading = false; // a cancelled Claude load may have left it on
            EmptyMessage = Agent == AgentKind.Codex
                ? _host.CodexConfigurationError ?? AppText.Get("Common_CodexConfigError")
                : AppText.Get("Projects_AgentUnsupported");
            ListFooter = "";
            return;
        }

        var dataPath = porter.Agent == AgentKind.Codex ? _host.CodexDataRoot : _host.Claude.Paths.ProjectsDir;
        var agentName = porter.Agent == AgentKind.Codex ? "Codex" : "Claude Code";
        IsLoading = true;
        try
        {
            var projects = await Task.Run(() => porter.ListProjectsAsync(ct), ct);
            if (ct.IsCancellationRequested)
            {
                return;
            }

            foreach (var p in projects)
            {
                Projects.Add(new ProjectItemViewModel(p, Unit));
            }

            ListFooter = AppText.FormatCount("Projects_ListFooter", projects.Count, dataPath);
            if (projects.Count == 0)
            {
                EmptyMessage = Directory.Exists(dataPath)
                    ? AppText.Format("Projects_EmptyNoProjects", agentName)
                    : AppText.Format("Projects_EmptyNoFolder", dataPath);
            }

            SelectedProject = Projects.FirstOrDefault();
        }
        catch (OperationCanceledException)
        {
            // A newer load replaced this one.
        }
        catch (Exception ex) when (ex is PorterException or IOException or UnauthorizedAccessException)
        {
            ErrorMessage = ex.Message;
            AppLog.Error("List projects", ex);
        }
        finally
        {
            if (!ct.IsCancellationRequested)
            {
                IsLoading = false;
            }
        }
    }

    [RelayCommand(CanExecute = nameof(CanExport))]
    private async Task ExportAsync()
    {
        var project = SelectedProject;
        var porter = _host.Get(Agent);
        if (project is null || porter is null)
        {
            return;
        }

        var file = _dialogs.SaveFile(AppText.Get("Projects_SavePackageTitle"), $"{project.Name}-{DateTime.Now:yyyyMMdd-HHmm}.cspkg.zip", "Session Porter package (*.cspkg.zip)|*.cspkg.zip");
        if (file is null)
        {
            return;
        }

        var ids = Sessions.Where(s => s.IsChecked).Select(s => s.Info.Id).ToList();
        using var _ = _busyScope();
        ErrorMessage = null;
        try
        {
            var result = await _dialogs.RunWithProgressAsync(
                AppText.Get("Projects_ExportingTitle"),
                AppText.Get("Projects_ExportingNote"),
                (progress, ct) => porter.ExportAsync(new ExportRequest(project.Path, ids, file), progress, ct));
            _dialogs.ShowExportDone(new ExportDoneViewModel(result, Unit));
        }
        catch (OperationCanceledException)
        {
            ErrorMessage = null; // user cancelled; nothing left behind
        }
        catch (PorterException ex)
        {
            ErrorMessage = ex.Message;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            ErrorMessage = AppText.Format("Projects_ExportFailed", ex.Message);
            AppLog.Error($"Export {project.Path}", ex);
        }
    }

    private bool CanExport() => SelectedProject is not null && Sessions.Any(s => s.IsChecked);

    // ---------- Markdown hand-off (read-only export of the highlighted session) ----------
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ExportMarkdownCommand))]
    private SessionRowViewModel? _selectedSession;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNotice))]
    private string? _noticeMessage;

    private string? _noticePath;

    public bool HasNotice => NoticeMessage is not null;

    [RelayCommand(CanExecute = nameof(CanExportMarkdown))]
    private async Task ExportMarkdownAsync()
    {
        var project = SelectedProject;
        var session = SelectedSession;
        var exporter = _host.GetMarkdownExporter(Agent);
        if (project is null || session is null || exporter is null)
        {
            return;
        }

        var optionsVm = new MarkdownOptionsViewModel(session.Title, Agent);
        if (!_dialogs.ShowMarkdownOptions(optionsVm))
        {
            return;
        }

        var file = _dialogs.SaveFile(AppText.Get("Projects_SaveMarkdownTitle"), $"{SafeFileName(project.Name)}-{Format.ShortId(session.Info.Id)}.md", "Markdown (*.md)|*.md");
        if (file is null)
        {
            return;
        }

        using var _ = _busyScope();
        ErrorMessage = null;
        NoticeMessage = null;
        try
        {
            var request = new MarkdownExportRequest(project.Path, session.Info.Id, file, optionsVm.ToOptions());
            var result = await _dialogs.RunWithProgressAsync(
                AppText.Get("Projects_MdExportingTitle"),
                AppText.Get("Projects_MdExportingNote"),
                (progress, ct) => exporter.ExportAsync(request, progress, ct));
            _noticePath = result.OutputPath;
            NoticeMessage = AppText.Format("Projects_MdDone", result.OutputPath, AppText.FormatCount("Count_Turn", result.Turns), Format.Number(result.Characters))
                + (result.Warnings.Count > 0 ? "\n" + string.Join("\n", result.Warnings) : "");
        }
        catch (OperationCanceledException)
        {
            // user cancelled; nothing left behind
        }
        catch (PorterException ex)
        {
            ErrorMessage = ex.Message;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ErrorMessage = AppText.Format("Projects_MdFailed", ex.Message);
            AppLog.Error($"Markdown {project.Path}", ex);
        }
    }

    private bool CanExportMarkdown() => SelectedProject is not null && SelectedSession is not null;

    [RelayCommand]
    private void OpenNotice()
    {
        if (_noticePath is not null)
        {
            DialogService.Reveal(_noticePath);
        }
    }

    [RelayCommand]
    private void DismissNotice() => NoticeMessage = null;

    private static string SafeFileName(string name) =>
        string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));

    private void ShowSessions(ProjectItemViewModel? project)
    {
        foreach (var s in Sessions)
        {
            s.PropertyChanged -= OnSessionChanged;
        }

        Sessions.Clear();
        SelectedSession = null;
        NoticeMessage = null;
        foreach (var info in project?.Info.Sessions ?? [])
        {
            var row = new SessionRowViewModel(info, Agent);
            row.PropertyChanged += OnSessionChanged;
            Sessions.Add(row);
        }

        RefreshSelectionState();
    }

    private void OnSessionChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SessionRowViewModel.IsChecked))
        {
            RefreshSelectionState();
        }
    }

    private void RefreshSelectionState()
    {
        var picked = Sessions.Where(s => s.IsChecked).ToList();
        ExportText = picked.Count == 0 ? "Export…" : $"Export {Format.Units(picked.Count, Unit)}…";
        OnPropertyChanged(nameof(AllChecked));
        ExportCommand.NotifyCanExecuteChanged();

        Kpis.Clear();
        if (SelectedProject is { } p)
        {
            Kpis.Add(new KpiItem(Agent == AgentKind.Claude ? "Session" : "Thread", Format.Number(p.Info.Sessions.Count)));
            Kpis.Add(new KpiItem(AppText.Get("Projects_KpiSelected"), Format.Number(picked.Count)));
            Kpis.Add(new KpiItem(AppText.Get("Projects_KpiTotalLines"), Format.Number(picked.Sum(s => (long)s.Info.LineCount))));
            Kpis.Add(new KpiItem(AppText.Get("Projects_KpiSize"), Format.Bytes(p.Info.TotalBytes)));
        }
    }

    private bool Matches(ProjectItemViewModel p) =>
        string.IsNullOrWhiteSpace(SearchText)
        || p.Name.Contains(SearchText, StringComparison.OrdinalIgnoreCase)
        || PathText.Normalize(p.Path).Contains(SearchText.Trim(), StringComparison.OrdinalIgnoreCase);
}

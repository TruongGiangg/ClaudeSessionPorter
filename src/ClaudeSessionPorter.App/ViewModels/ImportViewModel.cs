using System.Collections.ObjectModel;
using System.IO;
using ClaudeSessionPorter.App.Services;
using ClaudeSessionPorter.Core.Claude;
using ClaudeSessionPorter.Core.Codex;
using ClaudeSessionPorter.Core.Shared.Contracts;
using ClaudeSessionPorter.Core.Shared.Packaging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ClaudeSessionPorter.App.ViewModels;

/// <summary>
/// Import wizard: 1) package + target, 2) dry-run plan, 3) result. Every Core call runs off the UI thread;
/// apply shows the progress dialog. Nothing is written before step 2's "Apply".
/// </summary>
public sealed partial class ImportViewModel : ObservableObject
{
    private readonly PorterHost _host;
    private readonly DialogService _dialogs;
    private readonly Func<IDisposable> _busyScope;
    private readonly Func<AgentKind, bool> _isAgentRunning;
    private ImportPlan? _plan;
    private PlanGroup? _filter;
    private int _targetLoadVersion;

    public ImportViewModel(PorterHost host, DialogService dialogs, Func<IDisposable> busyScope, Func<AgentKind, bool> isAgentRunning)
    {
        _host = host;
        _dialogs = dialogs;
        _busyScope = busyScope;
        _isAgentRunning = isAgentRunning;
    }

    // ---------- step state ----------
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsStep1), nameof(IsStep2), nameof(IsStep3), nameof(Steps), nameof(ShowSetup))]
    private int _step = 1;

    public bool IsStep1 => Step == 1;

    public bool IsStep2 => Step == 2;

    public bool IsStep3 => Step == 3;

    public IReadOnlyList<StepState> Steps =>
    [
        new("1", AppText.Get("Import_Step1Title"), Tag(1)),
        new("2", AppText.Get("Import_Step2Title"), Tag(2)),
        new("3", AppText.Get("Import_Step3Title"), Tag(3)),
    ];

    [ObservableProperty]
    private string? _errorMessage;

    /// <summary>True while a dry-run is computed: every input of step 1 is locked so the plan always matches what is shown.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIdle), nameof(ShowSetup))]
    [NotifyCanExecuteChangedFor(nameof(PlanCommand), nameof(ApplyCommand), nameof(ChoosePackageCommand), nameof(BrowseTargetCommand),
        nameof(AddMappingCommand), nameof(ResetCommand), nameof(BackCommand))]
    private bool _isWorking;

    public bool IsIdle => !IsWorking;

    public bool ShowSetup => IsStep1 && IsIdle;

    // ---------- step 1 ----------
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPackage))]
    [NotifyCanExecuteChangedFor(nameof(PlanCommand))]
    private PackageManifest? _manifest;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PackageName))]
    private string _packagePath = "";

    [ObservableProperty]
    private string _packageSize = "";

    public string PackageName => Path.GetFileName(PackagePath);

    public bool HasPackage => Manifest is not null;

    public bool IsCodexPackage => Manifest?.Agent == AgentKind.Codex;

    public bool ShowClaudeOptions => !IsCodexPackage;

    public string AgentText => IsCodexPackage ? "Codex" : "Claude Code";

    public string TargetLabel => AppText.Get(IsCodexPackage ? "Import_TargetLabelCodex" : "Import_TargetLabelClaude");

    public string ExportedAtText => Manifest is null ? "" : Manifest.ExportedAt.ToLocalTime().ToString("dd/MM/yyyy HH:mm");

    public string SessionCountText => Manifest is null ? "" : Format.Units(Manifest.Sessions.Count, IsCodexPackage ? "thread" : "session");

    public string VersionsText => Manifest is null ? "" : string.Join(", ", Manifest.AgentVersions);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowAllowUnknownVersion))]
    private bool _versionsTested = true;

    public bool ShowAllowUnknownVersion => IsCodexPackage || !VersionsTested;

    public ObservableCollection<ImportTarget> Targets { get; } = [];

    [ObservableProperty]
    private ImportTarget? _selectedTarget;

    [ObservableProperty]
    private bool _isCopyMode;

    [ObservableProperty]
    private bool _createDesktopEntries;

    [ObservableProperty]
    private bool _allowUnknownVersion;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(PlanCommand))]
    private string _targetProjectPath = "";

    [ObservableProperty]
    private string _targetStatus = "";

    public ObservableCollection<MappingRowViewModel> ExtraMappings { get; } = [];

    // ---------- step 2 ----------
    public ObservableCollection<PlanFilterViewModel> Filters { get; } = [];

    public ObservableCollection<PlanRowViewModel> Rows { get; } = [];

    public bool HasPlanFilter => _filter is not null;

    public string PlanCount => $"{Format.Number(Rows.Count)}/{Format.Number(_plan?.Sessions.Count ?? 0)}";

    public ObservableCollection<string> Warnings { get; } = [];

    public ObservableCollection<string> BlockingErrors { get; } = [];

    [ObservableProperty]
    private string _localProjectPath = "";

    [ObservableProperty]
    private string _untouchedText = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ApplyHint))]
    [NotifyCanExecuteChangedFor(nameof(ApplyCommand))]
    private bool _agentRunning;

    public string BackupDir => _host.Claude.BackupDir;

    public bool HasWarnings => Warnings.Count > 0;

    public bool HasBlockingErrors => BlockingErrors.Count > 0;

    public string RunningTitle => AppText.Format("Import_RunningTitle", AgentText);

    public string RunningInstructions => AppText.Get(IsCodexPackage ? "Import_RunningInstructionsCodex" : "Import_RunningInstructionsClaude");

    public string ApplyHint => AgentRunning
        ? AppText.Format("Import_ApplyHintRunning", AgentText)
        : _plan is null ? "" : AppText.FormatCount("Import_ApplyHintBackup", _plan.FilesToBackup.Count);

    // ---------- step 3 ----------
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasVerificationWarnings), nameof(ResultAlertTag))]
    [NotifyCanExecuteChangedFor(nameof(OpenBackupCommand))]
    private ImportResult? _result;

    public string ResultTitle => Result is null ? "" : AppText.Format("Import_ResultTitle", Result.LocalProjectPath);

    public bool HasVerificationWarnings => Result is { Verification: var verification } &&
        (verification.RemainingSourcePaths > 0 || verification.PreexistingSessionsIntact < verification.PreexistingSessionsTotal);

    public string ResultAlertTag => HasVerificationWarnings ? "warn" : "ok";

    public string ResultSummary => Result is null ? "" : string.Join(" · ",
        Result.Sessions.GroupBy(session => session.Action)
            .Select(group => (Row: new PlanRowViewModel(group.First()), Count: group.Count()))
            .OrderBy(item => item.Row.Group)
            .Select(item => $"{item.Row.ActionText}{(item.Row.ConflictOutcome is { } outcome ? $" {outcome}" : "")}: {Format.Number(item.Count)}"))
        + ". " + AppText.Get(HasVerificationWarnings ? "Import_VerificationWarning" : "Import_ResultNoDeleted");

    public string VerifyRemaining => Result is null ? "" : Format.Number(Result.Verification.RemainingSourcePaths);

    public string VerifyRemainingTag => Result?.Verification.RemainingSourcePaths == 0 ? "added" : "error";

    public string VerifyIntact => Result is null ? "" : $"{Result.Verification.PreexistingSessionsIntact} / {Result.Verification.PreexistingSessionsTotal}";

    public string VerifyIntactTag => Result is { } r && r.Verification.PreexistingSessionsIntact == r.Verification.PreexistingSessionsTotal ? "added" : "error";

    public string VerifyDesktop => Result is null ? "" : Format.Number(Result.DesktopEntriesCreated);

    public string VerifyMalformed => Result is null ? "" : Format.Number(Result.Verification.SkippedMalformedLines);

    public string BackupText => Result?.BackupPath ?? AppText.Get("Import_NoBackupNeeded");

    public string BackupSize => Result?.BackupPath is null ? "" : Format.Bytes(Result.BackupBytes);

    public string NextStepDesktop => AppText.Get(IsCodexPackage ? "Import_NextStepDesktopCodex" : "Import_NextStepDesktopClaude");

    public string NextStepTerminal => Result is null
        ? "" : AppText.Format("Import_NextStepTerminal", Result.LocalProjectPath, IsCodexPackage ? "codex resume" : "claude --resume");

    public string NextStepMissing => AppText.Get(IsCodexPackage ? "Import_NextStepMissingCodex" : "Import_NextStepMissingClaude");

    partial void OnResultChanged(ImportResult? value)
    {
        foreach (var name in new[] { nameof(ResultTitle), nameof(ResultSummary), nameof(VerifyRemaining), nameof(VerifyRemainingTag),
                     nameof(VerifyIntact), nameof(VerifyIntactTag), nameof(VerifyDesktop), nameof(VerifyMalformed), nameof(BackupText), nameof(BackupSize), nameof(NextStepTerminal) })
        {
            OnPropertyChanged(name);
        }
    }

    partial void OnManifestChanged(PackageManifest? value)
    {
        OnPropertyChanged(nameof(IsCodexPackage));
        OnPropertyChanged(nameof(ShowClaudeOptions));
        OnPropertyChanged(nameof(ShowAllowUnknownVersion));
        OnPropertyChanged(nameof(AgentText));
        OnPropertyChanged(nameof(TargetLabel));
        OnPropertyChanged(nameof(RunningTitle));
        OnPropertyChanged(nameof(RunningInstructions));
        OnPropertyChanged(nameof(ApplyHint));
        OnPropertyChanged(nameof(NextStepDesktop));
        OnPropertyChanged(nameof(NextStepTerminal));
        OnPropertyChanged(nameof(NextStepMissing));
        OnPropertyChanged(nameof(ExportedAtText));
        OnPropertyChanged(nameof(SessionCountText));
        OnPropertyChanged(nameof(VersionsText));
    }

    partial void OnTargetProjectPathChanged(string value) => TargetStatus = DescribeTarget(value);

    // ---------- commands ----------
    [RelayCommand(CanExecute = nameof(IsIdle))]
    private async Task ChoosePackageAsync()
    {
        var file = _dialogs.OpenFile(AppText.Get("Import_ChoosePackageTitle"), "Session Porter package (*.cspkg.zip)|*.cspkg.zip|Zip (*.zip)|*.zip");
        if (file is null)
        {
            return;
        }

        ErrorMessage = null;
        IsWorking = true;
        using var _ = _busyScope();
        try
        {
            var manifest = await Task.Run(() => PackageReader.ReadManifestAsync(file, CancellationToken.None));
            if (_host.Get(manifest.Agent) is not { } porter)
            {
                throw new PorterException(manifest.Agent == AgentKind.Codex
                    ? _host.CodexConfigurationError ?? AppText.Get("Common_CodexConfigError")
                    : AppText.Get("Import_PackageAgentUnsupported"));
            }

            manifest = await porter.ReadManifestAsync(file, CancellationToken.None);
            PackageSize = Format.Bytes(new FileInfo(file).Length);
            PackagePath = file;
            VersionsTested = manifest.Agent == AgentKind.Codex
                ? manifest.AgentVersions.All(version => CodexPorter.TestedVersions.Contains(version, StringComparer.Ordinal))
                : ClaudePorter.UntestedVersions(manifest.AgentVersions).Count == 0;
            IsCopyMode = false;
            CreateDesktopEntries = false;
            AllowUnknownVersion = false;
            ExtraMappings.Clear();
            TargetProjectPath = manifest.SourceProjectPath;
            Manifest = manifest;

            await LoadTargetsAsync(manifest.Agent);
        }
        catch (PorterException ex)
        {
            ErrorMessage = ex.Message;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ErrorMessage = AppText.Format("Import_ReadPackageFailed", ex.Message);
            AppLog.Error($"Read manifest {file}", ex);
        }
        finally
        {
            IsWorking = false;
        }
    }

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private void BrowseTarget()
    {
        if (_dialogs.PickFolder(AppText.Get("Import_PickProjectFolderTitle"), TargetProjectPath) is { } folder)
        {
            TargetProjectPath = folder;
        }
    }

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private void AddMapping() => ExtraMappings.Add(new MappingRowViewModel(row => ExtraMappings.Remove(row)));

    [RelayCommand(CanExecute = nameof(CanPlan))]
    private async Task PlanAsync()
    {
        if (Manifest is null || _host.Get(Manifest.Agent) is not { } porter)
        {
            return;
        }

        ErrorMessage = null;
        if (ExtraMappings.Any(mapping => !string.IsNullOrWhiteSpace(mapping.Source) && !string.IsNullOrWhiteSpace(mapping.Target) &&
            (!Path.IsPathFullyQualified(mapping.Source.Trim()) || !Path.IsPathFullyQualified(mapping.Target.Trim()))))
        {
            ErrorMessage = AppText.Get("Import_InvalidExtraMapping");
            return;
        }

        IsWorking = true;
        using var _ = _busyScope();
        try
        {
            var request = BuildRequest(Manifest);
            var plan = await Task.Run(() => porter.PlanImportAsync(request, null, CancellationToken.None));
            ShowPlan(plan);
            RefreshRunning();
            Step = 2;
        }
        catch (PorterException ex)
        {
            ErrorMessage = ex.Message;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            ErrorMessage = AppText.Format("Import_PlanFailed", ex.Message);
            AppLog.Error("Dry-run import", ex);
        }
        finally
        {
            IsWorking = false;
        }
    }

    private bool CanPlan() => !IsWorking && Manifest is not null && Path.IsPathFullyQualified(TargetProjectPath.Trim());

    [RelayCommand(CanExecute = nameof(CanApply))]
    private async Task ApplyAsync()
    {
        if (_plan is null || Manifest is null || _host.Get(Manifest.Agent) is not { } porter)
        {
            return;
        }

        ErrorMessage = null;
        var plan = _plan;
        using var _ = _busyScope();
        try
        {
            Result = await _dialogs.RunWithProgressAsync(
                AppText.Get("Import_ApplyingTitle"),
                AppText.Get("Import_ApplyingNote"),
                (progress, ct) => porter.ApplyImportAsync(plan, progress, ct));
            Step = 3;
        }
        catch (OperationCanceledException)
        {
            ErrorMessage = AppText.Get("Import_CancelledBeforeWrite");
        }
        catch (PorterException ex)
        {
            ErrorMessage = ex.Message;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            ErrorMessage = AppText.Format("Import_ApplyFailed", ex.Message);
            AppLog.Error("Apply import", ex);
        }
    }

    private bool CanApply() => !IsWorking && _plan is { CanApply: true } && !AgentRunning;

    [RelayCommand]
    private void RefreshRunning()
    {
        try
        {
            AgentRunning = _isAgentRunning(Manifest?.Agent ?? AgentKind.Claude);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            AppLog.Error("Process probe (Recheck)", ex);
        }

        OnPropertyChanged(nameof(ApplyHint));
    }

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private void Back() => Step = 1;

    [RelayCommand(CanExecute = nameof(IsIdle))]
    private void Reset()
    {
        _plan = null;
        _filter = null;
        _targetLoadVersion++;
        Manifest = null;
        Result = null;
        PackagePath = "";
        PackageSize = "";
        TargetProjectPath = "";
        ExtraMappings.Clear();
        Rows.Clear();
        OnPropertyChanged(nameof(PlanCount));
        ClearPlanFilterCommand.NotifyCanExecuteChanged();
        Filters.Clear();
        ErrorMessage = null;
        Step = 1;
        OnPropertyChanged(nameof(BackupDir)); // settings may have changed the backup folder
    }

    [RelayCommand(CanExecute = nameof(HasBackup))]
    private void OpenBackup()
    {
        if (Result?.BackupPath is { } p)
        {
            DialogService.Reveal(p);
        }
    }

    private bool HasBackup() => Result?.BackupPath is not null;

    private void ShowPlan(ImportPlan plan)
    {
        _plan = plan;
        _filter = null;
        LocalProjectPath = plan.LocalProjectPath;
        UntouchedText = AppText.FormatCount("Import_UntouchedText", plan.UntouchedLocalSessions);
        Warnings.Clear();
        foreach (var w in plan.Warnings)
        {
            Warnings.Add(w);
        }

        BlockingErrors.Clear();
        foreach (var e in plan.BlockingErrors)
        {
            BlockingErrors.Add(e);
        }

        var rows = plan.Sessions.Select(s => new PlanRowViewModel(s)).ToList();
        Filters.Clear();
        foreach (var g in Enum.GetValues<PlanGroup>())
        {
            Filters.Add(new PlanFilterViewModel(g, rows.Count(r => r.Group == g), plan.Request.ConflictMode == ConflictMode.Copy, ToggleFilter));
        }

        ApplyFilter(rows);
        ClearPlanFilterCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(HasWarnings));
        OnPropertyChanged(nameof(HasBlockingErrors));
        OnPropertyChanged(nameof(ApplyHint));
        ApplyCommand.NotifyCanExecuteChanged();
    }

    private void ToggleFilter(PlanGroup group) => SetPlanFilter(_filter == group ? null : group);

    [RelayCommand(CanExecute = nameof(HasPlanFilter))]
    private void ClearPlanFilter() => SetPlanFilter(null);

    private void SetPlanFilter(PlanGroup? group)
    {
        _filter = group;
        foreach (var f in Filters)
        {
            f.IsSelected = f.Group == _filter;
        }

        ApplyFilter(_plan?.Sessions.Select(s => new PlanRowViewModel(s)).ToList() ?? []);
        ClearPlanFilterCommand.NotifyCanExecuteChanged();
    }

    private void ApplyFilter(IReadOnlyList<PlanRowViewModel> rows)
    {
        Rows.Clear();
        foreach (var r in rows.Where(r => _filter is null || r.Group == _filter))
        {
            Rows.Add(r);
        }

        OnPropertyChanged(nameof(PlanCount));
    }

    private ImportRequest BuildRequest(PackageManifest manifest)
    {
        var mappings = new List<PathMapping> { new(manifest.SourceProjectPath, TargetProjectPath.Trim()) };
        mappings.AddRange(ExtraMappings
            .Where(m => !string.IsNullOrWhiteSpace(m.Source) && !string.IsNullOrWhiteSpace(m.Target))
            .Select(m => new PathMapping(m.Source.Trim(), m.Target.Trim())));
        return new ImportRequest(PackagePath, mappings, SelectedTarget?.Id,
            IsCopyMode ? ConflictMode.Copy : ConflictMode.Skip,
            manifest.Agent == AgentKind.Claude && CreateDesktopEntries, AllowUnknownVersion);
    }

    /// <summary>Fills the account combo before a package is picked (Claude buckets).</summary>
    public Task InitializeAsync() => LoadTargetsAsync(AgentKind.Claude);

    private async Task LoadTargetsAsync(AgentKind agent)
    {
        var loadVersion = ++_targetLoadVersion;
        Targets.Clear();
        SelectedTarget = null;
        if (_host.Get(agent) is not { } porter)
        {
            return;
        }

        try
        {
            var targets = await Task.Run(() => porter.ListImportTargetsAsync(CancellationToken.None));
            if (loadVersion != _targetLoadVersion)
            {
                return;
            }

            foreach (var t in targets)
            {
                Targets.Add(t);
            }

            SelectedTarget = Targets.FirstOrDefault();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PorterException)
        {
            if (loadVersion == _targetLoadVersion)
            {
                ErrorMessage = AppText.Format("Import_ReadTargetsFailed", AgentText, ex.Message);
            }

            AppLog.Error("List import targets", ex);
        }
    }

    private static string DescribeTarget(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return "";
        }

        path = path.Trim();
        if (!Path.IsPathFullyQualified(path))
        {
            return AppText.Get("Import_InvalidTargetPath");
        }

        return Directory.Exists(path)
            ? AppText.Get("Import_TargetExists")
            : AppText.Get("Import_TargetMissing");
    }

    private string Tag(int step) => step == Step ? "cur" : step < Step ? "done" : "todo";
}

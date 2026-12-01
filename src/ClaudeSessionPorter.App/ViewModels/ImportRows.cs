using ClaudeSessionPorter.App.Services;
using ClaudeSessionPorter.Core.Shared.Contracts;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ClaudeSessionPorter.App.ViewModels;

/// <summary>Merge actions grouped the way the UI shows them (copied and skipped conflicts share "Diverged").</summary>
public enum PlanGroup
{
    Added,
    Extended,
    Unchanged,
    Kept,
    Conflict,
}

/// <summary>One dry-run row.</summary>
public sealed class PlanRowViewModel(PlannedSessionAction action)
{
    public PlannedSessionAction Action { get; } = action;

    public string Title => Action.Title;

    public string ShortId => Format.ShortId(Action.SessionId) + "…";

    public PlanGroup Group => Action.Action switch
    {
        MergeAction.Added => PlanGroup.Added,
        MergeAction.Extended => PlanGroup.Extended,
        MergeAction.Unchanged => PlanGroup.Unchanged,
        MergeAction.KeptLocalNewer => PlanGroup.Kept,
        _ => PlanGroup.Conflict,
    };

    public string ActionText => ImportLabels.For(Group, Action.Action == MergeAction.ConflictCopied);

    /// <summary>Pill style tag.</summary>
    public string ActionTag => Group switch
    {
        PlanGroup.Added => "added",
        PlanGroup.Extended => "extended",
        PlanGroup.Unchanged => "unchanged",
        PlanGroup.Kept => "kept",
        _ => "conflict",
    };

    public string? ConflictOutcome => Action.Action switch
    {
        MergeAction.ConflictSkipped => AppText.Get("Plan_ConflictSkipped"),
        MergeAction.ConflictCopied => AppText.Get("Plan_ConflictCopied"),
        _ => null,
    };

    public string LinesText => $"{(Action.LocalLines is { } l ? Format.Number(l) : "—")} → {Format.Number(Action.PackageLines)}";

    public string Note => Action.Note ?? "";

    public bool IsMuted => Group == PlanGroup.Unchanged;
}

/// <summary>KPI tile that filters the plan grid.</summary>
public sealed partial class PlanFilterViewModel(PlanGroup group, int count, bool copyConflicts, Action<PlanGroup> toggle) : ObservableObject
{
    public PlanGroup Group { get; } = group;

    public string Label => ImportLabels.For(Group, copyConflicts);

    public string Value => Format.Number(count);

    [ObservableProperty]
    private bool _isSelected;

    [RelayCommand]
    private void Toggle() => toggle(Group);
}

/// <summary>Extra "old → new" path mapping row.</summary>
public sealed partial class MappingRowViewModel(Action<MappingRowViewModel> remove) : ObservableObject
{
    [ObservableProperty]
    private string _source = "";

    [ObservableProperty]
    private string _target = "";

    [RelayCommand]
    private void Remove() => remove(this);
}

/// <summary>Import step indicator state.</summary>
public sealed record StepState(string Number, string Label, string Tag);

/// <summary>Localized labels of the merge groups.</summary>
public static class ImportLabels
{
    public static string For(PlanGroup g, bool copyConflicts) => g switch
    {
        PlanGroup.Added => AppText.Get("Plan_Added"),
        PlanGroup.Extended => AppText.Get("Plan_Extended"),
        PlanGroup.Unchanged => AppText.Get("Plan_Unchanged"),
        PlanGroup.Kept => AppText.Get("Plan_Kept"),
        _ => AppText.Get(copyConflicts ? "Plan_Conflict" : "Plan_SkippedConflict"),
    };
}

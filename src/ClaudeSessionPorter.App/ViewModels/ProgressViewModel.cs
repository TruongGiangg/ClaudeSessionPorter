using System.Collections.ObjectModel;
using ClaudeSessionPorter.App.Services;
using ClaudeSessionPorter.Core.Shared.Contracts;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ClaudeSessionPorter.App.ViewModels;

/// <summary>One line of the progress step list. <see cref="State"/> = todo | cur | done (style Tag).</summary>
public sealed partial class ProgressStepItem : ObservableObject
{
    [ObservableProperty]
    private string _label = "";

    [ObservableProperty]
    private string _state = "todo";
}

/// <summary>
/// State of the export/import progress dialog. Fed by <see cref="Update"/> through a UI-thread
/// <c>Progress&lt;T&gt;</c>; the work itself runs on a background task.
/// </summary>
public sealed partial class ProgressViewModel : ObservableObject
{
    private readonly CancellationTokenSource _cts = new();

    public ProgressViewModel(string title, string note)
    {
        Title = title;
        Note = note;
    }

    public string Title { get; }

    public string Note { get; }

    public CancellationToken Token => _cts.Token;

    public ObservableCollection<ProgressStepItem> Steps { get; } = [];

    [ObservableProperty]
    private string _stepLabel = AppText.Get("Progress_Preparing");

    [ObservableProperty]
    private double _percent;

    [ObservableProperty]
    private string _currentFile = "—";

    [ObservableProperty]
    private string _countText = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CancelCommand))]
    private bool _canCancel = true;

    [ObservableProperty]
    private bool _isCancelling;

    public void Update(PorterProgress p)
    {
        while (Steps.Count < p.StepCount)
        {
            Steps.Add(new ProgressStepItem { Label = AppText.Format("Progress_StepN", Steps.Count + 1, p.StepCount) });
        }

        StepLabel = p.StepLabel;
        Percent = p.Percent;
        CurrentFile = string.IsNullOrEmpty(p.CurrentFile) ? "—" : p.CurrentFile;
        CountText = AppText.Format("Progress_FileCount", p.DoneFiles, p.TotalFiles);
        CanCancel = p.CanCancel && !IsCancelling;

        var finished = p.TotalFiles > 0 && p.DoneFiles >= p.TotalFiles;
        for (var i = 0; i < Steps.Count; i++)
        {
            if (i == p.StepIndex)
            {
                Steps[i].Label = p.StepLabel;
            }

            Steps[i].State = finished || i < p.StepIndex ? "done" : i == p.StepIndex ? "cur" : "todo";
        }
    }

    [RelayCommand(CanExecute = nameof(CanCancel))]
    private void Cancel()
    {
        IsCancelling = true;
        CanCancel = false;
        StepLabel = AppText.Get("Progress_Cancelling");
        _cts.Cancel();
    }
}

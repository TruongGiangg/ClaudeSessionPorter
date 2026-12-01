using ClaudeSessionPorter.App.Services;
using ClaudeSessionPorter.Core.Markdown;
using ClaudeSessionPorter.Core.Shared.Contracts;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ClaudeSessionPorter.App.ViewModels;

/// <summary>Options dialog of "Export Markdown". <see cref="Accepted"/> is set when the user continues.</summary>
public sealed partial class MarkdownOptionsViewModel : ObservableObject
{
    public MarkdownOptionsViewModel(string sessionTitle, AgentKind source)
    {
        SessionTitle = sessionTitle;
        Target = source == AgentKind.Claude ? "Codex" : "Claude Code";
    }

    public event Action? CloseRequested;

    public string SessionTitle { get; }

    /// <summary>Agent that will receive the Markdown.</summary>
    public string Target { get; }

    public bool Accepted { get; private set; }

    [ObservableProperty]
    private bool _redact = true;

    [ObservableProperty]
    private bool _summary = true;

    [ObservableProperty]
    private bool _includeTools;

    [ObservableProperty]
    private bool _limitToLastTurns;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsValid), nameof(ValidationMessage))]
    private string _lastTurnsText = "10";

    [ObservableProperty]
    private bool _limitLength;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsValid), nameof(ValidationMessage))]
    private string _maxCharsText = "60000";

    public bool IsValid => ValidationMessage is null;

    public string? ValidationMessage =>
        LimitToLastTurns && !IsPositive(LastTurnsText) ? AppText.Get("Markdown_ErrLastTurns")
        : LimitLength && !IsPositive(MaxCharsText) ? AppText.Get("Markdown_ErrMaxChars")
        : null;

    partial void OnLimitToLastTurnsChanged(bool value) => OnPropertyChanged(nameof(ValidationMessage));

    partial void OnLimitLengthChanged(bool value) => OnPropertyChanged(nameof(ValidationMessage));

    public MarkdownOptions ToOptions() => new(
        IncludeTools: IncludeTools,
        MaxChars: LimitLength ? int.Parse(MaxCharsText) : null,
        LastTurns: LimitToLastTurns ? int.Parse(LastTurnsText) : null,
        Redact: Redact,
        Summary: Summary);

    [RelayCommand]
    private void Continue()
    {
        if (!IsValid)
        {
            OnPropertyChanged(nameof(ValidationMessage));
            return;
        }

        Accepted = true;
        CloseRequested?.Invoke();
    }

    [RelayCommand]
    private void Cancel() => CloseRequested?.Invoke();

    private static bool IsPositive(string text) => int.TryParse(text, out var n) && n > 0;
}

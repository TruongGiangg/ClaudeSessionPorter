using ClaudeSessionPorter.App.Services;
using ClaudeSessionPorter.Core.Shared.Contracts;
using CommunityToolkit.Mvvm.Input;

namespace ClaudeSessionPorter.App.ViewModels;

/// <summary>"Package created" dialog content.</summary>
public sealed partial class ExportDoneViewModel
{
    public ExportDoneViewModel(ExportResult result, string unit)
    {
        PackagePath = result.PackagePath;
        ContentText = AppText.Format("ExportDone_ContentText", Format.Units(result.SessionCount, unit), AppText.FormatCount("Count_File", result.FileCount));
        SizeText = Format.Bytes(result.PackageBytes);
        Warnings = result.Warnings ?? [];
    }

    public event Action? CloseRequested;

    public string PackagePath { get; }

    public string ContentText { get; }

    public string SizeText { get; }

    public IReadOnlyList<string> Warnings { get; }

    public bool HasWarnings => Warnings.Count > 0;

    [RelayCommand]
    private void OpenFolder() => DialogService.Reveal(PackagePath);

    [RelayCommand]
    private void Close() => CloseRequested?.Invoke();
}

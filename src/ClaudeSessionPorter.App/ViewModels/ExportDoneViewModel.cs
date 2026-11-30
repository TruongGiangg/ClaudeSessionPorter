using ClaudeSessionPorter.App.Services;
using ClaudeSessionPorter.Core.Shared.Contracts;
using CommunityToolkit.Mvvm.Input;

namespace ClaudeSessionPorter.App.ViewModels;

/// <summary>"Đã tạo package" dialog content.</summary>
public sealed partial class ExportDoneViewModel
{
    public ExportDoneViewModel(ExportResult result, string unit)
    {
        PackagePath = result.PackagePath;
        ContentText = $"{result.SessionCount} {unit} · {result.FileCount} file";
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

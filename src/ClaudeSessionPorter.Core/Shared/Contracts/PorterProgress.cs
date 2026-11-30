namespace ClaudeSessionPorter.Core.Shared.Contracts;

/// <summary>
/// Progress snapshot reported by export/import. Report at most ~10 times per second.
/// Percent is file-count based so it moves evenly regardless of file sizes.
/// </summary>
/// <param name="StepIndex">Zero-based index of the current step.</param>
/// <param name="StepCount">Total number of steps of this operation.</param>
/// <param name="StepLabel">User-facing label of the current step.</param>
/// <param name="DoneFiles">Files completed so far across all steps.</param>
/// <param name="TotalFiles">Total files the operation will process.</param>
/// <param name="CurrentFile">File being processed (relative path or name), if any.</param>
/// <param name="CanCancel">False once an import has started writing.</param>
public sealed record PorterProgress(
    int StepIndex,
    int StepCount,
    string StepLabel,
    int DoneFiles,
    int TotalFiles,
    string? CurrentFile,
    bool CanCancel)
{
    public double Percent => TotalFiles <= 0 ? 0 : Math.Clamp(100.0 * DoneFiles / TotalFiles, 0, 100);
}

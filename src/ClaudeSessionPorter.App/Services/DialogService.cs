using System.Diagnostics;
using System.IO;
using System.Windows;
using ClaudeSessionPorter.App.ViewModels;
using ClaudeSessionPorter.App.Views;
using ClaudeSessionPorter.Core.Shared.Contracts;
using Microsoft.Win32;

namespace ClaudeSessionPorter.App.Services;

/// <summary>File pickers, the progress dialog and shell actions. Keeps Window APIs out of ViewModels.</summary>
public sealed class DialogService
{
    public string? SaveFile(string title, string defaultName, string filter)
    {
        var dlg = new SaveFileDialog { Title = title, FileName = defaultName, Filter = filter, AddExtension = true, OverwritePrompt = false };
        return Show(dlg) ? dlg.FileName : null;
    }

    public string? OpenFile(string title, string filter)
    {
        var dlg = new OpenFileDialog { Title = title, Filter = filter, CheckFileExists = true };
        return Show(dlg) ? dlg.FileName : null;
    }

    public string? PickFolder(string title, string? initial)
    {
        var dlg = new OpenFolderDialog { Title = title };
        if (!string.IsNullOrWhiteSpace(initial) && Directory.Exists(initial))
        {
            dlg.InitialDirectory = initial;
        }

        return Show(dlg) ? dlg.FolderName : null;
    }

    private static bool Show(CommonDialog dlg) => (Owner is { } owner ? dlg.ShowDialog(owner) : dlg.ShowDialog()) == true;

    /// <summary>
    /// Runs <paramref name="work"/> on a background task while a modal progress dialog shows its reports.
    /// The dialog closes itself when the work ends; exceptions (incl. cancellation) are re-thrown to the caller.
    /// </summary>
    public async Task<T> RunWithProgressAsync<T>(string title, string note, Func<IProgress<PorterProgress>, CancellationToken, Task<T>> work)
    {
        var vm = new ProgressViewModel(title, note);
        var dialog = new ProgressDialog { DataContext = vm, Owner = Owner };
        var progress = new Progress<PorterProgress>(vm.Update); // created on the UI thread → reports marshal back here
        Task<T>? task = null;

        dialog.Loaded += (_, _) => task = RunAsync();
        dialog.ShowDialog();
        return await (task ?? throw new InvalidOperationException("Progress dialog did not start the work."));

        async Task<T> RunAsync()
        {
            try
            {
                return await Task.Run(() => work(progress, vm.Token));
            }
            finally
            {
                dialog.AllowClose();
                dialog.Close();
            }
        }
    }

    /// <summary>Shows the Markdown options; true when the user chose to continue.</summary>
    public bool ShowMarkdownOptions(MarkdownOptionsViewModel vm)
    {
        var dialog = new MarkdownOptionsDialog { DataContext = vm, Owner = Owner };
        vm.CloseRequested += dialog.Close;
        dialog.ShowDialog();
        return vm.Accepted;
    }

    public void ShowExportDone(ExportDoneViewModel vm)
    {
        var dialog = new ExportDoneDialog { DataContext = vm, Owner = Owner };
        vm.CloseRequested += dialog.Close;
        dialog.ShowDialog();
    }

    /// <summary>Opens Explorer with the file selected, or the folder itself.</summary>
    public static void Reveal(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
            }
            else if (Directory.Exists(path))
            {
                Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
            }
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            AppLog.Error($"Không mở được Explorer cho {path}", ex);
        }
    }

    private static Window? Owner => Application.Current?.MainWindow is { IsLoaded: true } w ? w : null;
}

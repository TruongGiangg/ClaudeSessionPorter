using System.ComponentModel;
using System.Windows;
using ClaudeSessionPorter.App.ViewModels;

namespace ClaudeSessionPorter.App.Views;

/// <summary>
/// Modal progress window. It can only be closed by the work finishing (<see cref="AllowClose"/>);
/// the title-bar close button is routed to the ViewModel's cancel command.
/// </summary>
public partial class ProgressDialog : Window
{
    private bool _allowClose;

    public ProgressDialog()
    {
        InitializeComponent();
    }

    public void AllowClose() => _allowClose = true;

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_allowClose)
        {
            e.Cancel = true;
            if (DataContext is ProgressViewModel vm && vm.CancelCommand.CanExecute(null))
            {
                vm.CancelCommand.Execute(null);
            }
        }

        base.OnClosing(e);
    }
}

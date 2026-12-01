using System.Windows;
using System.Windows.Threading;
using ClaudeSessionPorter.App.Services;
using ClaudeSessionPorter.App.ViewModels;
using ClaudeSessionPorter.App.Views;
using ClaudeSessionPorter.Core.Shared.Localization;

namespace ClaudeSessionPorter.App;

/// <summary>Composition root: settings → porters → main window.</summary>
public partial class App : Application
{
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnUnhandled;

        var settings = AppSettings.Load();
        AppLanguage.Apply(settings.Language);
        var host = new PorterHost(settings);
        var main = new MainViewModel(host, new DialogService());
        var window = new MainWindow { DataContext = main };
        MainWindow = window;
        window.Show();
        await main.StartAsync();
    }

    private static void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        AppLog.Error("Lỗi không mong đợi", e.Exception);
        MessageBox.Show(
            $"Có lỗi không mong đợi. Chi tiết đã được ghi vào log:\n{AppLog.LogDir}\n\n{e.Exception.Message}",
            "Session Porter", MessageBoxButton.OK, MessageBoxImage.Error);
        e.Handled = true;
    }
}

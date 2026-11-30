using System.Windows;

namespace ClaudeSessionPorter.App.Views;

/// <summary>
/// Carries a DataContext into places outside the visual tree (DataGrid column headers).
/// Usage: <c>&lt;views:BindingProxy x:Key="Proxy" Data="{Binding}"/&gt;</c> then <c>{Binding Data.X, Source={StaticResource Proxy}}</c>.
/// </summary>
public sealed class BindingProxy : Freezable
{
    public static readonly DependencyProperty DataProperty =
        DependencyProperty.Register(nameof(Data), typeof(object), typeof(BindingProxy));

    public object? Data
    {
        get => GetValue(DataProperty);
        set => SetValue(DataProperty, value);
    }

    protected override Freezable CreateInstanceCore() => new BindingProxy();
}

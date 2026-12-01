using System.Windows.Markup;

namespace ClaudeSessionPorter.App.Services;

/// <summary>XAML text lookup: <c>Text="{svc:Loc Nav_Import}"</c>. Language is fixed at startup, so a one-time lookup is enough.</summary>
[MarkupExtensionReturnType(typeof(string))]
public sealed class LocExtension : MarkupExtension
{
    public LocExtension(string key) => Key = key;

    public string Key { get; set; }

    public override object ProvideValue(IServiceProvider serviceProvider) => AppText.Get(Key);
}

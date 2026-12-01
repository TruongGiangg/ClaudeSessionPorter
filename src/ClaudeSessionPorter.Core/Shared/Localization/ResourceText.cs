using System.Globalization;
using System.Reflection;
using System.Resources;

namespace ClaudeSessionPorter.Core.Shared.Localization;

/// <summary>
/// Looks up UI strings by key. Each assembly owns two resource files, <c>{baseName}En.resx</c> and
/// <c>{baseName}Vi.resx</c> (both embedded in the main assembly, so no satellite DLLs to deploy).
/// Falls back to English, then to the key itself, so a missing translation never crashes.
/// </summary>
public sealed class ResourceText
{
    private readonly ResourceManager _en;
    private readonly ResourceManager _vi;

    public ResourceText(string baseName, Assembly assembly)
    {
        _en = new ResourceManager(baseName + "En", assembly);
        _vi = new ResourceManager(baseName + "Vi", assembly);
    }

    public string Get(string key)
    {
        if (AppLanguage.Current == AppLanguage.Vietnamese && _vi.GetString(key, CultureInfo.InvariantCulture) is { } vi)
        {
            return vi;
        }

        return _en.GetString(key, CultureInfo.InvariantCulture) ?? key;
    }

    /// <summary>Formats a string with <c>{0}</c> placeholders using the current language's culture.</summary>
    public string Format(string key, params object?[] args) => string.Format(AppLanguage.Culture, Get(key), args);

    /// <summary>
    /// Like <see cref="Format"/> but for strings whose first argument is a count: when the count is 1 and the
    /// current language defines <c>{key}_One</c>, that singular form is used (English only; Vietnamese has no plural).
    /// </summary>
    public string FormatCount(string key, long count, params object?[] extraArgs)
    {
        var manager = AppLanguage.Current == AppLanguage.Vietnamese ? _vi : _en;
        var template = count == 1 ? manager.GetString(key + "_One", CultureInfo.InvariantCulture) : null;
        return string.Format(AppLanguage.Culture, template ?? Get(key), [count, .. extraArgs]);
    }
}

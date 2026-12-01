using System.Globalization;

namespace ClaudeSessionPorter.Core.Shared.Localization;

/// <summary>
/// The language used for every user-facing string. Supported: <c>en</c> (default) and <c>vi</c>.
/// Resolved once at startup from the user's setting; "auto" follows the Windows display language.
/// </summary>
public static class AppLanguage
{
    public const string English = "en";
    public const string Vietnamese = "vi";
    public const string Auto = "auto";

    /// <summary>Current language code, always <see cref="English"/> or <see cref="Vietnamese"/>.</summary>
    public static string Current { get; private set; } = Detect();

    /// <summary>Applies a setting value (<c>auto</c>, <c>en</c>, <c>vi</c>; null/unknown = auto) and returns the code in effect.</summary>
    public static string Apply(string? setting)
    {
        Current = setting?.Trim().ToLowerInvariant() switch
        {
            English => English,
            Vietnamese => Vietnamese,
            _ => Detect(),
        };
        return Current;
    }

    /// <summary>Windows display language: Vietnamese → <c>vi</c>, anything else → <c>en</c>.</summary>
    public static string Detect() =>
        CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.Equals(Vietnamese, StringComparison.OrdinalIgnoreCase)
            ? Vietnamese
            : English;

    /// <summary>Culture for number/date formatting that matches <see cref="Current"/>.</summary>
    public static CultureInfo Culture => CultureInfo.GetCultureInfo(Current == Vietnamese ? "vi-VN" : "en-US");
}

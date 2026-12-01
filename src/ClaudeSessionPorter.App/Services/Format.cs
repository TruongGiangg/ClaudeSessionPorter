using System.Globalization;
using ClaudeSessionPorter.Core.Shared.Localization;

namespace ClaudeSessionPorter.App.Services;

/// <summary>Display formatting shared by ViewModels (numbers and dates follow the UI language).</summary>
public static class Format
{
    private static CultureInfo Culture => AppLanguage.Culture;

    public static string Bytes(long bytes) => bytes switch
    {
        >= 1L << 30 => (bytes / (double)(1L << 30)).ToString("0.0", Culture) + " GB",
        >= 1L << 20 => (bytes / (double)(1L << 20)).ToString("0.0", Culture) + " MB",
        >= 1L << 10 => (bytes / (double)(1L << 10)).ToString("0", Culture) + " KB",
        _ => bytes + " B",
    };

    public static string Number(long n) => n.ToString("N0", Culture);

    public static string DateTime(DateTimeOffset t) => t.ToLocalTime().ToString("dd/MM HH:mm", Culture);

    public static string Ago(DateTimeOffset? t)
    {
        if (t is null)
        {
            return AppText.Get("Time_Never");
        }

        var span = DateTimeOffset.Now - t.Value;
        if (span.TotalMinutes < 1)
        {
            return AppText.Get("Time_JustNow");
        }

        if (span.TotalHours < 1)
        {
            return Count((int)span.TotalMinutes, "Time_OneMinuteAgo", "Time_MinutesAgo");
        }

        if (span.TotalDays < 1)
        {
            return Count((int)span.TotalHours, "Time_OneHourAgo", "Time_HoursAgo");
        }

        if (span.TotalDays < 2)
        {
            return AppText.Get("Time_Yesterday");
        }

        if (span.TotalDays < 7)
        {
            return AppText.Format("Time_DaysAgo", (int)span.TotalDays);
        }

        return span.TotalDays < 30
            ? Count((int)(span.TotalDays / 7), "Time_OneWeekAgo", "Time_WeeksAgo")
            : t.Value.ToLocalTime().ToString("dd/MM/yyyy", Culture);
    }

    /// <summary>"3 sessions" / "1 session" (English plural; Vietnamese has none). <paramref name="unit"/> is "session" or "thread".</summary>
    public static string Units(long n, string unit) => AppText.FormatCount(unit == "thread" ? "Count_Thread" : "Count_Session", n);

    public static string ShortId(string id) => id.Length > 8 ? id[..8] : id;

    private static string Count(int n, string oneKey, string manyKey) =>
        n == 1 ? AppText.Get(oneKey) : AppText.Format(manyKey, n);
}

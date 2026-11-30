using System.Globalization;

namespace ClaudeSessionPorter.App.Services;

/// <summary>Display formatting shared by ViewModels.</summary>
public static class Format
{
    private static readonly CultureInfo Vi = CultureInfo.GetCultureInfo("vi-VN");

    public static string Bytes(long bytes) => bytes switch
    {
        >= 1L << 30 => (bytes / (double)(1L << 30)).ToString("0.0", Vi) + " GB",
        >= 1L << 20 => (bytes / (double)(1L << 20)).ToString("0.0", Vi) + " MB",
        >= 1L << 10 => (bytes / (double)(1L << 10)).ToString("0", Vi) + " KB",
        _ => bytes + " B",
    };

    public static string Number(long n) => n.ToString("N0", Vi);

    public static string DateTime(DateTimeOffset t) => t.ToLocalTime().ToString("dd/MM HH:mm", Vi);

    public static string Ago(DateTimeOffset? t)
    {
        if (t is null)
        {
            return "chưa có hoạt động";
        }

        var span = DateTimeOffset.Now - t.Value;
        return span.TotalMinutes < 1 ? "vừa xong"
            : span.TotalHours < 1 ? $"{(int)span.TotalMinutes} phút trước"
            : span.TotalDays < 1 ? $"{(int)span.TotalHours} giờ trước"
            : span.TotalDays < 2 ? "hôm qua"
            : span.TotalDays < 7 ? $"{(int)span.TotalDays} ngày trước"
            : span.TotalDays < 30 ? $"{(int)(span.TotalDays / 7)} tuần trước"
            : t.Value.ToLocalTime().ToString("dd/MM/yyyy", Vi);
    }

    public static string ShortId(string id) => id.Length > 8 ? id[..8] : id;
}

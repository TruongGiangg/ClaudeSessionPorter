using System.IO;
using System.Text.Json;

namespace ClaudeSessionPorter.App.Services;

/// <summary>User settings persisted to <c>%LOCALAPPDATA%\ClaudeSessionPorter\settings.json</c>. Null = auto-detect.</summary>
public sealed class AppSettings
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public string? ClaudeCliDir { get; set; }

    public string? ClaudeDesktopDir { get; set; }

    public string? CodexHome { get; set; }

    public string? BackupDir { get; set; }

    /// <summary>"auto" (follow Windows), "en" or "vi". Null = auto. Applied at startup.</summary>
    public string? Language { get; set; }

    public static string AppDataDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ClaudeSessionPorter");

    private static string FilePath => Path.Combine(AppDataDir, "settings.json");

    public static AppSettings Load()
    {
        try
        {
            return File.Exists(FilePath)
                ? JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new AppSettings()
                : new AppSettings();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            AppLog.Error("Không đọc được settings.json, dùng mặc định", ex);
            return new AppSettings();
        }
    }

    public void Save()
    {
        Directory.CreateDirectory(AppDataDir);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(this, JsonOptions));
    }
}

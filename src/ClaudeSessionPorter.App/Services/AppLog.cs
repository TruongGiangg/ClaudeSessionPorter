using System.IO;

namespace ClaudeSessionPorter.App.Services;

/// <summary>Minimal file log for unexpected errors (<c>%LOCALAPPDATA%\ClaudeSessionPorter\logs</c>). Users only see friendly text.</summary>
public static class AppLog
{
    private static readonly object Gate = new();

    public static string LogDir => Path.Combine(AppSettings.AppDataDir, "logs");

    public static void Error(string context, Exception ex)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(LogDir);
                File.AppendAllText(
                    Path.Combine(LogDir, $"app-{DateTime.Now:yyyyMMdd}.log"),
                    $"[{DateTime.Now:HH:mm:ss}] {context}{Environment.NewLine}{ex}{Environment.NewLine}{Environment.NewLine}");
            }
        }
        catch (Exception logEx) when (logEx is IOException or UnauthorizedAccessException)
        {
            // Logging must never take the app down; the error is still shown to the user.
        }
    }
}

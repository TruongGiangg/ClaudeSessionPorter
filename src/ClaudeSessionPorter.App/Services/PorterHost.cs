using ClaudeSessionPorter.Core.Claude;
using ClaudeSessionPorter.Core.Codex;
using ClaudeSessionPorter.Core.Markdown;
using ClaudeSessionPorter.Core.Shared.Contracts;

namespace ClaudeSessionPorter.App.Services;

/// <summary>Owns the agent porters built from <see cref="AppSettings"/>.</summary>
public sealed class PorterHost
{
    private CodexPorter? _codex;

    public PorterHost(AppSettings settings)
    {
        Settings = settings;
        Claude = BuildClaude(settings);
        LoadCodex();
    }

    public AppSettings Settings { get; private set; }

    public ClaudePorter Claude { get; private set; }

    public IAgentPorter? Codex => _codex;

    public string CodexDataRoot => _codex?.DataRoot ?? Settings.CodexHome ??
        Environment.GetEnvironmentVariable("CODEX_HOME") ?? "";

    public string? CodexConfigurationError { get; private set; }

    public IAgentPorter? Get(AgentKind agent) => agent switch
    {
        AgentKind.Claude => Claude,
        AgentKind.Codex => Codex,
        _ => null,
    };

    /// <summary>Read-only exporter of one session to Markdown (hand-off context for the other agent).</summary>
    public IConversationMarkdownExporter? GetMarkdownExporter(AgentKind agent) => agent switch
    {
        AgentKind.Claude => new ClaudeMarkdownExporter(Claude.Paths),
        AgentKind.Codex when Codex is not null => new CodexMarkdownExporter(Settings.CodexHome),
        _ => null,
    };

    /// <summary>Rebuilds porters after the configured paths have changed.</summary>
    public void Reload()
    {
        Claude = BuildClaude(Settings);
        LoadCodex();
    }

    public void Save(AppSettings settings)
    {
        var claude = BuildClaude(settings);
        var codex = new CodexPorter(settings.CodexHome, settings.BackupDir);
        settings.Save();
        Settings = settings;
        Claude = claude;
        _codex = codex;
        CodexConfigurationError = null;
    }

    private void LoadCodex()
    {
        try
        {
            _codex = new CodexPorter(Settings.CodexHome, Settings.BackupDir);
            CodexConfigurationError = null;
        }
        catch (PorterException ex)
        {
            // Keep Settings and Claude available even if a saved Codex path needs repair.
            _codex = null;
            CodexConfigurationError = ex.Message;
        }
    }

    private static ClaudePorter BuildClaude(AppSettings settings) =>
        new(ClaudePaths.Detect(Empty(settings.ClaudeCliDir), Empty(settings.ClaudeDesktopDir)), Empty(settings.BackupDir));

    private static string? Empty(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
}

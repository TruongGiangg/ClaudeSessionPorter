using System.Globalization;
using System.Text;
using ClaudeSessionPorter.Core.Claude;
using ClaudeSessionPorter.Core.Codex;
using ClaudeSessionPorter.Core.Markdown;
using ClaudeSessionPorter.Core.Shared;
using ClaudeSessionPorter.Core.Shared.Contracts;
using ClaudeSessionPorter.Core.Shared.Localization;
using ClaudeSessionPorter.Core.Shared.Packaging;

Console.OutputEncoding = Encoding.UTF8;

try
{
    var cli = CliArgs.Parse(args);
    AppLanguage.Apply(cli.Get("lang"));
    if (cli.Command is null or "help" or "--help" or "-h")
    {
        PrintHelp();
        return 0;
    }

    using var cts = new CancellationTokenSource();
    Console.CancelKeyPress += (_, e) =>
    {
        e.Cancel = true;
        cts.Cancel();
    };

    return cli.Command switch
    {
        "list" => await ListAsync(CreatePorter(ReadAgent(cli) ?? AgentKind.Claude, cli), cts.Token),
        "export" => await ExportAsync(CreatePorter(ReadAgent(cli) ?? AgentKind.Claude, cli), cli, cts.Token),
        "import" => await ImportAsync(cli, cts.Token),
        "markdown" => await MarkdownAsync(cli, cts.Token),
        _ => Fail(CliText.Format("Cli_UnknownCommand", cli.Command)),
    };
}
catch (PorterException ex)
{
    return Fail(ex.Message);
}
catch (OperationCanceledException)
{
    return Fail(CliText.Get("Cli_Cancelled"));
}
catch (Exception ex)
{
    Console.Error.WriteLine(CliText.Format("Cli_Unexpected", ex));
    return 2;
}

static AgentKind? ReadAgent(CliArgs cli) => cli.Get("agent")?.ToLowerInvariant() switch
{
    null => null,
    "claude" => AgentKind.Claude,
    "codex" => AgentKind.Codex,
    _ => throw new PorterException(CliText.Get("Cli_AgentOnly")),
};

static IAgentPorter CreatePorter(AgentKind agent, CliArgs cli) => agent switch
{
    AgentKind.Claude => new ClaudePorter(ClaudePaths.Detect(cli.Get("claude-dir"), cli.Get("desktop-dir")), cli.Get("backup-dir")),
    AgentKind.Codex => new CodexPorter(cli.Get("codex-home"), cli.Get("backup-dir")),
    _ => throw new PorterException(CliText.Get("Cli_UnsupportedAgent")),
};

static async Task<int> ListAsync(IAgentPorter porter, CancellationToken ct)
{
    var status = await porter.GetEnvironmentStatusAsync(ct);
    var isCodex = porter.Agent == AgentKind.Codex;
    Console.WriteLine($"{(isCodex ? "Codex home" : "Claude CLI data")}: {status.DataRoot}");
    var projects = await porter.ListProjectsAsync(ct);
    foreach (var p in projects)
    {
        Console.WriteLine();
        Console.WriteLine($"{p.Name}  ({Units(p.Sessions.Count, isCodex)}, {FormatBytes(p.TotalBytes)})");
        Console.WriteLine($"  {p.ProjectPath}");
        foreach (var s in p.Sessions)
        {
            var id = isCodex ? s.Id : s.Id[..Math.Min(8, s.Id.Length)];
            var detail = isCodex ? (s.Model ?? "—") : s.HasDesktopEntry == true ? "sidebar" : CliText.Get("List_CliOnly");
            Console.WriteLine($"  - {id,-8}  {s.LastActivity.ToLocalTime():dd/MM HH:mm}  {s.LineCount,6} {CliText.Get("List_Lines")}  {s.ChildCount,2} sub  {detail,-8}  {s.Title}");
        }
    }

    Console.WriteLine();
    Console.WriteLine(CliText.FormatCount("Count_ProjectSentence", projects.Count));
    return 0;
}

static async Task<int> ExportAsync(IAgentPorter porter, CliArgs cli, CancellationToken ct)
{
    var project = cli.Get("project") ?? throw new PorterException(CliText.Get("Cli_MissingProject"));
    var output = cli.Get("out") ?? throw new PorterException(CliText.Get("Cli_MissingOutPackage"));
    var sessions = cli.Get("sessions")?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    Console.WriteLine(CliText.Get("Cli_PackageSecretsNote"));
    var progress = new ConsoleProgress();
    var result = await porter.ExportAsync(new ExportRequest(project, sessions, output), progress, ct);
    progress.Finish();

    Console.WriteLine(CliText.Format("Cli_Created", result.PackagePath));
    Console.WriteLine("  " + CliText.Format("Cli_ExportSummary", CliText.FormatCount("Count_Session", result.SessionCount), CliText.FormatCount("Count_File", result.FileCount), FormatBytes(result.PackageBytes)));
    foreach (var warning in result.Warnings ?? [])
    {
        Console.WriteLine("  " + CliText.Format("Cli_Warning", warning));
    }

    return 0;
}

static async Task<int> ImportAsync(CliArgs cli, CancellationToken ct)
{
    var package = cli.Get("package") ?? throw new PorterException(CliText.Get("Cli_MissingPackage"));
    var manifest = await PackageReader.ReadManifestAsync(package, ct);
    if (ReadAgent(cli) is { } selectedAgent && selectedAgent != manifest.Agent)
    {
        throw new PorterException(CliText.Get("Cli_AgentMismatch"));
    }

    var porter = CreatePorter(manifest.Agent, cli);
    manifest = await porter.ReadManifestAsync(package, ct);
    if (string.IsNullOrWhiteSpace(manifest.SourceProjectPath) || manifest.Sessions is null || manifest.AgentVersions is null)
    {
        throw new PorterException(CliText.Get("Cli_ManifestIncomplete"));
    }

    var isCodex = porter.Agent == AgentKind.Codex;
    var mappings = new List<PathMapping>();
    if (cli.Get("target") is { } target)
    {
        mappings.Add(new PathMapping(manifest.SourceProjectPath, target));
    }

    foreach (var map in cli.GetAll("map"))
    {
        var parts = map.Split("=>", 2, StringSplitOptions.TrimEntries);
        if (parts.Length != 2)
        {
            throw new PorterException(CliText.Format("Cli_BadMap", map));
        }

        mappings.Add(new PathMapping(parts[0], parts[1]));
    }

    if (mappings.Count == 0)
    {
        throw new PorterException(CliText.Get("Cli_MissingTarget"));
    }

    var force = cli.Switch("force");
    var apply = cli.Switch("apply");
    if (force && isCodex && cli.Get("codex-home") is null)
    {
        throw new PorterException(CliText.Get("Cli_ForceCodex"));
    }

    if (force && !isCodex &&
        (cli.Get("claude-dir") is not { } claudeHome || !IsTempSandbox(claudeHome) ||
         cli.Get("desktop-dir") is not { } desktopHome || !IsTempSandbox(desktopHome)))
    {
        throw new PorterException(CliText.Get("Cli_ForceClaude"));
    }

    var mode = cli.Get("conflict")?.ToLowerInvariant() switch
    {
        null or "skip" => ConflictMode.Skip,
        "copy" => ConflictMode.Copy,
        var other => throw new PorterException(CliText.Format("Cli_BadConflict", other)),
    };
    var request = new ImportRequest(package, mappings, cli.Get("bucket"), mode,
        CreateDesktopEntries: cli.Switch("create-desktop-entries"),
        AllowUnknownVersion: cli.Switch("allow-unknown-version"),
        IgnoreRunningProcesses: force);

    var agentName = isCodex ? "Codex" : "Claude Code";
    Console.WriteLine($"Package: {manifest.SourceMachine} · {manifest.SourceProjectPath} · {Units(manifest.Sessions.Count, isCodex)} · {agentName} {string.Join(", ", manifest.AgentVersions)}");
    var plan = await porter.PlanImportAsync(request, null, ct);
    Console.WriteLine(CliText.Format("Cli_Target", plan.LocalProjectPath));
    Console.WriteLine();
    foreach (var s in plan.Sessions)
    {
        var lines = $"{(s.LocalLines?.ToString(CultureInfo.InvariantCulture) ?? "—")} → {s.PackageLines}";
        Console.WriteLine($"  {s.Action,-16} {lines,-14} {s.SessionId[..Math.Min(8, s.SessionId.Length)],-8}  {s.Title}  ({s.Note})");
    }

    Console.WriteLine();
    Console.WriteLine(CliText.Format("Cli_Untouched", CliText.FormatCount("Count_Session", plan.UntouchedLocalSessions), plan.FilesToBackup.Count));
    foreach (var w in plan.Warnings)
    {
        Console.WriteLine("  " + CliText.Format("Cli_Warning", w));
    }

    foreach (var e in plan.BlockingErrors)
    {
        Console.WriteLine("  " + CliText.Format("Cli_BlockingError", e));
    }

    if (!plan.CanApply)
    {
        return 1;
    }

    if (!apply)
    {
        Console.WriteLine(CliText.Get("Cli_DryRun"));
        return 0;
    }

    var progress = new ConsoleProgress();
    var result = await porter.ApplyImportAsync(plan, progress, ct);
    progress.Finish();
    Console.WriteLine(CliText.Format("Cli_Imported", result.LocalProjectPath));
    Console.WriteLine($"  Backup: {result.BackupPath ?? CliText.Get("Cli_NoBackupNeeded")}");
    var sidebar = isCodex ? "" : CliText.Format("Cli_NewSidebarEntries", result.DesktopEntriesCreated);
    Console.WriteLine("  " + CliText.Format("Cli_VerifySummary", sidebar, result.Verification.RemainingSourcePaths, result.Verification.PreexistingSessionsIntact, result.Verification.PreexistingSessionsTotal));
    return result.Verification.RemainingSourcePaths == 0
        && result.Verification.PreexistingSessionsIntact == result.Verification.PreexistingSessionsTotal ? 0 : 1;
}

static async Task<int> MarkdownAsync(CliArgs cli, CancellationToken ct)
{
    var agent = ReadAgent(cli) ?? throw new PorterException(CliText.Get("Cli_MissingAgent"));
    var project = cli.Get("project") ?? throw new PorterException(CliText.Get("Cli_MissingProject"));
    var session = cli.Get("session") ?? throw new PorterException(CliText.Get("Cli_MissingSession"));
    var output = cli.Get("out") ?? throw new PorterException(CliText.Get("Cli_MissingOutMarkdown"));

    IConversationMarkdownExporter exporter = agent switch
    {
        AgentKind.Claude => new ClaudeMarkdownExporter(ClaudePaths.Detect(cli.Get("claude-dir"), cli.Get("desktop-dir"))),
        _ => new CodexMarkdownExporter(cli.Get("codex-home")),
    };

    var (summary, summaryValue) = cli.Option("summary");
    var options = new MarkdownOptions(
        IncludeTools: cli.Switch("include-tools"),
        MaxChars: ParseInt(cli, "max-chars"),
        FromTurn: ParseInt(cli, "from-turn"),
        LastTurns: ParseInt(cli, "last-turns"),
        IncludeSubagents: cli.Switch("include-subagents"),
        Redact: cli.Switch("redact"),
        Summary: summary,
        SummaryTurns: summaryValue is null ? 3 : int.TryParse(summaryValue, out var n) && n > 0
            ? n : throw new PorterException(CliText.Format("Cli_BadSummary", summaryValue)));

    Console.WriteLine(CliText.Get("Cli_MarkdownSecretsNote"));
    var progress = new ConsoleProgress();
    var result = await exporter.ExportAsync(new MarkdownExportRequest(project, session, output, options), progress, ct);
    progress.Finish();
    Console.WriteLine(CliText.Format("Cli_Created", result.OutputPath));
    Console.WriteLine("  " + CliText.Format("Cli_MarkdownSummary", CliText.FormatCount("Count_Turn", result.Turns), result.Characters.ToString("N0", AppLanguage.Culture)));
    foreach (var warning in result.Warnings)
    {
        Console.WriteLine("  " + CliText.Format("Cli_Warning", warning));
    }

    return 0;
}

static int? ParseInt(CliArgs cli, string name) => cli.Get(name) is { } v
    ? int.TryParse(v, out var n) && n > 0 ? n : throw new PorterException(CliText.Format("Cli_BadPositiveInt", name, v))
    : null;

static bool IsTempSandbox(string path)
{
    try
    {
        var full = Path.GetFullPath(path);
        var temp = Path.GetFullPath(Path.GetTempPath());
        if (!PathText.IsSameOrUnder(full, temp) || PathText.AreEqual(full, temp))
        {
            return false;
        }

        var userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var configured = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR");
        var protectedRoots = new[] { Path.Combine(userProfile, ".claude"), Path.Combine(localAppData, "Claude-Data"), configured };
        if (protectedRoots.Any(p => !string.IsNullOrWhiteSpace(p) &&
            (PathText.IsSameOrUnder(full, Path.GetFullPath(p)) || PathText.IsSameOrUnder(Path.GetFullPath(p), full))))
        {
            return false;
        }

        for (string? folder = full; folder is not null; folder = Path.GetDirectoryName(folder))
        {
            try
            {
                if ((File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0)
                {
                    return false;
                }
            }
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                // A sandbox can be new. Its existing ancestors still need checking.
            }
        }

        return true;
    }
    catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException)
    {
        throw new PorterException(CliText.Get("Cli_SandboxUnverified"), ex);
    }
}

static string Units(int count, bool isCodex) => CliText.FormatCount(isCodex ? "Count_Thread" : "Count_Session", count);

static string FormatBytes(long bytes) => bytes switch
{
    >= 1L << 20 => (bytes / (double)(1L << 20)).ToString("0.0", CultureInfo.InvariantCulture) + " MB",
    >= 1L << 10 => (bytes / (double)(1L << 10)).ToString("0.0", CultureInfo.InvariantCulture) + " KB",
    _ => bytes + " B",
};

static int Fail(string message)
{
    Console.Error.WriteLine(message);
    return 1;
}

static void PrintHelp() => Console.WriteLine(CliText.Get("Help"));

/// <summary>Minimal "--key value" parser; the first bare word is the command.</summary>
internal sealed class CliArgs
{
    private readonly Dictionary<string, List<string?>> _options = new(StringComparer.OrdinalIgnoreCase);

    public string? Command { get; private set; }

    public string? Get(string name) => _options.TryGetValue(name, out var values)
        ? RequireValue(name, values[^1]) : null;

    public IReadOnlyList<string> GetAll(string name) => _options.TryGetValue(name, out var values)
        ? values.Select(value => RequireValue(name, value)).ToArray() : [];

    /// <summary>Option whose value is optional (<c>--summary</c> or <c>--summary 5</c>).</summary>
    public (bool Present, string? Value) Option(string name) =>
        _options.TryGetValue(name, out var values) ? (true, values[^1]) : (false, null);

    public bool Switch(string name)
    {
        if (!_options.TryGetValue(name, out var values))
        {
            return false;
        }

        if (values.Any(value => value is not null))
        {
            throw new PorterException(CliText.Format("Cli_FlagNoValue", name));
        }

        return true;
    }

    private static string RequireValue(string name, string? value) =>
        !string.IsNullOrWhiteSpace(value) ? value : throw new PorterException(CliText.Format("Cli_NeedsValue", name));

    public static CliArgs Parse(string[] args)
    {
        var result = new CliArgs();
        for (var i = 0; i < args.Length; i++)
        {
            var a = args[i];
            if (a.StartsWith("--", StringComparison.Ordinal) && a.Length > 2)
            {
                var hasValue = i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal);
                var key = a[2..];
                if (!result._options.TryGetValue(key, out var values))
                {
                    result._options[key] = values = [];
                }

                values.Add(hasValue ? args[++i] : null);
            }
            else
            {
                result.Command ??= a.ToLowerInvariant();
            }
        }

        return result;
    }
}

/// <summary>Single-line console progress ("[2/4] Chép memory… 45% (9/20) file").</summary>
internal sealed class ConsoleProgress : IProgress<PorterProgress>
{
    private int _lastLength;

    public void Report(PorterProgress p)
    {
        var line = $"[{p.StepIndex + 1}/{p.StepCount}] {p.StepLabel} {p.Percent,3:0}% ({p.DoneFiles}/{p.TotalFiles})";
        if (Console.IsOutputRedirected)
        {
            return;
        }

        Console.Write('\r' + line.PadRight(_lastLength));
        _lastLength = line.Length;
    }

    public void Finish()
    {
        if (!Console.IsOutputRedirected && _lastLength > 0)
        {
            Console.WriteLine();
        }
    }
}

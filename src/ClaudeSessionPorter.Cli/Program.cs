using System.Globalization;
using System.Text;
using ClaudeSessionPorter.Core.Claude;
using ClaudeSessionPorter.Core.Codex;
using ClaudeSessionPorter.Core.Markdown;
using ClaudeSessionPorter.Core.Shared;
using ClaudeSessionPorter.Core.Shared.Contracts;
using ClaudeSessionPorter.Core.Shared.Packaging;

Console.OutputEncoding = Encoding.UTF8;

try
{
    var cli = CliArgs.Parse(args);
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
        _ => Fail($"Lệnh không hợp lệ: {cli.Command}. Gõ 'csp help'."),
    };
}
catch (PorterException ex)
{
    return Fail(ex.Message);
}
catch (OperationCanceledException)
{
    return Fail("Đã huỷ.");
}
catch (Exception ex)
{
    Console.Error.WriteLine($"Lỗi không mong đợi: {ex}");
    return 2;
}

static AgentKind? ReadAgent(CliArgs cli) => cli.Get("agent")?.ToLowerInvariant() switch
{
    null => null,
    "claude" => AgentKind.Claude,
    "codex" => AgentKind.Codex,
    _ => throw new PorterException("--agent chỉ nhận claude hoặc codex."),
};

static IAgentPorter CreatePorter(AgentKind agent, CliArgs cli) => agent switch
{
    AgentKind.Claude => new ClaudePorter(ClaudePaths.Detect(cli.Get("claude-dir"), cli.Get("desktop-dir")), cli.Get("backup-dir")),
    AgentKind.Codex => new CodexPorter(cli.Get("codex-home"), cli.Get("backup-dir")),
    _ => throw new PorterException("Package thuộc agent chưa được hỗ trợ."),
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
        Console.WriteLine($"{p.Name}  ({p.Sessions.Count} {(isCodex ? "thread" : "session")}, {FormatBytes(p.TotalBytes)})");
        Console.WriteLine($"  {p.ProjectPath}");
        foreach (var s in p.Sessions)
        {
            var id = isCodex ? s.Id : s.Id[..Math.Min(8, s.Id.Length)];
            var detail = isCodex ? (s.Model ?? "—") : s.HasDesktopEntry == true ? "sidebar" : "chỉ CLI";
            Console.WriteLine($"  - {id,-8}  {s.LastActivity.ToLocalTime():dd/MM HH:mm}  {s.LineCount,6} dòng  {s.ChildCount,2} sub  {detail,-8}  {s.Title}");
        }
    }

    Console.WriteLine();
    Console.WriteLine($"{projects.Count} project.");
    return 0;
}

static async Task<int> ExportAsync(IAgentPorter porter, CliArgs cli, CancellationToken ct)
{
    var project = cli.Get("project") ?? throw new PorterException("Thiếu --project <đường dẫn project>.");
    var output = cli.Get("out") ?? throw new PorterException("Thiếu --out <file .cspkg.zip>.");
    var sessions = cli.Get("sessions")?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    Console.WriteLine("Lưu ý: package chứa toàn bộ nội dung chat (có thể có secret đã dán vào chat).");
    var progress = new ConsoleProgress();
    var result = await porter.ExportAsync(new ExportRequest(project, sessions, output), progress, ct);
    progress.Finish();

    Console.WriteLine($"Đã tạo {result.PackagePath}");
    Console.WriteLine($"  {result.SessionCount} session · {result.FileCount} file · {FormatBytes(result.PackageBytes)} · sha256 khớp");
    foreach (var warning in result.Warnings ?? [])
    {
        Console.WriteLine($"  Cảnh báo: {warning}");
    }

    return 0;
}

static async Task<int> ImportAsync(CliArgs cli, CancellationToken ct)
{
    var package = cli.Get("package") ?? throw new PorterException("Thiếu --package <file .cspkg.zip>.");
    var manifest = await PackageReader.ReadManifestAsync(package, ct);
    if (ReadAgent(cli) is { } selectedAgent && selectedAgent != manifest.Agent)
    {
        throw new PorterException("--agent khác với agent ghi trong package.");
    }

    var porter = CreatePorter(manifest.Agent, cli);
    manifest = await porter.ReadManifestAsync(package, ct);
    if (string.IsNullOrWhiteSpace(manifest.SourceProjectPath) || manifest.Sessions is null || manifest.AgentVersions is null)
    {
        throw new PorterException("Manifest thiếu thông tin project, session hoặc phiên bản.");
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
            throw new PorterException($"--map phải có dạng \"<cũ>=><mới>\": {map}");
        }

        mappings.Add(new PathMapping(parts[0], parts[1]));
    }

    if (mappings.Count == 0)
    {
        throw new PorterException("Thiếu --target <đường dẫn project ở máy này> (hoặc --map).");
    }

    var force = cli.Switch("force");
    var apply = cli.Switch("apply");
    if (force && isCodex && cli.Get("codex-home") is null)
    {
        throw new PorterException("--force chỉ dùng cho sandbox Codex: cần --codex-home trỏ vào một thư mục bên dưới TEMP.");
    }

    if (force && !isCodex &&
        (cli.Get("claude-dir") is not { } claudeHome || !IsTempSandbox(claudeHome) ||
         cli.Get("desktop-dir") is not { } desktopHome || !IsTempSandbox(desktopHome)))
    {
        throw new PorterException("--force chỉ dùng cho sandbox: cả --claude-dir và --desktop-dir phải trỏ vào thư mục riêng bên dưới TEMP.");
    }

    var mode = cli.Get("conflict")?.ToLowerInvariant() switch
    {
        null or "skip" => ConflictMode.Skip,
        "copy" => ConflictMode.Copy,
        var other => throw new PorterException($"--conflict chỉ nhận skip hoặc copy (nhận được: {other})."),
    };
    var request = new ImportRequest(package, mappings, cli.Get("bucket"), mode,
        CreateDesktopEntries: cli.Switch("create-desktop-entries"),
        AllowUnknownVersion: cli.Switch("allow-unknown-version"),
        IgnoreRunningProcesses: force);

    var agentName = isCodex ? "Codex" : "Claude Code";
    Console.WriteLine($"Package: {manifest.SourceMachine} · {manifest.SourceProjectPath} · {manifest.Sessions.Count} {(isCodex ? "thread" : "session")} · {agentName} {string.Join(", ", manifest.AgentVersions)}");
    var plan = await porter.PlanImportAsync(request, null, ct);
    Console.WriteLine($"Đích: {plan.LocalProjectPath}");
    Console.WriteLine();
    foreach (var s in plan.Sessions)
    {
        var lines = $"{(s.LocalLines?.ToString(CultureInfo.InvariantCulture) ?? "—")} → {s.PackageLines}";
        Console.WriteLine($"  {s.Action,-16} {lines,-14} {s.SessionId[..Math.Min(8, s.SessionId.Length)],-8}  {s.Title}  ({s.Note})");
    }

    Console.WriteLine();
    Console.WriteLine($"Không động tới: {plan.UntouchedLocalSessions} session chỉ có ở máy này · file sẽ bị thay (có backup): {plan.FilesToBackup.Count}");
    foreach (var w in plan.Warnings)
    {
        Console.WriteLine($"  Cảnh báo: {w}");
    }

    foreach (var e in plan.BlockingErrors)
    {
        Console.WriteLine($"  LỖI CHẶN: {e}");
    }

    if (!plan.CanApply)
    {
        return 1;
    }

    if (!apply)
    {
        Console.WriteLine("Dry-run: chưa ghi gì. Thêm --apply để áp dụng.");
        return 0;
    }

    var progress = new ConsoleProgress();
    var result = await porter.ApplyImportAsync(plan, progress, ct);
    progress.Finish();
    Console.WriteLine($"Đã import vào {result.LocalProjectPath}");
    Console.WriteLine($"  Backup: {result.BackupPath ?? "(không cần — không có file nào bị thay hoặc tạo)"}");
    var sidebar = isCodex ? "" : $"Mục sidebar mới: {result.DesktopEntriesCreated} · ";
    Console.WriteLine($"  {sidebar}đường dẫn nguồn còn sót: {result.Verification.RemainingSourcePaths} · session cũ còn nguyên: {result.Verification.PreexistingSessionsIntact}/{result.Verification.PreexistingSessionsTotal}");
    return result.Verification.RemainingSourcePaths == 0
        && result.Verification.PreexistingSessionsIntact == result.Verification.PreexistingSessionsTotal ? 0 : 1;
}

static async Task<int> MarkdownAsync(CliArgs cli, CancellationToken ct)
{
    var agent = ReadAgent(cli) ?? throw new PorterException("Thiếu --agent claude|codex.");
    var project = cli.Get("project") ?? throw new PorterException("Thiếu --project <đường dẫn project>.");
    var session = cli.Get("session") ?? throw new PorterException("Thiếu --session <id>.");
    var output = cli.Get("out") ?? throw new PorterException("Thiếu --out <file.md>.");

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
            ? n : throw new PorterException($"--summary cần số nguyên dương (nhận được: {summaryValue})."));

    Console.WriteLine("Lưu ý: file Markdown có thể chứa secret đã dán vào chat; kiểm tra trước khi chia sẻ.");
    var progress = new ConsoleProgress();
    var result = await exporter.ExportAsync(new MarkdownExportRequest(project, session, output, options), progress, ct);
    progress.Finish();
    Console.WriteLine($"Đã tạo {result.OutputPath}");
    Console.WriteLine($"  {result.Turns} lượt · {result.Characters:N0} ký tự");
    foreach (var warning in result.Warnings)
    {
        Console.WriteLine($"  Cảnh báo: {warning}");
    }

    return 0;
}

static int? ParseInt(CliArgs cli, string name) => cli.Get(name) is { } v
    ? int.TryParse(v, out var n) && n > 0 ? n : throw new PorterException($"--{name} cần số nguyên dương (nhận được: {v}).")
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
        throw new PorterException("Không xác minh được đường dẫn sandbox dùng với --force.", ex);
    }
}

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

static void PrintHelp() => Console.WriteLine("""
    Session Porter (csp) — chuyển project và lịch sử Claude Code hoặc Codex giữa các máy.

      csp list   [--agent claude|codex] [--codex-home <path>]
      csp export [--agent claude|codex] --project <đường dẫn project> --out <file.cspkg.zip>
                 [--sessions id1,id2] [--codex-home <path>]
      csp import --package <file.cspkg.zip> --target <đường dẫn project ở máy này>
                 [--map "<cũ>=><mới>"]... [--conflict skip|copy] [--allow-unknown-version]
                 [--codex-home <path>] [--backup-dir <path>] [--apply] [--force]

      csp markdown --agent claude|codex --project <đường dẫn project> --session <id> --out <file.md>
                 [--include-tools] [--max-chars N] [--from-turn N] [--last-turns N]
                 [--include-subagents] [--redact] [--summary [N]]
                 [--claude-dir <path>] [--desktop-dir <path>] [--codex-home <path>]

    Markdown chỉ đọc dữ liệu nguồn, ghi một file .md để dán làm ngữ cảnh sang agent kia (không resume).

    List và export mặc định dùng Claude Code. Import chọn agent theo manifest của package.
    Claude Code hỗ trợ --claude-dir, --desktop-dir và khi import có thêm --bucket, --create-desktop-entries.
    Codex dùng --codex-home, rồi CODEX_HOME, rồi %USERPROFILE%\.codex.
    Import mặc định dry-run. Thêm --apply để ghi sau khi backup. --force chỉ dùng trong sandbox.
    """);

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
            throw new PorterException($"--{name} là cờ và không nhận giá trị.");
        }

        return true;
    }

    private static string RequireValue(string name, string? value) =>
        !string.IsNullOrWhiteSpace(value) ? value : throw new PorterException($"--{name} cần một giá trị.");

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

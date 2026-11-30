using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using ClaudeSessionPorter.Core.Codex;
using ClaudeSessionPorter.Core.Shared.Contracts;
using Microsoft.Data.Sqlite;
using ZstdSharp;

namespace ClaudeSessionPorter.Tests.Codex;

internal sealed class CodexFixture : IDisposable
{
    public const string SourceProject = @"E:\Prima\project";
    public const string TargetProject = @"D:\Work\migrated";
    public const string ParentId = "11111111-aaaa-7aaa-8aaa-000000000001";
    public const string ChildId = "22222222-bbbb-7bbb-8bbb-000000000002";
    public const string GrandchildId = "33333333-cccc-7ccc-8ccc-000000000003";
    public const string OwnId = "44444444-dddd-7ddd-8ddd-000000000004";
    public const string OtherOwnId = "55555555-eeee-7eee-8eee-000000000005";
    public const string SourceTitle = "Anonymized saved title";
    public const string TestedCliVersion = "0.171.0-alpha.13.2";

    private const string RolloutStamp = "2026-11-28T15-31-40";
    private const string ProjectId = "fake-project";
    private const long UnixTime = 1795879900;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public string Root { get; } = Directory.CreateTempSubdirectory("csp-codex-tests-").FullName;
    public string SourceHome => Path.Combine(Root, "machine-a");
    public string TargetHome => Path.Combine(Root, "machine-b");
    public string BackupDir => Path.Combine(Root, "backups");
    public IAgentPorter Source { get; }
    public IAgentPorter Target { get; }

    public CodexFixture()
    {
        Directory.CreateDirectory(SourceHome);
        Directory.CreateDirectory(TargetHome);
        Source = new CodexPorter(SourceHome, BackupDir);
        Target = new CodexPorter(TargetHome, BackupDir);
    }

    public void Dispose() => Directory.Delete(Root, recursive: true);

    public string AddSourceThread(string id = ParentId, string cwd = SourceProject, bool compressed = false,
        string? parentId = null, bool withState = true, string? title = null) =>
        WriteThread(SourceHome, id, cwd, compressed, parentId, withState, title ?? SourceTitle);

    public string AddTargetThread(string id, string cwd = TargetProject, bool compressed = false,
        string? parentId = null, bool withState = true, string? title = null) =>
        WriteThread(TargetHome, id, cwd, compressed, parentId, withState, title ?? "Local saved title");

    public async Task<(string Package, ExportResult Report)> ExportAsync(
        IReadOnlyCollection<string>? selection = null,
        string project = SourceProject,
        IAgentPorter? porter = null)
    {
        var path = Path.Combine(Root, Guid.NewGuid().ToString("N") + ".cspkg.zip");
        var report = await (porter ?? Source).ExportAsync(new ExportRequest(project, selection, path), null, CancellationToken.None);
        return (path, report);
    }

    public static ImportRequest Request(string package, ConflictMode mode = ConflictMode.Skip, string? targetId = null) =>
        new(package, [new PathMapping(SourceProject, TargetProject)], targetId, mode,
            CreateDesktopEntries: false, AllowUnknownVersion: false, IgnoreRunningProcesses: true);

    public Task<ImportPlan> PlanAsync(string package, ConflictMode mode = ConflictMode.Skip) =>
        Target.PlanImportAsync(Request(package, mode), null, CancellationToken.None);

    public async Task<ImportResult> ImportAsync(string package, ConflictMode mode = ConflictMode.Skip) =>
        await Target.ApplyImportAsync(await PlanAsync(package, mode), null, CancellationToken.None);

    public static string RolloutPath(string home, string id, bool compressed = false) =>
        Path.Combine(home, "sessions", "2026", "11", "28", $"rollout-{RolloutStamp}-{id}.jsonl" + (compressed ? ".zst" : ""));

    public static string FindRollout(string home, string id) =>
        Assert.Single(Directory.EnumerateFiles(Path.Combine(home, "sessions"), $"rollout-*-{id}.jsonl*", SearchOption.AllDirectories));

    public static byte[] ReadRollout(string path)
    {
        if (!path.EndsWith(".zst", StringComparison.OrdinalIgnoreCase))
        {
            return File.ReadAllBytes(path);
        }

        using var compressed = File.OpenRead(path);
        using var decompression = new DecompressionStream(compressed);
        using var plain = new MemoryStream();
        decompression.CopyTo(plain);
        return plain.ToArray();
    }

    public static void WriteRollout(string path, byte[] bytes)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path) ?? throw new InvalidOperationException("Rollout folder is required."));
        if (path.EndsWith(".zst", StringComparison.OrdinalIgnoreCase))
        {
            using var compressor = new Compressor();
            File.WriteAllBytes(path, compressor.Wrap(bytes).ToArray());
        }
        else
        {
            File.WriteAllBytes(path, bytes);
        }
    }

    public static void AppendMessage(string path, string message)
    {
        var line = JsonSerializer.Serialize(new
        {
            timestamp = "2026-11-28T15:31:45.000Z",
            type = "response_item",
            payload = new
            {
                type = "message",
                role = "user",
                content = new[] { new { type = "input_text", text = message } }
            }
        });
        AppendLine(path, line);
    }

    public static void AppendLine(string path, string line) =>
        WriteRollout(path, [.. ReadRollout(path), .. Encoding.UTF8.GetBytes(line + "\n")]);

    public static string TextOfRollout(string path) => Encoding.UTF8.GetString(ReadRollout(path));

    public static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    public static byte[] EntryBytes(ZipArchiveEntry entry)
    {
        using var stream = entry.Open();
        using var bytes = new MemoryStream();
        stream.CopyTo(bytes);
        return bytes.ToArray();
    }

    public static string EnsureState(string home)
    {
        var path = Path.Combine(home, "state_5.sqlite");
        if (!File.Exists(path))
        {
            using var state = OpenDatabase(path);
            Execute(state, ReadAsset("state-schema.sql"));
        }
        return path;
    }

    public static SqliteConnection OpenDatabase(string path, bool readOnly = false)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Pooling = false,
            Mode = readOnly ? SqliteOpenMode.ReadOnly : SqliteOpenMode.ReadWriteCreate,
            ForeignKeys = true
        }.ConnectionString);
        connection.Open();
        return connection;
    }

    public static int Execute(SqliteConnection connection, string sql, params (string Name, object Value)[] parameters)
    {
        using var command = BuildCommand(connection, sql, parameters);
        return command.ExecuteNonQuery();
    }

    public static object? Scalar(SqliteConnection connection, string sql, params (string Name, object Value)[] parameters)
    {
        using var command = BuildCommand(connection, sql, parameters);
        return command.ExecuteScalar();
    }

    public static string ReadAsset(string name)
    {
        for (DirectoryInfo? directory = new(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            var path = Path.Combine(directory.FullName, "tests", "fixtures", "codex", name);
            if (File.Exists(path))
            {
                return File.ReadAllText(path);
            }
        }
        throw new FileNotFoundException($"Codex fixture is missing: {name}");
    }

    private static SqliteCommand BuildCommand(SqliteConnection connection, string sql, (string Name, object Value)[] parameters)
    {
        var command = connection.CreateCommand();
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }
        return command;
    }

    private static string WriteThread(
        string home, string id, string cwd, bool compressed, string? parentId, bool withState, string title)
    {
        var path = RolloutPath(home, id, compressed);
        var text = ReadAsset("rollout.jsonl").Replace(ParentId, id, StringComparison.Ordinal);
        if (!string.Equals(cwd, SourceProject, StringComparison.Ordinal))
        {
            var encodedPath = JsonSerializer.Serialize(cwd, JsonOptions);
            var encodedSource = JsonSerializer.Serialize(SourceProject, JsonOptions);
            text = text.Replace(encodedSource[..^1], encodedPath[..^1], StringComparison.Ordinal);
        }

        var source = "cli";
        if (parentId is not null)
        {
            source = JsonSerializer.Serialize(new
            {
                subagent = new { thread_spawn = new { parent_thread_id = parentId, depth = parentId == ParentId ? 1 : 2 } }
            }, JsonOptions);
            text = text.Replace("\"source\":\"cli\"", "\"source\":" + source, StringComparison.Ordinal);
        }

        WriteRollout(path, Encoding.UTF8.GetBytes(text.TrimEnd('\r', '\n') + "\n"));
        if (withState)
        {
            var rolloutIndexPath = RolloutPath(home, id);
            using var state = OpenDatabase(EnsureState(home));
            Execute(state, """
                INSERT OR IGNORE INTO projects (id, name, position, created_at_ms, updated_at_ms)
                VALUES ($project, 'Anonymized project', 0, $time * 1000, $time * 1000);
                INSERT INTO threads (id, rollout_path, created_at, updated_at, source, model_provider, cwd, title,
                    sandbox_policy, approval_mode, cli_version, model, created_at_ms, updated_at_ms, recency_at,
                    recency_at_ms, project_id, originator, thread_source, name)
                VALUES ($id, $rollout, $time, $time, $source, 'openai', $cwd, $title, '{"mode":"read-only"}',
                    'never', $version, 'anonymized-model', $time * 1000, $time * 1000, $time,
                    $time * 1000, $project, 'codex_cli_rs', $threadSource, $title);
                """, ("$project", ProjectId), ("$time", UnixTime), ("$id", id), ("$rollout", @"\\?\" + rolloutIndexPath),
                ("$source", source), ("$cwd", @"\\?\" + cwd), ("$title", title),
                ("$version", TestedCliVersion), ("$threadSource", parentId is null ? "user" : "subagent"));
            if (parentId is not null)
            {
                Execute(state, """
                    INSERT INTO thread_spawn_edges (parent_thread_id, child_thread_id, status)
                    VALUES ($parent, $child, 'closed')
                    """, ("$parent", parentId), ("$child", id));
            }
        }
        return path;
    }
}

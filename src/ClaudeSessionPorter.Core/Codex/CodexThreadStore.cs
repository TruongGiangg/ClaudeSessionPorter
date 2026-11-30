using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using ClaudeSessionPorter.Core.Shared.Contracts;
using Microsoft.Data.Sqlite;

namespace ClaudeSessionPorter.Core.Codex;

internal sealed record CodexDiskState(
    IReadOnlyDictionary<string, CodexThreadRow> Threads,
    IReadOnlyList<CodexSpawnEdge> Edges,
    int? StateVersion,
    int? HistoryVersion,
    string? CatalogVersion);

internal sealed record CodexThreadRow(Dictionary<string, JsonElement> Values)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<CodexDynamicTool>? DynamicTools { get; init; }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<CodexThreadAttachment>? Attachments { get; init; }

    public string Id => GetText("id");
    public string Cwd => GetText("cwd");
    public string RolloutPath => GetText("rollout_path");
    public string Title => string.IsNullOrWhiteSpace(GetText("name")) ? GetText("title") : GetText("name");
    public string CliVersion => GetText("cli_version");
    public string Model => GetText("model");
    public bool Archived => GetInteger("archived") > 0;

    public DateTimeOffset LastActivity
    {
        get
        {
            var milliseconds = GetInteger("updated_at_ms") ?? ToMilliseconds(GetInteger("updated_at"))
                ?? GetInteger("created_at_ms") ?? ToMilliseconds(GetInteger("created_at"));
            return milliseconds is >= -62135596800000 and <= 253402300799999
                ? DateTimeOffset.FromUnixTimeMilliseconds(milliseconds.Value)
                : DateTimeOffset.UnixEpoch;
        }
    }

    internal string GetText(string column) =>
        Values.TryGetValue(column, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? ""
            : "";

    internal long? GetInteger(string column)
    {
        if (!Values.TryGetValue(column, out var value))
        {
            return null;
        }

        return value.ValueKind switch
        {
            JsonValueKind.Number when value.TryGetInt64(out var integer) => integer,
            JsonValueKind.True => 1,
            JsonValueKind.False => 0,
            _ => null,
        };
    }

    internal static long? ToMilliseconds(long? seconds) =>
        seconds is >= -62135596800 and <= 253402300799 ? seconds.Value * 1000 : null;
}

internal sealed record CodexDynamicTool(long Position, string Name, string? Namespace, bool DeferLoading);

internal sealed record CodexThreadAttachment(string AttachmentType, long CreatedAt);

internal sealed record CodexSpawnEdge(string ParentId, string ChildId, string? Status = null);

internal sealed record CodexDbWrite(CodexThreadRow Row, string Id, string Cwd, string RolloutPath, string Title);

/// <summary>Reads Codex metadata from snapshots, and writes only the supported thread and projection rows.</summary>
internal static class CodexThreadStore
{
    private static readonly string[] TextColumns =
    [
        "id", "rollout_path", "source", "model_provider", "cwd", "title", "git_sha", "git_branch",
        "git_origin_url", "cli_version", "first_user_message", "agent_nickname", "agent_role", "model",
        "reasoning_effort", "agent_path", "thread_source", "preview", "history_mode", "name", "originator",
    ];

    private static readonly string[] IntegerColumns =
    [
        "created_at", "updated_at", "tokens_used", "has_user_event", "archived", "archived_at", "created_at_ms",
        "updated_at_ms", "recency_at", "recency_at_ms",
    ];

    private static readonly string[] HistoryTables =
    [
        "thread_items", "thread_realtime_items", "thread_turns", "thread_history_projection_state",
    ];

    public static async Task<CodexDiskState> ReadAsync(CodexPaths paths, bool includeVersions, CancellationToken ct)
    {
        var threads = new Dictionary<string, CodexThreadRow>(StringComparer.OrdinalIgnoreCase);
        var edges = new List<CodexSpawnEdge>();
        var stateVersion = await ReadSnapshotAsync<int?>(paths.StateDb, connection =>
        {
            ReadThreads(connection, threads, ct);
            ReadEdges(connection, edges, ct);
            ReadPortableMetadata(connection, threads, ct);
            return ReadSqlxVersion(connection);
        }, ct).ConfigureAwait(false);

        int? historyVersion = null;
        string? catalogVersion = null;
        if (includeVersions)
        {
            historyVersion = await ReadSnapshotAsync(paths.HistoryDb, ReadSqlxVersion, ct).ConfigureAwait(false);
            catalogVersion = await ReadSnapshotAsync(paths.CatalogDb, ReadCatalogVersion, ct).ConfigureAwait(false);
        }

        return new CodexDiskState(threads, edges, stateVersion, historyVersion, catalogVersion);
    }

    public static SqliteConnection OpenForWrite(string path) => Open(path, SqliteOpenMode.ReadWrite);

    public static void InsertThreads(
        SqliteConnection con,
        SqliteTransaction tx,
        IReadOnlyList<CodexDbWrite> rows,
        IReadOnlyList<CodexSpawnEdge> edges)
    {
        if (rows.Count > 0)
        {
            var columns = ReadColumns(con, "threads", tx);
            EnsureColumns(columns, "threads", "id", "rollout_path", "cwd", "title");
            var parents = edges.ToDictionary(edge => edge.ChildId, edge => edge.ParentId, StringComparer.OrdinalIgnoreCase);
            foreach (var row in rows)
            {
                InsertThread(con, tx, columns, row, parents.GetValueOrDefault(row.Id));
            }
        }

        if (edges.Count > 0)
        {
            InsertEdges(con, tx, edges);
        }
    }

    public static void UpdateExtended(SqliteConnection con, SqliteTransaction tx, IEnumerable<CodexThreadRow> rows)
    {
        var columns = ReadColumns(con, "threads", tx);
        var mutable = new[] { "updated_at", "updated_at_ms", "tokens_used" }.Where(columns.Contains).ToArray();
        if (mutable.Length == 0)
        {
            return;
        }

        using var select = con.CreateCommand();
        select.Transaction = tx;
        select.CommandText = $"SELECT {string.Join(", ", mutable)} FROM threads WHERE id = $id";
        var selectId = select.Parameters.Add("$id", SqliteType.Text);

        foreach (var row in rows)
        {
            selectId.Value = row.Id;
            var current = new Dictionary<string, long>(StringComparer.Ordinal);
            using (var reader = select.ExecuteReader())
            {
                if (!reader.Read())
                {
                    continue;
                }

                for (var index = 0; index < mutable.Length; index++)
                {
                    if (!reader.IsDBNull(index))
                    {
                        current.Add(mutable[index], reader.GetInt64(index));
                    }
                }
            }

            var changes = new Dictionary<string, long>(StringComparer.Ordinal);
            var incomingMilliseconds = row.GetInteger("updated_at_ms") ?? CodexThreadRow.ToMilliseconds(row.GetInteger("updated_at"));
            var currentMilliseconds = current.TryGetValue("updated_at_ms", out var existingMilliseconds)
                ? existingMilliseconds
                : current.TryGetValue("updated_at", out var existingSeconds) ? CodexThreadRow.ToMilliseconds(existingSeconds) : null;
            if (incomingMilliseconds is { } milliseconds && (currentMilliseconds is null || milliseconds > currentMilliseconds))
            {
                AddIncrease("updated_at", milliseconds / 1000);
                AddIncrease("updated_at_ms", milliseconds);
            }

            AddIncrease("tokens_used", row.GetInteger("tokens_used"));
            if (changes.Count == 0)
            {
                continue;
            }

            using var update = con.CreateCommand();
            update.Transaction = tx;
            update.CommandText = $"UPDATE threads SET {string.Join(", ", changes.Keys.Select(name => $"{name} = ${name}"))} WHERE id = $id";
            update.Parameters.AddWithValue("$id", row.Id);
            foreach (var (name, value) in changes)
            {
                update.Parameters.AddWithValue("$" + name, value);
            }

            update.ExecuteNonQuery();

            void AddIncrease(string name, long? candidate)
            {
                if (columns.Contains(name) && candidate is { } value && (!current.TryGetValue(name, out var old) || value > old))
                {
                    changes.Add(name, value);
                }
            }
        }
    }

    public static void InvalidateHistory(SqliteConnection con, SqliteTransaction tx, IEnumerable<string> ids)
    {
        var threadIds = ids.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        foreach (var table in HistoryTables)
        {
            var columns = ReadColumns(con, table, tx);
            if (columns.Count == 0)
            {
                continue;
            }

            EnsureColumns(columns, table, "thread_id");
            using var delete = con.CreateCommand();
            delete.Transaction = tx;
            delete.CommandText = $"DELETE FROM {table} WHERE thread_id = $id";
            var id = delete.Parameters.Add("$id", SqliteType.Text);
            foreach (var threadId in threadIds)
            {
                id.Value = threadId;
                delete.ExecuteNonQuery();
            }
        }
    }

    private static void ReadThreads(SqliteConnection connection, Dictionary<string, CodexThreadRow> threads, CancellationToken ct)
    {
        var existingColumns = ReadColumns(connection, "threads");
        if (existingColumns.Count == 0)
        {
            return;
        }

        EnsureColumns(existingColumns, "threads", "id", "rollout_path", "cwd");
        var columns = TextColumns.Concat(IntegerColumns).Where(existingColumns.Contains).ToArray();
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT {string.Join(", ", columns)} FROM threads";
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            ct.ThrowIfCancellationRequested();
            var values = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
            for (var index = 0; index < columns.Length; index++)
            {
                values.Add(columns[index], JsonSerializer.SerializeToElement(reader.IsDBNull(index) ? null : reader.GetValue(index)));
            }

            var row = new CodexThreadRow(values);
            if (row.Id.Length == 0 || !threads.TryAdd(row.Id, row))
            {
                throw new PorterException("SQLite của Codex có thread thiếu ID hoặc trùng ID.");
            }
        }
    }

    private static void ReadEdges(SqliteConnection connection, List<CodexSpawnEdge> edges, CancellationToken ct)
    {
        var columns = ReadColumns(connection, "thread_spawn_edges");
        if (columns.Count == 0)
        {
            return;
        }

        EnsureColumns(columns, "thread_spawn_edges", "parent_thread_id", "child_thread_id");
        using var command = connection.CreateCommand();
        command.CommandText = columns.Contains("status")
            ? "SELECT parent_thread_id, child_thread_id, status FROM thread_spawn_edges"
            : "SELECT parent_thread_id, child_thread_id, NULL FROM thread_spawn_edges";
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            ct.ThrowIfCancellationRequested();
            edges.Add(new CodexSpawnEdge(reader.GetString(0), reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2)));
        }
    }

    private static void ReadPortableMetadata(SqliteConnection connection, Dictionary<string, CodexThreadRow> threads, CancellationToken ct)
    {
        var toolColumns = ReadColumns(connection, "thread_dynamic_tools");
        if (toolColumns.IsSupersetOf(["thread_id", "position", "name"]))
        {
            var toolNamespace = toolColumns.Contains("namespace") ? "namespace" : "NULL";
            var deferLoading = toolColumns.Contains("defer_loading") ? "defer_loading" : "0";
            // Descriptions and input schemas may contain credentials or customer data in free text and defaults.
            ReadAssociated(connection, threads,
                $"SELECT thread_id, position, name, {toolNamespace}, {deferLoading} FROM thread_dynamic_tools ORDER BY thread_id, position",
                static reader =>
                {
                    if (reader.GetValue(1) is not long position || reader.GetValue(2) is not string name || !IsIdentifier(name))
                    {
                        return null;
                    }

                    var nameSpace = reader.GetValue(3) is string value && IsIdentifier(value) ? value : null;
                    return new CodexDynamicTool(position, name, nameSpace, reader.GetValue(4) is long flag && flag > 0);
                },
                static (row, items) => row with { DynamicTools = items }, ct);
        }

        var attachmentColumns = ReadColumns(connection, "thread_attachments");
        if (attachmentColumns.IsSupersetOf(["thread_id", "attachment_type", "created_at"]))
        {
            // Attachment identities and payloads can expose machine-local or account-specific resources.
            ReadAssociated(connection, threads,
                "SELECT thread_id, attachment_type, created_at FROM thread_attachments ORDER BY thread_id, created_at, attachment_type",
                static reader => reader.GetValue(1) is string type && IsIdentifier(type) && reader.GetValue(2) is long createdAt
                    ? new CodexThreadAttachment(type, createdAt) : null,
                static (row, items) => row with { Attachments = items }, ct);
        }
    }

    private static void ReadAssociated<T>(SqliteConnection connection, Dictionary<string, CodexThreadRow> threads,
        string sql, Func<SqliteDataReader, T?> decode, Func<CodexThreadRow, IReadOnlyList<T>, CodexThreadRow> withItems,
        CancellationToken ct) where T : class
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        using var reader = command.ExecuteReader();
        var grouped = new Dictionary<string, List<T>>(StringComparer.OrdinalIgnoreCase);
        while (reader.Read())
        {
            ct.ThrowIfCancellationRequested();
            if (reader.GetValue(0) is not string id || !threads.ContainsKey(id) || decode(reader) is not { } item)
            {
                continue;
            }

            if (!grouped.TryGetValue(id, out var items))
            {
                items = [];
                grouped.Add(id, items);
            }

            items.Add(item);
        }

        foreach (var (id, items) in grouped)
        {
            threads[id] = withItems(threads[id], items);
        }
    }

    private static bool IsIdentifier(string value) => value.Length is > 0 and <= 128
        && value.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_' or '.');

    private static void InsertThread(SqliteConnection con, SqliteTransaction tx, HashSet<string> columns, CodexDbWrite write, string? parentId)
    {
        var values = new Dictionary<string, object>(StringComparer.Ordinal);
        foreach (var column in TextColumns)
        {
            if (write.Row.Values.TryGetValue(column, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { } text)
            {
                values[column] = text;
            }
        }

        foreach (var column in IntegerColumns)
        {
            if (write.Row.GetInteger(column) is { } integer)
            {
                values[column] = integer;
            }
        }

        var isCopy = !string.Equals(write.Row.Id, write.Id, StringComparison.OrdinalIgnoreCase);
        values["id"] = write.Id;
        values["cwd"] = write.Cwd;
        values["rollout_path"] = write.RolloutPath;
        values["title"] = isCopy || string.IsNullOrWhiteSpace(write.Row.GetText("title")) ? write.Title : write.Row.GetText("title");
        if (isCopy)
        {
            values["name"] = write.Title;
        }

        values["source"] = ThreadSource(write.Row.GetText("source"), parentId);
        values.TryAdd("model_provider", "openai");
        values.TryAdd("created_at", write.Row.LastActivity.ToUnixTimeSeconds());
        values.TryAdd("updated_at", write.Row.LastActivity.ToUnixTimeSeconds());
        values["project_id"] = DBNull.Value;
        values["sandbox_policy"] = "{\"type\":\"read-only\"}";
        values["approval_mode"] = "on-request";

        var names = values.Keys.Where(columns.Contains).ToArray();
        using var command = con.CreateCommand();
        command.Transaction = tx;
        command.CommandText = $"INSERT INTO threads ({string.Join(", ", names)}) VALUES ({string.Join(", ", names.Select(name => "$" + name))})";
        foreach (var name in names)
        {
            command.Parameters.AddWithValue("$" + name, values[name]);
        }

        command.ExecuteNonQuery();
    }

    private static string ThreadSource(string source, string? parentId)
    {
        if (parentId is not null && source.StartsWith('{'))
        {
            try
            {
                if (JsonNode.Parse(source) is JsonObject root && root["subagent"] is JsonObject subagent
                    && subagent["thread_spawn"] is JsonObject spawn && spawn["parent_thread_id"] is JsonValue value
                    && value.TryGetValue<string>(out var currentParent) && !string.Equals(currentParent, parentId, StringComparison.OrdinalIgnoreCase))
                {
                    spawn["parent_thread_id"] = parentId;
                    return root.ToJsonString();
                }
            }
            catch (Exception exception) when (exception is JsonException or ArgumentException or InvalidOperationException)
            {
                throw new PorterException("Metadata nguồn của thread con Codex không hợp lệ.", exception);
            }
        }

        return string.IsNullOrWhiteSpace(source) ? "cli" : source;
    }

    private static void InsertEdges(SqliteConnection con, SqliteTransaction tx, IReadOnlyList<CodexSpawnEdge> edges)
    {
        var columns = ReadColumns(con, "thread_spawn_edges", tx);
        EnsureColumns(columns, "thread_spawn_edges", "parent_thread_id", "child_thread_id");
        var hasStatus = columns.Contains("status");
        using var check = con.CreateCommand();
        check.Transaction = tx;
        check.CommandText = "SELECT parent_thread_id FROM thread_spawn_edges WHERE child_thread_id = $child";
        var checkChild = check.Parameters.Add("$child", SqliteType.Text);

        using var insert = con.CreateCommand();
        insert.Transaction = tx;
        insert.CommandText = hasStatus
            ? "INSERT INTO thread_spawn_edges (parent_thread_id, child_thread_id, status) SELECT $parent, $child, $status WHERE EXISTS (SELECT 1 FROM threads WHERE id = $parent) AND EXISTS (SELECT 1 FROM threads WHERE id = $child)"
            : "INSERT INTO thread_spawn_edges (parent_thread_id, child_thread_id) SELECT $parent, $child WHERE EXISTS (SELECT 1 FROM threads WHERE id = $parent) AND EXISTS (SELECT 1 FROM threads WHERE id = $child)";
        var parent = insert.Parameters.Add("$parent", SqliteType.Text);
        var child = insert.Parameters.Add("$child", SqliteType.Text);
        var status = hasStatus ? insert.Parameters.Add("$status", SqliteType.Text) : null;

        foreach (var edge in edges)
        {
            checkChild.Value = edge.ChildId;
            if (check.ExecuteScalar() is string previousParent)
            {
                if (!string.Equals(previousParent, edge.ParentId, StringComparison.OrdinalIgnoreCase))
                {
                    throw new PorterException("Thread con Codex đã thuộc một thread cha khác trên máy này.");
                }

                continue;
            }

            parent.Value = edge.ParentId;
            child.Value = edge.ChildId;
            if (status is not null)
            {
                status.Value = edge.Status == "open" ? "open" : "closed";
            }

            if (insert.ExecuteNonQuery() == 0)
            {
                throw new PorterException("Không thể lưu quan hệ Codex vì thiếu thread cha hoặc thread con trong SQLite.");
            }
        }
    }

    private static int? ReadSqlxVersion(SqliteConnection connection)
    {
        var columns = ReadColumns(connection, "_sqlx_migrations");
        if (!columns.Contains("version"))
        {
            return null;
        }

        using var command = connection.CreateCommand();
        command.CommandText = columns.Contains("success")
            ? "SELECT CASE WHEN EXISTS (SELECT 1 FROM _sqlx_migrations WHERE success IS NOT 1) THEN -1 ELSE MAX(version) END FROM _sqlx_migrations"
            : "SELECT MAX(version) FROM _sqlx_migrations";
        return command.ExecuteScalar() is long version && version is >= int.MinValue and <= int.MaxValue ? (int)version : null;
    }

    private static string? ReadCatalogVersion(SqliteConnection connection)
    {
        var columns = ReadColumns(connection, "codex_schema_migrations");
        if (!columns.Contains("id") || !columns.Contains("predecessor_id"))
        {
            return null;
        }

        using var command = connection.CreateCommand();
        command.CommandText = "SELECT id FROM codex_schema_migrations AS current WHERE NOT EXISTS (SELECT 1 FROM codex_schema_migrations AS next WHERE next.predecessor_id = current.id)";
        using var reader = command.ExecuteReader();
        if (!reader.Read())
        {
            return null;
        }

        var version = reader.GetString(0);
        return reader.Read() ? null : version;
    }

    private static HashSet<string> ReadColumns(SqliteConnection connection, string table, SqliteTransaction? transaction = null)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT name FROM pragma_table_info($table)";
        command.Parameters.AddWithValue("$table", table);
        using var reader = command.ExecuteReader();
        var columns = new HashSet<string>(StringComparer.Ordinal);
        while (reader.Read())
        {
            columns.Add(reader.GetString(0));
        }

        return columns;
    }

    private static void EnsureColumns(HashSet<string> columns, string table, params string[] required)
    {
        if (required.Any(name => !columns.Contains(name)))
        {
            throw new PorterException($"Cấu trúc bảng {table} của Codex không được hỗ trợ.");
        }
    }

    private static async Task<T?> ReadSnapshotAsync<T>(string path, Func<SqliteConnection, T> read, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var wal = path + "-wal";
        var temporaryRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()));
        try
        {
            for (var attempt = 0; attempt < 3; attempt++)
            {
                ct.ThrowIfCancellationRequested();
                DirectoryInfo? directory = null;
                try
                {
                    var initialDb = GetStamp(path, 100);
                    if (initialDb is null)
                    {
                        return default;
                    }

                    var initialWal = GetStamp(wal, 32);
                    directory = Directory.CreateTempSubdirectory("csp-codex-sqlite-");
                    CheckSnapshotDirectory(directory, temporaryRoot);
                    var snapshot = Path.Combine(directory.FullName, Path.GetFileName(path));
                    await CopyPrefixAsync(path, snapshot, initialDb.Length, ct).ConfigureAwait(false);
                    if (initialWal is not null)
                    {
                        await CopyPrefixAsync(wal, snapshot + "-wal", initialWal.Length, ct).ConfigureAwait(false);
                    }

                    if (initialDb != GetStamp(path, 100) || !HasStableWalPrefix(initialWal, GetStamp(wal, 32), snapshot + "-wal"))
                    {
                        continue;
                    }

                    using var connection = Open(snapshot, SqliteOpenMode.ReadOnly);
                    return read(connection);
                }
                catch (Exception exception) when (attempt < 2 && exception is FileNotFoundException or EndOfStreamException)
                {
                    // A checkpoint can remove or truncate the WAL while its initial prefix is being copied.
                }
                finally
                {
                    if (directory is not null)
                    {
                        CheckSnapshotDirectory(directory, temporaryRoot);
                        directory.Delete(recursive: true);
                    }
                }
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or SqliteException)
        {
            throw new PorterException($"Không đọc được SQLite của Codex ({Path.GetFileName(path)}).", exception);
        }

        throw new PorterException($"SQLite của Codex ({Path.GetFileName(path)}) thay đổi trong lúc đọc. Hãy thử lại.");
    }

    private static SqliteConnection Open(string path, SqliteOpenMode mode)
    {
        var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = mode,
            Pooling = false,
            ForeignKeys = mode == SqliteOpenMode.ReadWrite ? true : null,
        }.ConnectionString);
        try
        {
            connection.Open();
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    private sealed record SnapshotStamp(long Length, DateTime LastWriteUtc, string Header);

    private static SnapshotStamp? GetStamp(string path, int headerLength)
    {
        try
        {
            using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var length = input.Length;
            Span<byte> header = stackalloc byte[(int)Math.Min(length, headerLength)];
            input.ReadExactly(header);
            return new SnapshotStamp(length, File.GetLastWriteTimeUtc(path), Convert.ToHexString(header));
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
    }

    private static bool HasStableWalPrefix(SnapshotStamp? initial, SnapshotStamp? current, string snapshot)
    {
        // An append retains the WAL header and salts. A new WAL generation must be copied afresh.
        if (initial is null || current is null || initial.Length < 32)
        {
            return initial == current;
        }

        var copied = GetStamp(snapshot, 32);
        return copied?.Header == initial.Header && current.Header == initial.Header && current.Length >= initial.Length;
    }

    private static void CheckSnapshotDirectory(DirectoryInfo directory, string temporaryRoot)
    {
        directory.Refresh();
        var fullPath = Path.GetFullPath(directory.FullName);
        if (!string.Equals(Path.GetDirectoryName(fullPath), temporaryRoot, StringComparison.OrdinalIgnoreCase)
            || !directory.Name.StartsWith("csp-codex-sqlite-", StringComparison.Ordinal)
            || (directory.Attributes & FileAttributes.ReparsePoint) != 0)
        {
            throw new PorterException("Thư mục snapshot SQLite của Codex nằm ngoài vùng tạm an toàn.");
        }
    }

    private static async Task CopyPrefixAsync(string source, string target, long remaining, CancellationToken ct)
    {
        await using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 81920, FileOptions.Asynchronous | FileOptions.SequentialScan);
        await using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous);
        var buffer = new byte[81920];
        while (remaining > 0)
        {
            var length = (int)Math.Min(remaining, buffer.Length);
            await input.ReadExactlyAsync(buffer.AsMemory(0, length), ct).ConfigureAwait(false);
            await output.WriteAsync(buffer.AsMemory(0, length), ct).ConfigureAwait(false);
            remaining -= length;
        }
    }
}

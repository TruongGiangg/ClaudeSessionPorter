using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ClaudeSessionPorter.Core.Codex;
using ClaudeSessionPorter.Core.Shared.Contracts;
using Xunit.Abstractions;
using Xunit.Sdk;

namespace ClaudeSessionPorter.Tests.Codex;

public sealed class CodexRuntimeTests(ITestOutputHelper output)
{
    private const string OptInVariable = "CSP_CODEX_RUNTIME";
    private const string SandboxPrefix = "csp-codex-runtime-";

    [RuntimeFact]
    public async Task ExportImportAndResumeRealThreadAsync()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        var cancellationToken = timeout.Token;
        var sourceHome = Environment.GetEnvironmentVariable("CSP_CODEX_RUNTIME_SOURCE")
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex");
        var requestedId = Environment.GetEnvironmentVariable("CSP_CODEX_RUNTIME_THREAD");
        var expectedChildren = int.TryParse(Environment.GetEnvironmentVariable("CSP_CODEX_RUNTIME_EXPECTED_CHILDREN"),
            out var childCount) ? childCount : 0;
        var expectedSessions = expectedChildren + 1;
        var executable = Environment.GetEnvironmentVariable("CSP_CODEX_RUNTIME_EXECUTABLE") ?? "codex.exe";
        var sandbox = Directory.CreateTempSubdirectory(SandboxPrefix);
        var phase = "initializing sandbox";

        try
        {
            var targetHome = Path.Combine(sandbox.FullName, "codex-home");
            var workspace = Path.Combine(sandbox.FullName, "workspace");
            var backupDir = Path.Combine(sandbox.FullName, "backups");
            var packagePath = Path.Combine(sandbox.FullName, "runtime.cspkg.zip");
            Directory.CreateDirectory(targetHome);
            Directory.CreateDirectory(workspace);
            await File.WriteAllTextAsync(Path.Combine(targetHome, "config.toml"),
                "cli_auth_credentials_store = \"file\"\n", cancellationToken);

            await using (var server = await AppServer.StartAsync(executable, targetHome, workspace, cancellationToken))
            {
                var empty = await server.RequestAsync("thread/list", new { }, cancellationToken);
                Assert.Equal(0, empty.GetProperty("data").GetArrayLength());
            }

            phase = "scanning source projects";
            IAgentPorter source = new CodexPorter(sourceHome, backupDir);
            IAgentPorter target = new CodexPorter(targetHome, backupDir);
            var projects = await source.ListProjectsAsync(cancellationToken);
            var candidate = projects
                .SelectMany(project => project.Sessions.Select(session => (Project: project, Session: session)))
                .FirstOrDefault(pair => pair.Session.ChildCount == expectedChildren && (requestedId is null
                    ? pair.Session.LineCount is >= 80 and <= 250
                    : pair.Session.Id.Equals(requestedId, StringComparison.OrdinalIgnoreCase)));
            Assert.NotNull(candidate.Session);
            var threadId = candidate.Session.Id;
            var projectPath = candidate.Project.ProjectPath;
            phase = "exporting the selected source thread";
            var exported = await source.ExportAsync(new ExportRequest(projectPath, [threadId], packagePath),
                null, cancellationToken);
            Assert.Equal(expectedSessions, exported.SessionCount);
            Assert.True(exported.HashesVerified, "Exported package hashes did not verify.");
            var manifest = await target.ReadManifestAsync(packagePath, cancellationToken);
            Assert.Equal(AgentKind.Codex, manifest.Agent);
            var packageIds = manifest.Sessions.Select(session => session.SessionId).ToHashSet(StringComparer.Ordinal);
            Assert.Equal(expectedSessions, packageIds.Count);
            Assert.True(packageIds.Contains(threadId), "The package does not contain the selected thread.");
            output.WriteLine("Export: {0} thread(s), {1} rollout lines, {2} bytes in package, hashes verified.",
                exported.SessionCount, manifest.Sessions.Sum(session => session.LineCount), exported.PackageBytes);

            phase = "planning a read-only dry run";
            var request = new ImportRequest(packagePath, [new PathMapping(projectPath, workspace)], "local",
                ConflictMode.Skip, CreateDesktopEntries: false, AllowUnknownVersion: false, IgnoreRunningProcesses: true);
            var before = await SnapshotAsync(targetHome, cancellationToken);
            var plan = await target.PlanImportAsync(request, null, cancellationToken);
            var after = await SnapshotAsync(targetHome, cancellationToken);
            Assert.True(before.OrderBy(file => file.Key).SequenceEqual(after.OrderBy(file => file.Key)),
                "Dry-run modified the sandbox file set or contents.");
            Assert.True(plan.CanApply, $"Dry-run recorded {plan.BlockingErrors.Count} blocking errors.");
            CheckActions(plan.Sessions, packageIds, MergeAction.Added);
            output.WriteLine("Dry-run: ADDED, sandbox files unchanged, {0} warnings ({1} for workspace paths outside the mapping).",
                plan.Warnings.Count, plan.Warnings.Count(warning => warning.Contains("ngoài mapping", StringComparison.Ordinal)));

            phase = "applying import and rechecking idempotence";
            var imported = await target.ApplyImportAsync(plan, null, cancellationToken);
            CheckActions(imported.Sessions, packageIds, MergeAction.Added);
            Assert.Equal(0, imported.Verification.RemainingSourcePaths);
            if (plan.FilesToBackup.Count > 0)
            {
                Assert.True(File.Exists(imported.BackupPath), "The declared backup was not created.");
            }

            var repeated = await target.PlanImportAsync(request, null, cancellationToken);
            Assert.True(repeated.CanApply, "The repeated dry-run could not be applied.");
            CheckActions(repeated.Sessions, packageIds, MergeAction.Unchanged);
            output.WriteLine("Apply: ADDED, {0} backed-up files planned, zero remaining source metadata paths, repeated dry-run UNCHANGED.",
                plan.FilesToBackup.Count);

            phase = "listing, reading, and resuming the imported thread";
            int projectedTurns;
            await using (var server = await AppServer.StartAsync(executable, targetHome, workspace, cancellationToken))
            {
                var listed = await server.RequestAsync("thread/list", new { cwd = workspace }, cancellationToken);
                var threads = listed.GetProperty("data");
                Assert.True(threads.GetArrayLength() <= expectedSessions, "Unexpected threads were returned for the mapped workspace.");
                var parent = threads.EnumerateArray().FirstOrDefault(thread => thread.GetProperty("id").GetString() == threadId);
                Assert.True(parent.ValueKind == JsonValueKind.Object, "The selected thread was absent from the mapped workspace.");
                CheckThread(parent, threadId, workspace);

                var read = await ReadThreadAsync(server, threadId, cancellationToken);
                var beforeTurns = CheckThread(read, threadId, workspace);
                var resumed = await server.RequestAsync("thread/resume", new { threadId }, cancellationToken);
                Assert.True(IsMappedPath(resumed.GetProperty("cwd").GetString(), workspace),
                    "The resumed session's effective cwd differs from the mapped workspace.");
                var resumedTurns = CheckThread(resumed.GetProperty("thread"), threadId, workspace);
                var readAgain = await ReadThreadAsync(server, threadId, cancellationToken);
                projectedTurns = CheckThread(readAgain, threadId, workspace);
                Assert.True(projectedTurns > 0, "The resumed thread has no projected history.");
                Assert.Equal(projectedTurns, resumedTurns);
                if (int.TryParse(Environment.GetEnvironmentVariable("CSP_CODEX_RUNTIME_EXPECTED_TURNS"), out var expectedTurns))
                {
                    Assert.Equal(expectedTurns, projectedTurns);
                }

                output.WriteLine("App-server: thread/list found {0} thread(s) by mapped cwd; thread/read found {1} turns before resume, thread/resume and thread/read found {2} turns afterward.",
                    threads.GetArrayLength(), beforeTurns, projectedTurns);
                var childParentLinks = 0;
                foreach (var childId in packageIds.Where(id => id != threadId))
                {
                    var child = await ReadThreadAsync(server, childId, cancellationToken);
                    CheckThread(child, childId, workspace);
                    if (child.TryGetProperty("parentThreadId", out var parentId) && parentId.ValueKind == JsonValueKind.String)
                    {
                        Assert.True(packageIds.Contains(parentId.GetString()!), "A child points outside the imported cluster.");
                        childParentLinks++;
                    }
                }

                if (expectedChildren > 0)
                {
                    output.WriteLine("Child reads: {0} matched identity and mapped cwd, {1} exposed a parent link.", expectedChildren, childParentLinks);
                }
            }

            phase = "checking persisted history after restarting app-server";
            await using (var server = await AppServer.StartAsync(executable, targetHome, workspace, cancellationToken))
            {
                var reopened = await ReadThreadAsync(server, threadId, cancellationToken);
                Assert.Equal(projectedTurns, CheckThread(reopened, threadId, workspace));
            }

            output.WriteLine("App-server restart: {0} persisted turns; thread identity and mapped cwd matched throughout.", projectedTurns);
        }
        catch (Exception ex) when (ex is not XunitException)
        {
            // Porter and protocol messages may contain source paths or conversation data.
            var cause = ex.GetBaseException();
            var origin = new StackTrace(cause).GetFrame(0)?.GetMethod()?.DeclaringType?.Name;
            throw new XunitException($"Runtime check failed while {phase} ({cause.GetType().Name} in {origin ?? "unknown code"}).");
        }
        finally
        {
            var tempRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.GetTempPath()));
            if (Path.GetFullPath(sandbox.FullName) != Path.Combine(tempRoot, sandbox.Name)
                || !sandbox.Name.StartsWith(SandboxPrefix, StringComparison.Ordinal)
                || (File.GetAttributes(sandbox.FullName) & FileAttributes.ReparsePoint) != 0)
            {
                throw new XunitException("Refused to remove a path outside the generated runtime sandbox.");
            }

            sandbox.Delete(recursive: true);
        }
    }

    private static async Task<Dictionary<string, string>> SnapshotAsync(string directory, CancellationToken cancellationToken)
    {
        var hashes = new Dictionary<string, string>(StringComparer.Ordinal);
        var options = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };
        foreach (var path in Directory.EnumerateFiles(directory, "*", options))
        {
            using var stream = File.OpenRead(path);
            hashes.Add(Path.GetRelativePath(directory, path),
                Convert.ToHexString(await SHA256.HashDataAsync(stream, cancellationToken)));
        }

        return hashes;
    }

    private static void CheckActions(IReadOnlyList<PlannedSessionAction> sessions, HashSet<string> ids, MergeAction action)
    {
        Assert.Equal(ids.Count, sessions.Count);
        Assert.True(ids.SetEquals(sessions.Select(session => session.SessionId)),
            "Import result does not identify the selected thread(s).");
        Assert.All(sessions.Select(session => session.Action), actual => Assert.Equal(action, actual));
    }

    private static async Task<JsonElement> ReadThreadAsync(AppServer server, string threadId, CancellationToken cancellationToken)
    {
        var result = await server.RequestAsync("thread/read", new { threadId, includeTurns = true }, cancellationToken);
        return result.GetProperty("thread");
    }

    private static int CheckThread(JsonElement thread, string threadId, string workspace)
    {
        Assert.True(thread.GetProperty("id").GetString() == threadId, "RPC returned a different thread.");
        Assert.True(IsMappedPath(thread.GetProperty("cwd").GetString(), workspace),
            "RPC thread cwd differs from the mapped workspace.");
        return thread.GetProperty("turns").GetArrayLength();
    }

    private static bool IsMappedPath(string? actual, string expected) =>
        string.Equals(actual?.StartsWith(@"\\?\", StringComparison.Ordinal) == true ? actual[4..] : actual,
            expected, StringComparison.OrdinalIgnoreCase);

    private sealed class RuntimeFactAttribute : FactAttribute
    {
        public RuntimeFactAttribute()
        {
            if (Environment.GetEnvironmentVariable(OptInVariable) != "1")
            {
                Skip = $"Set {OptInVariable}=1 to run this test against a real Codex transcript.";
            }
        }
    }

    private sealed class AppServer : IAsyncDisposable
    {
        private readonly Process _process;
        private readonly Task _stderrDrain;
        private int _requestId;

        private AppServer(Process process)
        {
            _process = process;
            _stderrDrain = process.StandardError.BaseStream.CopyToAsync(Stream.Null);
        }

        public static async Task<AppServer> StartAsync(string executable, string home, string workspace,
            CancellationToken cancellationToken)
        {
            var start = new ProcessStartInfo(executable, "app-server")
            {
                WorkingDirectory = workspace,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardInputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
                StandardOutputEncoding = Encoding.UTF8,
            };
            var agentVariableNames = start.Environment.Keys
                .Where(key => key.StartsWith("CODEX_", StringComparison.OrdinalIgnoreCase) ||
                    key.StartsWith("OPENAI_", StringComparison.OrdinalIgnoreCase))
                .ToArray();
            foreach (var key in agentVariableNames)
            {
                start.Environment.Remove(key);
            }

            start.Environment["CODEX_HOME"] = home;
            start.Environment["CODEX_SQLITE_HOME"] = home;
            var server = new AppServer(Process.Start(start) ?? throw new InvalidOperationException("App-server failed to start."));
            try
            {
                await server.RequestAsync("initialize", new { clientInfo = new { name = "csp_runtime_test", version = "0.1.0" } },
                    cancellationToken);
                await server.SendAsync(new { method = "initialized" }, cancellationToken);
                return server;
            }
            catch
            {
                await server.DisposeAsync();
                throw;
            }
        }

        public async Task<JsonElement> RequestAsync(string method, object parameters, CancellationToken cancellationToken)
        {
            var id = ++_requestId;
            await SendAsync(new { id, method, @params = parameters }, cancellationToken);
            while (await _process.StandardOutput.ReadLineAsync(cancellationToken) is { } line)
            {
                using var reply = JsonDocument.Parse(line);
                var root = reply.RootElement;
                if (root.TryGetProperty("id", out var actual) && actual.ValueKind == JsonValueKind.Number && actual.GetInt32() == id)
                {
                    if (root.TryGetProperty("error", out var error))
                    {
                        throw new XunitException($"{method} failed with RPC code {error.GetProperty("code").GetInt32()}.");
                    }

                    return root.GetProperty("result").Clone();
                }
            }

            throw new XunitException($"App-server exited before replying to {method}.");
        }

        public async ValueTask DisposeAsync()
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            try
            {
                _process.StandardInput.Close();
                await _process.WaitForExitAsync(timeout.Token);
                await _stderrDrain;
            }
            catch (OperationCanceledException) when (timeout.IsCancellationRequested)
            {
                // The RPC check has finished. Terminate only this sandbox's stalled app-server.
            }
            finally
            {
                if (!_process.HasExited)
                {
                    _process.Kill(entireProcessTree: true);
                    await _process.WaitForExitAsync();
                }

                _process.Dispose();
            }
        }

        private async Task SendAsync(object message, CancellationToken cancellationToken)
        {
            await _process.StandardInput.WriteLineAsync(JsonSerializer.Serialize(message).AsMemory(), cancellationToken);
            await _process.StandardInput.FlushAsync(cancellationToken);
        }
    }
}

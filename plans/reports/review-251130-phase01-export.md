# Review — Phase 01 core discovery + export (adversarial, read-only)

Scope: Core/Shared (PathText, SharedFileReader, ThrottledProgress, Packaging/*, Contracts/*), Core/Claude/*, Cli/Program.cs, tests.
Baseline: `dotnet test ClaudeSessionPorter.sln` → 31/31 pass.
Verification: code reading + a scratch probe app (`scratchpad/probe`, references Core) that reproduced findings marked **[repro]**.

## Important

### I1. `PackageWriter.Dispose` is not exception-safe → partial file + open handle leak
`src/ClaudeSessionPorter.Core/Shared/Packaging/PackageWriter.cs:87-96`
- On the abort path (error/cancel before `Commit`) `Dispose` calls `_archive.Dispose()` first. In Create mode that runs `ZipArchive.WriteFile()` (writes the central directory). If it throws (realistic: export failed *because* disk is full → writing the central directory fails again), `_stream.Dispose()` and `File.Delete(PartialPath)` are skipped. `_stream.Dispose()` itself can also throw on flush of its 80 KB buffer.
- Result: large `<out>.partial` left on a full disk, FileStream (FileShare.None) stays open until finalizer, and the original exception is replaced by the dispose exception.
- Fix: on the abort path do not finalize the zip; wrap each step: `try { _archive?.Dispose(); } catch (IOException) { /* log */ } finally { _archive = null; try { _stream.Dispose(); } catch (IOException) {} finally { if (!_committed) TryDelete(PartialPath); } }`. Same try/finally pattern in `Commit` (lines 78-85).

### I2. Any file with mtime outside 1980–2107, or vanishing between scan and export, aborts the whole export with a raw exception [repro]
`PackageWriter.cs:65` (`entry.LastWriteTime = File.GetLastWriteTime(sourceFile)`), `ClaudePackageExporter.cs:77`
- `ZipArchiveEntry.LastWriteTime` throws `ArgumentOutOfRangeException` for years < 1980. Probe: memory file with mtime 1979 → `ArgumentOutOfRangeException: The DateTimeOffset specified cannot be converted into a Zip file timestamp`.
- A file deleted after `FindProjectAsync` listed it (Claude Code is live: tool-results, file-history, subagents) → `File.GetLastWriteTime` returns 1601-01-01 → same `ArgumentOutOfRangeException` (probe "file vanishes"), not even `FileNotFoundException`. Same for `GetEnvironmentStatusAsync`/`ScanFolderAsync` (`FileNotFoundException` from `ScanAsync` on a vanished jsonl) — one disappearing file breaks listing of all projects.
- Fix: clamp timestamp (`< 1980 → 1980-01-01`, or skip setting it); open the source first and take the time from the open handle; catch `FileNotFoundException`/`DirectoryNotFoundException` per non-transcript file → skip + add warning (and drop it from `files[]`). For a vanished transcript, throw `PorterException("Session … đã bị xoá trong lúc export")`.

### I3. Output path inside `.claude` is not refused [repro]
`PackageWriter.cs:30-46`, `ClaudePorter.cs:91-96`
- `--out %USERPROFILE%\.claude\projects\<enc>\x.cspkg.zip` succeeds: `Directory.CreateDirectory` + `.partial` + final zip are written inside Claude's data (probe "output inside .claude": written = True). Violates the "export never writes into .claude" invariant; a name ending in `.jsonl` would even be picked up by Claude/scanner as a session.
- Fix: in `ClaudePorter.ExportAsync` reject `PathText.IsSameOrUnder(Path.GetFullPath(out), Paths.CliRoot)` and every `DesktopSessionRoots` entry with a Vietnamese `PorterException`.

### I4. Subagent transcripts (and other live jsonl in the session dir) are copied raw, including a half-written last line [repro]
`ClaudePackageExporter.cs:82-87` → `PackageWriter.AddFileAsync`
- Only the main transcript is cut at the last `\n`. `<id>/subagents/agent-*.jsonl` is written concurrently while a subagent runs. Probe: source `{"a":1}\n{"a":` → package contains `{"a":1}\n{"a":`. After import, Claude appends `json+"\n"` to that file → the fragment merges with the next record → an invalid line / lost record. Also these files have no sha256 in the manifest, so import cannot detect it.
- Fix: route `*.jsonl` under the session dir through `ReadCompleteLinesAsync` + `AddBytesAsync` (count in `droppedPartialLines`).

### I5. Expected failures escape as non-`PorterException` (raw/English messages in UI) [repro]
- `ClaudeDesktopStore.cs:59-72`: a `local_*.json` whose root is `null`/array → `root.TryGetProperty` throws `InvalidOperationException`; `lastActivityAt` out of range → `DateTimeOffset.FromUnixTimeMilliseconds` throws `ArgumentOutOfRangeException` (line 86). Neither is in the catch filter, so one bad sidebar file written by Claude Desktop breaks `ListProjects`, `Export`, `ListImportTargets` for everything (probe: both reproduce). Fix: check `root.ValueKind == Object` (else add issue + continue), use a range-checked conversion, and add `InvalidOperationException`/`ArgumentOutOfRangeException` to the filter.
- `PackageWriter.Create` (line 45): access denied (`UnauthorizedAccessException`), `.partial` locked by a concurrent export (`IOException`), invalid path chars (`ArgumentException` from `GetFullPath`), and `Commit` `File.Move` collision when the target appears meanwhile (line 83) all surface raw. Fix: wrap in `PorterException("Không tạo được file package tại …: …", ex)`.
- `PackageReader.Sha256OfEntryAsync`/`ReadManifestAsync(path)`: `IOException` (file locked) and `InvalidDataException` from a corrupt entry stream are not wrapped (only `ZipFile.OpenRead` is).

## Minor

- **M1. Large transcripts use ~3× their size in memory.** `SharedFileReader.cs:14-37`: MemoryStream buffer + `ToArray()` copy + `bytes[..keep]` copy when a tail is dropped; > 2 GB → raw `OutOfMemory`/`IOException`. `ListProjects` reads every transcript fully too. Fix: allocate `new byte[length]` and `ReadExactly` / `ReadAtLeast`, return `(byte[] buffer, int length)` / `ReadOnlyMemory<byte>`, no slice copy.
- **M2. Transcript with no complete line exports as an empty session.** `SharedFileReader.cs:29-36`: a session just started (only a partial first line) → `Bytes` empty, `LineCount 0`, still packaged. Fix: skip/warn sessions with 0 complete lines.
- **M3. Warnings are dropped.** `ClaudePorter.cs:74,93` pass `issues: null`; `ExportResult` has no warnings, so broken sidebar files and `droppedPartialLines` are never shown to the user (spec Risk says "bỏ dòng cuối … và cảnh báo"). Fix: add `IReadOnlyList<string> Warnings` to `ExportResult`/`ListProjects` result.
- **M4. `csp list` crashes on short session ids.** `Cli/Program.cs:59` `s.Id[..8]` → `ArgumentOutOfRangeException` for any `*.jsonl` in a project folder whose name is < 8 chars (scanner treats every `*.jsonl` as a session; scanner already guards with `Math.Min` at `ClaudeProjectScanner.cs:158`). Fix: same `Math.Min`.
- **M5. Folder/path match is case-sensitive.** `ClaudeProjectScanner.cs:176` compares `Encode(candidate)` with the folder name `Ordinal`; Windows folder names are case-insensitive and VS Code often records `e:\` vs terminal `E:\` (same folder on disk). If only differently-cased cwds remain, `FolderMatchesPath = false` and the fallback cwd is used. Fix: `OrdinalIgnoreCase`.
- **M6. Encoded-folder collisions merge two projects.** `E:\a_b` and `E:\a-b` both encode to `E--a-b`; scanner exports every session in the folder under one `SourceProjectPath`, the other project is never listed. Inherent to Claude's layout; at least warn when sessions in one folder have different resolved cwds.
- **M7. Desktop `sessionId` from file content goes into zip entry names unsanitized.** `ClaudePackageExporter.cs:98,121` (`DesktopPrefix + desktop.LocalSessionId + ".json"`); `LocalSessionId` comes from JSON (`ClaudeDesktopStore.cs:61`). A value with `/`, `..`, `:` produces odd entry names; harmless on export, but Phase 02 import must validate entry names (zip-slip). Fix now: use the source file name (`Path.GetFileNameWithoutExtension(FilePath)`) or validate `^local_[0-9a-f-]+$`.
- **M8. Failure after commit leaves a package and blocks retry.** `ClaudePackageExporter.cs:148-151`: if `VerifyAsync`/`FileInfo` throws after `Commit`, the caller sees an error but the file exists; retry hits "File package đã tồn tại". Fix: catch in verify → return `HashesVerified=false` with a message.

## Checked, no bug found
- Source data is opened read-only (`FileAccess.Read`, `FileShare.ReadWrite|Delete`); nothing writes under `.claude` except I3.
- Cancellation before commit deletes `.partial` (test + code); `File.Exists` + `File.Move(overwrite:false)` never overwrite an existing package.
- Progress: `totalFiles` equals the number of `Done()` calls, last report is 100 % with `CanCancel=false`; `ThrottledProgress` is only called sequentially (await chain), so no race.
- Desktop entries duplicated across buckets are deduped by `LocalSessionId` → no duplicate zip entries; session-dir nested folders map correctly via `GetRelativePath`.
- File-history path: `RelativeToSessionHistory` (`ClaudePackageExporter.cs:204-209`) is correct for flat and nested files; only wrong if a nested sub-folder is itself named the session id. `Path.GetRelativePath(Path.Combine(FileHistoryDir, id), file)` would be simpler and exact.
- Unicode paths: `ClaudePathEncoder` iterates UTF-16 code units like JS `replace(/[^a-zA-Z0-9]/g,'-')` (inference: consistent; not verified against Claude for surrogate pairs).

## Test gaps
1. Abort path where the zip/stream dispose throws (I1).
2. Pre-1980 mtime file; file deleted between scan and export (I2).
3. Output under `CliRoot` / desktop root refused (I3).
4. Subagent jsonl with partial tail is cut (I4).
5. Desktop `local_*.json` with `null`/array root, huge `lastActivityAt` (I5).
6. Source tree byte-identical before/after export (hash whole `.claude` fixture) — the core invariant has no test.
7. Same `LocalSessionId` in two buckets → one entry, `sourceBuckets` value.
8. Nested `<id>/tool-results/a/b.txt` and nested file-history paths.
9. Cancel at step 2 (just before commit); empty `SessionIds` list → `PorterException`.
10. Unicode (Vietnamese/Japanese) project path end-to-end; `FolderMatchesPath=false` + `FindProjectAsync` fallback.

## Unresolved questions
- Does Claude Code truncate/hash very long encoded folder names (spec marks as inference)? Fallback scan covers it, but `FindProjectAsync` then does a full scan each export.

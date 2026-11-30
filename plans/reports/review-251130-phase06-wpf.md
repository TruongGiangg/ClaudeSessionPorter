# Review — Phase 06 WPF desktop app (adversarial, read-only)

Scope: `src/ClaudeSessionPorter.App/**` against `phase-06-wpf-desktop-app.md`, Core contracts, `docs/DESIGN.md`.
Verification level: static analysis + grep + `dotnet build ClaudeSessionPorter.sln` (0 warn / 0 err, App rebuilt `--no-incremental`) + `dotnet test` (86/86 pass, Core only — App has no tests). App was NOT launched; binding behaviour reasoned from WPF source semantics, marked as such.

## Verified OK (no finding)
- No `.Result` / `.Wait()` / `GetResult()` in App. Only `async void` is `App.OnStartup` (+ timer lambda, see I3).
- All `StaticResource` keys used in Views/Theme are defined (set-diff empty); no forward references inside `VciDesignSystem.xaml`.
- `RunWithProgressAsync`: work starts only from `Loaded` (inside `ShowDialog`), continuation posts back to Dispatcher via nested pump, `finally` → `AllowClose()+Close()`, then `await task` rethrows → no deadlock, no lost exception. Late `Progress<T>` posts after close only touch the dead VM (harmless). Instant-failure case (continuation runs synchronously inside `Loaded`, calls `Close()` there) is legal in WPF.
- Import cancel: `ProgressDialog.OnClosing` routes X/Alt+F4 to `CancelCommand` only when `CanCancel`. Race "UI still shows CanCancel=true but Core already passed `ThrowIfCancellationRequested`" → import completes and Step 3 shows the real result; truthful, acceptable.
- Apply while Claude running: UI gate uses a ≤3 s stale flag, BUT Core `ClaudeImporter.ApplyAsync` re-checks `FindRunningProcesses` twice and re-plans → no data risk.
- Export to existing file (`OverwritePrompt=false`): Core `PackageWriter` refuses with friendly `PorterException`; cancel deletes only the `.partial` file → never deletes a user file.
- Choice-card RadioButtons (`InverseBool` two-way + same GroupName): no feedback loop (group uncheck uses SetCurrentValue, ConvertBack yields the same value).
- `SessionRowViewModel.PropertyChanged` handlers are detached in `ShowSessions` before `Clear()`; no leak.
- Settings Save: values equal to detected defaults are persisted as `null` (CLI, any Desktop root, Codex, Backup); `""` → `Empty()` → auto-detect. Correct.
- Stale `TargetId` / stale plan after Settings change → Core turns it into a blocking error / "data changed" `PorterException`, no wrong write.

## Important

**I1. Header "select all" checkbox can never uncheck all** — `Views/ProjectsView.xaml:134-135` + `ViewModels/ProjectsViewModel.cs:148-158`
`IsThreeState="True"`; `ToggleButton.OnToggle`: `true → null` (three-state), `null → false`. Setter maps `null` → `check = value != false` = true → all rows stay checked; `RefreshSelectionState` raises `AllChecked` during the setter so WPF (≥4.0) re-reads → checkbox snaps back to `true`. User clicking it from "all checked" stays at all checked forever; only "some → none" works. (Reasoned from ToggleButton source, not runtime-tested.)
Fix: `IsThreeState="False"` (it still *displays* null) and setter `var check = value == true;`. Optional: suspend `RefreshSelectionState` during the bulk loop (currently rebuilds Kpis N times → O(N²)).

**I2. Settings "Khôi phục mặc định" does not reset Claude paths/backup** — `ViewModels/SettingsViewModel.cs:143-149` (`ResetAsync`) + `:151-158` (`LoadFromSettings`)
Reset nulls `_host.Settings`, then `LoadFromSettings()` reads `_host.Claude.Paths` / `_host.Claude.BackupDir` — the porter is still the OLD one (no `Reload()` yet) → textboxes refilled with the old overrides → `SaveAsync` compares them with `Detect()` → differ → re-persists the old overrides. Only CodexHome actually resets.
Fix: in `ResetAsync` call `_host.Reload()` before `LoadFromSettings()` (or fill fields from `ClaudePaths.Detect()` / `BackupWriter.DefaultBackupDir` directly).

**I3. Timer tick can produce an endless MessageBox storm** — `ViewModels/MainViewModel.cs:30` + `:119-135`
Tick handler is an `async void` lambda; `RefreshProcessesAsync` only catches `InvalidOperationException`/`Win32Exception`. `ClaudePorter.FindRegisteredCliProcesses` calls `Directory.EnumerateFiles(<CliRoot>\sessions)` outside its try → `IOException`/`DirectoryNotFoundException`/`UnauthorizedAccessException` (dir removed mid-enumeration, redirected/ACL'd profile, odd override from Settings) escapes → `App.OnUnhandled` shows a modal MessageBox; the DispatcherTimer keeps ticking inside the MessageBox's nested pump → a new MessageBox every 3 s, stacked. Same for any other unexpected type.
Fix: in `RefreshProcessesAsync` catch `IOException or UnauthorizedAccessException` too (log once, keep last state); and guard re-entrancy (`if (_probing) return;`), or stop the timer while a probe is in flight.

**I4. Footer/inputs not locked while the dry-run is working → plan of package A applied while UI shows package B** — `ViewModels/ImportViewModel.cs:187-238, 241-272, 319-336`
Spec: "Đang chạy tác vụ thì khoá thanh điều hướng và **nút footer**". During `PlanAsync` only `PlanCommand` is disabled; `ResetCommand` ("Làm lại"), `ChoosePackageCommand`, `BrowseTarget`, `AddMapping`, mapping textboxes stay live. Scenario: click "Xem kế hoạch" on big package A → choose package B → plan A finishes → `ShowPlan` + `Step = 2` while `Manifest`/step-1 card is B → "Áp dụng" imports A (Core re-plans from `plan.Request` = A). Or "Làm lại" during plan → Step 2 with `Manifest == null` → Apply button enabled but silently no-ops.
Fix: give Reset/ChoosePackage/Back/BrowseTarget/AddMapping `CanExecute = !IsWorking` (and `[NotifyCanExecuteChangedFor]` on `IsWorking`); additionally in `PlanAsync` drop the result if `Manifest`/`PackagePath` changed since the request was built.

**I5. `IsLoading` stuck true when switching to Codex during a Claude load** — `ViewModels/ProjectsViewModel.cs:168-226`
Load A (Claude) sets `IsLoading=true`; user clicks Codex → load B cancels A, hits `porter is null` branch and returns before touching `IsLoading`; A's `finally` skips reset because its token is cancelled → Codex tab shows skeleton bars AND the empty message forever (until switching back). Startup scan of a big `.claude` makes this easy to hit.
Fix: set `IsLoading = false` in the `porter is null` branch (or always reset in `finally` when `_loadCts.Token == ct`).

**I6. Unexpected-but-common errors bypass friendly handling at startup / package pick** — `ViewModels/ImportViewModel.cs:412-427`, `ViewModels/SettingsViewModel.cs:71-97` (`RefreshStatusAsync`), `ViewModels/MainViewModel.cs:111-116`
`LoadTargetsAsync` has no try/catch; `ClaudeDesktopStore.ListBuckets/ReadEntries` enumerate directories outside any try (Core). `SettingsViewModel.RefreshStatusAsync` runs `Directory.EnumerateDirectories(...)` and `ListBuckets` (synchronously on the UI thread) outside its try. Any `IOException`/`UnauthorizedAccessException` there → `StartAsync`'s `Task.WhenAll` faults → generic "Có lỗi không mong đợi" dialog on launch instead of a status pill. In `ChoosePackageAsync` the same exception from `LoadTargetsAsync` is mislabelled "Không đọc được package".
Fix: wrap `LoadTargetsAsync` and the two status blocks in `RefreshStatusAsync` with `catch (IOException or UnauthorizedAccessException)` → log + friendly status ("không đọc được"), and move `ListBuckets` into the `Task.Run`.

**I7. Settings change does not propagate to the Import wizard** — `ViewModels/SettingsViewModel.cs:119-140`, `ViewModels/ImportViewModel.cs:126, 409-427`
After Save → `_host.Reload()`, only Projects reloads. Import keeps: `Targets` from the old Desktop root (picking one → blocking "Không tìm thấy tài khoản…" with no way to refresh except re-picking the package), a step-2 plan built against old paths, and `BackupDir` (computed property, never re-notified) showing the old backup folder in step 2. Not a data-loss risk (Core re-plans), but the step-2 screen can describe a different target/backup than what Apply will use.
Fix: let `onSaved` also call an `Import.OnSettingsChanged()` that reloads targets, raises `BackupDir`, and drops back to step 1 if a plan exists.

## Minor

- **M1** `ImportViewModel.cs:312-317` — "Kiểm tra lại" (`RefreshRunning`) only re-reads the cached `ClaudeRunning`; it does not probe processes. After closing Claude the button does nothing until the next 3 s tick. Fix: pass a `Func<Task<bool>>` that runs `RefreshProcessesAsync`.
- **M2** `SettingsViewModel.cs:112-116` (`OpenBackup`) — `Directory.CreateDirectory(BackupDir)` on the *unsaved* textbox value: creates a folder at a typo path; empty/invalid text → `ArgumentException`/`IOException` unhandled → generic error dialog. Fix: validate, try/catch, only create the saved/effective dir.
- **M3** `SettingsViewModel.cs:119-140` (`SaveAsync`) — `_host.Settings` mutated before `Save()`; if `Save()` throws, in-memory settings diverge from disk/porter. Also `RefreshStatusAsync` failure after a successful save shows "Không lưu được cài đặt". `AppSettings.Save` is non-atomic (crash → corrupt JSON → silent reset to defaults, logged).
- **M4** `ProjectsViewModel.cs:163` — `_ = LoadAsync()` fire-and-forget: exceptions outside the filter (e.g. `ArgumentException`, `JsonException`) become unobserved and the list just stays empty with no message.
- **M5** `ProjectsViewModel.cs:170-171`, `ProgressViewModel.cs:24` — `CancellationTokenSource` never disposed (no timer-based CTS, so negligible).
- **M6** `ExportDoneDialog.xaml:40` — pill "sha256 khớp nguồn" is hard-coded; `ExportResult.HashesVerified` is ignored (Core always returns true today; Codex porter may not).
- **M7** Export progress: Core reports `CanCancel=false` in export step 3 (verify), so export is not "huỷ lúc nào cũng được" as the spec says. Core-side; UI behaves correctly given the report.
- **M8** `ImportViewModel.cs:254` — dry-run uses `CancellationToken.None` while nav is locked; a slow plan on a large package cannot be cancelled.
- **M9** `ProgressDialog.xaml.cs:22-34` — `OnClosing` always cancels close while work runs, including Windows logoff/shutdown (app blocks session end). Acceptable during write phase; consider allowing when `CanCancel`.
- **M10** Design rule ("views reference theme keys only"): literal sizes remain — `ProjectsView.xaml:45` (13×13 icon), `:79/:82/:86` (260/420 skeleton & MaxWidth), `ImportStep2View.xaml:59-93` (MaxHeight 360, column widths 190/170), `MainWindow.xaml:8` (1120×720).

## Unresolved questions
- Is re-checking all sessions when re-selecting a project (unchecks are not remembered per project) intended?
- Should Import step 1 → Reset also reset `IsCopyMode` / `CreateDesktopEntries` / `SelectedTarget`? Currently they persist.

**Status:** DONE_WITH_CONCERNS
**Summary:** Build clean, tests 86/86; no deadlock in the progress-dialog pattern and no path found to write user data unexpectedly beyond I4. 7 important bugs (select-all checkbox stuck, Settings reset no-op, timer MessageBox storm, footer not locked during dry-run, IsLoading stuck, unhandled IO at startup, Settings→Import not propagated) + 10 minor.
**Concerns/Blockers:** Binding conclusions (I1) are from WPF semantics, not a runtime run; App has no automated tests.

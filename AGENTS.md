# AGENTS.md — ClaudeSessionPorter

C# tool (.NET 8) that moves Claude Code / Codex projects and sessions between machines and accounts, merging without ever deleting existing sessions.

Plan: `plans/261130-claude-session-porter/plan.md`. Design: `docs/DESIGN.md`. Approved mockup: `docs/session-porter/mockups/session-porter-main-window.html`.

## Two agents, one repo — file ownership (hard rule)
| Agent | May edit |
|---|---|
| **Codex** | `src/ClaudeSessionPorter.Core/Codex/**`, `src/ClaudeSessionPorter.Core/Markdown/**` (Markdown handoff feature, both directions), `tests/ClaudeSessionPorter.Tests/Codex/**`, `tests/ClaudeSessionPorter.Tests/Markdown/**`, `tests/fixtures/codex/**`, `tests/fixtures/markdown/**`, `plans/reports/codex-*.md`, `.github/**`, `CONTRIBUTING.md`, `SECURITY.md`, `CHANGELOG.md`, `packaging/**`, `docs/community/**`, checkboxes/Status in `phase-04-*.md`, `phase-05-*.md` and `phase-07-*.md` |
| **Claude** | everything else (`Core/Shared/**` incl. `Shared/Contracts`, `Core/Claude/**`, `Cli/**`, `App/**`, other tests, `docs/**`, `*.sln`, `*.csproj`, `Directory.Build.props`, `plans/**`) |

- Shared contract = `src/ClaudeSessionPorter.Core/Shared/Contracts/*`. Codex implements `CodexPorter : IAgentPorter`; CLI and WPF only talk to `IAgentPorter`.
- Need a contract change, a NuGet package, or an edit outside your area → append a request to `plans/reports/codex-contract-requests.md`. Do not edit the file yourself.
- Never edit or delete the other agent's tests.

## Safety
- Never write to the real `%USERPROFILE%\.claude`, `%LOCALAPPDATA%\Claude-Data`, or `%USERPROFILE%\.codex`. Read-only access is allowed for discovery; all write tests run in a sandbox under `%TEMP%`.
- Import is dry-run by default, backs up before writing, writes atomically (`.tmp` + move), refuses while the target app is running.
- Merge only adds or extends sessions; never deletes existing sessions.
- Fixtures committed to the repo must be anonymized (fake message text, real structure).
- No git commit/push unless the user asks.

## Conventions
- .NET 8, `Nullable` enabled (nullable warnings are errors), System.Text.Json.
- Async APIs take `IProgress<PorterProgress>?` and `CancellationToken`; no `.Result` / `.Wait()`.
- PascalCase types/members, `_camelCase` private fields, `Async` suffix, English code comments.
- Try/catch at I/O boundaries only; never swallow exceptions; log with context.

## Verify before reporting done
```
dotnet build ClaudeSessionPorter.sln
dotnet test ClaudeSessionPorter.sln
```
End reports with `**Status:** DONE | DONE_WITH_CONCERNS | BLOCKED | NEEDS_CONTEXT`, `**Summary:**`, `**Concerns/Blockers:**`.

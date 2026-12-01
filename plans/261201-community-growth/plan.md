# Plan: make Session Porter easy to find, trust and install

Status: planned. Repo: https://github.com/TruongGiangg/ClaudeSessionPorter (public, MIT).
Done already (Claude, 2026-12-01): LICENSE (MIT), English `README.md` + `README.vi.md`, screenshots in `docs/images/`, repo description + topics.

| # | Phase | Owner | Files | Status |
|---|---|---|---|---|
| 08 | English UI + CLI (language setting) | Claude | resx, `App/**`, `Cli/**`, `Core/Shared+Claude` | done on branch `feat/english-ui` (Core/Codex+Markdown: see prompt-codex-localize-core.md) |
| 09 | GitHub Actions: CI + release workflow | Codex | `.github/workflows/**` | planned |
| 10 | Community files + badges | Codex | `CONTRIBUTING.md`, `SECURITY.md`, `CHANGELOG.md`, `.github/ISSUE_TEMPLATE/**`, README badges | planned |
| 11 | Easier install: portable zip, winget, Scoop | Codex | `packaging/**` | planned |
| 12 | Outreach kit (drafts only, a human posts) | Codex | `docs/community/**` | planned |

Order: 09 → 10 → 11 → 12; phase 08 runs separately (it edits the same files as the app code, so Claude and Codex must not edit `App/**` at the same time). After 08, retake screenshots in English.

## Phase 08 – English UI + CLI (Claude)
- Move every Vietnamese string in `App/**` and `Cli/**` to resource files (`Resources/Strings.resx` = English default, `Strings.vi.resx`).
- Settings: Language = Auto (OS culture) / English / Tiếng Việt; applied at startup (restart note is acceptable).
- CLI: `--lang en|vi`, default from OS culture.
- Core `PorterException` messages are shown to users: localize them the same way or return error codes + format args.
- Done when: both languages render without truncation (check the longest strings), tests green, README says "UI: English / Vietnamese", new English screenshots.

## Phase 09 – CI + release workflow (Codex)
- `ci.yml`: on push/PR to `main` → `windows-latest`, setup .NET from `global.json`, `dotnet build` + `dotnet test`. Tests must not touch real `~\.claude`/`~\.codex` (they already use `%TEMP%` sandboxes).
- `release.yml`: on tag `v*` → `dotnet publish` App + Cli (`-r win-x64 --self-contained`), zip as `SessionPorter-<ver>-win-x64-portable.zip`, create a GitHub Release with the zip. The MSI needs Advanced Installer (not on runners) and stays a manual upload.
- README badges (build status, latest release, license).
- Done when: a PR shows green CI; pushing a test tag on a fork produces the zip.

## Phase 10 – Community files (Codex)
- `CONTRIBUTING.md` (build/test, ownership rules summary, "never write to real ~\.claude"), `SECURITY.md` (chat packages may contain secrets; how to report), `CHANGELOG.md` (from 0.1.0), issue templates: bug report (ask for Claude/Codex version, Windows version, `%LOCALAPPDATA%\ClaudeSessionPorter` log, **warn not to attach chat files**), compatibility report ("Claude Code X.Y changed the format"), feature request.
- Fixtures in issues/PRs must be anonymized – say so.

## Phase 11 – Easier install (Codex)
- Portable zip (from phase 09) documented in README.
- `packaging/winget/` manifests (installer type `wix`/`msi`, URL = Release asset, SHA256 filled by script) + instructions to submit to `microsoft/winget-pkgs` (the user submits the PR).
- `packaging/scoop/session-porter.json` manifest using the portable zip.
- Script `packaging/update-manifests.ps1` to refresh version + hash from a Release.
- Done when: `winget validate` passes locally and `scoop install ./session-porter.json` works in a sandbox.

## Phase 12 – Outreach kit (Codex writes, human posts)
`docs/community/`: honest, no-hype drafts in English and Vietnamese:
- Show HN post, Reddit (r/ClaudeAI, r/ClaudeCode, r/dotnet) post, short X/LinkedIn post, Viblo/blog article "Mất session Claude khi đổi máy – mình đã giải quyết thế nào".
- Short comment template for relevant issues in `anthropics/claude-code` (link only where it truly answers the issue).
- 30-second demo GIF script (steps to record, using fake data from `tests/fixtures`).
- Rules: state the limits (Windows only, undocumented formats, tested versions), never claim official affiliation with Anthropic or OpenAI, no private project names or paths in any sample.

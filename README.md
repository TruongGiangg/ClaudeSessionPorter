# Session Porter

**English** · [Tiếng Việt](README.vi.md)

[![CI](https://github.com/TruongGiangg/ClaudeSessionPorter/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/TruongGiangg/ClaudeSessionPorter/actions/workflows/ci.yml)
[![Latest release](https://img.shields.io/github/v/release/TruongGiangg/ClaudeSessionPorter)](https://github.com/TruongGiangg/ClaudeSessionPorter/releases/latest)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)
[![Portable ZIP guide](https://img.shields.io/badge/portable_ZIP-install_guide-blue.svg)](packaging/README.md#portable-zip)

A Windows tool (C# / .NET 8) that **moves Claude Code and Codex projects together with all their sessions** between machines and between accounts. After the move, the sessions show up in Claude Desktop / the CLI (and Codex) on the target machine as if you had worked there all along.

Typical use: you work on a company PC, go home, and find your Claude/Codex history missing. Export on one machine, import on the other.

![Session Porter main window](docs/images/main-window.png)

## Safety guarantees

- **Never deletes existing sessions.** Import only adds sessions or extends them; a newer local session is always kept.
- **Dry-run by default**, backup before writing, atomic writes (`.tmp` + move), and it refuses to run while Claude/Codex is open.
- Only chat data and metadata move. Source code, artifacts, remote sessions and connectors (they live on the server) are **not** transferred.
- Chat content is never rewritten; only metadata (project paths, sidebar entries) is mapped to the new machine.
- Nothing is sent over the network. Everything stays on your disk.

## Install

Download `SessionPorter-<version>-win-x64.msi` from [Releases](https://github.com/TruongGiangg/ClaudeSessionPorter/releases) (self-contained, no .NET install needed). It installs:

| File | Purpose |
|---|---|
| `SessionPorter.exe` | WPF desktop app |
| `csp.exe` | Command-line tool |

Requires Windows 10/11 x64.

> The app and the CLI are available in English and Vietnamese. The language follows your Windows display language by default; change it in **Settings → Language** (apps) or with `--lang en|vi` (CLI).

## Using the app

1. **Project & Export** – pick the Claude Code or Codex tab, select a project, tick the sessions to take along, click **Export** to create a `.cspkg.zip` package.
2. **Import** (3 steps: *Package and destination → Preview → Result*) – choose the package, map the project path to this machine and pick the target Claude Desktop account; review the dry-run merge plan (ADDED / UNCHANGED / EXTENDED / KEPT_LOCAL_NEWER / CONFLICT); apply. A progress dialog is shown and the operation can be cancelled.
3. **Export Markdown…** – select a session row and click this button to produce a `.md` context file for the *other* agent (Claude → Codex or back). It is a context file only; the session is not resumable from it.
4. **Settings** – data and backup folders for Claude Code, Claude Desktop and Codex (each shows whether it was found), the interface language, and version/compatibility information.

![Settings](docs/images/settings.png)

> Packages and Markdown files contain the full chat, which may include secrets you once pasted. Do not upload them to public services. The "redact keys/tokens" option is pattern-based and can miss things, so review the file before sharing.

## Command line

```powershell
csp list   [--agent claude|codex]
csp export [--agent claude|codex] --project <project path> --out <file.cspkg.zip> [--sessions id1,id2]
csp import --package <file.cspkg.zip> --target <project path on this machine>
           [--map "<old>=><new>"] [--conflict skip|copy] [--allow-unknown-version]
           [--backup-dir <path>] [--apply]
csp markdown --agent claude|codex --project <path> --session <id> --out <file.md>
           [--include-tools] [--max-chars N] [--from-turn N] [--last-turns N]
           [--include-subagents] [--redact] [--summary [N]]
```

Import is a dry-run unless you add `--apply`. Example – moving a project from the office PC to your home PC:

```powershell
# Office PC
csp export --project E:\Work\MyProject --out MyProject.cspkg.zip

# Home PC: preview first, then apply
csp import --package MyProject.cspkg.zip --target D:\Dev\MyProject
csp import --package MyProject.cspkg.zip --target D:\Dev\MyProject --apply
```


## Supported versions

- Claude Code: tested with 2.1.330. Packages from newer versions trigger a warning and need `--allow-unknown-version`.
- Codex: the SQLite schema version is checked before anything is written.

These tools read **undocumented internal formats** of Claude Code and Codex, so a future release of either may break compatibility. Please open an issue if something changes.

## Development

Requires .NET SDK 8.0.421 (see `global.json`).

```powershell
dotnet build ClaudeSessionPorter.sln
dotnet test  ClaudeSessionPorter.sln
```

The MSI is built with Advanced Installer: run `build-installer.cmd` (output in `installer/bin/`).

Layout:

```
src/ClaudeSessionPorter.Core   Logic: Shared, Claude, Codex, Markdown
src/ClaudeSessionPorter.Cli    csp.exe
src/ClaudeSessionPorter.App    WPF app (VciDesignSystem theme)
tests/                         xUnit + anonymized fixtures
docs/DESIGN.md                 Design system and mockup
plans/                         Plans and review reports
```

Tests that write data run only in sandboxes under `%TEMP%` and never touch your real `~\.claude` or `~\.codex`.

## License

[MIT](LICENSE)

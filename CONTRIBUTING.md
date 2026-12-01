# Contributing to Session Porter

Build on Windows x64 using the .NET SDK pinned in [global.json](global.json). Run the solution build and tests before opening a pull request.

```powershell
dotnet build ClaudeSessionPorter.sln
dotnet test ClaudeSessionPorter.sln
```

Read [AGENTS.md](AGENTS.md) for the collaboration boundaries. Codex owns the Codex and Markdown areas of Core and their tests and fixtures, plus the community and packaging files listed there. Claude owns the shared contracts, Claude integration, desktop app and CLI. Coordinate cross-area changes through the requests file named in AGENTS.md.

Run any test that writes session data in a sandbox under `%TEMP%`. Never write test data to `%USERPROFILE%\.claude`, `%LOCALAPPDATA%\Claude-Data`, or `%USERPROFILE%\.codex`. Use synthetic or anonymized fixtures in issues and pull requests. A fixture should preserve the relevant record structure while replacing chat text, tokens, paths, account identifiers and project names.

Choose the closest [issue form](https://github.com/TruongGiangg/ClaudeSessionPorter/issues/new/choose) for bugs, format changes or feature requests. Use the private process in [SECURITY.md](SECURITY.md) for security reports.

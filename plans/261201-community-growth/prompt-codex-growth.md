# Prompt for Codex – community growth phases 09–12

Repo: E:\Work\SourceForDev\ClaudeSessionPorter (public: github.com/TruongGiangg/ClaudeSessionPorter, branch `main`).
Read first: `AGENTS.md`, `plans/261201-community-growth/plan.md`, `README.md`.

Do phases 09, 10, 11, 12 in that order, one commit-ready change per phase. Do NOT edit `src/ClaudeSessionPorter.App/**` or `src/ClaudeSessionPorter.Cli/**` (phase 08 is Claude's). Files you may create/edit for this task: `.github/**`, `CONTRIBUTING.md`, `SECURITY.md`, `CHANGELOG.md`, `packaging/**`, `docs/community/**`, README badge lines only. (`AGENTS.md` ownership table now lists these for you.)

Rules:
- Never write to the real `~\.claude`, `%LOCALAPPDATA%\Claude-Data`, `~\.codex`. No private paths/project names in docs or samples.
- Do not commit, push, create tags/releases, or submit PRs to other repos – the user does that.
- Verify what you can: workflow YAML lint, `dotnet publish` of the portable zip locally, `winget validate`, Scoop manifest JSON validity. State what could not be run.
- Never claim affiliation with Anthropic or OpenAI. Tone: factual, state limits.

Report to `plans/reports/codex-community-growth-261201.md`, ending with `**Status:**`, `**Summary:**`, `**Concerns/Blockers:**`.

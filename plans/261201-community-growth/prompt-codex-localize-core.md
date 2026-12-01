# Prompt for Codex - localize Core/Codex and Core/Markdown messages (phase 08b)

Run this AFTER branch `feat/english-ui` is merged into `main` (it adds the localization infrastructure).
Repo: E:\Work\SourceForDev\ClaudeSessionPorter. Read `AGENTS.md` first.

Goal: error messages, warnings, step labels and notes shown to users from **your** Core areas must exist in English (default) and Vietnamese, like the rest of the app.

Your files only: `src/ClaudeSessionPorter.Core/Codex/**`, `src/ClaudeSessionPorter.Core/Markdown/**`, your tests/fixtures.
Do not edit `Core/Shared/**`, `Core/Claude/**`, `App/**`, `Cli/**`.

How the infrastructure works (see `Core/Shared/Localization/*` and `Core/Resources/`):
- `CoreText.Get("Key")` / `CoreText.Format("Key", args...)` look up `Core/Resources/CoreStringsEn.resx` (English, default) and `CoreStringsVi.resx` (Vietnamese). Both files are embedded in the main assembly (no satellite DLLs). Language comes from `AppLanguage.Current` (set by the app/CLI at startup).
- Because both resx files are shared with Claude's code, **do not edit them directly** (merge conflicts). Instead create your own pair: `Core/Resources/CodexStringsEn.resx` / `CodexStringsVi.resx` and a small `Core/Codex/CodexText.cs` modeled on `CoreText` (`new ResourceText("ClaudeSessionPorter.Core.Resources.CodexStrings", typeof(CodexText).Assembly)`). Key prefix `Codex_` / `Markdown_`.
- Find strings: `grep -rIEi '[àáảãạăằắẳẵặâầấẩẫậèéẻẽẹêềếểễệìíỉĩịòóỏõọôồốổỗộơờớởỡợùúủũụưừứửữựỳýỷỹỵđ]' src/ClaudeSessionPorter.Core/Codex src/ClaudeSessionPorter.Core/Markdown --include=*.cs` (ignore comments).

Rules:
- Vietnamese resx value = the ORIGINAL Vietnamese text unchanged; English value = natural English. Same `{0}`/`{1}` placeholders in both.
- Step labels that are `static readonly` arrays/consts must become properties (`=>`) so they follow the language chosen at startup.
- Generated Markdown **document headings/labels** (the .md file you write for the other agent) follow the same language setting; the **conversation content itself** must never be translated or changed.
- Tests that assert Vietnamese message text must call `AppLanguage.Apply("vi")` (or assert on English after `Apply("en")`); do not leave them depending on the OS language.
- Add a parity test like `tests/ClaudeSessionPorter.Tests/Shared/CoreResourceParityTests.cs` for your two resx files.
- Never write to the real ~\.claude / ~\.codex. No commit/push.

Verify: `dotnet build ClaudeSessionPorter.sln`, `dotnet test ClaudeSessionPorter.sln`. Report to `plans/reports/codex-localize-core-<date>.md` ending with `**Status:**`, `**Summary:**`, `**Concerns/Blockers:**`.

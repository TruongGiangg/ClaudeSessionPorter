# DESIGN.md — ClaudeSessionPorter (WPF)

Design system for the desktop app. **Single theme: VciDesignSystem (green).** No theme switching.
Source of truth for values = this file; the approved mockup
[`docs/session-porter/mockups/session-porter-main-window.html`](session-porter/mockups/session-porter-main-window.html) uses exactly these tokens.
WPF: every value below lives in one `Themes/VciDesignSystem.xaml` ResourceDictionary — no inline hex, sizes or radii in views.

## 1. Color tokens

| WPF key (Color / Brush) | Hex | CSS var (mockup) | Use |
|---|---|---|---|
| AccentColor / AccentBrush | #1AA64B | `--accent` | Toggle on, selected nav bar, primary hover |
| AccentLightColor / AccentLightBrush | #E7F6EC | `--accent-light` | Card header band, selected row / list item / nav, focused input bg, "Nối tiếp" pill bg |
| AccentMidColor / AccentMidBrush | #34B45E | `--accent-mid` | Focus border, selected choice-card border, selected KPI filter border |
| AccentDarkColor / AccentDarkBrush | #15803D | `--accent-dark` | Primary button bg, card header text, links, icon buttons |
| BorderColor / BorderBrush | #E3E8E4 | `--border` | Default borders, grid lines, dividers |
| BorderHoverColor / BorderHoverBrush | #CBD5D0 | `--border-hover` | Card outline, hover border, toggle off track |
| TextPrimaryColor / TextPrimaryBrush | #14201A | `--text-primary` | Main text |
| TextSecondaryColor / TextSecondaryBrush | #5B6B61 | `--text-secondary` | Labels, column headers, notes |
| TextTertiaryColor / TextTertiaryBrush | #9CA3AF | `--text-tertiary` | Hints, paths in list, unchanged rows |
| PanelBgColor / PanelBgBrush | #FFFFFF | `--panel-bg` | Window body, pages, grids, inputs |
| PanelGradientBrush | #FFFFFF → #F7FCF9 (vertical) | `--panel-grad` | Header band, footer band, dialog footer |
| SurfaceColor / SurfaceBrush | #F5FAF6 | `--surface` | Hover bg, read-only input, empty-state icon tile |
| SurfaceGradientBrush | #F5FAF6 → #ECF4EE (vertical) | `--surface-grad` | Card body, KPI tile |
| SuccessColor / SuccessBrush | #16A34A | `--success` | "Thêm mới", ok alerts, process "đã tắt" dot |
| WarningColor / WarningBrush | #E5A700 | `--warning` | "Rẽ nhánh", "thử nghiệm", warn alerts |
| ErrorColor / ErrorBrush | #E2231A | `--error` | Process "đang chạy", blocking alerts |
| OnAccentColor / OnAccentBrush | #FFFFFF | `--on-accent` | Text on primary button / current step |

### Derived tints (precomputed brushes — mockup uses `color-mix`)
| WPF key | Formula | Use |
|---|---|---|
| SuccessTintBrush | Success @ 13% over PanelBg | "Thêm mới" pill bg |
| WarningTintBrush | Warning @ 15% | "Rẽ nhánh" / "thử nghiệm" pill bg |
| ErrorTintBrush | Error @ 12% | error pill bg |
| NeutralTintBrush | TextTertiary @ 14% | "Không đổi" pill bg |
| SecondaryTintBrush | TextSecondary @ 12% | "Giữ bản máy này" pill bg |
| AlertErrorBg / AlertErrorBorder | Error @ 7% / 45% | Blocking alert |
| AlertWarnBg / AlertWarnBorder | Warning @ 8% / 50% | Warning alert |
| AlertOkBg / AlertOkBorder | Success @ 7% / 40% | Success alert |
| OverlayBrush | #14200E @ 35% (`rgba(10,20,14,.35)`) | Modal dim |

Semantic rule: AccentDark = the single primary action per surface. Success / Warning / Error only for status (merge actions, process state, alerts), never decoration.

## 2. Typography
- Font: **Segoe UI**. Mono (paths, IDs, file names): **Cascadia Mono**, fallback Consolas.
- Scale: **10 · 11 · 12 · 13 · 15** only.

| Role | Size | Weight | Brush |
|---|---|---|---|
| Window title | 15 | SemiBold | TextPrimary |
| Window subtitle | 11 | Normal | TextTertiary |
| Page / project title | 15 | SemiBold | TextPrimary |
| Card header | 12 | SemiBold | AccentDark |
| Section label | 11 | SemiBold, UPPERCASE, +0.04em | TextSecondary |
| Field label | 11 | Normal | TextSecondary |
| Input / value | 13 | Normal | TextPrimary (mono inputs 12) |
| Grid cell / button / body | 12 | Normal (button primary SemiBold) | TextPrimary |
| Grid column header | 11 | SemiBold | TextSecondary |
| KPI value | 15 | SemiBold, tabular digits | TextPrimary |
| Pill | 11 | SemiBold | status brush |
| Hint / meta / ID | 10–11 | Normal | TextTertiary |

Numbers in grids/KPIs: tabular figures, right-aligned.

## 3. Spacing · radius · border
- 4 px grid. Page padding `20,18`. Section gap 16, card→card 12, field→field 10, label→field 4.
- Radius: **4** (pills), **6** (cards, inputs, buttons, KPI, choice cards, grid frame), **8** (window, dialog), 50% (status dots, step circles).
- Border 1 px everywhere; selected choice card 2 px AccentMid (reduce padding by 1 to avoid shift).
- Padding: button `10,5` (primary `16,6`, MinWidth 104); icon button 28×28; input `6,4`; card header `14,9`; card body `14,10`; KPI `12,9`; grid cell `10,7`; list item `12,9`.

## 4. Shell (main window)
- Window 1120 × 720 (min), radius 8.
- **Header band** (PanelGradient, bottom border): logo tile 30×30 (AccentLight bg, AccentDark icon) + title 15 / subtitle 11; right side: machine name (11 tertiary, mono), process chips `Claude: …` `Codex: …`, refresh icon button.
- **Nav rail** 184 px, right border: Project & Export · Import · Cài đặt. Item `16,9`, 16 px icon + 12 SemiBold; selected = AccentLight bg + 3 px Accent left bar + AccentDark text; hover = Surface.
- **Page** area scrolls; PanelBg.
- **Footer band** (PanelGradient, top border): hint text (11 secondary) left, FlatButtons, then exactly **one AccentButton at bottom-right**.

## 5. Components

| Component | Spec |
|---|---|
| AccentButton | AccentDark bg, OnAccent text 12 SemiBold, radius 6; hover Accent; disabled 45% opacity |
| FlatButton | transparent, 1 px Border, radius 6; hover Surface + BorderHover |
| IconButton | 28×28 FlatButton, AccentDark icon |
| Link | AccentDark 12 SemiBold, underline on hover |
| TextBox | PanelBg, 1 px Border, radius 6; hover BorderHover; focus AccentMid border + AccentLight bg; read-only Surface bg + TextSecondary |
| SearchBox | TextBox 12 with 13 px search icon left (TextTertiary) |
| ComboBox | same chrome as TextBox |
| Segmented | 1 px Border radius 6, equal segments, selected AccentLight bg + AccentDark text (Claude Code / Codex) |
| Toggle | 36×20 track (BorderHover → Accent), 16 px white thumb, 200 ms |
| ChoiceCard | Border 1 radius 6 PanelBg, title 12 SemiBold + desc 11 secondary; selected 2 px AccentMid + AccentLight bg + AccentDark title |
| Card (RoundedGroupBox) | 1 px BorderHover radius 6; header AccentLight band (optional right aside 11 secondary); body SurfaceGradient. Never nest cards |
| KPI tile | SurfaceGradient, 1 px Border, radius 6; label 11 secondary + value 15 SemiBold. Filter variant: hover BorderHover, selected AccentMid border + AccentLight bg |
| Project list item | name 12 SemiBold, path 10 mono tertiary (ellipsis), meta 11 secondary; selected AccentLight + 3 px Accent left bar |
| DataGrid | frame 1 px Border radius 6; sticky header 11 SemiBold secondary; rows 12, hover Surface, selected AccentLight; muted row = TextTertiary; checkbox column 32 px (header = tri-state select all) |
| Pill | radius 4, `8,2`, 11 SemiBold. Thêm mới = Success/SuccessTint · Nối tiếp = AccentDark/AccentLight · Không đổi = TextTertiary/NeutralTint · Giữ bản máy này = TextSecondary/SecondaryTint · Rẽ nhánh, thử nghiệm = Warning/WarningTint · neutral = TextSecondary + 1 px Border |
| Alert | radius 6, `12,10`, 18 px icon in status color, title 12 SemiBold + body 11 secondary, optional FlatButton right |
| Process chip | pill radius 12, 1 px Border, 7 px dot; off = Success dot; running = Error dot + Error border |
| Stepper | 22 px circles: todo BorderHover outline; current AccentDark fill + OnAccent number + AccentDark label; done AccentLight fill + AccentMid border; 40 px connector BorderHover |
| Key-value grid | 2 columns (label 120 px, 11 secondary / value 12–13) |
| Empty state | centered 52 px icon tile (Surface, radius 12), title 13 SemiBold, body 12 secondary (max 420), actions |
| Loading | placeholder bars Surface radius 4, opacity pulse 1.1 s |
| Dialog | 460 px, radius 8, BorderHover, soft shadow; header icon + 13 SemiBold; footer PanelGradient with AccentButton right; Overlay dim |
| ProgressBar | height 6, radius 3, track Border, fill Accent; determinate (file count based), value animates ≤150 ms linear. Above: current step 12 + percent 12 SemiBold tabular right; below: current file 11 mono tertiary (ellipsis) + `done/total file` 11 tertiary |
| Progress step list | 16 px marker per step: todo BorderHover ring; current 2 px Accent ring + pulsing Accent dot, label 12 SemiBold TextPrimary; done AccentLight fill + AccentMid border + check, label TextSecondary |
| Progress dialog | Dialog + ProgressBar + step list; footer note 11 tertiary + FlatButton `Huỷ`. Export: cancel allowed (partial package deleted). Import apply: cancel only during backup step, disabled once writing starts. Closes itself on success → Export done dialog / Import step 3 |

States required for every control: default / hover / focus / selected / disabled. Every data surface: empty / loading / error.
Motion: 120–200 ms ease, no bounce.

## 6. Screens (approved mockup)
1. Project & Export (Claude / Codex) — list + session grid + KPI; footer: warning hint + `Export N session…`.
2. Export progress dialog → Export done dialog.
3. Import step 1 — package manifest, target bucket, conflict choice, path map.
4. Import step 2 — dry-run plan (KPI filters + grid), blocked state when Claude/Codex running; `Áp dụng` opens the progress dialog (backup → write sessions → sidebar entries → verify).
5. Import step 3 — result, verification, backup location.
6. Projects empty state.
7. Cài đặt — data folders, backup, **Phiên bản** (app version, package format, tested Claude/Codex versions).

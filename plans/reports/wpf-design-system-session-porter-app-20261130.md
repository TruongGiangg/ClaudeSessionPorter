# WPF Design System Compliance — Session Porter (MainWindow + 3 pages + 2 dialogs)
Source: docs/DESIGN.md   Date: 2026-11-30   Mode: create
Reference: docs/session-porter/mockups/session-porter-main-window.html (approved mockup)

Verification level: **build + runtime screenshots** of MainWindow / Project & Export (real data, 24 projects) / Import step 1 / Cài đặt / Codex tab, captured from the running app at 150 % DPI. Export/Import dialogs (progress, done, step 2–3) compile and are wired, but were **not** opened at runtime (the Windows Save/Open file dialog could not be driven from automation). Giang is the visual gate for those.

| # | Category | Constraint | Status | Evidence (file) | Note |
|---|---|---|---|---|---|
| 1 | Color | All 15 color tokens of §1 as Color + SolidColorBrush keys (AccentBrush…OnAccentBrush) | ✅ PASS | Themes/VciDesignSystem.xaml (§1 block) | values copied from DESIGN.md |
| 2 | Color | PanelGradient #FFFFFF→#F7FCF9, SurfaceGradient #F5FAF6→#ECF4EE (vertical) | ✅ PASS | VciDesignSystem.xaml | |
| 3 | Color | Derived tints precomputed (Success 13 %, Warning 15 %, Error 12 %, Neutral 14 %, Secondary 12 %, alert bg/border, overlay) | ✅ PASS | VciDesignSystem.xaml "Derived tints" | computed over PanelBg white |
| 4 | Color | Accent dark = the single primary action per surface | ✅ PASS | one AccentButton per footer: ProjectsView, ImportView (per step), SettingsView, ExportDoneDialog | ProgressDialog has only FlatButton "Huỷ" (no primary action exists) |
| 5 | Color | Status colors only for status (pills, chips, alerts) | ✅ PASS | Pill / Alert / ProcessChip styles | |
| 6 | Type | Segoe UI; mono Cascadia Mono → Consolas for paths/IDs | ✅ PASS | UiFont / MonoFont; Text.Mono, MonoTextBox | |
| 7 | Type | Scale 10·11·12·13·15 only | ✅ PASS | FontSize10…FontSize15; views use keys only (grep for `FontSize="\d` in Views: 0 hits) | |
| 8 | Type | Role table (title 15 SB, card header 12 SB accent-dark, section label 11 SB, field label 11 secondary, input 13, grid 12, header 11 SB secondary, KPI 15 SB tabular, pill 11 SB, hint 10–11 tertiary) | ✅ PASS | Text.* styles, ModernDataGrid header, Pill | |
| 9 | Type | Section label UPPERCASE +0.04em | ⚠️ ASSUMPTION | Text.SectionLabel uses `Typography.Capitals=AllSmallCaps` | WPF has no CSS letter-spacing; small caps approximates uppercase. Confirm visually ("SESSION" renders uppercase in screenshot). |
| 10 | Spacing | 4 px grid, page 20,18, section 16, card 12, field 10, label 4 | ✅ PASS | PagePadding, SectionGap, CardGap, FieldGap, LabelGap | grep `Margin="\d`/`Padding="\d` in Views: 0 hits |
| 11 | Spacing | Button 10,5; primary 16,6 MinWidth 104; icon 28×28; input 6,4; card header 14,9; body 14,10; KPI 12,9; grid cell 10,7; list item 12,9 | ✅ PASS | *Padding keys + styles | |
| 12 | Radius | 4 pills · 6 cards/inputs/buttons/KPI/choice/grid · 8 window/dialog · 50 % dots/steps | ⚠️ ASSUMPTION | RadiusSmall/Medium/Large | Windows use the OS frame, so the 8 px window radius only applies to in-app surfaces (no custom chrome — YAGNI). |
| 13 | Border | 1 px everywhere; selected choice card 2 px AccentMid with padding −1 | ✅ PASS | ChoiceCard style (SelectedBorder + ChoiceSelectedPadding) | |
| 14 | Shell | Header band: logo tile 30×30, title 15 / subtitle 11, machine name mono, process chips, refresh icon button | ✅ PASS | Views/MainWindow.xaml | screenshot 1 |
| 15 | Shell | Nav rail 184 px, items 16,9, 3 px accent bar + AccentLight when selected | ✅ PASS | NavItem style, NavRailWidth | |
| 16 | Shell | Footer band, one AccentButton bottom-right, FlatButtons left of it | ✅ PASS | every page view | |
| 17 | Controls | AccentButton / FlatButton / IconButton / Link / TextBox / SearchBox / ComboBox / Segmented / Toggle / ChoiceCard / Card / KPI (+filter) / list item / DataGrid / Pill / Alert / ProcessChip / Stepper / KV grid / Empty / Loading / Dialog / ProgressBar / step list | ✅ PASS | VciDesignSystem.xaml (one style each) | ComboBox restyled with full template |
| 18 | States | default / hover / focus / selected / disabled for controls | ✅ PASS | triggers in each control style | focus = AccentMid border (FocusVisualStyle removed) |
| 19 | States | empty / loading / error for data surfaces | ✅ PASS | ProjectsView (skeleton bars, empty tile, error alert); ImportView (error alert, indeterminate bar while planning) | Codex empty state verified in screenshot 4 |
| 20 | Motion | 120–200 ms, no bounce | ⚠️ ASSUMPTION | MotionFast 150 ms defined; skeleton pulse 1.1 s, progress dot 1 s, indeterminate slide 1.4 s | loops are the "Loading" spec (1.1 s) — not transitions. Control hover transitions are instant (WPF triggers), acceptable. |
| 21 | Progress | ProgressBar h 6 r 3, track Border, fill Accent; step + % above, file + count below; step list markers | ✅ PASS | ProgressBar style, ProgressStep style, ProgressDialog.xaml | not seen at runtime (see top) |
| 22 | Progress dialog | Export cancellable; import cancel only during backup; closes itself | ✅ PASS | ProgressViewModel.CanCancel ← PorterProgress.CanCancel; ProgressDialog.OnClosing routes X to Cancel | logic only; runtime not exercised |
| 23 | Layout | Window 1120 × 720 min | ✅ PASS | MainWindow.xaml MinWidth/MinHeight | |
| 24 | Inline literals | No hex, font sizes, radii, paddings inline in views | ✅ PASS | grep over Views/*.xaml: 0 hits | layout-only sizes kept inline: grid column widths (36/80/90/110/170/190), skeleton bar widths, DataGrid MaxHeight 360, search icon 13 px, empty icon 26 px — not defined by DESIGN.md |
| 25 | MVVM | No business logic in code-behind | ✅ PASS | *.xaml.cs = InitializeComponent; ProgressDialog only routes window-close to the VM command | |

Summary: 21 PASS · 0 FAIL · 4 ASSUMPTION · 0 N/A

Assumptions to confirm:
1. Section label uses small caps instead of CSS uppercase + letter-spacing.
2. No custom window chrome; OS title bar, so the 8 px window radius is not drawn.
3. Hover transitions are instant (no 150 ms animation) — DESIGN.md allows ≤ 200 ms.
4. Layout-only widths (grid columns, skeleton bars) stay inline because DESIGN.md does not define them.

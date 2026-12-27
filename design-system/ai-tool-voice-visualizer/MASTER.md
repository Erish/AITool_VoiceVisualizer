# Design System: AITool VoiceVisualizer

Generated with the ui-ux-pro-max skill (search.py --design-system,
density 8 / variance 3 / motion 2, plus --stack winui and --domain ux
searches) and adapted to Fluent / WinUI 3. Where the generated palette
conflicted with the user's direction (Desktop Acrylic backdrop, system
light/dark theme), the user's direction and WinUI theme resources win.

## Direction
- Dense professional dashboard, minimalism: scan speed and data density
  over decoration; high-contrast neutral surfaces, crisp 1px borders,
  semantic status colors.
- Materials: Desktop Acrylic window backdrop (user direction), custom
  title bar, translucent Fluent cards above it.
- Color: WinUI theme resources only for chrome
  (CardBackgroundFillColorDefaultBrush, CardStrokeColorDefaultBrush,
  TextFillColorPrimary/SecondaryBrush, AccentTextFillColorPrimaryBrush,
  AccentButtonStyle) — no hardcoded hex for surfaces/text. Data series
  keep semantic colors (pitch cyan/blue, F1-F4 red/orange/amber/green/
  magenta) with per-theme variants for contrast.
- Typography: Segoe UI Variable hierarchy 20/15/14/13/12/11;
  numeric readouts and log in Cascadia Mono (tabular figures).
- Spacing: 8pt rhythm (4/8/12/16), card padding 16x12, corner radius
  8 cards / 4 graph surfaces, minimum control height 32.
- Icons: Segoe Fluent Icons glyphs only, 14-16px, icon+label buttons,
  accent style for the primary action of each card.
- Accessibility: AutomationProperties.Name on interactive controls,
  visible focus (default WinUI), text contrast >= 4.5:1 in both themes,
  legend uses dot + label (not color alone), empty states explain the
  next action.

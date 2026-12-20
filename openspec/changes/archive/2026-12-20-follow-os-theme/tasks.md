# Tasks

## 1. Palette with two sets of values

- [x] 1.1 Turn `Palette` members into static properties filled by `Palette.Use(ThemeVariant)`, light by default, with the light and dark values from design.md; verify a test in `Brim.Tests` that `Use(Dark)` gives the dark `Film`, `Ink` and `Band` and `Use(Light)` restores today's values
- [x] 1.2 Add the roles `Band`, `OnBand`, `OnBandQuiet` (renamed from `OnInk`/`OnInkQuiet`), `OnOrange`, `OnAccent`, `OrangeHover`, `BandHover`, `BandDisabled`, `AccentHover`, `TreemapGround`, `TreemapLine`; verify `dotnet build` succeeds with no remaining reference to `OnInk`

## 2. Use the roles everywhere

- [x] 2.1 In `MainWindow`, paint the header band with `Band`, the Scan button and the "cached" mark text with `OnOrange`, and replace the hard-coded hover and disabled hex values with the new roles; verify no `Color.Parse` remains in `MainWindow` except the logo tiles
- [x] 2.2 In `ConfirmDialog`, use `OnAccent` for the proceed button text; verify by building and reading the code path for both the dangerous and the normal button
- [x] 2.3 In `TreemapControl`, take the label plate from `Palette.LabelPlate` (`Band` at 82%, set by `Use`) when drawing; verify a test that after `Palette.Use(Dark)` the label plate is the dark band
- [x] 2.4 In `TreemapImage`, take ground and line colours from `Palette.TreemapGround` and `Palette.TreemapLine`; verify the existing treemap tests pass and a test that the line colour follows `Use(Dark)`

## 3. Follow the OS at startup

- [x] 3.1 In `App`, leave `RequestedThemeVariant` at `Default`, read `ActualThemeVariant` in `OnFrameworkInitializationCompleted` before building `MainWindow`, call `Palette.Use`, pin `RequestedThemeVariant` to that variant and set the Fluent accent from the chosen `MintDeep`; verify `dotnet test` passes and the app starts in dark mode when Windows is set to dark
- [ ] 3.2 Run the app with Windows in light mode and check it looks as before; run it in dark mode with a real scan and check the header, list, usage bars, treemap tints, tile lines, labels, selection, confirm dialog and failure banner are legible; adjust only the values that fail and record any tint change in design.md

## Workflow follow-up

- Archive the change after review.

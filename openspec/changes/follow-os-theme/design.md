# Design

## Context

See proposal.md for why. The UI is built in code, without markup. Nearly every colour
comes from `Palette` (`src/Brim/Usage/Palette.cs`) as a `static readonly` brush, read
in about 70 places. `App.Initialize` sets `RequestedThemeVariant = ThemeVariant.Light`
and uses `Palette.MintDeepColor` as the Fluent accent. A few colours are written as hex
outside `Palette`: button hover and disabled grounds in `MainWindow`, the logo tiles,
and the `Ground`/`Ink` constants of `TreemapImage`. The treemap's per-kind tints live in
`FileKinds`.

## Goals / Non-Goals

**Goals:**
- One appearance per session, chosen before any window is built.
- Every colour the app paints comes from `Palette`, so a theme is one set of values.
- The light appearance looks the same as today.

**Non-Goals:**
- Resource bindings or `DynamicResource`-style lookups for live switching.
- New per-kind treemap tints, unless the dark check shows they fail (see Risks).

## Decisions

### Read the theme from Avalonia, then pin it

In `OnFrameworkInitializationCompleted`, before `MainWindow` is constructed, the app
reads `Application.ActualThemeVariant` with `RequestedThemeVariant` left at `Default`
(Avalonia then reports the OS variant). It tells `Palette` which set to use and then sets
`RequestedThemeVariant` to that same variant.

Pinning matters: with `Default`, Fluent's own controls (scroll bars, text boxes, menus)
would follow a later OS change live while `Palette` stays put, leaving a mixed window.
Pinned, the whole session stays in one appearance, as the spec asks.

Alternative: reading the Windows registry (`AppsUseLightTheme`). Rejected: Windows-only,
and Avalonia already abstracts this across platforms, which matches the
cross-platform goal.

### Palette values chosen once, not static readonly

`Palette`'s members become static properties with private setters, filled by one
`Palette.Use(ThemeVariant)` call (light is the default until then, so tests and code that
never call it keep today's colours). Since every window and control is created after the
call, call sites keep reading `Palette.Ink` and don't change.

`TreemapControl` held its label plate as a static brush made from `Ink`, and its static
initializer could run before `Palette.Use`. The plate moves into `Palette`
(`LabelPlate`, the band at 82%), set by `Use` and read when the control draws. Its
other static pens use orange, mint and white, which are the same in both themes.

Alternative: two palette objects passed into the windows. Rejected: it touches every
call site for no gain, because the choice never changes during a session.

### Split Ink into text and band

`Ink` today means both "text" and "dark ground". The split:

| Role | Used for | Light | Dark |
|---|---|---|---|
| `Ink` | text | `#33383D` | `#F1F5F9` |
| `Band` | header band, treemap label plate, tile lines | `#33383D` | `#151A1D` |
| `OnOrange` | text on the orange Scan button and the "cached" mark | `#33383D` | `#33383D` |

`OnInk` and `OnInkQuiet` are renamed to `OnBand` and `OnBandQuiet`. Their values stay
the same in both themes, because the band is dark in both.

The orange `#F97316` needs dark text in both themes, so `OnOrange` doesn't change.

### Dark values from the site

From `site/src/styles/global.css` (dark block):

| Role | Light (today) | Dark |
|---|---|---|
| `Film` window ground | `#E7E8EA` | `#1D2327` (paper) |
| `Sheet` panels | `#F6F6F7` | `#262E33` (well) |
| `Graphite` secondary text | `#4F555B` | `#A7B2BA` (muted) |
| `Rule` hairlines | `#CCCFD2` | `#364047` (rule) |
| `MintDeep` links, accent | `#0F766E` | `#5EEAD4` (link) |
| `Mint` bars, marks | `#2DD4BF` | `#2DD4BF` |
| `Orange` | `#F97316` | `#F97316` |
| `Failure` | `#A8321F` | `#A8321F` |

`MintDeep` is also the Fluent accent. In dark mode the accent `#5EEAD4` becomes a
light ground under white button text, so the confirm button's text uses a new role,
`OnAccent`: `#F6F6F7` in light mode, `#1D2327` in dark mode.

`Failure` is only ever a ground under `OnBand` text (the failure banner and the dangerous
confirm button), so it stays `#A8321F` in both themes. A lighter red would weaken that
contrast. The dangerous button keeps `OnBand` text; only the accent button uses `OnAccent`.

### Hard-coded colours move into Palette

| Today | New role | Light | Dark |
|---|---|---|---|
| `#FB923C` Scan hover | `OrangeHover` | `#FB923C` | `#FB923C` |
| `#454A50` Cancel hover (on band) | `BandHover` | `#454A50` | `#2A3237` |
| `#4A4F55` disabled on band | `BandDisabled` | `#4A4F55` | `#2F383E` |
| `#C5F2EA` skipped-link hover | `AccentHover` | `#C5F2EA` | `#1F4A46` |

The logo tiles (`MainWindow` 466-471) stay as fixed brand colours. They sit on the
band, which is dark in both themes.

`TreemapImage`'s `Ground` and `Ink` constants come from the palette as packed ARGB
values (`TreemapGround`, `TreemapLine`). Light keeps `#94989C` and `#33383D`. Dark uses
`#4A555C` for ground and `#151A1D` (the band) for lines.

## Risks / Trade-offs

- [Kind tints were picked for a light ground] → Check a real scan in dark mode by
  eye. If two tints blur together or one glares, adjust that tint only; the tints
  are kept the same in both themes unless the check fails.
- [A static field created from Palette before `Use` keeps the light value] → No
  static field reads a role that differs between themes; a test checks that
  `Palette.LabelPlate` follows `Use(Dark)`.
- [Exact dark hover and disabled values are a first guess] → Settle them by eye
  while implementing; they aren't part of the spec.

## Migration Plan

No data or settings change. Rollback is reverting the commit.

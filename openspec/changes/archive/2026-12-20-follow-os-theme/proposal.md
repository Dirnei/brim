# Proposal

## Why

The app is always light, while the project website has a dark look that the owner wants
the app to share. Most people who pick dark mode in Windows expect a desktop tool to
follow it, and a bright window stands out on a dark desktop.

## What Changes

- The app reads the Windows light/dark setting once at startup and uses a matching
  colour palette: the current light palette, or a new dark palette.
- The dark palette takes its values from the website's dark colours
  (`site/src/styles/global.css`): a slate ground with a hint of teal, light text, and
  bright mint for links. Orange and mint, the brand colours, stay as they are.
- The palette's roles are made safe for a dark ground: `Ink` today is both the text
  colour and the ground of the header band, the treemap label plate and the tile lines.
  It is split so text and dark grounds can differ.
- Colours that are hard-coded outside the palette (button hover and disabled colours)
  move into it, so each theme can set them.

Out of scope:
- Switching live when Windows changes its theme while the app runs. The new theme
  applies at the next launch.
- A theme setting or switch inside the app.
- The website's typefaces. The app keeps its current fonts.
- Changing the light palette beyond what the role split needs.

## Capabilities

### New Capabilities

None.

### Modified Capabilities

- `usage-view`: adds a requirement that the application uses a light or dark
  appearance to match the operating system's setting at startup.

## Impact

- `src/Brim/Usage/Palette.cs`: two sets of values, chosen once at startup; new roles.
- `src/Brim/App.cs`: the theme variant follows the OS instead of being fixed to light.
- `src/Brim/MainWindow.cs`, `src/Brim/ConfirmDialog.cs`, `src/Brim/Usage/TreemapControl.cs`,
  `src/Brim/Usage/TreemapImage.cs`: use the split roles and the palette's hover colours.
- No new dependencies. Native AOT compatibility is unaffected.

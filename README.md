<img src="docs/logo/brim-logo.svg" alt="Brim" width="320">

Brim shows what fills a disk. It scans a volume and draws the result as a treemap next
to a directory list. On NTFS it reads the file table directly instead of walking the
directories, which brings a scan of millions of files down to seconds. Measured figures
are in [docs/benchmarks.md](docs/benchmarks.md).

## The scanner never changes the volume it scans

The scanner opens the volume for reading only. A scan creates, changes or deletes
nothing on the scanned volume: no file contents, no timestamps, no filesystem settings,
and no temporary files, caches or logs of its own.

Two things outside the scanner do write, and both are the app's:

- The app keeps the last finished scan of each volume in `%LOCALAPPDATA%\Brim`, so it
  can show it again at the next start or when you choose that volume. If you scan the
  volume your profile is on, those files are on it.
- The app deletes a file or moves it to the Recycle Bin when you ask it to and confirm.

## Build and run

You need the .NET SDK named in [global.json](global.json).

```
dotnet build Brim.slnx
dotnet test Brim.slnx
dotnet run --project src/Brim
```

The app starts without administrator rights and stays that way. When you scan an NTFS
volume, Windows asks whether the scanner may have administrator rights:

- If you approve, the scanner reads the file table. This is the fast path, with exact
  sizes.
- If you decline, the scanner walks the directories instead. This is slower, and the
  result is marked as approximate.

The scanner also runs on its own; `--version` and a bare run print its options:

```
dotnet run --project src/Brim.Scanner -- --version
dotnet run --project src/Brim.Scanner
```

The stream it writes is described in [docs/protocol.md](docs/protocol.md).

## Architecture

The architecture is described as a [LikeC4](https://likec4.dev) model in
[docs/architecture](docs/architecture). It needs Node.js; nothing has to be installed
beforehand.

To browse the diagrams with live reload:

```
npx likec4 start docs/architecture
```

To check the model and to build the diagrams as a static site:

```
npx likec4 validate docs/architecture
npx likec4 build docs/architecture -o artifacts/architecture
```

## Website

The site at [dirnei.github.io/brim](https://dirnei.github.io/brim/) is built with
[Astro](https://astro.build) from `site/`. It renders the benchmarks and the protocol from
`docs/`, includes the architecture diagrams, and links the latest release. It is published by
`.github/workflows/pages.yml`.

```
cd site
npm ci
npm run dev
```

## Licence

Brim is free software under the [GNU General Public License, version 3](LICENSE) or,
at your option, any later version. Copyright (C) 2026 Christian Dirnhofer.

Brim comes with no warranty. If you pass on a changed version, you must pass on its
source under the same licence.

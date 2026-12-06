# Contributing to Brim

Thanks for wanting to help. This page says how to build Brim, what a change should look
like, and how it gets released.

## Build and test

You need the .NET SDK named in [global.json](global.json), on Windows 10 or 11.

```
dotnet build Brim.slnx
dotnet test Brim.slnx
dotnet run --project src/Brim
```

The build treats warnings as errors. A change is ready when the build is clean and all
tests pass.

## What the project cares about

- **Speed comes first.** Brim's goal is to be the fastest tool of its kind. If a change
  touches the scan, measure it before and after with the scanner's `--discard` option
  and say what you measured. [docs/benchmarks.md](docs/benchmarks.md) shows how.
- **The scanner never writes to the volume it scans.** No temporary files, no caches, no
  logs on the scanned volume.
- **Only the scanner is given administrator rights.** The app never runs elevated.
- **The scanner stays small.** `Brim.Core` and `Brim.Scanner` reference no Akka and no UI
  framework, and both must keep working under Native AOT. Tests check the first part.

## Where things go

All source is in `src/`. There are three projects, each with its tests in a sibling
`.Tests` project:

| Project | What it is |
|---|---|
| `Brim` | The app: the Avalonia UI and the Akka.NET scan sessions |
| `Brim.Core` | Scan strategies and the scanner protocol |
| `Brim.Scanner` | A thin executable around `Brim.Core`, run as its own process |

Inside a project, folders are features: everything a feature needs lives together.
Name things for what they are or do. Avoid catch-all names such as `Common`, `Helpers`,
`Utils`, `Services` or `Managers`.

## Changes that alter behaviour or structure

- **Behaviour** is specified in [openspec/specs](openspec/specs). If your change alters
  what Brim does, update the spec it belongs to in the same pull request.
- **The scanner protocol** is described in [docs/protocol.md](docs/protocol.md). A change
  to the stream must update that document and the protocol version.
- **Architecture** is described as a LikeC4 model in
  [docs/architecture](docs/architecture). If you add, remove or rewire a component,
  update the model and check it with `npx likec4 validate docs/architecture`.

## Commit messages

Releases are made by [release-please](https://github.com/googleapis/release-please),
which reads the commit subjects on `master`. Write them as
[Conventional Commits](https://www.conventionalcommits.org):

| Prefix | Use it for | Effect on the next release |
|---|---|---|
| `feat:` | Something new for the user | Raises the minor version |
| `fix:` | A repair | Raises the patch version |
| `docs:`, `test:`, `refactor:`, `chore:` | Changes without new behaviour | None |

Keep the subject to one line of at most 74 characters. A commit without a prefix is
left out of the changelog and does not lead to a release.

## Releases

You do not make releases by hand. release-please keeps a release pull request up to date
with the next version and the changelog. When a maintainer merges it, the tag and the
GitHub release are created, and the workflow in
[.github/workflows/release.yml](.github/workflows/release.yml) attaches the Windows
build: a zip with `Brim.exe` and `Brim.Scanner.exe`, which belong side by side.

## Reporting a bug

Open an issue and include the Brim version, the Windows version, the filesystem of the
volume, whether you approved the administrator prompt, and what you expected to see.
If a scan gives sizes you think are wrong, say what another tool reports for the same
directory.

## Licence of contributions

Brim is licensed under the [GNU General Public License, version 3 or later](LICENSE).
By opening a pull request you agree that your contribution is licensed the same way.

# Proposal

## Why

Disk-usage tools that walk the directory tree take tens of seconds to minutes on large
volumes. Reading the NTFS Master File Table directly can bring a scan of millions of
files down to seconds. This change builds the first vertical slice of a new disk-usage
tool whose goal is to be the fastest available: a local Windows scan shown as a treemap.

The slice also fixes the process and protocol boundaries that later work depends on
(cross-platform scanners, scanning over SSH, live updates), so those can be added
without restructuring.

## What Changes

Status markers: **[confirmed]** was decided by the project owner during exploration;
**[proposed]** is a recommendation that has not been explicitly accepted yet and should
be settled in design.

- **[confirmed]** Scan a local NTFS volume by reading the MFT instead of walking
  directories, and produce per-file and per-directory sizes.
- **[confirmed]** Report the space files actually occupy on disk (allocated size), with
  the stated file size as secondary information, and count data shared by several
  hard links once. Totals must not exceed what the volume has in use. When the
  directory-walk fallback cannot guarantee this, it says its totals are approximate.
- **[confirmed]** Show the result in a minimal treemap UI with a directory tree/list.
- **[confirmed]** Document the architecture with LikeC4 (context, containers,
  components, and dynamic views for the scan flow), suitable for publishing on GitHub.
- **[proposed]** The scanner never writes to the volume it scans; it opens the volume
  read-only and keeps results in memory unless the user asks to save them.
- **[confirmed]** Run the scanner as a separate headless process that streams results
  to the app over one protocol. Only the scanner is elevated; the UI runs unelevated.
  The same protocol is later reused over SSH. The scanner executable is a thin wrapper
  around a library that holds the scan logic and the protocol, and does not use Akka.
- **[confirmed]** Build the app on the Akka.NET 1.6 preview with Akka.Hosting on the
  generic host. Servus and Servus.Akka, planned earlier for startup code, are dropped:
  the owner made that conditional on Akka 1.6 working under Native AOT, and a test app
  with hosting, a DI-constructed actor and a stream published and ran as Native AOT
  without warnings.
- **[confirmed]** Run a benchmark spike first, comparing single-threaded walk, parallel
  walk and MFT read on a real volume, to replace the speed estimates with measurements
  before the design is fixed.
- **[proposed]** Publish the scanner as Native AOT so it is a small self-contained
  binary.
- **[proposed]** Fall back to a parallel directory walk when the MFT cannot be read
  (no admin rights, or a non-NTFS volume).
- **[proposed]** Use Akka.NET on the app side only: a session actor per scan target
  that owns the tree state, and Akka.Streams for ingesting the scanner's result stream.
  Akka is not used inside the scan itself.
- **[proposed]** Build the UI with Avalonia so it can run on Linux and macOS later.
  Alternatives have not been compared yet.

### Out of scope for this change

- Linux and macOS scanner backends (the project is confirmed to become cross-platform;
  Windows is first).
- Scanning over SSH (confirmed as a later goal).
- Live updates from the NTFS change journal (USN).
- Several saved snapshots, scan comparison, moving files.

Added during implementation at the owner's request: the last scan result is saved and shown
again at the next start, and an entry can be shown in File Explorer, moved to the Recycle Bin or
deleted permanently, each deletion after a confirmation. The scanner itself still never writes
to the volume; deleting is an action of the app that the user starts.

### Open questions

- The speed figures behind this proposal are estimates until the benchmark spike has
  run. See the measured baseline below for the one data point so far.
- Whether the app itself is published as Native AOT. Akka 1.6 allows it; Avalonia
  under Native AOT has not been tried in this project.

Settled in `design.md`: hard-link attribution (section 6), the wire format (section 7),
coordinating the host with the Avalonia UI loop (section 11), and the LikeC4
views and commands (section 13). The items marked **[proposed]** above are decided
there and listed for review under "Decisions taken without explicit confirmation".

### Measured baseline

A list-only directory walk of one real system volume (`robocopy /L`, not elevated,
2026-12-06) gives the figures the MFT scan has to beat. The volume holds about
3.76 million files in 727,000 directories on a 999 GB drive with 997 GB in use.

| Run | Time | Conditions |
|---|---|---|
| Walk, 1 thread | 2 min 50 s | First run, cold cache |
| Walk, 16 threads | 21 s | Second run, cache warmed by the first |

- The gap between the two runs mixes threading with cache warmth; it is not a
  measurement of parallel speed-up.
- 123 directories were skipped for lack of access rights.
- The walk summed 1,174 GB of stated file sizes, 176 GB more than the volume has in
  use. This is the over-count that the allocated-size and hard-link requirements
  remove.
- The MFT read time for this volume is still an estimate: roughly 4.5 million records
  of 1 KB each, so about 4.5 GB of mostly sequential reading plus parsing.

## Capabilities

### New Capabilities

- `volume-scan`: Scanning a storage volume to produce a size-annotated file tree,
  including strategy selection (MFT read or directory walk), the read-only guarantee,
  progress and cancellation.
- `scan-protocol`: The stream contract between a scanner process and the app: how a
  scan is started, how entries, progress, errors and completion are transmitted.
- `usage-view`: Presenting a scan result to the user as a treemap and a directory
  tree, including navigation and selection.

### Modified Capabilities

None. This is the first change in the project.

## Impact

- New repository; no existing code is affected.
- Introduces a .NET solution with three projects under `src/`, each with a sibling
  test project: `Brim` (app: UI and Akka-based session handling), `Brim.Core` (scan
  logic and protocol, no Akka or UI dependency) and `Brim.Scanner` (thin
  scanner executable).
- Dependencies: Akka.NET, Akka.Streams and Akka.Hosting 1.6 preview (confirmed);
  Avalonia (proposed); LikeC4 tooling for the docs.
- Requires administrator rights for the MFT fast path; without them the tool still
  works using the slower fallback.
- Windows 10/11 with NTFS is the only supported target for this change.

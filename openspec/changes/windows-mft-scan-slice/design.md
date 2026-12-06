# Design

## Context

See `proposal.md` for motivation, scope and the measured baseline, and the three specs
for required behavior. This document covers how the first slice is built.

Constraints that shape the approach:

- The repository is empty; this change creates the solution.
- The fast path needs administrator rights, but the UI must not run elevated.
- The scanner must later run on another machine over SSH, so it cannot depend on the
  app, on Akka or on a UI framework.
- The development machine has the .NET 10 SDK. The app uses the Akka.NET 1.6 preview
  (`1.6.0-beta8` at the time of writing), which targets .NET 10 only.

Several choices below were recommendations during exploration that the project owner
has not explicitly accepted. They are decided here so the slice can be planned, and
are listed under "Decisions taken without explicit confirmation" for review.

## Goals / Non-Goals

**Goals:**

- A file-table scan of a multi-million-file NTFS volume that clearly beats the
  measured parallel-walk baseline (about 20 s warm, about 3 min cold).
- One scan path through one protocol, so a remote scanner later needs a new transport
  and nothing else.
- Akka used where it carries real weight: scan session state and stream ingest.
- Startup code in the app that stays short: one registration method per feature.

**Non-Goals:**

- Showing a partial treemap while the scan runs. The file table is not in tree order,
  and the scan is expected to take seconds, so the treemap is built on completion.
- Keeping an elevated scanner alive between scans. Each scan starts one scanner
  process and may show one rights prompt.
- Exact allocated sizes and hard-link detection in the directory-walk fallback.
- Compression or encryption of the protocol stream.

## Decisions

### 1. Three projects, split by what is deployed

```
src/
  Brim.Core/            library: scan strategies and the protocol
    Ntfs/                 file-table reading and record parsing
    DirectoryWalk/        fallback strategy
    Protocol/             message types, writer, reader
  Brim.Core.Tests/
  Brim.Scanner/         executable: argument parsing, output channel, runs Brim.Core
  Brim.Scanner.Tests/
  Brim/                 app: Avalonia UI and Akka
    Volumes/              volume list, starting a scan
    ScanSessions/         session actor, scanner launch, stream ingest, tree build
    Treemap/              layout, drawing, selection, zoom
    DirectoryList/        tree list next to the treemap
  Brim.Tests/
docs/
  architecture/         LikeC4 model and views
  benchmarks.md         measured results
```

`Brim.Core` references no Akka or UI package and is marked AOT-compatible so
the compiler reports violations. The protocol reader lives in `Brim.Core` too; the app
uses it, and tests can round-trip writer and reader in one project.

Alternative considered: scan in-process in the app with only two projects. Rejected by
the owner (option B) because it forces the UI to run elevated and postpones the
boundary SSH needs.

### 2. The scanner writes to a named pipe locally, standard output otherwise

Windows cannot redirect the standard output of a process started elevated from a
non-elevated parent. So for local scans the app creates a named pipe restricted to the
current user, starts `Brim.Scanner` with the pipe name as an argument, and reads the
stream from the pipe. The scanner writes the same bytes to standard output when no
pipe is given, which is the mode a remote scan over SSH will use.

The scanner takes its channel as a plain stream, so both modes share all code past
argument parsing. Diagnostics go to standard error, never into the protocol stream.

Alternatives considered: a local TCP socket (needs port handling and is reachable by
other users on the machine); running the whole app elevated (rejected, see 1).

### 3. Elevation by rights prompt, with automatic fallback

For an NTFS volume the app starts the scanner with a request for administrator rights.
If the user declines, the app starts the scanner again without elevation; the scanner
then selects the directory walk by itself, and the scan description tells the app the
result will be approximate. The app never decides the strategy; it only reports what
the scanner chose. A non-NTFS volume is scanned without a rights prompt.

### 4. Read the file table from the raw volume

The scanner opens the volume device for reading only, asks the filesystem for the
record size and the location of the file table, reads the table's own first record to
get the list of extents the table occupies (it can be fragmented), then reads those
extents in order in large blocks.

Per record: apply the integrity fix-up, skip records not in use, and read

- the standard information (attributes such as reparse point),
- every file name with its parent reference, ignoring short-name-only entries,
- the allocated size of every attribute stored outside the record.

An entry's allocated size is the sum over all of its externally stored attributes, so
alternate streams, directory indexes and compressed data are counted where they live.
Content stored inside the record counts as zero; the file table itself is a file and
is counted through its own record. This is what makes the total comparable with the
volume's used space.

Records that continue another record (used when a file has many attributes) are
folded into their base record before the entry is emitted.

Alternatives considered:

- Asking the filesystem for one record at a time: one system call per record,
  millions of calls.
- Enumerating the change journal's file list: fast, but carries no sizes.
- Directory walk only: the baseline this change exists to beat, and it over-counts
  (see proposal, measured baseline).

### 5. One reader, several parsers, plain .NET

Reading is sequential on one thread. Blocks are handed to a small pool of parser
workers through a bounded channel; records are fixed-size and independent, so parsing
parallelises trivially. Folding continuation records and emitting entries happens on a
single consumer so the output needs no locks. The worker count and block size are set
from the benchmark results, not guessed.

No Akka here: the scan has no state to protect and no backpressure problem beyond what
a bounded channel gives.

### 6. Hard links: the first name carries the size

A file with several names produces one entry per name. The name stored first in the
file's record carries the sizes; the others are marked as links with zero size. The
choice is stable across scans of an unchanged volume, which the spec requires.

Alternative considered: a separate "shared" bucket in the tree. Clearer about what is
shared, but it needs UI of its own and changes how directory totals read. Deferred;
the protocol's link flag is enough to add it later without a protocol change.

### 7. Protocol: length-prefixed binary frames, entries in batches

- Every frame: a 4-byte little-endian length, a 1-byte kind, then the payload.
- Kinds: greeting (magic bytes and version), scan description, entry batch, progress,
  warning, outcome (completed / cancelled / failed).
- An entry batch carries many entries, up to about 64 KB per frame. Each entry: a
  64-bit identifier, a 64-bit parent identifier, flags (directory, link, reparse
  point), allocated size, stated size, and the name as length-prefixed UTF-16 code
  units copied as stored, so names that are not valid text survive.
- For file-table scans the identifier is the record number, which is why entries can
  be sent in table order with parents arriving later.
- Encoding and decoding are hand-written over spans, with no reflection, so they work
  under AOT and cost little per entry.

Batching matters for the app side: the stream pipeline handles a few thousand frames
for a multi-million-entry scan, not millions of elements.

Alternatives considered: Protobuf or MessagePack (a dependency and generated code in
the AOT scanner for a format with six message kinds); JSON lines (several times the
bytes and parse cost).

### 8. App side: one session actor per scan, a stream pipeline for ingest

```
  named pipe --> [ frame splitting ] --> [ decode ] --> [ session actor ]
                   Akka.Streams           Brim.Core       owns the scan state
                   (backpressure to the pipe)
```

- A session actor is created per scan. Its states are starting, receiving, completed,
  cancelled and failed. It owns the scanner process handle, the pipe and the tree
  under construction, so none of them needs a lock.
- The pipeline reads the pipe, splits frames and decodes them with the reader from
  `Brim.Core`. It delivers batches to the actor with acknowledgement, so a slow tree
  build slows the scanner down through the pipe instead of filling memory.
- The actor publishes throttled progress to the UI and, on completion, hands over the
  finished tree as an immutable snapshot.
- If the pipeline ends without an outcome frame, or the process exits early, the actor
  moves to failed. Cancellation closes the pipe and stops the process.

For a local pipe the backpressure is rarely exercised. The pipeline is here because
the same code will ingest a remote stream, where stalls and disconnects are normal,
and the session actor is where reconnect and supervision will attach.

### 9. Tree model: flat arrays, built once

The tree is held as parallel arrays indexed by a dense entry index: parent index,
first child, next sibling, flags, allocated size, stated size, and an offset into one
shared name buffer. A map from protocol identifier to dense index exists only during
the build. After the outcome frame the actor links children, rolls sizes up to
directories in one bottom-up pass, sorts children by size and freezes the result.

At about 4.5 million entries this is on the order of 250 MB, against well over 1 GB
for one object per entry. Entries whose parent never arrived are attached to a
placeholder directory, as the protocol spec requires.

### 10. UI: Avalonia with a custom-drawn treemap

- Squarified layout computed on a background thread for the current zoom root, only
  down to rectangles of about one pixel; anything smaller is drawn as part of its
  directory. This bounds the work by pixels on screen, not by entries.
- Drawn directly by one custom control, not as one visual element per rectangle.
- The directory list is virtualised and reads children from the tree on expansion.
- Selection and zoom root are shared state that both views observe.

Avalonia is chosen because the project is confirmed to become cross-platform.
Alternatives considered: WPF or WinUI (Windows only, which contradicts that goal).

### 11. Startup: generic host with Akka.Hosting started first, Avalonia owns the main thread

`Program.cs` builds a generic host, registers Akka through Akka.Hosting and calls one
registration method per feature folder, starts the host without blocking, then starts
Avalonia's desktop lifetime with access to the host's services. When the main window
closes, the app stops the host, which shuts the actor system down in order.

Actors are created with constructor injection through Akka.Hosting and registered in
its actor registry; view models receive them as required-actor references from the
service provider instead of looking them up by name.

Before the main window offers any scan, the app runs the scanner with a version
argument and continues only if the executable exists and reports a supported protocol
version; otherwise it shows the error required by the `usage-view` spec.

Servus and Servus.Akka were planned for this and then dropped by the owner, on the
condition that Akka 1.6 works under Native AOT. That was checked with a test app
(Akka.Hosting, an actor constructed through dependency injection, an Akka.Streams
pipeline) published as Native AOT: no trim or AOT warnings, and it ran correctly.
Remoting, clustering and persistence were not exercised; the app uses none of them.
Without Servus the app has no ASP.NET Core runtime dependency, and nothing in its
dependencies so far rules out publishing it as Native AOT later.

### 12. Benchmark with the real scanner, not a separate project

`Brim.Scanner` gets an option to discard its output and print timings, and an option
to force a strategy. The benchmark is then the shipped code path run three ways
(walk with one thread, walk in parallel, file table). Results go into
`docs/benchmarks.md`. Cold-cache figures are taken on the first run after a reboot,
because the filesystem's metadata cache cannot be reliably emptied otherwise.

The spike runs before the rest of the slice. If the file-table read does not clearly
beat the parallel walk, the design is revisited before more is built on it.

### 13. Architecture docs in LikeC4

The model lives in `docs/architecture/`. Views: system context, the three projects as
containers, components inside `Brim.Core` and `Brim`, and two dynamic views in the
sequence variant: "scan with administrator rights" and "rights declined, fallback".
`likec4 validate` checks the model; `likec4 build` produces the static site.

### Decisions taken without explicit confirmation

| Decision | Section |
|---|---|
| The scanner never writes to the scanned volume | Spec `volume-scan`, section 4 |
| Avalonia for the UI | 10 |
| The scanner is published as Native AOT | 1, 7 |
| Directory-walk fallback, always run inside the scanner process | 3 |
| Akka for the session actor and stream ingest only | 8 |
| First name carries the size of a hard-linked file | 6 |
| Treemap built on completion, not during the scan | Non-Goals |
| Named pipe for the local channel | 2 |

## Risks / Trade-offs

- [File-table parsing has many special cases: fragmented table, continuation records,
  damaged records] → Parser tests on captured record bytes for each case; damaged
  records are skipped with a warning; the total is checked against the volume's used
  space on a real volume as an acceptance step.
- [The file-table read may not beat the warm parallel walk by much on a fast drive] →
  The benchmark spike runs first and gates the rest of the work. Accuracy is a second
  reason for the file-table path that holds even if speed is close.
- [One rights prompt per scan is annoying] → Accepted for this slice. A scanner that
  stays alive between scans is a later change.
- [An elevated scanner is a target: a local attacker could try to make it read for
  them] → The scanner only reads metadata, takes a volume and a pipe name, and the
  pipe is restricted to the user who started the app. It accepts no other commands.
- [Stream ingest adds overhead per frame] → Entries are batched into large frames, so
  the per-frame cost is paid a few thousand times per scan. The benchmark's
  end-to-end figure (scan start to tree ready) keeps this visible.
- [Tree memory for very large volumes] → Flat arrays keep it to roughly 50–60 bytes
  per entry plus names. Volumes with tens of millions of files may need further work.
- [Coordinating the host and Avalonia lifetimes] → Covered by an early task that
  proves start and clean shutdown before features are built on it.
- [Akka 1.6 is a preview and may change before release] → The app uses a small part of
  it (local actors, hosting, streams); the version is pinned centrally.
- [Native AOT may reject something `Brim.Core` uses] → The AOT analyzers are on from
  the first commit, and the scanner is published as AOT in the spike already.
- [The walk fallback reports approximate sizes] → Declared in the result and shown in
  the UI, as the specs require.

## Open Questions

- Colouring of treemap rectangles (by file type, by depth, by top-level directory).
  The first version uses one simple scheme; the choice does not affect the model.
- Whether the "shared" bucket for hard-linked files is wanted later (section 6).
- Whether the app is published as Native AOT. Akka 1.6 allows it; Avalonia under
  Native AOT has not been tried here.

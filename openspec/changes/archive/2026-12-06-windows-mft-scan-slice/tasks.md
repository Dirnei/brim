# Tasks

## 1. Solution scaffolding

- [x] 1.1 Create the solution at the repo root with `src/Brim.Core`, `src/Brim.Scanner`, `src/Brim` and a sibling `.Tests` project for each; verify `dotnet build` and `dotnet test` succeed on the empty projects
- [x] 1.2 Add shared build settings (target framework, nullable, warnings as errors, central package versions) and mark `Brim.Core` and `Brim.Scanner` as AOT-compatible; verify a deliberate reflection call in `Brim.Core` produces an AOT analyzer error, then remove it
- [x] 1.3 Add a test that fails if `Brim.Core` or `Brim.Scanner` references an Akka, Servus or Avalonia assembly; verify it passes and fails when such a reference is added temporarily
- [x] 1.4 Add `.gitignore` and initialise the git repository; verify `git status` shows no build output

## 2. Benchmark spike

- [x] 2.1 Implement the minimal file-table read in `Brim.Core/Ntfs`: open the volume read-only, locate the table, read all extents in order and count records in use; verify on the development machine that the count is within 1% of the entry count from the measured baseline
- [x] 2.2 Implement the directory walk in `Brim.Core/DirectoryWalk` with a single-threaded and a parallel mode, skipping reparse points and unreadable directories; verify both modes report the same entry count on a test directory tree created in the test
- [x] 2.3 Add scanner options to force a strategy and to discard output while printing entry count and elapsed time; verify each of the three modes runs to completion on the system volume
- [x] 2.4 Publish `Brim.Scanner` as Native AOT and run the file-table mode from the published binary; verify it produces the same count as the non-AOT build
- [x] 2.5 Run the three modes cold (first run after a reboot) and warm, record the figures and the machine details in `docs/benchmarks.md`; verify the document states for each figure whether it was cold or warm
- [x] 2.6 Decision checkpoint: compare the file-table figures with the parallel walk and write the conclusion into `docs/benchmarks.md`; if the file-table read is not clearly faster, stop and revise the design before continuing

## 3. File-table scan

- [x] 3.1 Parse one record: integrity fix-up, in-use and directory flags, standard information, file names with parent reference (ignoring short-name-only entries); verify with unit tests on captured record bytes for a file, a directory and a record that fails the fix-up
- [x] 3.2 Compute allocated and stated size as the sum over externally stored attributes, with content stored in the record counting as zero; verify with unit tests for a small in-record file, a sparse file, a compressed file and a file with an alternate stream
- [x] 3.3 Fold continuation records into their base record before emitting; verify with a unit test on a captured file whose attributes span two records
- [x] 3.4 Emit one entry per name, the first name carrying the sizes and the rest marked as links; verify with a unit test on a captured record with two names, and that two parses give the same choice
- [x] 3.5 Mark reparse points and do not treat their targets as children; verify with a unit test on a captured junction record
- [x] 3.6 Add the bounded channel between the reader and parser workers with a single emitting consumer, with worker count and block size taken from the benchmark; verify the parallel pipeline emits the same set of entries as a single-threaded run over the same captured table image
- [x] 3.7 Report progress (entries processed, fraction of the table read) and honour cancellation; verify with tests that progress is monotonic and that cancelling stops the scan within one second
- [x] 3.8 Skip damaged records with a warning and continue; verify with a table image containing one corrupted record that all other entries are still emitted
- [x] 3.9 Acceptance check on the development machine, elevated: the sum of allocated sizes does not exceed the volume's used space; record both numbers and the gap in `docs/benchmarks.md`

## 4. Directory-walk fallback

- [x] 4.1 Emit entries with stated sizes from the parallel walk, with a result flag that marks the scan approximate; verify with a test on a created directory tree that every file and directory appears once
- [x] 4.2 Record a warning for each unreadable directory and continue; verify with a test that denies access to one directory
- [x] 4.3 Select the strategy inside the scanner: file table when the volume is NTFS and the process is elevated, walk otherwise; verify with unit tests over the four combinations using a substituted volume and rights check

## 5. Protocol

- [x] 5.1 Define the frame format and message kinds in `Brim.Core/Protocol` and write the format down in `docs/protocol.md`; verify the document lists every field of every message kind with its size and byte order
- [x] 5.2 Implement the writer with entry batching up to the frame size limit; verify with unit tests that batches never exceed the limit and that names with unpaired surrogates survive
- [x] 5.3 Implement the reader, tolerant of frames split across reads at any byte; verify by round-tripping a generated stream delivered in chunks of 1 byte, 7 bytes and 64 KB
- [x] 5.4 Reject bad input: missing greeting, unsupported version, unknown kind, truncated frame, entry count mismatch; verify with one unit test per case
- [x] 5.5 Treat a stream that ends without an outcome frame as failed; verify with a unit test

## 6. Scanner executable

- [x] 6.1 Parse arguments (volume, pipe name, forced strategy, version query) and write the stream to the named pipe or to standard output, with diagnostics on standard error only; verify a test that runs the built scanner against a created directory and decodes its standard output
- [x] 6.2 Send greeting, scan description (volume capacity and used space, strategy, approximate flag), entries, progress at least once per second, warnings and exactly one outcome; verify with the same process-level test that the stream satisfies each scenario of the `scan-protocol` spec that concerns the sender
- [x] 6.3 Stop cleanly when the output channel closes or a cancel signal arrives; verify with a test that closes the pipe mid-scan and observes the process exit within one second
- [x] 6.4 Verify the read-only guarantee: review that the volume is opened without write access and add a test that scans a created directory and asserts no file, directory or timestamp in it changed

## 7. App startup

- [x] 7.1 Add Avalonia and Akka.Hosting 1.6 to `Brim`; build `Program.cs` from a generic host with Akka registered, start it without blocking, then start the Avalonia desktop lifetime; verify the app opens an empty main window and the actor system is running
- [x] 7.2 Stop the host when the main window closes; verify the process exits within two seconds of closing the window and logs an orderly actor-system shutdown
- [x] 7.3 Register one placeholder actor, constructed with dependency injection, in the actor registry; verify a test host resolves it as a required-actor reference and gets a reply
- [x] 7.4 Add the startup check that runs the scanner's version query; verify the app reports a clear error when the scanner executable is renamed away, and starts normally when it is present

## 8. Scan sessions

- [x] 8.1 Launch the scanner for a volume with a named pipe restricted to the current user, requesting administrator rights for NTFS volumes and relaunching without them when the user declines; verify manually that approving gives a file-table scan, declining gives a walk, and the app window is not elevated in either case
- [x] 8.2 Build the ingest pipeline: read the pipe, split frames, decode with the `Brim.Core` reader, deliver batches to the session actor with acknowledgement; verify with a test that feeds a recorded stream through the pipeline and receives every entry in order
- [x] 8.3 Implement the session actor with the states starting, receiving, completed, cancelled and failed; verify with actor tests for the normal run, cancellation, early process exit and a stream without an outcome frame
- [x] 8.4 Build the flat-array tree: append entries during the scan, then link children, attach orphans to a placeholder, roll sizes up and sort children by size; verify with unit tests for out-of-order parents, an orphan, and that every directory's size equals the sum of its children
- [x] 8.5 Publish throttled progress and the final snapshot to subscribers; verify with an actor test that progress arrives at most a few times per second and the snapshot arrives exactly once
- [x] 8.6 Measure the end-to-end time from scan start to tree ready on the system volume and add it to `docs/benchmarks.md`; verify the document shows scanner-only and end-to-end figures side by side

## 9. Volume list, treemap and directory list

- [x] 9.1 Show local volumes with name, capacity and free space and start a scan from one; verify manually that the listed figures match Windows Explorer
- [x] 9.2 Show progress (entries, elapsed time, fraction when known) with a cancel action, and show failures with their reason; verify manually by cancelling a scan and by starting one on a volume that is removed mid-scan, or with a session actor substituted in a view-model test
- [x] 9.3 Implement the squarified treemap layout for a zoom root, stopping at about one pixel; verify with unit tests that rectangle areas are proportional to sizes within rounding and that all rectangles lie inside their parent
- [x] 9.4 Draw the treemap in one custom control with the layout computed off the UI thread; verify on the system-volume result that the treemap appears within two seconds and that resizing the window does not freeze it
- [x] 9.5 Show the virtualised directory list with size and percentage of parent, largest first, links marked; verify with a view-model test for ordering and percentages, and manually that expanding a directory with 100,000 children stays responsive
- [x] 9.6 Share selection between treemap and list, showing the selected entry's full path and sizes; verify with a view-model test in both directions
- [x] 9.7 Zoom into a directory and back out through the shown path; verify with a view-model test that the zoom root and path update, and manually that the treemap refills the area
- [x] 9.8 Show the result summary: total allocated size, file and directory counts, duration, strategy, approximate marker and the list of skipped entries; verify manually for one file-table scan and one walk scan

## 10. Architecture documentation

- [x] 10.1 Write the LikeC4 model in `docs/architecture` with the system context, the three projects and the components inside `Brim.Core` and `Brim`; verify `likec4 validate` reports no errors
- [x] 10.2 Add the two dynamic views in the sequence variant: scan with administrator rights, and rights declined with fallback; verify both render in `likec4 start` and match the implemented message flow
- [x] 10.3 Add a README section on building, running and viewing the architecture docs, and state the read-only guarantee; verify the documented commands run as written
- [x] 10.4 Verify `likec4 build` produces the static site without errors

## 11. Integration checks

- [x] 11.1 Run `openspec validate windows-mft-scan-slice --strict` and walk every scenario in the three specs against the running app, noting any that are not met
- [x] 11.2 Scan the system volume from the published build, elevated, and compare the largest ten directories with another disk-usage tool; record agreement or explained differences in `docs/benchmarks.md`

## 12. Added during implementation

- [x] 12.1 Repaint the UI: file kinds as colours with a legend, labelled top-level directories, light palette, share bars in the list; verify the app runs and the layout and kind tests pass
- [x] 12.2 Keyboard navigation for list, map and window; verify the app builds and runs; the keys themselves are checked by hand in 12.5
- [x] 12.3 Save the last finished scan and show it at the next start; verify with a round-trip test and a test with a damaged file
- [x] 12.4 Context menu with File Explorer, Recycle Bin and permanent delete behind a confirmation, and removal of the entry from the result; verify removal and permanent delete with tests; the menu and the Recycle Bin are checked by hand in 12.5
- [x] 12.5 Check by hand: keys, saved scan after restart, Recycle Bin and permanent delete on a test directory
- [x] 12.6 Add the requirements for saved scans and deleting to the `usage-view` spec
- [x] 12.7 Save the last finished scan per volume: the app starts with the scan made last, and choosing a volume shows its saved scan; verify with tests for separate files per volume, spelling of the volume and the latest scan

## Workflow follow-up

- Archive the change after the checks in group 11 pass.

# Benchmarks

Status: warm figures complete, checkpoint closed. Cold figures after a reboot are still missing,
see [Open measurements](#open-measurements).

## Machine

| | |
|---|---|
| Processor | AMD Ryzen 9 5900X, 12 cores / 24 threads |
| Memory | 64 GB |
| Volume | `C:` on a Samsung SSD 980 PRO 1TB (NVMe), NTFS, 999 GB, 993 GB in use |
| Content | about 3.89 million files in 747,000 directories |
| System | Windows 11 Pro, build 26200 |
| Date | 2026-12-06 |

## How the figures were taken

All figures come from the scanner itself, run with its output discarded:

```
Brim.Scanner scan C: --discard --strategy walk
Brim.Scanner scan C: --discard --strategy walk-parallel
Brim.Scanner scan C: --discard --strategy table --elevate
```

The scanner was built in Release and, unless noted, published as Native AOT. "Warm" means the
filesystem's metadata was already in memory from an earlier run. No figure here was taken directly
after a reboot.

## Results on `C:`

| Strategy | Threads | Build | Cache | Seconds | Entries |
|---|---|---|---|---|---|
| Directory walk | 1 | .NET runtime | warm | 51.6 | 4,487,964 |
| Directory walk | 24 | .NET runtime | warm | 15.8 | 4,487,962 |
| File table | 24 | Native AOT | first read since boot | 11.4 | 4,638,611 |
| File table | 24 | Native AOT | warm | 3.5 | 4,638,610 |
| File table | 4 | Native AOT | warm | 3.4 | 4,638,614 |
| File table | 1 | Native AOT | warm | 4.1 | 4,638,613 |
| File table | 24 | .NET runtime | warm | 6.0 | 4,638,612 |
| File table | 24 | Native AOT | warm | 4.2 | 4,638,615 |
| Directory walk, elevated | 24 | Native AOT | warm | 37.0 | 4,638,024 |

The last two rows were taken together in a later session, started through `--elevate`. The walks
in the first two rows ran without administrator rights.

For reference, a list-only `robocopy` walk of the same volume, measured before any code existed,
took 2 min 50 s on its first run and 21 s with 16 threads on a warm cache.

What the figures show:

- Warm, the file-table scan is about 4.5 times faster than the parallel walk and about 15 times
  faster than the single-threaded walk.
- The file-table scan is limited by reading, not by parsing: one parser thread is only 0.7 s slower
  than four, and more than four gain nothing. The table is about 4.6 GB, so 3.4 s is roughly
  1.4 GB/s from a drive that can deliver more. Reading with several requests in flight is the
  obvious next thing to try.
- Native AOT matters for a run this short: 3.5 s against 6.0 s for the same code on the .NET
  runtime, which spends the difference starting up and compiling.
- The entry counts drift by one or two between runs because the volume is in use.

## Entry counts: file table against walk

Run with administrator rights, the walk finds 4,638,024 entries and the file-table scan 4,638,615:
a difference of 591, or 0.013%. The walk still could not list 21 directories, and the file table
also contains the filesystem's own system files. Files and directories agree separately as well
(3,891,771 against 3,891,274 files; 746,844 against 746,750 directories).

Without administrator rights the walk skipped 123 directories and found about 150,000 entries
fewer (3.4%).

The elevated walk took 37.0 s, more than twice the 15.8 s of the walk without rights. It lists
more directories, but why it is that much slower has not been investigated.

## Sizes

| | Bytes |
|---|---|
| Allocated, summed by the file-table scan | 993,124,339,712 |
| In use according to the volume | 993,144,328,192 |
| Gap | 19,988,480 (about 20 MB, 0.002%) |
| Stated sizes, file-table scan | 1,172,804,604,369 |
| Stated sizes, elevated walk | 1,124,636,436,596 |

The allocated total stays below the volume's used space, as required. The scanner counts clusters
from each attribute's list of cluster runs. An earlier version summed the reserved-size field of
the attribute header and reported 1,992 GB: the filesystem's bad-cluster file states the entire
volume there while occupying none of it.

The stated sizes sum to 1,173 GB, 180 GB more than the volume has in use. That is the over-count
the allocated size exists to avoid.

## Full file-table scan

The figures above come from a spike that only counted records. The scan now produces every entry
with its name, parent, flags and sizes, folds files spread over several records, and marks
further names of a file as links. Run with the entries discarded after counting them, elevated,
24 parser threads, warm cache:

| Run | Seconds | Entries | Allocated bytes | Volume in use | Gap |
|---|---|---|---|---|---|
| 1 | 4.5 | 4,640,106 | 993,195,151,360 | 993,215,782,912 | 20,631,552 |
| 2 | 3.8 | 4,638,798 | 993,176,317,952 | 993,196,920,832 | 20,602,880 |

The sum of allocated sizes stays below the volume's used space in both runs, by about 20 MB.
One record was skipped with a warning in each run; which one is not known yet, because the
scanner does not print warnings in this mode.

Producing the entries costs little against the counting spike (3.4 to 4.2 s).

## Scan through the protocol stream

The scanner now writes every scan as the stream described in `protocol.md`. `--discard` runs the
scan through that stream, decodes it again in the same process and keeps only totals, so the
figures include encoding and decoding but no pipe and no receiver. Native AOT, 24 threads, warm.

| Strategy | Rights | Seconds | Entries | Stream size | Longest gap between progress reports |
|---|---|---|---|---|---|
| File table | elevated | 3.98 | 4,638,730 | 384 MB | 1.00 s |
| File table | elevated | 3.62 | 4,638,731 | 384 MB | 0.51 s |
| File table | elevated | 3.59 | 4,638,733 | 384 MB | 0.51 s |
| Directory walk | not elevated | 16.37 | 4,488,051 | 371 MB | 0.52 s |

- Encoding and decoding 4.6 million entries takes about 0.3 s when measured alone, so the stream
  costs little against the scan.
- 193,309 of the entries are further names of files (hard links) that carry no size.
- The one warning of the file-table scan is record 16, a reserved system record without a name
  that occupies 589,824 bytes. Those bytes are not shown anywhere in the result.
- The walk without rights could not list 123 directories and reports 1,098 GB as allocated, 100 GB
  more than the volume has in use; that is why its result is declared approximate.

## Reading the volume without the system's cache

The figures above were taken with the volume opened the ordinary way, so the system cached the
file table. That made repeated runs fast (3.6 s) but the first run after other disk activity slow:
10.7 s directly after a full directory walk, 11.6 s as the first scan in a session of the app, and
11.4 s as the first read since boot. A person who scans once sees the slow figure.

The scanner now opens the volume for unbuffered reads. Three elevated runs in a row, same
conditions as above:

| Run | Seconds | First entries after |
|---|---|---|
| 1 | 5.06 | 1.81 s |
| 2 | 5.64 | 0.88 s |
| 3 | 4.30 | 1.09 s |

Later runs measured 3.7 to 4.9 s. This is slower than a warm cache and more than twice as fast as
a cold one, and it no longer fills 4.6 GB of memory with cached table.

Where the time before the first entries goes was measured with temporary timers in two runs:
locating the table took 755 and 538 ms, while reading a 4 MB block took 3 ms. Locating needs only
a handful of small reads, so it is the first read on the volume handle that is slow. The likely
cause is that the filesystem writes out its pending changes before it lets a program read the
volume directly; that would also explain the 8 s pause seen once after a walk. This is an
assumption, not something verified.

Ideas not tried yet:

- Several reads in flight at once. One thread reading 4 MB blocks gets about 1 GB/s from a drive
  that can deliver several times that.
- Reading the disk below the filesystem would avoid the slow first read, but returns encrypted
  data on BitLocker volumes and can miss changes of the last seconds.

## From scan start to tree ready

Measured in the app (Release build, started with `--scan C: --exit-when-ready`), with the Native
AOT scanner next to it, elevated through the system's prompt. Time counts from the moment the
scanner connects, so the prompt is not included.

| Run | Scanner alone | Until the tree is ready | Entries |
|---|---|---|---|
| 1 | 3.87 s | 4.62 s | 4,639,363 |
| 2 | 3.77 s | 4.45 s | 4,639,362 |
| 3 | 3.72 s | 4.44 s | 4,639,362 |

Receiving the stream through the pipe happens while the scanner runs; linking 4.6 million entries
into a tree, summing sizes and sorting children adds about 0.7 s.

## Open measurements

Cold figures: run each of the three strategies as the first thing after a reboot, one reboot per
strategy, because any of them warms the cache for the others.

```
artifacts\scanner\Brim.Scanner.exe scan C: --discard --strategy table --elevate
artifacts\scanner\Brim.Scanner.exe scan C: --discard --strategy walk-parallel --elevate
artifacts\scanner\Brim.Scanner.exe scan C: --discard --strategy walk --elevate
```

## Conclusion

The file-table read is clearly faster than the parallel walk on this machine: 3.4 to 4.2 s against
15.8 s (walk without rights) or 37.0 s (walk with rights) on a warm cache, and 11.4 s on the first
read since boot against a walk that took minutes when cold. It finds the same entries as an
elevated walk to within 0.013%, and its allocated total matches the volume's used space to within
20 MB. The design stands; the file-table scan is the primary strategy and the walk the fallback.

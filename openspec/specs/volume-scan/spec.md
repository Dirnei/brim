# volume-scan Specification

## Purpose

Scans a storage volume and produces a tree of its files and directories annotated with
the space each one occupies, as fast as the volume's filesystem allows and without
modifying the volume.

## Requirements

### Requirement: Scan produces a size-annotated tree
A scan of a volume SHALL produce one entry for every file and directory it can read.
Each entry SHALL carry its name, its parent directory, whether it is a file or a
directory, its allocated size and its stated size.

#### Scenario: Complete scan of a readable volume
- **WHEN** a scan of a volume finishes successfully
- **THEN** every file and directory the scanner could read appears exactly once per name it has on the volume
- **AND** every entry except the volume root refers to a parent directory that is also in the result

#### Scenario: Volume does not exist
- **WHEN** a scan is requested for a volume that does not exist or cannot be opened at all
- **THEN** the scan fails with an error that names the volume and the reason
- **AND** no partial result is reported as complete

### Requirement: Fastest available strategy is selected
The scanner SHALL read the filesystem's own file table when the volume is NTFS and the
scanner has the rights to read it, and SHALL otherwise fall back to walking the
directory tree. The result SHALL state which strategy was used.

#### Scenario: NTFS volume with administrator rights
- **WHEN** a scan runs with administrator rights on an NTFS volume
- **THEN** the file-table strategy is used
- **AND** the result states that the file-table strategy was used

#### Scenario: No administrator rights
- **WHEN** a scan runs without administrator rights
- **THEN** the directory-walk strategy is used
- **AND** the result states that the directory-walk strategy was used

#### Scenario: Volume is not NTFS
- **WHEN** a scan runs on a volume whose filesystem is not NTFS
- **THEN** the directory-walk strategy is used regardless of the rights the scanner has

### Requirement: Sizes reflect space occupied on disk
The allocated size of an entry SHALL be the space its data occupies on the volume, not
the size the file states. Compressed files, sparse files and files whose content is
not stored locally SHALL be reported with the space they actually occupy.

#### Scenario: Sparse file
- **WHEN** the volume contains a sparse file whose stated size is 10 GB and which occupies 1 MB
- **THEN** its allocated size is reported as 1 MB
- **AND** its stated size is reported as 10 GB

#### Scenario: File stored inside the file table
- **WHEN** a file is small enough that the filesystem stores its content inside the file table
- **THEN** its allocated size is reported as zero
- **AND** its stated size is reported as the size of its content

### Requirement: Hard-linked data is counted once
When several names on the volume refer to the same file, the scan SHALL attribute the
file's allocated size to exactly one of those names and SHALL mark the other names as
links that carry no size.

#### Scenario: File with two names in different directories
- **WHEN** a 100 MB file has one name in directory A and a second name in directory B
- **THEN** both names appear in the result
- **AND** exactly one of them carries the 100 MB
- **AND** the other is marked as a link with an allocated size of zero

#### Scenario: Same name choice on repeated scans
- **WHEN** an unchanged volume is scanned twice
- **THEN** the same name carries the size in both results

### Requirement: Accurate totals do not exceed space in use
When the file-table strategy is used, the sum of the allocated sizes of all entries
SHALL NOT exceed the space the volume reports as in use.

#### Scenario: Volume with hard links and sparse files
- **WHEN** a file-table scan completes on a volume that contains hard links, compressed files and sparse files
- **THEN** the sum of all allocated sizes is less than or equal to the volume's used space

### Requirement: Approximate results are declared
A scan SHALL declare its result approximate when the strategy used cannot guarantee
allocated sizes or cannot detect hard links. An approximate result SHALL still be
complete in the entries it lists.

#### Scenario: Directory-walk result
- **WHEN** a scan completes using the directory-walk strategy
- **THEN** the result is declared approximate

#### Scenario: File-table result
- **WHEN** a scan completes using the file-table strategy
- **THEN** the result is not declared approximate

### Requirement: The scanned volume is never modified
A scan SHALL NOT create, change or delete anything on the volume it scans, including
file contents, timestamps and filesystem settings.

#### Scenario: Scan leaves the volume untouched
- **WHEN** a scan of a volume runs to completion
- **THEN** no file, directory or timestamp on that volume has been changed by the scanner

#### Scenario: Scan results are not stored on the scanned volume
- **WHEN** a scan runs
- **THEN** the scanner writes no temporary files, caches or logs to the volume being scanned

### Requirement: Unreadable entries do not stop the scan
When the scanner cannot read a directory or file entry, it SHALL skip that entry,
record a warning that identifies it and the reason, and continue.

#### Scenario: Directory without access rights
- **WHEN** a directory-walk scan meets a directory it has no right to list
- **THEN** the directory is skipped and a warning naming it is recorded
- **AND** the scan continues with the remaining directories

#### Scenario: Damaged file-table record
- **WHEN** a file-table scan meets a record that fails its integrity check
- **THEN** the record is skipped and a warning is recorded
- **AND** the scan continues with the remaining records

### Requirement: Links to other locations are not followed
The scan SHALL list junctions, symbolic links and mount points as entries but SHALL NOT
descend into their targets.

#### Scenario: Junction pointing into the same volume
- **WHEN** the volume contains a junction that points to another directory on the same volume
- **THEN** the junction appears as an entry
- **AND** the files of the target directory are counted only at their real location

### Requirement: Progress is reported during a scan
While a scan runs, the scanner SHALL report how many entries it has processed and,
where the strategy knows the total amount of work, how much of it is done.

#### Scenario: File-table scan in progress
- **WHEN** a file-table scan is running
- **THEN** progress reports include the number of entries processed and the fraction of the file table read

#### Scenario: Directory-walk scan in progress
- **WHEN** a directory-walk scan is running
- **THEN** progress reports include the number of entries processed
- **AND** no completion fraction is claimed

### Requirement: A running scan can be cancelled
A scan SHALL stop promptly when cancellation is requested and SHALL report that it was
cancelled rather than completed.

#### Scenario: Cancel during a scan
- **WHEN** cancellation is requested while a scan is running
- **THEN** the scan stops within one second
- **AND** the outcome is reported as cancelled, not as completed or failed

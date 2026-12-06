# Spec Delta

## Purpose

Lets a user start a scan of a volume and see where its space goes, as a treemap and a
directory list that stay in step with each other.

## ADDED Requirements

### Requirement: User can choose a volume and start a scan
The application SHALL list the local volumes with their capacity and free space and
SHALL let the user start a scan of one of them.

#### Scenario: Volumes are listed
- **WHEN** the application starts
- **THEN** the user sees each local volume with its name, capacity and free space

#### Scenario: Starting a scan
- **WHEN** the user picks a volume and starts a scan
- **THEN** the scan of that volume begins and the view switches to showing its progress

### Requirement: The fast scan asks for administrator rights
When the fast strategy needs administrator rights, the application SHALL request them
for the scanner only. When the user declines, the application SHALL run the scan with
the slower strategy and tell the user so.

#### Scenario: User grants rights
- **WHEN** the user starts a scan of an NTFS volume and approves the rights request
- **THEN** the scan runs with the fast strategy
- **AND** the application window itself keeps running without administrator rights

#### Scenario: User declines rights
- **WHEN** the user starts a scan and declines the rights request
- **THEN** the scan runs with the slower strategy
- **AND** the application shows that the slower strategy is in use and why

### Requirement: Progress is visible and the scan can be cancelled
While a scan runs, the application SHALL show how many entries have been processed,
the elapsed time and, where known, the fraction completed, and SHALL offer a way to
cancel.

#### Scenario: Scan in progress
- **WHEN** a scan is running
- **THEN** the entry count and elapsed time update at least once per second

#### Scenario: User cancels
- **WHEN** the user cancels a running scan
- **THEN** the scan stops and the application returns to the volume list
- **AND** no partial result is shown as if it were complete

### Requirement: Treemap shows space by area
After a scan completes, the application SHALL show a treemap in which each file is a
rectangle whose area is proportional to its allocated size, grouped by directory.

#### Scenario: Larger files get larger rectangles
- **WHEN** the result contains a 2 GB file and a 1 GB file in the same directory
- **THEN** the rectangle of the 2 GB file has about twice the area of the other

#### Scenario: Files too small to draw
- **WHEN** a directory contains files whose rectangles would be smaller than one pixel
- **THEN** their combined area is still shown as part of the directory's rectangle

#### Scenario: Large result stays responsive
- **WHEN** the result contains several million entries
- **THEN** the treemap appears within two seconds of the scan completing
- **AND** resizing the window redraws it without the window freezing

### Requirement: Directory list shows sizes in order
Next to the treemap, the application SHALL show the directory tree with, for each
entry, its allocated size and its share of its parent, sorted largest first.

#### Scenario: Children sorted by size
- **WHEN** the user expands a directory in the list
- **THEN** its children appear in descending order of allocated size
- **AND** each shows its size and its percentage of the parent

#### Scenario: Linked names
- **WHEN** a directory contains a name that is a link carrying no size
- **THEN** the list shows it marked as a link with a size of zero

### Requirement: Treemap and list share one selection
Selecting an entry in the treemap SHALL select it in the list, and selecting an entry
in the list SHALL highlight it in the treemap.

#### Scenario: Select in the treemap
- **WHEN** the user clicks a rectangle in the treemap
- **THEN** the corresponding entry is selected and scrolled into view in the list
- **AND** its full path and sizes are shown

#### Scenario: Select in the list
- **WHEN** the user selects a directory in the list
- **THEN** the area that directory covers in the treemap is highlighted

### Requirement: User can zoom into a directory and back out
The application SHALL let the user make any directory the root of the treemap and
return to its parent or to the volume root.

#### Scenario: Zoom in
- **WHEN** the user zooms into a directory
- **THEN** the treemap shows only that directory's contents, filling the available area
- **AND** the path from the volume root to that directory is shown

#### Scenario: Zoom out
- **WHEN** the user picks a directory higher up in the shown path
- **THEN** the treemap shows that directory's contents again

### Requirement: The result states how it was obtained
With every result, the application SHALL show the total allocated size, the number of
files and directories, the scan duration, the strategy used and the number of entries
skipped.

#### Scenario: Accurate result
- **WHEN** a fast-strategy scan completes
- **THEN** the summary shows the totals, the duration and that the fast strategy was used

#### Scenario: Approximate result
- **WHEN** a scan completes with a result declared approximate
- **THEN** the summary marks the sizes as approximate and says why

#### Scenario: Entries were skipped
- **WHEN** a scan completes with skipped entries
- **THEN** the summary shows how many were skipped
- **AND** the user can open the list of skipped entries with their reasons

### Requirement: Failures are shown, not hidden
When a scan fails, the application SHALL show what failed and why, and SHALL let the
user start another scan.

#### Scenario: Scanner cannot be started
- **WHEN** the scanner program is missing or reports an unsupported protocol version at startup
- **THEN** the application reports this before offering any scan
- **AND** does not offer scans it cannot run

#### Scenario: Scan fails midway
- **WHEN** a running scan fails
- **THEN** the application shows the reason and returns to the volume list

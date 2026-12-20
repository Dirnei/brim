# usage-view Specification

## Purpose

Lets a user start a scan of a volume and see where its space goes, as a treemap and a
directory list that stay in step with each other.

## Requirements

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

### Requirement: The last scan of each volume is kept and shown again
The application SHALL keep the result of the last completed scan of every volume and
SHALL show a kept result again without scanning: at start, the one made most recently,
and afterwards the one of whichever volume the user chooses. A kept result SHALL be
marked as saved, with the time it was made.

#### Scenario: Starting with saved scans
- **WHEN** the application starts and results of earlier scans are kept
- **THEN** it shows the result that was made most recently and selects that volume
- **AND** it says that this is a saved scan and when it was made

#### Scenario: Starting without saved scans
- **WHEN** the application starts and no result is kept
- **THEN** it shows no result and tells the user how to start a scan

#### Scenario: Choosing a volume that was scanned before
- **WHEN** the user chooses another volume of which a result is kept, and no scan is running
- **THEN** the application shows the kept result of that volume

#### Scenario: Choosing a volume that was not scanned before
- **WHEN** the user chooses a volume of which no result is kept, and no scan is running
- **THEN** the result of the volume shown before is taken away
- **AND** the application says that no scan of the chosen volume is saved

#### Scenario: A new scan replaces only its own volume's result
- **WHEN** a scan of a volume completes
- **THEN** the kept result of that volume is replaced
- **AND** the kept results of other volumes stay as they were

#### Scenario: Scans that did not complete are not kept
- **WHEN** a scan is cancelled or fails
- **THEN** the result kept for that volume before, if any, stays as it was

#### Scenario: A kept result cannot be read
- **WHEN** the kept result of a volume is damaged or was written in a format the application does not read
- **THEN** the application treats the volume as having no kept result
- **AND** shows no error for it

### Requirement: A saved scan sums up small entries
A kept result MAY leave out entries below a fixed size and show them as one sum per
directory instead. It SHALL keep the exact size of every directory it shows and the
volume's counts of files and directories. Where the result is marked as saved, the mark
SHALL tell on request that small entries are summed up and below which size.

#### Scenario: Small entries of a saved scan are summed up
- **WHEN** a kept result is shown whose directory held several files below the size limit
- **THEN** that directory shows one entry that names how many smaller files it stands for and carries their combined size
- **AND** the directory's own size, the volume total and the file and directory counts are the same as in the scan
- **AND** pointing at the mark that shows the result as saved tells that files below the limit are summed up

#### Scenario: A sum of smaller entries is not a file
- **WHEN** the user selects an entry that sums up smaller files
- **THEN** the application offers neither to delete it nor to show it in the file manager

#### Scenario: A fresh scan is complete
- **WHEN** a scan has just completed
- **THEN** the result shows every entry one by one, however small

### Requirement: User can show an entry in the file manager
The application SHALL let the user open the system's file manager at the selected file
or directory.

#### Scenario: Show in the file manager
- **WHEN** the user asks to show the selected entry in the file manager
- **THEN** the file manager opens with that entry selected

#### Scenario: The file manager cannot be opened
- **WHEN** the file manager cannot be opened for the entry
- **THEN** the application shows the path and the reason

### Requirement: User can delete an entry after confirming
The application SHALL let the user move the selected file or directory to the Recycle
Bin, where the system has one, or delete it permanently. It SHALL NOT delete anything
before the user has confirmed a question that names the full path, the size on disk and
what the action means. After a successful deletion the entry SHALL be taken out of the
shown result.

#### Scenario: Move to the Recycle Bin
- **WHEN** the user asks to move the selected entry to the Recycle Bin and confirms
- **THEN** the entry is moved to the Recycle Bin
- **AND** it disappears from the treemap and the list, and the sizes and counts above it are reduced

#### Scenario: Delete permanently
- **WHEN** the user asks to delete the selected entry permanently and confirms
- **THEN** the entry is deleted without going to the Recycle Bin
- **AND** the question asked beforehand said that this cannot be undone

#### Scenario: User does not confirm
- **WHEN** the user closes the question without confirming
- **THEN** nothing on the volume and nothing in the result changes

#### Scenario: Deleting from a saved scan
- **WHEN** the user asks to delete an entry of a result that is marked as saved
- **THEN** the question also says when the scan was made and that the entry may have changed since

#### Scenario: Deletion fails or is incomplete
- **WHEN** the entry cannot be deleted, or only part of a directory could be deleted
- **THEN** the application shows the path and the reason and advises scanning again
- **AND** the entry stays in the shown result

#### Scenario: Entries that cannot be deleted from here
- **WHEN** the selected entry is the volume itself, a reparse point, or the placeholder for entries whose directory is unknown or anything in it
- **THEN** the application does not offer to delete it

### Requirement: Appearance follows the operating system at startup
When it starts, the application SHALL read whether the operating system is set to a
light or a dark appearance and SHALL show all its windows in the matching appearance
for the rest of the session. Text, marks and the treemap SHALL stay legible in both.

#### Scenario: Dark system setting
- **WHEN** the operating system is set to dark mode and the application starts
- **THEN** the application's windows use a dark ground with light text

#### Scenario: Light system setting
- **WHEN** the operating system is set to light mode and the application starts
- **THEN** the application's windows use a light ground with dark text

#### Scenario: Setting changes while running
- **WHEN** the operating system's appearance changes while the application is running
- **THEN** the application keeps its current appearance
- **AND** the application uses the new appearance the next time it starts

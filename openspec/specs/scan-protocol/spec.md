# scan-protocol Specification

## Purpose

Defines the stream of messages a scanner process sends to the application, so that a
scan runs the same way whether the scanner is a local process or, later, a process on
another machine.

## Requirements

### Requirement: The stream opens with a versioned greeting
The first message of every stream SHALL state the protocol version the scanner speaks.
The application SHALL reject a stream whose version it does not support.

#### Scenario: Matching versions
- **WHEN** the scanner sends a greeting with a version the application supports
- **THEN** the application accepts the stream and processes the messages that follow

#### Scenario: Unsupported version
- **WHEN** the scanner sends a greeting with a version the application does not support
- **THEN** the application rejects the stream
- **AND** reports an error that states both versions

#### Scenario: Stream does not start with a greeting
- **WHEN** the first bytes of the stream are not a valid greeting
- **THEN** the application rejects the stream as not coming from a scanner

### Requirement: The scan is described before any entries
Before the first entry, the stream SHALL carry a description of the scan: the volume,
its capacity and used space, the strategy in use and whether the result will be
approximate.

#### Scenario: Description precedes entries
- **WHEN** a scan starts successfully
- **THEN** the application receives the scan description before it receives any entry

### Requirement: Entries carry identity, parent and sizes
Each entry message SHALL carry an identifier unique within the scan, the identifier of
its parent, its name, its kind, its allocated size, its stated size and whether it is
a link that carries no size.

#### Scenario: Entry for a regular file
- **WHEN** the scanner reports a regular file
- **THEN** the entry carries the file's identifier, its parent's identifier, its name and both sizes

#### Scenario: Name with characters outside ASCII
- **WHEN** a file name contains characters outside ASCII, or characters that do not form valid text
- **THEN** the name arrives without loss and can be displayed

### Requirement: Entries may arrive in any order
The stream SHALL permit an entry to arrive before its parent. By the time the stream
reports completion, the parent of every entry except the volume root SHALL have been
sent.

#### Scenario: Child arrives before its parent
- **WHEN** an entry arrives whose parent has not been sent yet
- **THEN** the application keeps the entry and attaches it when the parent arrives

#### Scenario: Parent never arrives
- **WHEN** the stream reports completion and an entry's parent was never sent
- **THEN** the application keeps the entry under a placeholder for orphaned entries
- **AND** reports a warning

### Requirement: Every stream ends with exactly one outcome
A stream SHALL end with exactly one outcome message: completed, cancelled or failed. A
stream that ends without an outcome message SHALL be treated as failed.

#### Scenario: Successful scan
- **WHEN** the scan finishes
- **THEN** the last message is a completed outcome carrying the number of entries sent and the scan duration

#### Scenario: Scanner process dies
- **WHEN** the stream ends without an outcome message
- **THEN** the application treats the scan as failed
- **AND** does not present the partial result as complete

#### Scenario: Entry count does not match
- **WHEN** the completed outcome states a number of entries that differs from the number received
- **THEN** the application treats the scan as failed

### Requirement: Warnings and progress travel in the stream
The stream SHALL carry warnings about skipped entries and progress reports as messages
of their own, interleaved with entries.

#### Scenario: Skipped directory
- **WHEN** the scanner skips a directory it cannot read
- **THEN** the application receives a warning message that identifies the directory and the reason

#### Scenario: Progress during a long scan
- **WHEN** a scan runs for longer than one second
- **THEN** the application receives at least one progress message per second

### Requirement: The stream is independent of its transport
The protocol SHALL be defined as a sequence of bytes over any ordered, reliable byte
channel, with no dependence on features of a particular channel.

#### Scenario: Same stream over two channels
- **WHEN** the same scan output is delivered once through a local pipe and once through a file read back later
- **THEN** the application produces the same result in both cases

### Requirement: Corrupt input is rejected, not guessed at
When a message cannot be decoded, the application SHALL stop reading and treat the
scan as failed.

#### Scenario: Truncated message
- **WHEN** a message is shorter than its stated length because the stream ended
- **THEN** the application treats the scan as failed

#### Scenario: Unknown message kind
- **WHEN** a message of a kind the application does not know arrives in a stream whose version it supports
- **THEN** the application treats the scan as failed and reports the unknown kind

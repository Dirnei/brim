# Scanner protocol

The stream a scanner process sends to the application. Version **1**.

The stream runs in one direction, from the scanner to the application, over any ordered and
reliable byte channel: a named pipe locally, standard output otherwise. Nothing in it depends on
the channel. The code is in `src/Brim.Core/Protocol`.

## Conventions

- All numbers are **little-endian**. `u8`, `u16`, `u32` are unsigned, `i64` is signed.
- `text` is a `u16` count of UTF-16 code units followed by that many code units, each a
  little-endian `u16`. Code units are copied as they are stored on the volume, so a name that is
  not valid text (an unpaired surrogate) survives. There is no terminator.
- Writers limit the text of a description, warning or outcome to 4,096 code units.

## Frames

The stream is a sequence of frames. Every frame is:

| Field | Type | Meaning |
|---|---|---|
| length | `u32` | Number of bytes that follow this field: 1 for the kind plus the payload |
| kind | `u8` | What the payload is, see below |
| payload | `length - 1` bytes | Fields of the message, in the order given below |

A writer never produces a frame larger than 65,536 bytes, the length field included. A reader
rejects a stated length of 0 or of more than 1,048,576.

## Messages

### 1: Greeting

| Field | Type | Meaning |
|---|---|---|
| magic | 4 bytes | The ASCII letters `BRIM` |
| version | `u16` | Protocol version the scanner speaks |

The greeting has this layout in every version, so a reader can tell "not a scanner" from "a
scanner of another version".

### 2: Description

| Field | Type | Meaning |
|---|---|---|
| strategy | `u8` | 1 = file table, 2 = directory walk |
| approximate | `u8` | 1 if sizes are approximate and shared data may be counted more than once, else 0 |
| capacity | `i64` | Size of the volume in bytes |
| used | `i64` | Bytes the volume reports as in use |
| volume | `text` | The volume as the scanner names it, for example `C:` |

### 3: Entries

| Field | Type | Meaning |
|---|---|---|
| count | `u16` | Number of entries that follow |
| entries | `count` times the entry below | |

One entry:

| Field | Type | Meaning |
|---|---|---|
| id | `i64` | Identifies the file or directory within the scan. Further names of the same file repeat it |
| parent | `i64` | `id` of the directory holding this name. The volume root states its own `id` |
| flags | `u8` | Bit 0 (1): directory. Bit 1 (2): link, a further name of a file whose sizes another entry carries. Bit 2 (4): junction, symbolic link or mount point |
| allocated | `i64` | Bytes occupied on the volume. 0 for a link |
| stated | `i64` | Bytes the file states as its size. 0 for a link |
| name | `text` | Name within its directory, without a path |

For a file-table scan `id` is the record number in the file table; for a directory walk it is a
number the scanner assigns. Either way it means nothing outside the scan.

### 4: Progress

| Field | Type | Meaning |
|---|---|---|
| entries | `i64` | Entries produced so far |
| done | `i64` | Units of work finished. For a file-table scan: bytes of the table read |
| total | `i64` | Units of work in all, or 0 when the scanner cannot know, as in a directory walk |

### 5: Warning

| Field | Type | Meaning |
|---|---|---|
| subject | `text` | What was skipped: a path, or a file-table record |
| reason | `text` | Why |

### 6: Outcome

| Field | Type | Meaning |
|---|---|---|
| status | `u8` | 1 = completed, 2 = cancelled, 3 = failed |
| entries | `i64` | Entries the scanner sent |
| duration | `i64` | Duration of the scan in milliseconds |
| message | `text` | Why the scan failed; empty otherwise |

## Order

1. The first frame is the greeting.
2. The description comes before the first entries frame.
3. Entries, progress and warning frames follow in any order. An entry may arrive before its
   parent; by the outcome, the parent of every entry except the root has been sent.
4. The last frame is the outcome, exactly once. A scan that fails before it can describe the
   volume sends the outcome directly after the greeting.

## What a reader rejects

A reader stops and treats the scan as failed when:

- the first bytes are not a greeting,
- the greeting states a version other than the reader's,
- a frame has an unknown kind, an impossible length, or a payload shorter or longer than its
  fields,
- entries arrive before the description, or a greeting or description arrives twice,
- a completed outcome states a number of entries other than the number received,
- anything follows the outcome,
- the channel closes inside a frame or before an outcome.

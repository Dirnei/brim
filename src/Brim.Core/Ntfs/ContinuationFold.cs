namespace Brim.Core.Ntfs;

/// <summary>
/// Collects the records of files spread over several records and, once the whole table is read,
/// turns each such file into its entries.
/// </summary>
internal sealed class ContinuationFold
{
    private readonly Dictionary<long, List<RecordPart>> _files = [];

    public void Add(RecordPart part)
    {
        if (!_files.TryGetValue(part.BaseRecordNumber, out var parts))
        {
            parts = [];
            _files.Add(part.BaseRecordNumber, parts);
        }

        parts.Add(part);
    }

    /// <summary>Adds the entries of every collected file to <paramref name="target"/>.</summary>
    public void Complete(EntryBatch target, Action<ScanWarning>? warning)
    {
        // Parts arrive in whatever order the parsers finish; sorting makes the result the same on every scan.
        var baseRecordNumbers = _files.Keys.ToArray();
        Array.Sort(baseRecordNumbers);

        foreach (var baseRecordNumber in baseRecordNumbers)
        {
            var parts = _files[baseRecordNumber];
            parts.Sort(static (left, right) =>
                left.IsBase != right.IsBase ? (left.IsBase ? -1 : 1) : left.RecordNumber.CompareTo(right.RecordNumber));

            var allocatedBytes = 0L;
            var statedBytes = 0L;
            foreach (var part in parts)
            {
                allocatedBytes += part.AllocatedBytes;
                statedBytes += part.StatedBytes;
            }

            if (!parts[0].IsBase)
            {
                warning?.Invoke(new ScanWarning(
                    FileRecordParser.Subject(parts[0].RecordNumber),
                    $"it continues record {baseRecordNumber}, which is not in use or damaged; {allocatedBytes} bytes are not shown"));
                continue;
            }

            var flags = parts[0].Flags;
            var isFirstName = true;
            foreach (var part in parts)
            {
                foreach (var (parentId, name) in part.Names)
                {
                    if (isFirstName)
                    {
                        target.Add(baseRecordNumber, parentId, flags, allocatedBytes, statedBytes, name);
                        isFirstName = false;
                    }
                    else
                    {
                        target.Add(baseRecordNumber, parentId, flags | EntryFlags.Link, 0, 0, name);
                    }
                }
            }

            if (isFirstName && allocatedBytes > 0)
            {
                warning?.Invoke(new ScanWarning(
                    FileRecordParser.Subject(baseRecordNumber),
                    $"it has no name; {allocatedBytes} bytes are not shown"));
            }
        }

        _files.Clear();
    }
}

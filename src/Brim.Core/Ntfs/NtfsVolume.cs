using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using Microsoft.Win32.SafeHandles;

namespace Brim.Core.Ntfs;

/// <summary>An NTFS volume opened for reading only. Nothing on the volume is ever written.</summary>
[SupportedOSPlatform("windows")]
public sealed unsafe class NtfsVolume : IDisposable
{
    private readonly SafeFileHandle _handle;

    private NtfsVolume(SafeFileHandle handle, string name, ReadOnlySpan<byte> volumeData)
    {
        _handle = handle;
        Name = name;
        TotalClusters = BinaryPrimitives.ReadInt64LittleEndian(volumeData[16..]);
        FreeClusters = BinaryPrimitives.ReadInt64LittleEndian(volumeData[24..]);
        BytesPerSector = BinaryPrimitives.ReadInt32LittleEndian(volumeData[40..]);
        BytesPerCluster = BinaryPrimitives.ReadInt32LittleEndian(volumeData[44..]);
        BytesPerFileRecord = BinaryPrimitives.ReadInt32LittleEndian(volumeData[48..]);
        FileTableValidLength = BinaryPrimitives.ReadInt64LittleEndian(volumeData[56..]);
        FileTableStartCluster = BinaryPrimitives.ReadInt64LittleEndian(volumeData[64..]);
    }

    /// <summary>The volume as a drive specification, for example <c>C:</c>.</summary>
    public string Name { get; }

    public long TotalClusters { get; }

    public long FreeClusters { get; }

    public int BytesPerSector { get; }

    public int BytesPerCluster { get; }

    public int BytesPerFileRecord { get; }

    public long FileTableValidLength { get; }

    public long FileTableStartCluster { get; }

    public long CapacityBytes => TotalClusters * BytesPerCluster;

    public long UsedBytes => (TotalClusters - FreeClusters) * BytesPerCluster;

    /// <summary>Opens a volume given as <c>C</c>, <c>C:</c> or <c>C:\</c>.</summary>
    /// <exception cref="UnauthorizedAccessException">The process lacks administrator rights.</exception>
    /// <exception cref="NotSupportedException">The volume is not NTFS.</exception>
    /// <exception cref="IOException">The volume does not exist or cannot be opened.</exception>
    public static NtfsVolume Open(string volume)
    {
        var name = NormalizeName(volume);
        var handle = NativeMethods.CreateFile(
            @"\\.\" + name,
            NativeMethods.GenericRead,
            NativeMethods.FileShareAll,
            0,
            NativeMethods.OpenExisting,
            NativeMethods.FileFlagNoBuffering,
            0);

        if (handle.IsInvalid)
        {
            var error = Marshal.GetLastPInvokeError();
            handle.Dispose();
            if (error == NativeMethods.ErrorAccessDenied)
            {
                throw new UnauthorizedAccessException($"Reading the file table of {name} requires administrator rights.");
            }

            throw new IOException($"Cannot open volume {name}: {Marshal.GetPInvokeErrorMessage(error)} (error {error}).");
        }

        Span<byte> volumeData = stackalloc byte[96];
        bool isNtfs;
        fixed (byte* output = volumeData)
        {
            isNtfs = NativeMethods.DeviceIoControl(
                handle, NativeMethods.FsctlGetNtfsVolumeData, null, 0, output, (uint)volumeData.Length, out _, 0);
        }

        if (!isNtfs)
        {
            handle.Dispose();
            throw new NotSupportedException($"Volume {name} is not an NTFS volume.");
        }

        return new NtfsVolume(handle, name, volumeData);
    }

    /// <summary>Reads exactly <paramref name="buffer"/>.Length bytes. Offset and length must be multiples of the sector size.</summary>
    internal void Read(long offset, Span<byte> buffer)
    {
        var done = 0;
        fixed (byte* pointer = buffer)
        {
            while (done < buffer.Length)
            {
                var position = offset + done;
                var overlapped = new NativeOverlapped
                {
                    OffsetLow = unchecked((int)(position & 0xFFFFFFFF)),
                    OffsetHigh = (int)(position >> 32),
                };

                if (!NativeMethods.ReadFile(_handle, pointer + done, (uint)(buffer.Length - done), out var read, &overlapped))
                {
                    var error = Marshal.GetLastPInvokeError();
                    throw new IOException(
                        $"Reading volume {Name} at offset {position} failed: {Marshal.GetPInvokeErrorMessage(error)} (error {error}).");
                }

                if (read == 0)
                {
                    throw new EndOfStreamException($"Volume {Name} ended at offset {position}.");
                }

                done += (int)read;
            }
        }
    }

    public void Dispose() => _handle.Dispose();

    public static string NormalizeName(string volume)
    {
        var trimmed = volume.Trim().TrimEnd('\\', '/');
        if (trimmed.Length == 1 && char.IsAsciiLetter(trimmed[0]))
        {
            return char.ToUpperInvariant(trimmed[0]) + ":";
        }

        if (trimmed.Length == 2 && char.IsAsciiLetter(trimmed[0]) && trimmed[1] == ':')
        {
            return char.ToUpperInvariant(trimmed[0]) + ":";
        }

        throw new ArgumentException($"'{volume}' is not a drive such as C: or C:\\.", nameof(volume));
    }
}

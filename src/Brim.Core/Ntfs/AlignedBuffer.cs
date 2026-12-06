using System.Runtime.InteropServices;

namespace Brim.Core.Ntfs;

/// <summary>Memory aligned for reads from a raw volume, which must be sector-aligned.</summary>
internal sealed unsafe class AlignedBuffer : IDisposable
{
    private const int Alignment = 4096;
    private void* _pointer;

    public AlignedBuffer(int length)
    {
        Length = length;
        _pointer = NativeMemory.AlignedAlloc((nuint)length, Alignment);
    }

    public int Length { get; }

    public Span<byte> Span => new(_pointer, Length);

    public void Dispose()
    {
        if (_pointer is not null)
        {
            NativeMemory.AlignedFree(_pointer);
            _pointer = null;
        }
    }
}

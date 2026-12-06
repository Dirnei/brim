namespace Brim.Scanner;

/// <summary>
/// The channel the scan is written to. When the other end closes it, the scan is cancelled:
/// nobody is left to read the result.
/// </summary>
internal sealed class OutputChannel(Stream inner, CancellationTokenSource scan) : Stream
{
    /// <summary>Whether the other end closed the channel.</summary>
    public bool IsClosed { get; private set; }

    public override bool CanRead => false;

    public override bool CanSeek => false;

    public override bool CanWrite => true;

    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        try
        {
            scan.Token.ThrowIfCancellationRequested();
            inner.Write(buffer);
        }
        catch (Exception exception) when (exception is IOException or ObjectDisposedException)
        {
            Close(exception);
        }
    }

    public override void Flush()
    {
        try
        {
            inner.Flush();
        }
        catch (Exception exception) when (exception is IOException or ObjectDisposedException)
        {
            Close(exception);
        }
    }

    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            try
            {
                inner.Dispose();
            }
            catch (IOException)
            {
                // Closing a channel whose other end is gone has nothing left to do.
            }
        }

        base.Dispose(disposing);
    }

    private void Close(Exception exception)
    {
        IsClosed = true;
        scan.Cancel();
        throw new OperationCanceledException("The output channel was closed.", exception, scan.Token);
    }
}

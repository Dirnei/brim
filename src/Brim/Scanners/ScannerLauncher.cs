using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;

namespace Brim.Scanners;

/// <summary>A running scanner and the channel its scan arrives on.</summary>
internal sealed class ScannerConnection(Stream output, bool isElevated, IDisposable? process = null) : IDisposable
{
    /// <summary>The scan, in the format of the scanner protocol.</summary>
    public Stream Output { get; } = output;

    /// <summary>Whether the scanner runs with administrator rights.</summary>
    public bool IsElevated { get; } = isElevated;

    /// <summary>Closes the channel. A scanner that is still running notices and stops.</summary>
    public void Dispose()
    {
        Output.Dispose();
        process?.Dispose();
    }
}

internal interface IScannerLauncher
{
    /// <summary>Starts a scanner for a volume and waits until it has connected.</summary>
    /// <exception cref="IOException">The scanner could not be started or did not connect.</exception>
    Task<ScannerConnection> LaunchAsync(string volume, CancellationToken cancellationToken);
}

/// <summary>
/// Starts the scanner program as a process of its own and receives its scan through a named pipe that only
/// the current user may open. Only the scanner is given administrator rights, never the app.
/// </summary>
internal sealed class ScannerLauncher(ScannerExecutable scanner) : IScannerLauncher
{
    private const int CancelledByUser = 1223;
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(30);

    public async Task<ScannerConnection> LaunchAsync(string volume, CancellationToken cancellationToken)
    {
        if (OperatingSystem.IsWindows() && !Environment.IsPrivilegedProcess && IsNtfsVolume(volume))
        {
            // Reading the file table needs administrator rights. If the user declines, the scanner
            // runs without them and walks the directories instead.
            var elevated = await StartAsync(volume, elevate: true, cancellationToken);
            if (elevated is not null)
            {
                return elevated;
            }
        }

        return await StartAsync(volume, elevate: false, cancellationToken)
            ?? throw new IOException("The scanner program could not be started.");
    }

    /// <summary>Whether the target is a whole NTFS volume, the only case in which the scanner reads the file table.</summary>
    private static bool IsNtfsVolume(string target)
    {
        var name = target.Trim();
        var isVolume = name.Length is 2 or 3
            && char.IsAsciiLetter(name[0])
            && name[1] == ':'
            && (name.Length == 2 || name[2] is '\\' or '/');
        if (!isVolume)
        {
            return false;
        }

        try
        {
            return string.Equals(new DriveInfo(name[..2] + "\\").DriveFormat, "NTFS", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception exception) when (exception is IOException or ArgumentException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <returns>The connection, or null when the user declined to grant administrator rights.</returns>
    private async Task<ScannerConnection?> StartAsync(string volume, bool elevate, CancellationToken cancellationToken)
    {
        var pipeName = "brim-" + Guid.NewGuid().ToString("N");
        var pipe = new NamedPipeServerStream(
            pipeName,
            PipeDirection.In,
            maxNumberOfServerInstances: 1,
            PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly,
            inBufferSize: 1 << 20,
            outBufferSize: 0);

        Process? process = null;
        try
        {
            var start = new ProcessStartInfo(scanner.Path, ["scan", volume, "--pipe", pipeName]);
            if (elevate)
            {
                // Rights can only be requested through the shell, which shows the system's prompt.
                start.UseShellExecute = true;
                start.Verb = "runas";
                start.WindowStyle = ProcessWindowStyle.Hidden;
            }
            else
            {
                start.UseShellExecute = false;
                start.CreateNoWindow = true;
            }

            try
            {
                process = Process.Start(start) ?? throw new IOException("The scanner program could not be started.");
            }
            catch (Win32Exception exception) when (elevate && exception.NativeErrorCode == CancelledByUser)
            {
                await pipe.DisposeAsync();
                return null;
            }
            catch (Win32Exception exception)
            {
                throw new IOException($"The scanner program at '{scanner.Path}' could not be started: {exception.Message}", exception);
            }

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(ConnectTimeout);
            var connected = pipe.WaitForConnectionAsync(timeout.Token);
            var exited = process.WaitForExitAsync(timeout.Token);

            if (await Task.WhenAny(connected, exited) == exited && !connected.IsCompletedSuccessfully)
            {
                cancellationToken.ThrowIfCancellationRequested();
                throw new IOException(exited.IsCompletedSuccessfully
                    ? $"The scanner program ended with exit code {process.ExitCode} before it sent anything."
                    : "The scanner program did not connect in time.");
            }

            await connected;
            return new ScannerConnection(pipe, elevate, process);
        }
        catch
        {
            await pipe.DisposeAsync();
            process?.Dispose();
            throw;
        }
    }
}

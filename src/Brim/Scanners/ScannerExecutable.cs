using System.ComponentModel;
using System.Diagnostics;
using Brim.Core.Protocol;

namespace Brim.Scanners;

/// <summary>The scanner program the app starts for every scan.</summary>
internal sealed class ScannerExecutable(string directory, string fileName)
{
    public ScannerExecutable(string directory)
        : this(directory, OperatingSystem.IsWindows() ? "Brim.Scanner.exe" : "Brim.Scanner")
    {
    }

    private static readonly TimeSpan AnswerTimeout = TimeSpan.FromSeconds(5);

    /// <summary>Where the scanner is expected: next to the app.</summary>
    public string Path { get; } = System.IO.Path.Combine(directory, fileName);

    /// <summary>Asks the scanner for its version, to find out before the first scan whether it can be used.</summary>
    public async Task<ScannerCheck> CheckAsync(CancellationToken cancellationToken = default)
    {
        if (!File.Exists(Path))
        {
            return new ScannerCheck.Missing(Path);
        }

        try
        {
            using var process = Process.Start(new ProcessStartInfo(Path, ["--version"])
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            })!;

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(AnswerTimeout);
            try
            {
                var answer = await process.StandardOutput.ReadToEndAsync(timeout.Token);
                await process.WaitForExitAsync(timeout.Token);
                return Interpret(answer);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                process.Kill();
                return new ScannerCheck.Unusable(Path, "it did not answer when asked for its version");
            }
        }
        catch (Win32Exception exception)
        {
            return new ScannerCheck.Unusable(Path, exception.Message);
        }
    }

    /// <summary>Reads an answer of the form <c>Brim.Scanner 0.1.0 protocol 1</c>.</summary>
    private ScannerCheck Interpret(string answer)
    {
        var words = answer.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (words is not ["Brim.Scanner", var version, "protocol", var protocol] || !int.TryParse(protocol, out var protocolVersion))
        {
            return new ScannerCheck.Unusable(Path, "it did not state its version");
        }

        return protocolVersion == ScanProtocol.Version
            ? new ScannerCheck.Ready(version)
            : new ScannerCheck.Incompatible(Path, protocolVersion);
    }
}

/// <summary>Whether the scanner can be used.</summary>
internal abstract record ScannerCheck
{
    private ScannerCheck()
    {
    }

    /// <summary>What to tell the user, or null when the scanner is ready.</summary>
    public abstract string? Problem { get; }

    public sealed record Ready(string Version) : ScannerCheck
    {
        public override string? Problem => null;
    }

    public sealed record Missing(string Path) : ScannerCheck
    {
        public override string Problem => $"The scanner program is missing. It is expected at '{Path}'. Without it no volume can be scanned.";
    }

    public sealed record Incompatible(string Path, int ProtocolVersion) : ScannerCheck
    {
        public override string Problem =>
            $"The scanner program at '{Path}' speaks protocol version {ProtocolVersion}, this app version {ScanProtocol.Version}. They do not belong to the same release.";
    }

    public sealed record Unusable(string Path, string Reason) : ScannerCheck
    {
        public override string Problem => $"The scanner program at '{Path}' cannot be used: {Reason}.";
    }
}

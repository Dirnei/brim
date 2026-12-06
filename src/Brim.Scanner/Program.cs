using System.Diagnostics;
using System.Globalization;
using System.IO.Pipes;
using System.Reflection;
using Brim.Core;
using Brim.Core.Protocol;
using Brim.Scanner;

return ScannerCommand.Run(args);

internal static class ScannerCommand
{
    private const int Succeeded = 0;
    private const int Failed = 1;
    private const int UsageError = 2;
    private const int Stopped = 3;

    private const string Usage = """
        Usage: Brim.Scanner scan <target> [options]
               Brim.Scanner --version

          <target>     Volume to scan, for example C:, or a directory

          --pipe <name>   Write the scan to this named pipe instead of standard output
          --strategy <s>  Force a strategy: table, walk or walk-parallel
                          Default: table for an NTFS volume with administrator rights, else walk-parallel
          --threads <n>   Threads for parsing (table) or listing (walk-parallel). Default: processor count
          --elevate       Ask for administrator rights if the scanner does not have them.
                          Needs --pipe or --discard: an elevated process cannot write to standard output
          --discard       Write no scan; print counts and elapsed time instead

        The scan is written in the format described in docs/protocol.md. Diagnostics go to standard error.
        Exit codes: 0 completed, 1 failed, 2 wrong usage, 3 cancelled or output closed.
        """;

    public static int Run(string[] args)
    {
        if (args is ["--version"])
        {
            var version = typeof(ScannerCommand).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0";
            Console.Out.WriteLine($"Brim.Scanner {version} protocol {ScanProtocol.Version}");
            return Succeeded;
        }

        if (args.Length < 2 || args[0] != "scan")
        {
            Console.Error.WriteLine(Usage);
            return UsageError;
        }

        var target = args[1];
        ScanStrategy? strategy = null;
        var threads = Environment.ProcessorCount;
        var discard = false;
        var elevate = false;
        string? pipeName = null;
        string? reportPath = null;

        for (var i = 2; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--discard":
                    discard = true;
                    break;
                case "--elevate":
                    elevate = true;
                    break;
                case "--pipe" when i + 1 < args.Length:
                    pipeName = args[++i];
                    break;
                case "--report" when i + 1 < args.Length:
                    // Set by the scanner itself when it restarts with administrator rights.
                    reportPath = args[++i];
                    break;
                case "--strategy" when i + 1 < args.Length && args[i + 1] is "table" or "walk" or "walk-parallel":
                    var name = args[++i];
                    strategy = name == "table" ? ScanStrategy.FileTable : ScanStrategy.DirectoryWalk;
                    if (name == "walk")
                    {
                        threads = 1;
                    }

                    break;
                case "--threads" when i + 1 < args.Length && int.TryParse(args[i + 1], out var parsed) && parsed > 0:
                    threads = parsed;
                    i++;
                    break;
                default:
                    Console.Error.WriteLine($"Unknown or incomplete option '{args[i]}'.");
                    Console.Error.WriteLine(Usage);
                    return UsageError;
            }
        }

        var request = new ScanRequest(target, strategy, threads);

        if (elevate && !Environment.IsPrivilegedProcess)
        {
            if (discard)
            {
                return MeasureElevated(args);
            }

            if (pipeName is null)
            {
                Console.Error.WriteLine("--elevate needs --pipe or --discard: an elevated process cannot write to standard output.");
                return UsageError;
            }

            return Elevation.Run(args.Where(argument => argument != "--elevate")) ?? Failed;
        }

        if (discard)
        {
            // An elevated copy cannot write to the console of the process that started it, so it
            // writes its report to a file that the starting process prints.
            using var report = reportPath is null ? null : new StreamWriter(reportPath);
            return Measure(request, report ?? Console.Out, report ?? Console.Error);
        }

        return Scan(request, pipeName);
    }

    private static int Scan(ScanRequest request, string? pipeName)
    {
        using var cancellation = new CancellationTokenSource();
        Console.CancelKeyPress += (_, pressed) =>
        {
            pressed.Cancel = true;
            cancellation.Cancel();
        };

        Stream destination;
        if (pipeName is null)
        {
            destination = Console.OpenStandardOutput();
        }
        else
        {
            var pipe = new NamedPipeClientStream(".", pipeName, PipeDirection.Out);
            try
            {
                pipe.Connect(TimeSpan.FromSeconds(10));
            }
            catch (Exception exception) when (exception is TimeoutException or IOException or UnauthorizedAccessException)
            {
                pipe.Dispose();
                Console.Error.WriteLine($"Could not connect to pipe '{pipeName}': {exception.Message}");
                return Failed;
            }

            destination = pipe;
        }

        using var output = new OutputChannel(destination, cancellation);
        try
        {
            return VolumeScanner.Run(request, output, cancellation.Token) switch
            {
                ScanStatus.Completed => Succeeded,
                ScanStatus.Cancelled => Stopped,
                _ => Failed,
            };
        }
        catch (OperationCanceledException) when (output.IsClosed)
        {
            Console.Error.WriteLine("The output was closed; the scan was stopped.");
            return Stopped;
        }
    }

    private static int MeasureElevated(string[] args)
    {
        var reportPath = Path.Combine(Path.GetTempPath(), $"brim-scanner-{Guid.NewGuid():N}.txt");
        try
        {
            var exitCode = Elevation.Run([.. args.Where(argument => argument != "--elevate"), "--report", reportPath]);
            if (File.Exists(reportPath))
            {
                Console.Out.Write(File.ReadAllText(reportPath));
            }

            return exitCode ?? Failed;
        }
        finally
        {
            File.Delete(reportPath);
        }
    }

    /// <summary>Runs the scan through the same stream as a real one, counts what arrives and throws it away.</summary>
    private static int Measure(ScanRequest request, TextWriter output, TextWriter error)
    {
        var counter = new CountingStream();
        var stopwatch = Stopwatch.StartNew();
        var status = VolumeScanner.Run(request, counter);
        stopwatch.Stop();

        if (status != ScanStatus.Completed)
        {
            error.WriteLine(counter.Outcome?.Message ?? "The scan did not complete.");
            if (!Environment.IsPrivilegedProcess)
            {
                error.WriteLine("If this needs administrator rights, pass --elevate.");
            }

            return Failed;
        }

        var description = counter.Description!;
        var culture = CultureInfo.InvariantCulture;
        output.WriteLine($"target:          {description.Volume}");
        output.WriteLine($"strategy:        {(description.Strategy == ScanStrategy.FileTable ? "table" : "walk")}");
        output.WriteLine($"threads:         {request.ThreadCount}");
        output.WriteLine(string.Create(culture, $"elapsed seconds: {stopwatch.Elapsed.TotalSeconds:F3}"));
        output.WriteLine($"entries:         {counter.Entries}");
        output.WriteLine($"files:           {counter.Entries - counter.Directories}");
        output.WriteLine($"directories:     {counter.Directories}");
        output.WriteLine($"links:           {counter.Links}");
        output.WriteLine($"warnings:        {counter.Warnings.Count}");
        output.WriteLine($"stated bytes:    {counter.StatedBytes}");
        output.WriteLine($"allocated bytes: {counter.AllocatedBytes}{(description.IsApproximate ? " (approximate)" : "")}");
        output.WriteLine($"volume used:     {description.UsedBytes}");
        output.WriteLine($"stream bytes:    {counter.Length}");
        output.WriteLine(string.Create(culture, $"first entries:   after {counter.FirstEntriesAfter?.TotalSeconds ?? 0:F3} s"));
        output.WriteLine(string.Create(culture, $"progress:        {counter.ProgressReports} reports, longest gap {counter.LongestProgressGap.TotalSeconds:F3} s"));
        foreach (var warning in counter.Warnings.Take(20))
        {
            output.WriteLine($"warning:         {warning.Subject}: {warning.Reason}");
        }

        return Succeeded;
    }
}

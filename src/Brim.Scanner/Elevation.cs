using System.ComponentModel;
using System.Diagnostics;

namespace Brim.Scanner;

/// <summary>Restarts the scanner with administrator rights, which makes Windows ask the user.</summary>
internal static class Elevation
{
    /// <summary>Runs this executable again with administrator rights and waits for it.</summary>
    /// <param name="arguments">Arguments for the new process.</param>
    /// <returns>The exit code of the new process, or null when the rights were not granted.</returns>
    public static int? Run(IEnumerable<string> arguments)
    {
        var start = new ProcessStartInfo(Environment.ProcessPath!)
        {
            UseShellExecute = true,
            Verb = "runas",
            WindowStyle = ProcessWindowStyle.Hidden,
        };

        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        try
        {
            using var process = Process.Start(start)!;
            process.WaitForExit();
            return process.ExitCode;
        }
        catch (Win32Exception exception)
        {
            Console.Error.WriteLine($"Administrator rights were not granted: {exception.Message}");
            return null;
        }
    }
}

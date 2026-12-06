using Avalonia;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Brim;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        var builder = Host.CreateApplicationBuilder(args);
        builder.Logging.AddSimpleConsole(console => console.TimestampFormat = "HH:mm:ss.fff ");
        builder.Services.AddBrim();
        builder.Services.AddSingleton(StartupOptions.Parse(args));
        using var host = builder.Build();

        // The actor system starts on other threads while the window comes up; the main thread belongs to the UI.
        var started = Task.Run(() => host.StartAsync());

        var exitCode = AppBuilder
            .Configure(() => new App(host.Services, started))
            .UsePlatformDetect()
            .StartWithClassicDesktopLifetime(args);

        // The main window is closed. Away from the UI thread, so that nothing waits for a loop that has ended.
        Task.Run(() => host.StopAsync(TimeSpan.FromSeconds(5))).GetAwaiter().GetResult();
        return exitCode;
    }
}

/// <param name="ScanVolume">A volume to scan right after starting, or null.</param>
/// <param name="ExitWhenReady">
/// Close the app as soon as it has started completely and, if a scan was asked for, that scan has ended.
/// For checking and measuring a build without a person.
/// </param>
internal sealed record StartupOptions(string? ScanVolume, bool ExitWhenReady)
{
    /// <summary>Reads <c>[--scan &lt;volume&gt;] [--exit-when-ready]</c>.</summary>
    public static StartupOptions Parse(string[] args)
    {
        var scan = Array.IndexOf(args, "--scan");
        return new StartupOptions(
            scan >= 0 && scan + 1 < args.Length ? args[scan + 1] : null,
            args.Contains("--exit-when-ready"));
    }
}

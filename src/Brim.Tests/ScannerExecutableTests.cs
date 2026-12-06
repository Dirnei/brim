using Brim.Core.Protocol;
using Brim.Scanners;

namespace Brim.Tests;

public sealed class ScannerExecutableTests : IDisposable
{
    private readonly string _directory = Directory.CreateTempSubdirectory("brim-app-").FullName;

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public async Task Finds_the_scanner_next_to_the_app_ready()
    {
        var scanner = new ScannerExecutable(AppContext.BaseDirectory);

        var check = await scanner.CheckAsync();

        Assert.IsType<ScannerCheck.Ready>(check);
        Assert.Null(check.Problem);
    }

    [Fact]
    public async Task Reports_a_missing_scanner_with_the_place_it_is_expected_at()
    {
        var scanner = new ScannerExecutable(_directory);

        var check = await scanner.CheckAsync();

        Assert.Equal(new ScannerCheck.Missing(scanner.Path), check);
        Assert.Contains(scanner.Path, check.Problem);
    }

    [Fact]
    public async Task Reports_a_program_that_is_not_the_scanner_as_unusable()
    {
        var scanner = new ScannerExecutable(_directory);
        File.WriteAllText(scanner.Path, "not a program");

        var check = await scanner.CheckAsync();

        Assert.IsType<ScannerCheck.Unusable>(check);
    }

    [Fact]
    public async Task Reports_a_scanner_of_another_protocol_version_as_incompatible()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        // A stand-in that answers like a scanner of a later release.
        var scanner = new ScannerExecutable(_directory);
        var script = Path.ChangeExtension(scanner.Path, ".cmd");
        File.WriteAllText(script, $"@echo Brim.Scanner 9.9.9 protocol {ScanProtocol.Version + 1}\r\n");
        var standIn = new ScannerExecutable(_directory, Path.GetFileName(script));

        var check = await standIn.CheckAsync();

        Assert.Equal(new ScannerCheck.Incompatible(standIn.Path, ScanProtocol.Version + 1), check);
    }
}

using System.Text.Json;

namespace Brim.Scanner.Tests;

public class DependencyTests
{
    private static readonly string[] Forbidden = ["Akka", "Servus", "Avalonia"];

    [Fact]
    public void Project_resolves_no_akka_servus_or_ui_package()
    {
        var assets = Path.Combine(FindRepositoryRoot(), "src", "Brim.Scanner", "obj", "project.assets.json");
        using var document = JsonDocument.Parse(File.ReadAllText(assets));

        var offending = document.RootElement.GetProperty("libraries").EnumerateObject()
            .Select(library => library.Name)
            .Where(name => Forbidden.Any(prefix =>
                name.StartsWith(prefix + ".", StringComparison.OrdinalIgnoreCase) ||
                name.StartsWith(prefix + "/", StringComparison.OrdinalIgnoreCase)))
            .ToList();

        Assert.Empty(offending);
    }

    private static string FindRepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Brim.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("Brim.slnx not found above the test directory.");
    }
}

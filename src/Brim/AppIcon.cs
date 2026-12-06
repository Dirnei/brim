using Avalonia.Controls;

namespace Brim;

/// <summary>The application's icon, as embedded in the assembly.</summary>
internal static class AppIcon
{
    internal const string ResourceName = "Brim.Icon";

    public static WindowIcon Load()
    {
        using var stream = typeof(AppIcon).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"The embedded resource {ResourceName} is missing.");
        return new WindowIcon(stream);
    }
}

using Akka.Actor;
using Akka.Hosting;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Brim.Scanners;
using Brim.Sessions;
using Brim.Usage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Brim;

/// <summary>The Avalonia side of the app. Built in code, without markup.</summary>
internal sealed class App(IServiceProvider services, Task hostStarted) : Application
{
    public override void Initialize()
    {
        RequestedThemeVariant = ThemeVariant.Light;
        Resources["SystemAccentColor"] = Palette.MintDeepColor;
        Styles.Add(new FluentTheme());
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.MainWindow = new MainWindow(
                hostStarted,
                services.GetRequiredService<ScannerExecutable>(),
                services.GetRequiredService<ActorSystem>(),
                services.GetRequiredService<IRequiredActor<ScanSessionsActor>>(),
                services.GetRequiredService<ScanCache>(),
                services.GetRequiredService<StartupOptions>(),
                services.GetRequiredService<ILogger<MainWindow>>());
        }

        base.OnFrameworkInitializationCompleted();
    }
}

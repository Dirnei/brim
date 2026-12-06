using Akka.Hosting;
using Brim.Scanners;
using Brim.Sessions;
using Microsoft.Extensions.DependencyInjection;

namespace Brim;

internal static class ServiceCollectionExtensions
{
    public const string ActorSystemName = "brim";

    /// <summary>Registers everything the app needs apart from its windows.</summary>
    public static IServiceCollection AddBrim(this IServiceCollection services)
    {
        services.AddSingleton(_ => new ScannerExecutable(AppContext.BaseDirectory));
        services.AddSingleton<IScannerLauncher, ScannerLauncher>();
        services.AddSingleton(_ => new ScanCache(Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Brim")));

        services.AddAkka(ActorSystemName, (akka, _) =>
        {
            akka.ConfigureLoggers(loggers =>
            {
                loggers.ClearLoggers();
                loggers.AddLoggerFactory();
            });

            akka.WithActors((system, registry, resolver) =>
            {
                var sessions = system.ActorOf(resolver.Props<ScanSessionsActor>(), "scan-sessions");
                registry.Register<ScanSessionsActor>(sessions);
            });
        });

        return services;
    }
}

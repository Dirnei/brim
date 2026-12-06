using Akka.Actor;
using Akka.Hosting;
using Brim.Scanners;
using Brim.Sessions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Brim.Tests;

public class StartupTests
{
    [Fact]
    public async Task Host_starts_the_actor_system_and_resolves_an_actor_built_with_its_dependencies()
    {
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddBrim();
        using var host = builder.Build();
        await host.StartAsync();

        var sessions = host.Services.GetRequiredService<IRequiredActor<ScanSessionsActor>>().ActorRef;
        var status = await sessions.Ask<ScanSessionsActor.Status>(ScanSessionsActor.GetStatus.Instance, TimeSpan.FromSeconds(5));

        Assert.Equal(host.Services.GetRequiredService<ScannerExecutable>().Path, status.ScannerPath);
        Assert.Equal(0, status.Sessions);

        var system = host.Services.GetRequiredService<ActorSystem>();
        await host.StopAsync();
        Assert.True(system.WhenTerminated.IsCompleted);
    }
}

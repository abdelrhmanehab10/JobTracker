using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using WinTrack.App.Api;
using WinTrack.App.Infrastructure;
using WinTrack.App.Services;
using WinTrack.Core.Storage;

namespace WinTrack.App;

public partial class App : System.Windows.Application
{
    private IHost? _host;

    protected override async void OnStartup(System.Windows.StartupEventArgs e)
    {
        base.OnStartup(e);
        ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown;

        _host = Host.CreateDefaultBuilder(e.Args)
            .ConfigureLogging(logging =>
            {
                logging.ClearProviders();
                logging.AddDebug();
            })
            .ConfigureServices((_, services) =>
            {
                services.AddSingleton<AppPaths>();
                services.AddSingleton<RuntimeState>();
                services.AddSingleton<TrackerOptionsProvider>();
                services.AddSingleton<IEventStore>(sp =>
                {
                    AppPaths paths = sp.GetRequiredService<AppPaths>();
                    return new SqliteEventStore(paths.Data);
                });
                services.AddSingleton<EventChannel>();

                services.AddHostedService<StartupTasksService>();
                services.AddHostedService<EventWriterService>();
                services.AddHostedService<CaptureProducerService>();
                services.AddHostedService<ApiHostService>();
                services.AddHostedService<TrayService>();
            })
            .Build();

        await _host.StartAsync();
    }

    protected override async void OnExit(System.Windows.ExitEventArgs e)
    {
        if (_host is not null)
        {
            await _host.StopAsync(TimeSpan.FromSeconds(5));
            _host.Dispose();
        }

        base.OnExit(e);
    }
}

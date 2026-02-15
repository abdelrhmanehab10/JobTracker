using System.IO;
using Microsoft.Extensions.Hosting;
using Microsoft.Win32;
using WinTrack.App.Infrastructure;
using WinTrack.Core.Storage;

namespace WinTrack.App.Services;

public sealed class StartupTasksService : IHostedService
{
    private readonly AppPaths _paths;
    private readonly TrackerOptionsProvider _options;
    private readonly RuntimeState _runtime;
    private readonly IEventStore _store;

    public StartupTasksService(AppPaths paths, TrackerOptionsProvider options, RuntimeState runtime, IEventStore store)
    {
        _paths = paths;
        _options = options;
        _runtime = runtime;
        _store = store;
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(_paths.Root);
        Directory.CreateDirectory(_paths.Data);
        Directory.CreateDirectory(_paths.Exports);

        await _options.InitializeAsync(cancellationToken);
        _runtime.PrivateMode = _options.Current.PrivateMode;

        if (string.IsNullOrWhiteSpace(_options.Current.BrowserCollectorToken))
        {
            _options.Current.BrowserCollectorToken = Convert.ToHexString(Guid.NewGuid().ToByteArray());
            await _options.SaveAsync(_options.Current, cancellationToken);
        }
        _runtime.BrowserToken = _options.Current.BrowserCollectorToken ?? string.Empty;

        await File.WriteAllTextAsync(_paths.BrowserToken, _runtime.BrowserToken, cancellationToken);
        await _store.InitializeAsync(cancellationToken);

        ConfigureStartupOnLogin();
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    private static void ConfigureStartupOnLogin()
    {
        try
        {
            string? exe = Environment.ProcessPath;
            if (string.IsNullOrWhiteSpace(exe))
            {
                return;
            }

            using RegistryKey? key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Run",
                writable: true);

            key?.SetValue("WinTrack", $"\"{exe}\"");
        }
        catch
        {
            // Running in restricted environments should not fail app startup.
        }
    }
}

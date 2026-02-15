using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;
using Microsoft.Extensions.Hosting;
using WinTrack.App.Infrastructure;
using WinTrack.Core.Config;

namespace WinTrack.App.Services;

public sealed class TrayService : IHostedService, IDisposable
{
    private readonly IHostApplicationLifetime _lifetime;
    private readonly RuntimeState _runtime;
    private readonly TrackerOptionsProvider _options;
    private NotifyIcon? _tray;

    public TrayService(IHostApplicationLifetime lifetime, RuntimeState runtime, TrackerOptionsProvider options)
    {
        _lifetime = lifetime;
        _runtime = runtime;
        _options = options;
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        System.Windows.Application.Current.Dispatcher.Invoke(() =>
        {
            _tray = new NotifyIcon
            {
                Text = "WinTrack",
                Icon = SystemIcons.Application,
                Visible = true,
                ContextMenuStrip = BuildMenu()
            };

            _tray.DoubleClick += (_, _) => OpenDashboard();
        });

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        Dispose();
        return Task.CompletedTask;
    }

    private ContextMenuStrip BuildMenu()
    {
        ContextMenuStrip menu = new();

        ToolStripMenuItem openItem = new("Open Dashboard");
        openItem.Click += (_, _) => OpenDashboard();
        menu.Items.Add(openItem);

        ToolStripMenuItem privateItem = new("Toggle Private Mode");
        privateItem.Click += async (_, _) =>
        {
            TrackerOptions next = _options.Current;
            next.PrivateMode = !next.PrivateMode;
            _runtime.PrivateMode = next.PrivateMode;
            await _options.SaveAsync(next, CancellationToken.None);
            if (_tray is not null)
            {
                _tray.Text = next.PrivateMode ? "WinTrack (Private Mode)" : "WinTrack";
            }
        };
        menu.Items.Add(privateItem);

        ToolStripMenuItem exitItem = new("Exit");
        exitItem.Click += (_, _) =>
        {
            _lifetime.StopApplication();
            System.Windows.Application.Current.Dispatcher.Invoke(() =>
            {
                System.Windows.Application.Current.Shutdown();
            });
        };
        menu.Items.Add(exitItem);

        return menu;
    }

    private static void OpenDashboard()
    {
        Process.Start(new ProcessStartInfo
        {
            FileName = "http://127.0.0.1:47391/dashboard",
            UseShellExecute = true
        });
    }

    public void Dispose()
    {
        System.Windows.Application.Current.Dispatcher.Invoke(() =>
        {
            if (_tray is not null)
            {
                _tray.Visible = false;
                _tray.Dispose();
                _tray = null;
            }
        });
    }
}

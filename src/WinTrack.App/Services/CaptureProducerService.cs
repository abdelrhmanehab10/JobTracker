using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using WinTrack.App.Infrastructure;
using WinTrack.Core.Models;
using WinTrack.Core.Rules;
using WinTrack.Core.Windows;

namespace WinTrack.App.Services;

public sealed class CaptureProducerService : BackgroundService
{
    private readonly EventChannel _eventChannel;
    private readonly TrackerOptionsProvider _optionsProvider;
    private readonly RuntimeState _runtime;
    private readonly ILogger<CaptureProducerService> _logger;

    public CaptureProducerService(
        EventChannel eventChannel,
        TrackerOptionsProvider optionsProvider,
        RuntimeState runtime,
        ILogger<CaptureProducerService> logger)
    {
        _eventChannel = eventChannel;
        _optionsProvider = optionsProvider;
        _runtime = runtime;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        string? lastFingerprint = null;
        DateTimeOffset lastEmit = DateTimeOffset.MinValue;
        bool? lastIdleState = null;

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var options = _optionsProvider.Current;
                bool isIdle = IdleProbe.GetIdleTime() >= TimeSpan.FromSeconds(options.IdleThresholdSeconds);

                if (ForegroundWindowProbe.TryGet(out ForegroundWindowInfo? info) && info is not null)
                {
                    string fingerprint = $"{info.Pid}|{info.AppName}|{info.ExePath}|{info.WindowTitle}|{isIdle}";
                    bool changed = !string.Equals(lastFingerprint, fingerprint, StringComparison.Ordinal);
                    bool heartbeat = DateTimeOffset.UtcNow - lastEmit >= TimeSpan.FromSeconds(options.HeartbeatSeconds);
                    bool idleChange = lastIdleState != isIdle;

                    if (changed || heartbeat || idleChange)
                    {
                        ActivityEvent evt = BuildEvent(info, isIdle);
                        RuleEngine engine = new(options);
                        ActivityEvent? transformed = engine.Apply(evt);
                        if (transformed is not null)
                        {
                            await _eventChannel.Channel.Writer.WriteAsync(transformed, stoppingToken);
                            _runtime.Push(transformed);
                            lastEmit = DateTimeOffset.UtcNow;
                            lastFingerprint = fingerprint;
                            lastIdleState = isIdle;
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Capture loop failed; continuing");
            }

            int delaySeconds = Math.Max(1, _optionsProvider.Current.PollSeconds);
            await Task.Delay(TimeSpan.FromSeconds(delaySeconds), stoppingToken);
        }
    }

    private ActivityEvent BuildEvent(ForegroundWindowInfo info, bool isIdle)
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        string rawTitle = info.WindowTitle ?? string.Empty;
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(rawTitle)));

        return new ActivityEvent(
            Id: Guid.NewGuid().ToString(),
            TimestampUtc: now,
            EventType: "window_sample",
            SessionId: _runtime.SessionId,
            Pid: info.Pid,
            AppName: info.AppName,
            ExePath: info.ExePath,
            WindowTitle: rawTitle,
            IsIdle: isIdle,
            Source: "desktop",
            TitleHash: hash);
    }
}


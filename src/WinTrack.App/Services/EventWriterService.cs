using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using WinTrack.App.Infrastructure;
using WinTrack.Core.Models;
using WinTrack.Core.Storage;

namespace WinTrack.App.Services;

public sealed class EventWriterService : BackgroundService
{
    private readonly EventChannel _eventChannel;
    private readonly IEventStore _eventStore;
    private readonly RuntimeState _runtime;
    private readonly ILogger<EventWriterService> _logger;

    public EventWriterService(
        EventChannel eventChannel,
        IEventStore eventStore,
        RuntimeState runtime,
        ILogger<EventWriterService> logger)
    {
        _eventChannel = eventChannel;
        _eventStore = eventStore;
        _runtime = runtime;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await _eventStore.InitializeAsync(stoppingToken);

        List<ActivityEvent> startup =
        [
            new ActivityEvent(
                Guid.NewGuid().ToString(),
                DateTimeOffset.UtcNow,
                "session_change",
                _runtime.SessionId,
                null,
                "WinTrack",
                null,
                "Session Start",
                false,
                "system",
                null,
                new Dictionary<string, string> { ["state"] = "start" })
        ];

        await _eventStore.AppendAsync(startup, stoppingToken);

        List<ActivityEvent> batch = [];
        PeriodicTimer timer = new(TimeSpan.FromSeconds(2));

        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                while (_eventChannel.Channel.Reader.TryRead(out ActivityEvent? evt))
                {
                    batch.Add(evt);
                    if (batch.Count >= 100)
                    {
                        await FlushAsync(batch, stoppingToken);
                    }
                }

                await timer.WaitForNextTickAsync(stoppingToken);
                if (batch.Count > 0)
                {
                    await FlushAsync(batch, stoppingToken);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Normal shutdown.
        }
        finally
        {
            if (batch.Count > 0)
            {
                try
                {
                    await FlushAsync(batch, CancellationToken.None);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning(ex, "Failed to flush final event batch");
                }
            }

            try
            {
                await _eventStore.AppendAsync([
                    new ActivityEvent(
                        Guid.NewGuid().ToString(),
                        DateTimeOffset.UtcNow,
                        "session_change",
                        _runtime.SessionId,
                        null,
                        "WinTrack",
                        null,
                        "Session End",
                        false,
                        "system",
                        null,
                        new Dictionary<string, string> { ["state"] = "end" })
                ], CancellationToken.None);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to write session end event");
            }

            timer.Dispose();
        }
    }

    private async Task FlushAsync(List<ActivityEvent> batch, CancellationToken cancellationToken)
    {
        await _eventStore.AppendAsync(batch, cancellationToken);
        batch.Clear();
    }
}


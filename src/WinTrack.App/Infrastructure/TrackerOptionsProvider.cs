using WinTrack.Core.Config;

namespace WinTrack.App.Infrastructure;

public sealed class TrackerOptionsProvider
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly AppPaths _paths;

    public TrackerOptionsProvider(AppPaths paths)
    {
        _paths = paths;
        Current = new TrackerOptions();
    }

    public TrackerOptions Current { get; private set; }

    public async Task InitializeAsync(CancellationToken cancellationToken)
    {
        Current = await TrackerOptionsStore.LoadAsync(_paths.Config, cancellationToken);
    }

    public async Task SaveAsync(TrackerOptions options, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            Current = options;
            await TrackerOptionsStore.SaveAsync(_paths.Config, options, cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }
}

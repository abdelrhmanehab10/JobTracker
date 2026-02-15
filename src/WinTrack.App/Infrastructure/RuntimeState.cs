using System.Collections.Concurrent;
using WinTrack.Core.Models;

namespace WinTrack.App.Infrastructure;

public sealed class RuntimeState
{
    private readonly ConcurrentQueue<ActivityEvent> _recent = new();

    public string SessionId { get; } = Guid.NewGuid().ToString("N");

    public bool PrivateMode { get; set; }

    public string BrowserToken { get; set; } = string.Empty;

    public void Push(ActivityEvent evt)
    {
        _recent.Enqueue(evt);
        while (_recent.Count > 1000 && _recent.TryDequeue(out _))
        {
        }
    }

    public IReadOnlyList<ActivityEvent> Recent()
    {
        return _recent.ToArray();
    }
}

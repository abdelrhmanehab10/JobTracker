using WinTrack.Core.Models;
using WinTrack.Core.Config;

namespace WinTrack.Core.Storage;

public interface IEventStore
{
    Task InitializeAsync(CancellationToken cancellationToken);
    Task AppendAsync(IReadOnlyList<ActivityEvent> events, CancellationToken cancellationToken);
    Task<IReadOnlyList<SummaryRow>> QuerySummaryAsync(DateTimeOffset fromUtc, DateTimeOffset toUtc, string groupBy, IReadOnlyList<CategoryRule>? categories, CancellationToken cancellationToken);
    Task<IReadOnlyList<TimelinePoint>> QueryTimelineAsync(DateTimeOffset fromUtc, DateTimeOffset toUtc, TimeSpan bucket, CancellationToken cancellationToken);
    Task<string> ExportAsync(string format, string outputPath, DateTimeOffset? fromUtc, DateTimeOffset? toUtc, CancellationToken cancellationToken);
    Task<int> ImportJsonAsync(string inputPath, CancellationToken cancellationToken);
}

namespace NestStay.Api.Common;

public sealed record RecentError(DateTimeOffset At, string Failure, string Method, string Route, string CorrelationId);

// The last unexpected failures of this process, as the kind of failure and the route's pattern. The log has the rest.
public sealed class RecentErrors
{
    const int Most = 50;
    readonly Queue<RecentError> items = new();
    public void Add(RecentError error) { lock (items) { items.Enqueue(error); while (items.Count > Most) items.Dequeue(); } }
    public IReadOnlyList<RecentError> List() { lock (items) return [.. items.Reverse()]; }
}

using System.Collections.Concurrent;
namespace NestStay.Api.Common;
public sealed class PerformanceMetrics
{
    private readonly ConcurrentDictionary<string, EndpointMetric> metrics = new();
    public void Observe(string path, int status, long elapsedMs) => metrics.GetOrAdd(path, _ => new()).Observe(status, elapsedMs);
    public IEnumerable<(string Path, long Count, long Errors, double AverageMs, long MaxMs)> Snapshot() => metrics.Select(x => (x.Key, x.Value.Count, x.Value.Errors, x.Value.AverageMs, x.Value.MaxMs));
    private sealed class EndpointMetric
    {
        private long count, errors, totalMs, maxMs;
        public long Count => Interlocked.Read(ref count); public long Errors => Interlocked.Read(ref errors); public double AverageMs => Count == 0 ? 0 : (double)Interlocked.Read(ref totalMs) / Count; public long MaxMs => Interlocked.Read(ref maxMs);
        public void Observe(int status, long elapsed) { Interlocked.Increment(ref count); if (status >= 500) Interlocked.Increment(ref errors); Interlocked.Add(ref totalMs, elapsed); long old; do { old = Interlocked.Read(ref maxMs); if (old >= elapsed) break; } while (Interlocked.CompareExchange(ref maxMs, elapsed, old) != old); }
    }
}

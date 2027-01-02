using Microsoft.Extensions.Caching.Memory;

namespace NestStay.Api.Common;

// Counts attempts within this process. An attempt is counted before the work it allows, so requests sent at the same
// moment cannot all see room for one more. The window starts with the first attempt and later ones do not extend it.
public sealed class Throttle(IMemoryCache cache)
{
    sealed class Count { public int Used; }
    readonly Lock gate = new();
    static object Key(string name) => (nameof(Throttle), name);

    public bool TryTake(string name, int limit, TimeSpan window)
    {
        lock (gate)
        {
            if (!cache.TryGetValue(Key(name), out Count? count)) cache.Set(Key(name), count = new Count(), window);
            if (count!.Used >= limit) return false;
            count.Used++;
            return true;
        }
    }

    // For an attempt that turned out not to be one, such as a message that could not be delivered.
    public void GiveBack(string name)
    {
        lock (gate) if (cache.TryGetValue(Key(name), out Count? count) && count!.Used > 0) count.Used--;
    }

    public void Clear(string name)
    {
        lock (gate) cache.Remove(Key(name));
    }
}

using System.Collections.Concurrent;

namespace Julekalender.Functions.Security;

/// <summary>
/// Per-instance rate limiter (defense in depth). Authoritative attempt limits live in the draw transaction.
/// </summary>
public sealed class RateLimiter
{
    private readonly ConcurrentDictionary<string, Queue<DateTimeOffset>> _hits = new();
    private readonly int _max;
    private readonly TimeSpan _window;

    public RateLimiter(int max = 60, int windowSeconds = 60)
    {
        _max = max;
        _window = TimeSpan.FromSeconds(windowSeconds);
    }

    public bool Allow(string key, DateTimeOffset now)
    {
        var queue = _hits.GetOrAdd(key, _ => new Queue<DateTimeOffset>());
        lock (queue)
        {
            while (queue.Count > 0 && now - queue.Peek() > _window)
            {
                queue.Dequeue();
            }

            if (queue.Count >= _max)
            {
                return false;
            }

            queue.Enqueue(now);
            return true;
        }
    }
}

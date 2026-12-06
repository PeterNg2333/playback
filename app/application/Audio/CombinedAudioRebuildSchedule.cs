namespace Playback.Application.Audio;

// Decides which sessions' quiet audio to rebuild now. Audio changes and recovery scans only mark
// a session pending; each session is rebuilt at most once per MinimumInterval. A change that
// arrives sooner stays pending until its session is allowed again, instead of being dropped or
// pushed back by each new change, so a session that is still recording updates about once a minute.
public sealed class CombinedAudioRebuildSchedule(TimeProvider clock)
{
    public static readonly TimeSpan MinimumInterval = TimeSpan.FromSeconds(60);

    readonly Lock gate = new();
    readonly HashSet<string> pending = [];
    readonly Dictionary<string, DateTimeOffset> lastStarted = [];

    public void Request(string sessionId)
    {
        lock (gate) pending.Add(sessionId);
    }
    public void Request(IEnumerable<string> sessionIds)
    {
        lock (gate) pending.UnionWith(sessionIds);
    }

    // The pending sessions whose interval has passed; each is counted as started now.
    public List<string> TakeDue()
    {
        var now = clock.GetUtcNow();
        lock (gate)
        {
            var due = pending.Where(id => !lastStarted.TryGetValue(id, out var at) || now - at >= MinimumInterval).ToList();
            foreach (var id in due) pending.Remove(id);
            // A start older than the interval no longer delays anything.
            foreach (var id in lastStarted.Where(x => now - x.Value >= MinimumInterval).Select(x => x.Key).ToList()) lastStarted.Remove(id);
            foreach (var id in due) lastStarted[id] = now;
            return due;
        }
    }
}

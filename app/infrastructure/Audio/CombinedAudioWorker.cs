using Playback.Application.Activity;
using Playback.Application.Audio;
using Playback.Infrastructure.Storage;

namespace Playback.Infrastructure.Audio;

public sealed class AudioStreamRecord
{
    public string Id { get; set; } = "";
    public string SessionId { get; set; } = "";
    public bool Closed { get; set; }
    public DateTime? LeaseExpiresAt { get; set; }
}

// File projection failures never turn successfully classified audio into an ASR failure.
// Changes and the recovery scan only mark sessions pending; CombinedAudioRebuildSchedule
// rebuilds each at most once a minute, because every rebuild reads the session from MongoDB
// and, for anything not yet cached, from the audio mount.
public sealed class CombinedAudioWorker(PlaybackStore store, ILogger<CombinedAudioWorker> logger) : BackgroundService
{
    static readonly TimeSpan RecoveryScanInterval = TimeSpan.FromSeconds(30);
    readonly CombinedAudioRebuildSchedule schedule = new(TimeProvider.System);
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        if (PlaybackEnvironment.Offline) return;
        void Changed(string id) => schedule.Request(id);
        store.AudioChanged += Changed;
        try
        {
            var nextRecovery = DateTime.MinValue;
            while (!ct.IsCancellationRequested)
            {
                if (DateTime.UtcNow >= nextRecovery)
                {
                    nextRecovery = DateTime.UtcNow + RecoveryScanInterval;
                    try { schedule.Request(await store.QuietAudioSessions()); } catch (Exception ex) { logger.LogWarning("Quiet recovery scan failed: {Message}", AiActivity.SafeError(ex)); }
                }
                foreach (var id in schedule.TakeDue().Where(PlaybackEnvironment.AllowsAutomaticWork))
                    try { await store.RebuildCombinedAudio(id, ct); } catch (Exception ex) when (!ct.IsCancellationRequested) { logger.LogWarning("Quiet audio projection retained originals for {Session}: {Message}", id, AiActivity.SafeError(ex)); }
                await Task.Delay(1000, ct);
            }
        }
        finally { store.AudioChanged -= Changed; }
    }
}

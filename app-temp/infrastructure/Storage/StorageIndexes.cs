using MongoDB.Bson;
using MongoDB.Driver;
using Playback.Application.Activity;
using Playback.Domain.Models;
namespace Playback.Infrastructure.Storage;
public partial class PlaybackStore
{
    // AI activity is an execution log, not lecture data: the database keeps 30 days of it (MongoDB removes expired
    // documents within a minute, Firestore within a day).
    public static readonly TimeSpan ActivityRetention = TimeSpan.FromDays(30);
    public async Task EnsureRecoveryIndexes(CancellationToken ct)
    {
        if (Environment.GetEnvironmentVariable("PLAYBACK_DIARIZATION") == "yes")
        {
            await Collection<SpeakerWindow>("speaker_windows").Indexes.CreateOneAsync(new CreateIndexModel<SpeakerWindow>(
                Builders<SpeakerWindow>.IndexKeys.Ascending(s => s.SessionId).Ascending(s => s.EndSample)), cancellationToken: ct);
            await Collection<SessionSpeaker>("session_speakers").Indexes.CreateOneAsync(new CreateIndexModel<SessionSpeaker>(
                Builders<SessionSpeaker>.IndexKeys.Ascending(s => s.SessionId)), cancellationToken: ct);
            await Collection<SpeakerProfile>("speaker_profiles").Indexes.CreateOneAsync(new CreateIndexModel<SpeakerProfile>(
                Builders<SpeakerProfile>.IndexKeys.Ascending(s => s.OwnerId).Ascending(s => s.GroupId)), cancellationToken: ct);
        }
        await Collection<ActivityRecord>("ai_activity").Indexes.CreateOneAsync(new CreateIndexModel<ActivityRecord>(Builders<ActivityRecord>.IndexKeys.Ascending(x => x.SessionId).Descending(x => x.StartedAt), new CreateIndexOptions {Name = "activity_session_time"}), cancellationToken: ct);
        await Collection<ActivityRecord>("ai_activity").Indexes.CreateOneAsync(new CreateIndexModel<ActivityRecord>(Builders<ActivityRecord>.IndexKeys.Ascending(x => x.StartedAt), new CreateIndexOptions {Name = "activity_expiry", ExpireAfter = ActivityRetention}), cancellationToken: ct);
        await Collection<Note>("notes").Indexes.CreateOneAsync(new CreateIndexModel<Note>(Builders<Note>.IndexKeys.Ascending(x => x.SessionId).Descending(x => x.Version), new CreateIndexOptions {Name = "note_session_version"}), cancellationToken: ct);
        await Collection<BsonDocument>("note_parts").Indexes.CreateOneAsync(new CreateIndexModel<BsonDocument>(Builders<BsonDocument>.IndexKeys.Ascending("SessionId"), new CreateIndexOptions {Name = "note_part_session"}), cancellationToken: ct);
        await Collection<ChunkRecord>("chunks").Indexes.CreateOneAsync(new CreateIndexModel<ChunkRecord>(Builders<ChunkRecord>.IndexKeys.Ascending(x => x.Status).Ascending(x => x.RecordedAt), new CreateIndexOptions {Name = "chunk_recovery"}), cancellationToken: ct);
        await Collection<ChunkRecord>("chunks").Indexes.CreateOneAsync(new CreateIndexModel<ChunkRecord>(Builders<ChunkRecord>.IndexKeys.Ascending(x => x.SessionId).Ascending(x => x.StartMs), new CreateIndexOptions {Name = "chunk_session_time"}), cancellationToken: ct);
        await Collection<Transcript>("transcripts").Indexes.CreateOneAsync(new CreateIndexModel<Transcript>(Builders<Transcript>.IndexKeys.Ascending(x => x.SessionId).Ascending(x => x.StartMs), new CreateIndexOptions {Name = "transcript_session_time"}), cancellationToken: ct);
        await Collection<Transcript>("transcripts").Indexes.CreateOneAsync(new CreateIndexModel<Transcript>(Builders<Transcript>.IndexKeys.Ascending(x => x.NoteStatus).Ascending(x => x.SessionId), new CreateIndexOptions {Name = "note_evidence_recovery"}), cancellationToken: ct);
    }
}
// Index creation is non-destructive; unavailable storage retries without reporting success.
public sealed class StorageIndexWorker(PlaybackStore store, ILogger<StorageIndexWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken ct)
    {
        if (PlaybackEnvironment.Offline) return;
        while (!ct.IsCancellationRequested)
        {
            try {await store.EnsureRecoveryIndexes(ct); return;}
            catch (Exception ex) when (!ct.IsCancellationRequested) {logger.LogWarning("Recovery indexes unavailable: {Error}", AiActivity.SafeError(ex));}
            await Task.Delay(TimeSpan.FromSeconds(30), ct);
        }
    }
}

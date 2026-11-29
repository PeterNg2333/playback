using MongoDB.Driver;
using Playback.Application.Speakers;
using Playback.Application.Workspace;
using Playback.Domain.Models;

namespace Playback.Infrastructure.Storage;

public partial class PlaybackStore : ISpeakerStore
{
    public string SpeakerOwner => CurrentOwner ?? "local";

    public async Task<IReadOnlyList<SessionSpeaker>> Speakers(string sessionId, CancellationToken ct)
        => await Collection<SessionSpeaker>("session_speakers").Find(s => s.SessionId == sessionId)
            .Limit(64).ToListAsync(ct);

    public Task<string?> SessionGroup(string sessionId, CancellationToken ct)
        => Collection<SessionRecord>("sessions").Find(s => s.Id == sessionId).Project(s => s.GroupId).FirstOrDefaultAsync(ct);

    public async Task RequireSpeakerGroup(string groupId, CancellationToken ct)
    {
        var owner = CurrentOwner;
        if (!await Collection<GroupRecord>("groups").Find(g => g.Id == groupId && (owner == null || g.OwnerId == owner)).AnyAsync(ct))
            throw new WorkspaceNotFoundException();
    }

    public async Task<IReadOnlyList<SpeakerProfile>> Profiles(string ownerId, string? groupId, CancellationToken ct)
        => await Collection<SpeakerProfile>("speaker_profiles").Find(s => s.OwnerId == ownerId && s.GroupId == groupId).ToListAsync(ct);

    public async Task<IReadOnlyDictionary<string, string>> ProfileNames(string ownerId, string[] ids, CancellationToken ct)
    {
        if (ids.Length == 0) return new Dictionary<string, string>();
        var names = await Collection<SpeakerProfile>("speaker_profiles").Find(s => s.OwnerId == ownerId && ids.Contains(s.Id))
            .Project(s => new { s.Id, s.Name }).ToListAsync(ct);
        return names.ToDictionary(s => s.Id, s => s.Name);
    }

    public Task SaveSpeaker(SessionSpeaker speaker, CancellationToken ct)
        => Collection<SessionSpeaker>("session_speakers").ReplaceOneAsync(s => s.Id == speaker.Id, speaker, new ReplaceOptions { IsUpsert = true }, ct);

    public Task RenameSpeaker(string sessionId, string speakerId, string? name, string? profileId, CancellationToken ct)
        => Collection<SessionSpeaker>("session_speakers").UpdateOneAsync(s => s.Id == speakerId && s.SessionId == sessionId,
            Builders<SessionSpeaker>.Update.Set(s => s.Name, name).Set(s => s.ProfileId, profileId), cancellationToken: ct);

    public Task SaveProfile(SpeakerProfile profile, CancellationToken ct)
        => Collection<SpeakerProfile>("speaker_profiles").UpdateOneAsync(
            s => s.Id == profile.Id && s.OwnerId == profile.OwnerId && s.GroupId == profile.GroupId,
            Builders<SpeakerProfile>.Update.SetOnInsert(s => s.Name, profile.Name).SetOnInsert(s => s.Model, profile.Model)
                .Set(s => s.Samples, profile.Samples), new UpdateOptions { IsUpsert = true }, ct);

    public async Task<bool> RenameProfile(string ownerId, string groupId, string id, string name, CancellationToken ct)
        => (await Collection<SpeakerProfile>("speaker_profiles").UpdateOneAsync(
            s => s.Id == id && s.OwnerId == ownerId && s.GroupId == groupId,
            Builders<SpeakerProfile>.Update.Set(s => s.Name, name), cancellationToken: ct)).MatchedCount > 0;

    public Task<SpeakerWindow?> Window(string id, CancellationToken ct)
        => Collection<SpeakerWindow>("speaker_windows").Find(s => s.Id == id).FirstOrDefaultAsync(ct)!;

    public Task SaveWindow(SpeakerWindow window, CancellationToken ct)
        => Collection<SpeakerWindow>("speaker_windows").ReplaceOneAsync(s => s.Id == window.Id, window, new ReplaceOptions { IsUpsert = true }, ct);

    public async Task<IReadOnlyList<SpeakerWindow>> Windows(string sessionId, CancellationToken ct)
        => await WindowsAfter(sessionId, 0, ct);

    public async Task<IReadOnlyList<SpeakerWindow>> WindowsAfter(string sessionId, long afterSample, CancellationToken ct)
    {
        return await Collection<SpeakerWindow>("speaker_windows").Find(s => s.SessionId == sessionId && s.EndSample > afterSample)
            .SortBy(s => s.EndSample).ToListAsync(ct);
    }

    async Task DeleteSpeakerSession(string id)
    {
        await Collection<SessionSpeaker>("session_speakers").DeleteManyAsync(s => s.SessionId == id);
        await Collection<SpeakerWindow>("speaker_windows").DeleteManyAsync(s => s.SessionId == id);
        await Collection<SpeakerProfile>("speaker_profiles").UpdateManyAsync(p => p.Samples.Any(s => s.SessionId == id),
            Builders<SpeakerProfile>.Update.PullFilter(p => p.Samples, s => s.SessionId == id));
    }
}

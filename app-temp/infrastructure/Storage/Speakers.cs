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

    public async Task<bool> SessionExists(string sessionId, CancellationToken ct)
        => await Collection<SessionRecord>("sessions").CountDocumentsAsync(s => s.Id == sessionId, cancellationToken: ct) > 0;

    // Deleting a session holds the same lock, so a live stream or an open edit cannot bring back its voice data.
    async Task WriteForSession(string sessionId, Func<Task> write, CancellationToken ct)
    {
        var writeLock = noteWriteLocks.GetOrAdd(sessionId, _ => new SemaphoreSlim(1, 1));
        await writeLock.WaitAsync(ct);
        try
        {
            if (!await SessionExists(sessionId, ct)) throw new InvalidOperationException("Session not found");
            await write();
        }
        finally { writeLock.Release(); }
    }

    public Task SaveSpeaker(SessionSpeaker speaker, CancellationToken ct)
        => WriteForSession(speaker.SessionId, () => Collection<SessionSpeaker>("session_speakers")
            .ReplaceOneAsync(s => s.Id == speaker.Id, speaker, new ReplaceOptions { IsUpsert = true }, ct), ct);

    public Task RenameSpeaker(string sessionId, string speakerId, string? name, string? profileId, CancellationToken ct)
        => Collection<SessionSpeaker>("session_speakers").UpdateOneAsync(s => s.Id == speakerId && s.SessionId == sessionId,
            Builders<SessionSpeaker>.Update.Set(s => s.Name, name).Set(s => s.ProfileId, profileId), cancellationToken: ct);

    public Task SaveProfile(SpeakerProfile profile, string sessionId, CancellationToken ct)
        => WriteForSession(sessionId, () => Collection<SpeakerProfile>("speaker_profiles").UpdateOneAsync(
            s => s.Id == profile.Id && s.OwnerId == profile.OwnerId && s.GroupId == profile.GroupId,
            Builders<SpeakerProfile>.Update.SetOnInsert(s => s.Name, profile.Name).SetOnInsert(s => s.Model, profile.Model)
                .Set(s => s.Samples, profile.Samples), new UpdateOptions { IsUpsert = true }, ct), ct);

    public async Task<bool> RenameProfile(string ownerId, string? groupId, string id, string name, CancellationToken ct)
        => (await Collection<SpeakerProfile>("speaker_profiles").UpdateOneAsync(
            s => s.Id == id && s.OwnerId == ownerId && s.GroupId == groupId,
            Builders<SpeakerProfile>.Update.Set(s => s.Name, name), cancellationToken: ct)).MatchedCount > 0;

    public Task<SpeakerWindow?> Window(string id, CancellationToken ct)
        => Collection<SpeakerWindow>("speaker_windows").Find(s => s.Id == id).FirstOrDefaultAsync(ct)!;

    public Task SaveWindow(SpeakerWindow window, CancellationToken ct)
        => WriteForSession(window.SessionId, () => Collection<SpeakerWindow>("speaker_windows")
            .ReplaceOneAsync(s => s.Id == window.Id, window, new ReplaceOptions { IsUpsert = true }, ct), ct);

    public async Task<IReadOnlyList<SpeakerWindow>> Windows(string sessionId, CancellationToken ct)
        => await WindowsAfter(sessionId, 0, ct);

    public async Task<IReadOnlyList<SpeakerWindow>> WindowsAfter(string sessionId, long afterSample, CancellationToken ct)
    {
        return await Collection<SpeakerWindow>("speaker_windows").Find(s => s.SessionId == sessionId && s.EndSample > afterSample)
            .SortBy(s => s.EndSample).ToListAsync(ct);
    }

    async Task DeleteSpeakerSession(string id)
    {
        var speakers = Collection<SessionSpeaker>("session_speakers");
        var profiles = Collection<SpeakerProfile>("speaker_profiles");
        var linked = await speakers.Find(s => s.SessionId == id).Project(s => s.ProfileId).ToListAsync();
        var sampled = await profiles.Find(Builders<SpeakerProfile>.Filter.Eq("Samples.SessionId", id)).Project(p => p.Id).ToListAsync();
        await speakers.DeleteManyAsync(s => s.SessionId == id);
        await Collection<SpeakerWindow>("speaker_windows").DeleteManyAsync(s => s.SessionId == id);
        foreach (var profileId in sampled)
            await profiles.UpdateOneAsync(p => p.Id == profileId, Builders<SpeakerProfile>.Update.PullFilter(p => p.Samples, s => s.SessionId == id));
        await DropUnusedProfiles(linked.OfType<string>().Union(sampled));
    }

    // A profile without a voice sample still names the speakers linked to it; without those it has no use left.
    async Task DropUnusedProfiles(IEnumerable<string> ids)
    {
        foreach (var id in ids)
            if (!await Collection<SessionSpeaker>("session_speakers").Find(s => s.ProfileId == id).AnyAsync())
                await Collection<SpeakerProfile>("speaker_profiles").DeleteOneAsync(p => p.Id == id && p.Samples.Count == 0);
    }

    // A deleted group's sessions become ungrouped, and the voices remembered in it go with them.
    Task UngroupProfiles(string groupId)
        => Collection<SpeakerProfile>("speaker_profiles").UpdateManyAsync(p => p.GroupId == groupId,
            Builders<SpeakerProfile>.Update.Set(p => p.GroupId, null));

    // An API version without speakers deletes sessions and groups but not their speaker data. Nothing changes unless apply is
    // set. Speaker data is only ever saved for an existing session or group, so reading its IDs first never takes a new one
    // for a deleted one.
    public async Task<SpeakerRepair> RepairSpeakers(bool apply, CancellationToken ct)
    {
        var speakers = Collection<SessionSpeaker>("session_speakers");
        var windows = Collection<SpeakerWindow>("speaker_windows");
        var profiles = Collection<SpeakerProfile>("speaker_profiles");
        var ids = await Distinct(speakers, "SessionId", ct);
        ids.UnionWith(await Distinct(windows, "SessionId", ct));
        ids.UnionWith(await Distinct(profiles, "Samples.SessionId", ct));
        long speakerRows = 0, windowRows = 0, sampledProfiles = 0;
        var sessions = new List<string>();
        foreach (var id in ids.Order(StringComparer.Ordinal))
        {
            if (await SessionExists(id, ct)) continue;
            sessions.Add(id);
            speakerRows += await speakers.CountDocumentsAsync(s => s.SessionId == id, cancellationToken: ct);
            windowRows += await windows.CountDocumentsAsync(s => s.SessionId == id, cancellationToken: ct);
            sampledProfiles += await profiles.CountDocumentsAsync(Builders<SpeakerProfile>.Filter.Eq("Samples.SessionId", id), cancellationToken: ct);
            if (apply) await DeleteSpeakerSession(id);
        }
        var groups = new List<string>();
        foreach (var groupId in (await Distinct(profiles, "GroupId", ct)).Order(StringComparer.Ordinal))
        {
            if (await Collection<GroupRecord>("groups").Find(g => g.Id == groupId).AnyAsync(ct)) continue;
            groups.Add(groupId);
            if (apply) await UngroupProfiles(groupId);
        }
        if (apply) await DropUnusedProfiles(await profiles.Find(p => p.Samples.Count == 0).Project(p => p.Id).ToListAsync(ct));
        return new(sessions, speakerRows, windowRows, sampledProfiles, groups);
    }

    static async Task<HashSet<string>> Distinct<T>(IMongoCollection<T> collection, string field, CancellationToken ct)
    {
        using var values = await collection.DistinctAsync<string?>(field, FilterDefinition<T>.Empty, cancellationToken: ct);
        return (await values.ToListAsync(ct)).OfType<string>().ToHashSet();
    }
}

public sealed record SpeakerRepair(IReadOnlyList<string> DeletedSessions, long Speakers, long Windows, long ProfilesWithSamples, IReadOnlyList<string> DeletedGroups);

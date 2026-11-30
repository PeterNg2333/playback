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

    // Matches SpeakerProfile.SuggestedIn, including voices saved while each one belonged to a single group.
    static FilterDefinition<SpeakerProfile> SuggestedIn(string? groupId)
    {
        var f = Builders<SpeakerProfile>.Filter;
        return f.AnyEq(p => p.GroupIds, groupId ?? SpeakerProfile.Ungrouped) | f.Eq(p => p.GroupIds, null) & f.Eq(p => p.GroupId, groupId);
    }

    public async Task<IReadOnlyList<SpeakerProfile>> Profiles(string ownerId, string? groupId, IEnumerable<string> ids, CancellationToken ct)
    {
        var f = Builders<SpeakerProfile>.Filter;
        return await Collection<SpeakerProfile>("speaker_profiles")
            .Find(f.Eq(p => p.OwnerId, ownerId) & (SuggestedIn(groupId) | f.In(p => p.Id, ids.Distinct()))).ToListAsync(ct);
    }

    public async Task<IReadOnlyList<SpeakerProfile>> AllProfiles(string ownerId, CancellationToken ct)
        => await Collection<SpeakerProfile>("speaker_profiles").Find(p => p.OwnerId == ownerId).ToListAsync(ct);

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
        => WriteForSession(speaker.SessionId, () => Collection<SessionSpeaker>("session_speakers").UpdateOneAsync(s => s.Id == speaker.Id,
            Builders<SessionSpeaker>.Update.SetOnInsert(s => s.SessionId, speaker.SessionId).SetOnInsert(s => s.Number, speaker.Number)
                .SetOnInsert(s => s.Model, speaker.Model).Set(s => s.Samples, speaker.Samples), new UpdateOptions { IsUpsert = true }, ct), ct);

    public Task RenameSpeaker(string sessionId, string speakerId, string? name, string? profileId, CancellationToken ct)
        => Collection<SessionSpeaker>("session_speakers").UpdateOneAsync(s => s.Id == speakerId && s.SessionId == sessionId,
            Builders<SessionSpeaker>.Update.Set(s => s.Name, name).Set(s => s.ProfileId, profileId), cancellationToken: ct);

    public Task SaveProfile(SpeakerProfile profile, string sessionId, CancellationToken ct)
        => WriteForSession(sessionId, () => Collection<SpeakerProfile>("speaker_profiles").UpdateOneAsync(
            s => s.Id == profile.Id && s.OwnerId == profile.OwnerId,
            Builders<SpeakerProfile>.Update.SetOnInsert(s => s.Name, profile.Name).SetOnInsert(s => s.Model, profile.Model)
                .Set(s => s.Samples, profile.Samples).Set(s => s.GroupIds, profile.GroupIds), new UpdateOptions { IsUpsert = true }, ct), ct);

    public async Task<bool> RenameProfile(string ownerId, string id, string name, CancellationToken ct)
        => (await Collection<SpeakerProfile>("speaker_profiles").UpdateOneAsync(s => s.Id == id && s.OwnerId == ownerId,
            Builders<SpeakerProfile>.Update.Set(s => s.Name, name), cancellationToken: ct)).MatchedCount > 0;

    public async Task<bool> SetProfileGroups(string ownerId, string id, List<string> groupIds, CancellationToken ct)
        => (await Collection<SpeakerProfile>("speaker_profiles").UpdateOneAsync(s => s.Id == id && s.OwnerId == ownerId,
            Builders<SpeakerProfile>.Update.Set(s => s.GroupIds, groupIds), cancellationToken: ct)).MatchedCount > 0;

    public async Task<bool> DeleteProfile(string ownerId, string id, CancellationToken ct)
    {
        var profiles = Collection<SpeakerProfile>("speaker_profiles");
        var profile = await profiles.Find(p => p.Id == id && p.OwnerId == ownerId).FirstOrDefaultAsync(ct);
        if (profile is null) return false;
        await Unlink(id, profile.Name, null, ct);
        await profiles.DeleteOneAsync(p => p.Id == id && p.OwnerId == ownerId, ct);
        return true;
    }

    // Points the profile's speakers at another profile, or at none, and keeps the name they show.
    async Task Unlink(string profileId, string name, SpeakerProfile? next, CancellationToken ct)
    {
        var speakers = Collection<SessionSpeaker>("session_speakers");
        if (next?.Name != name)
            await speakers.UpdateManyAsync(s => s.ProfileId == profileId && s.Name == null, Builders<SessionSpeaker>.Update.Set(s => s.Name, name), cancellationToken: ct);
        await speakers.UpdateManyAsync(s => s.ProfileId == profileId, Builders<SessionSpeaker>.Update.Set(s => s.ProfileId, next?.Id), cancellationToken: ct);
    }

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

    // A deleted group's sessions become ungrouped, and a voice suggested nowhere else goes with them.
    async Task RemoveProfileGroup(string groupId)
    {
        var profiles = Collection<SpeakerProfile>("speaker_profiles");
        foreach (var profile in await profiles.Find(SuggestedIn(groupId)).ToListAsync())
        {
            var places = profile.Places().Where(id => id != groupId).DefaultIfEmpty(SpeakerProfile.Ungrouped).ToList();
            await profiles.UpdateOneAsync(p => p.Id == profile.Id, Builders<SpeakerProfile>.Update.Set(p => p.GroupIds, places));
        }
    }

    // Remembering one speaker in two groups used to save two profiles, "{session}-{speaker}-{group}".
    async Task<int> MergeProfileCopies(bool apply, CancellationToken ct)
    {
        var profiles = Collection<SpeakerProfile>("speaker_profiles");
        var merged = 0;
        foreach (var copies in (await profiles.Find(FilterDefinition<SpeakerProfile>.Empty).ToListAsync(ct))
            .GroupBy(p => (p.OwnerId, p.Model, Speaker: string.Join('-', p.Id.Split('-').Take(2)))).Where(g => g.Count() > 1))
        {
            merged += copies.Count() - 1;
            if (!apply) continue;
            var speakerId = copies.Key.Speaker.Split('-')[^1];
            var linkedId = await Collection<SessionSpeaker>("session_speakers").Find(s => s.Id == speakerId).Project(s => s.ProfileId).FirstOrDefaultAsync(ct);
            var keep = copies.FirstOrDefault(p => p.Id == linkedId) ?? copies.First();
            var others = copies.Where(p => p.Id != keep.Id).ToArray();
            var samples = new List<SpeakerSample>();
            foreach (var sample in others.SelectMany(p => p.Samples).Concat(keep.Samples))
                if (samples.All(existing => SpeakerVectors.Score(existing.Vector, sample.Vector) < .98f)) samples.Add(sample);
            await profiles.UpdateOneAsync(p => p.Id == keep.Id, Builders<SpeakerProfile>.Update.Set(p => p.Samples, samples.TakeLast(5).ToList())
                .Set(p => p.GroupIds, copies.SelectMany(p => p.Places()).Distinct().ToList()), cancellationToken: ct);
            foreach (var other in others)
            {
                await Unlink(other.Id, other.Name, keep, ct);
                await profiles.DeleteOneAsync(p => p.Id == other.Id, ct);
            }
        }
        return merged;
    }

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
        var used = (await profiles.Find(FilterDefinition<SpeakerProfile>.Empty).ToListAsync(ct)).SelectMany(p => p.Places()).ToHashSet();
        foreach (var groupId in used.Where(id => id != SpeakerProfile.Ungrouped).Order(StringComparer.Ordinal))
        {
            if (await Collection<GroupRecord>("groups").Find(g => g.Id == groupId).AnyAsync(ct)) continue;
            groups.Add(groupId);
            if (apply) await RemoveProfileGroup(groupId);
        }
        if (apply) await DropUnusedProfiles(await profiles.Find(p => p.Samples.Count == 0).Project(p => p.Id).ToListAsync(ct));
        return new(sessions, speakerRows, windowRows, sampledProfiles, groups, await MergeProfileCopies(apply, ct));
    }

    static async Task<HashSet<string>> Distinct<T>(IMongoCollection<T> collection, string field, CancellationToken ct)
    {
        using var values = await collection.DistinctAsync<string?>(field, FilterDefinition<T>.Empty, cancellationToken: ct);
        return (await values.ToListAsync(ct)).OfType<string>().ToHashSet();
    }
}

public sealed record SpeakerRepair(IReadOnlyList<string> DeletedSessions, long Speakers, long Windows, long ProfilesWithSamples, IReadOnlyList<string> DeletedGroups, int Copies);

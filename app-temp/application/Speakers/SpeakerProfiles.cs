using System.Runtime.InteropServices;
using Playback.Domain.Models;

namespace Playback.Application.Speakers;

public interface ISpeakerStore
{
    Task<IReadOnlyList<SessionSpeaker>> Speakers(string sessionId, CancellationToken ct);
    Task<string?> SessionGroup(string sessionId, CancellationToken ct);
    Task<IReadOnlyList<SpeakerProfile>> Profiles(string ownerId, string? groupId, CancellationToken ct);
    Task<IReadOnlyDictionary<string, string>> ProfileNames(string ownerId, string[] ids, CancellationToken ct);
    Task SaveSpeaker(SessionSpeaker speaker, CancellationToken ct);
    Task RenameSpeaker(string sessionId, string speakerId, string? name, string? profileId, CancellationToken ct);
    Task<bool> RenameProfile(string ownerId, string? groupId, string id, string name, CancellationToken ct);
    // Adds the profile, or replaces the samples of a saved one; its saved name changes only through RenameProfile.
    Task SaveProfile(SpeakerProfile profile, string sessionId, CancellationToken ct);
    Task<SpeakerWindow?> Window(string id, CancellationToken ct);
    Task SaveWindow(SpeakerWindow window, CancellationToken ct);
    Task<IReadOnlyList<SpeakerWindow>> Windows(string sessionId, CancellationToken ct);
}

public sealed record SpeakerCandidate(string Id, string Name, float Score);
public sealed record SpeakerLabel(string Id, string Name, string? ProfileId, bool CanRemember, SpeakerCandidate[] Candidates);
public sealed record GroupSpeaker(string Id, string Name);

public static class SpeakerVectors
{
    public static byte[] Encode(float[] values)
    {
        var norm = MathF.Sqrt(values.Sum(value => value * value));
        if (!float.IsFinite(norm) || norm == 0) throw new ArgumentException("Invalid speaker embedding");
        for (var i = 0; i < values.Length; i++) values[i] /= norm;
        return MemoryMarshal.AsBytes(values.AsSpan()).ToArray();
    }

    public static float Score(byte[] left, byte[] right)
    {
        if (left.Length == 0 || left.Length != right.Length) return -1;
        var a = MemoryMarshal.Cast<byte, float>(left);
        var b = MemoryMarshal.Cast<byte, float>(right);
        var dot = 0f;
        for (var i = 0; i < a.Length; i++) dot += a[i] * b[i];
        return dot;
    }
}

public sealed class SpeakerProfiles(ISpeakerStore store, SpeakerTracking tracking)
{
    public async Task<SpeakerLabel[]> Labels(string sessionId, string ownerId, CancellationToken ct)
    {
        var speakers = await store.Speakers(sessionId, ct);
        if (speakers.Count == 0) return [];
        var groupId = await store.SessionGroup(sessionId, ct);
        var profiles = await store.Profiles(ownerId, groupId, ct);
        var scopeIds = profiles.Select(profile => profile.Id).ToHashSet();
        // A moved meeting can display a historical name without offering the old group's profile for matching.
        var historicalIds = speakers.Select(s => s.ProfileId).OfType<string>().Distinct().Where(id => !scopeIds.Contains(id)).ToArray();
        var historicalNames = await store.ProfileNames(ownerId, historicalIds, ct);
        return speakers.OrderBy(s => s.Number).Select(speaker =>
        {
            var profile = profiles.FirstOrDefault(p => p.Id == speaker.ProfileId);
            var candidates = profiles.Where(p => p.Model == speaker.Model && p.Samples.Count > 0 && speaker.Samples.Count > 0)
                .Select(p => new SpeakerCandidate(p.Id, p.Name, p.Samples.Max(sample => speaker.Samples.Max(v => SpeakerVectors.Score(v, sample.Vector)))))
                .Where(candidate => candidate.Score >= .4f).OrderByDescending(candidate => candidate.Score).Take(3).ToArray();
            var historicalName = speaker.ProfileId is { } id ? historicalNames.GetValueOrDefault(id) : null;
            return new SpeakerLabel(speaker.Id, speaker.Name ?? profile?.Name ?? historicalName ?? $"Speaker {speaker.Number}",
                profile?.Id, speaker.Samples.Count > 0, candidates);
        }).ToArray();
    }

    public async Task<GroupSpeaker[]> Group(string ownerId, string groupId, CancellationToken ct)
        => (await store.Profiles(ownerId, groupId, ct)).OrderBy(profile => profile.Name, StringComparer.OrdinalIgnoreCase)
            .Select(profile => new GroupSpeaker(profile.Id, profile.Name)).ToArray();

    public async Task<bool> RenameGroupSpeaker(string ownerId, string groupId, string id, string name, CancellationToken ct)
    {
        name = ValidateName(name);
        using var owner = await tracking.Lock(ownerId, profile: true, ct);
        return await store.RenameProfile(ownerId, groupId, id, name, ct);
    }

    public async Task<bool> Edit(string sessionId, string ownerId, string speakerId, string name, string? profileId,
        bool remember, CancellationToken ct)
    {
        name = ValidateName(name);
        // Serialize profile changes for one owner across meetings as well as speaker assignments for this session.
        using var owner = await tracking.Lock(ownerId, profile: true, ct);
        using var session = await tracking.Lock(sessionId, profile: false, ct);
        var speaker = (await store.Speakers(sessionId, ct)).FirstOrDefault(s => s.Id == speakerId);
        if (speaker is null) return false;
        var groupId = await store.SessionGroup(sessionId, ct);
        var profiles = await store.Profiles(ownerId, groupId, ct);
        var ownId = $"{sessionId}-{speaker.Id}-{groupId ?? "ungrouped"}";
        SpeakerProfile? Find(string? id) => id is null ? null : profiles.FirstOrDefault(p => p.Id == id);
        var profile = profileId is not null ? Find(profileId) : remember ? Find(speaker.ProfileId) : null;
        if (profileId is not null && profile is null) return false;
        // The meeting left this group and came back: the voice it remembered here is still the same profile.
        var returned = remember && profile is null ? Find(ownId) : null;
        profile ??= returned;
        if (remember || profile is not null)
        {
            if (speaker.Samples.Count == 0) throw new InvalidOperationException("More clear speech is needed to remember this speaker");
            profile ??= new SpeakerProfile { Id = ownId, OwnerId = ownerId,
                GroupId = groupId, Model = speaker.Model, Name = name };
            if (profile.Model != speaker.Model) throw new InvalidOperationException("This voice profile uses a different embedding model");
            foreach (var sample in speaker.Samples)
                if (profile.Samples.All(existing => SpeakerVectors.Score(existing.Vector, sample) < .98f))
                    profile.Samples.Add(new(sessionId, speaker.Id, sample));
            if (profile.Samples.Count > 5) profile.Samples = profile.Samples.TakeLast(5).ToList();
            await store.SaveProfile(profile, sessionId, ct);
            if (returned is not null && returned.Name != name && await store.RenameProfile(ownerId, groupId, returned.Id, name, ct))
                returned.Name = name;
        }
        // Only a name that differs from the linked profile is an alias, so an unchanged name keeps following the profile.
        var linkedId = profile?.Id ?? speaker.ProfileId;
        var linkedName = profile?.Name ?? (linkedId is null ? null : (await store.ProfileNames(ownerId, [linkedId], ct)).GetValueOrDefault(linkedId));
        await store.RenameSpeaker(sessionId, speakerId, linkedName == name ? null : name, linkedId, ct);
        return true;
    }

    static string ValidateName(string value)
    {
        var name = value.Trim();
        if (name.Length is < 1 or > 80) throw new InvalidOperationException("Speaker name must be 1–80 characters");
        return name;
    }
}

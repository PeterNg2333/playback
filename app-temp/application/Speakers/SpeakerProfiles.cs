using System.Runtime.InteropServices;
using Playback.Domain.Models;

namespace Playback.Application.Speakers;

public interface ISpeakerStore
{
    Task<IReadOnlyList<SessionSpeaker>> Speakers(string sessionId, CancellationToken ct);
    Task<string?> SessionGroup(string sessionId, CancellationToken ct);
    // The owner's voices suggested in the group (null: sessions without a group), and those named by ID.
    Task<IReadOnlyList<SpeakerProfile>> Profiles(string ownerId, string? groupId, IEnumerable<string> ids, CancellationToken ct);
    Task<IReadOnlyList<SpeakerProfile>> AllProfiles(string ownerId, CancellationToken ct);
    // Adds the speaker, or replaces the samples of a saved one.
    Task SaveSpeaker(SessionSpeaker speaker, CancellationToken ct);
    Task RenameSpeaker(string sessionId, string speakerId, string? name, string? profileId, CancellationToken ct);
    Task<bool> RenameProfile(string ownerId, string id, string name, CancellationToken ct);
    Task<bool> SetProfileGroups(string ownerId, string id, List<string> groupIds, CancellationToken ct);
    Task<bool> DeleteProfile(string ownerId, string id, CancellationToken ct);
    // Adds the profile, or replaces the samples and groups of a saved one; its saved name changes only through RenameProfile.
    Task SaveProfile(SpeakerProfile profile, string sessionId, CancellationToken ct);
    Task<SpeakerWindow?> Window(string id, CancellationToken ct);
    Task SaveWindow(SpeakerWindow window, CancellationToken ct);
    Task<IReadOnlyList<SpeakerWindow>> Windows(string sessionId, CancellationToken ct);
}

public sealed record SpeakerCandidate(string Id, string Name, float Score);
public sealed record SpeakerLabel(string Id, string Name, string? ProfileId, bool CanRemember, SpeakerCandidate[] Candidates, bool SuggestedHere);
public sealed record GroupSpeaker(string Id, string Name);
public sealed record Voice(string Id, string Name, IReadOnlyList<string> GroupIds, bool CanMatch);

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
        var profiles = await store.Profiles(ownerId, groupId, speakers.Select(s => s.ProfileId).OfType<string>(), ct);
        var suggested = profiles.Where(p => p.SuggestedIn(groupId)).ToArray();
        return speakers.OrderBy(s => s.Number).Select(speaker =>
        {
            var profile = profiles.FirstOrDefault(p => p.Id == speaker.ProfileId);
            var candidates = suggested.Where(p => p.Model == speaker.Model && p.Samples.Count > 0 && speaker.Samples.Count > 0)
                .Select(p => new SpeakerCandidate(p.Id, p.Name, p.Samples.Max(sample => speaker.Samples.Max(v => SpeakerVectors.Score(v, sample.Vector)))))
                .Where(candidate => candidate.Score >= .4f).OrderByDescending(candidate => candidate.Score).Take(3).ToArray();
            return new SpeakerLabel(speaker.Id, speaker.Name ?? profile?.Name ?? $"Speaker {speaker.Number}",
                profile?.Id, speaker.Samples.Count > 0, candidates, profile?.SuggestedIn(groupId) ?? false);
        }).ToArray();
    }

    public async Task<Voice[]> Voices(string ownerId, CancellationToken ct)
        => (await store.AllProfiles(ownerId, ct)).OrderBy(profile => profile.Name, StringComparer.OrdinalIgnoreCase).ThenBy(profile => profile.Id, StringComparer.Ordinal)
            .Select(profile => new Voice(profile.Id, profile.Name, profile.Places(), profile.Samples.Count > 0)).ToArray();

    // Null keeps the name or the groups. The caller checks that the groups are the owner's.
    public async Task<bool> EditVoice(string ownerId, string id, string? name, IEnumerable<string>? groupIds, CancellationToken ct)
    {
        if (name is not null) name = ValidateName(name);
        using var owner = await tracking.Lock(ownerId, profile: true, ct);
        return (name is null || await store.RenameProfile(ownerId, id, name, ct)) &&
            (groupIds is null || await store.SetProfileGroups(ownerId, id, groupIds.Distinct().ToList(), ct));
    }

    // Meetings keep the name they show.
    public async Task<bool> DeleteVoice(string ownerId, string id, CancellationToken ct)
    {
        using var owner = await tracking.Lock(ownerId, profile: true, ct);
        return await store.DeleteProfile(ownerId, id, ct);
    }

    public async Task<GroupSpeaker[]> Group(string ownerId, string groupId, CancellationToken ct)
        => (await store.Profiles(ownerId, groupId, [], ct)).OrderBy(profile => profile.Name, StringComparer.OrdinalIgnoreCase)
            .Select(profile => new GroupSpeaker(profile.Id, profile.Name)).ToArray();

    public async Task<bool> RenameGroupSpeaker(string ownerId, string groupId, string id, string name, CancellationToken ct)
        => (await store.Profiles(ownerId, groupId, [], ct)).Any(profile => profile.Id == id) && await EditVoice(ownerId, id, name, null, ct);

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
        var ownId = $"{sessionId}-{speaker.Id}";
        var profiles = await store.Profiles(ownerId, groupId, new[] { speaker.ProfileId, ownId }.OfType<string>(), ct);
        var linked = profiles.FirstOrDefault(p => p.Id == speaker.ProfileId);
        var profile = profileId is not null ? profiles.FirstOrDefault(p => p.Id == profileId) : remember ? linked ?? profiles.FirstOrDefault(p => p.Id == ownId) : null;
        if (profileId is not null && profile is null) return false;
        if (remember || profile is not null)
        {
            if (speaker.Samples.Count == 0) throw new InvalidOperationException("More clear speech is needed to remember this speaker");
            profile ??= new SpeakerProfile { Id = ownId, OwnerId = ownerId, Model = speaker.Model, Name = name, GroupIds = [] };
            if (profile.Model != speaker.Model) throw new InvalidOperationException("This voice profile uses a different embedding model");
            foreach (var sample in speaker.Samples)
                if (profile.Samples.All(existing => SpeakerVectors.Score(existing.Vector, sample) < .98f))
                    profile.Samples.Add(new(sessionId, speaker.Id, sample));
            if (profile.Samples.Count > 5) profile.Samples = profile.Samples.TakeLast(5).ToList();
            profile.GroupIds = (remember ? profile.Places().Append(groupId ?? SpeakerProfile.Ungrouped) : profile.Places()).Distinct().ToList();
            await store.SaveProfile(profile, sessionId, ct);
        }
        // Only a name that differs from the linked profile is an alias, so an unchanged name keeps following the profile.
        var current = profile ?? linked;
        await store.RenameSpeaker(sessionId, speakerId, current?.Name == name ? null : name, current?.Id, ct);
        return true;
    }

    static string ValidateName(string value)
    {
        var name = value.Trim();
        if (name.Length is < 1 or > 80) throw new InvalidOperationException("Speaker name must be 1–80 characters");
        return name;
    }
}

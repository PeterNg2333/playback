using NAudio.Wave;
using Playback.Application.Speakers;
using Playback.Domain.Models;
using Playback.Infrastructure.Audio.Diarization;

static class SpeakerTrackingChecks
{
    public static async Task Run()
    {
        var store = new SpeakerMemory();
        var tracker = new SpeakerTracking(store, new FixtureModel());
        var profiles = new SpeakerProfiles(store, tracker);
        var source = tracker.Open("meeting-a", "microphone", "capture-a");
        var first = await source.Feed(0, new byte[] { 1, 0 }.Repeat(8000), default);
        var second = await source.Feed(8000, new byte[] { 2, 0 }.Repeat(8000), default);
        var firstId = first.Turns.Single().SpeakerId!;
        Require(firstId != second.Turns.Single().SpeakerId, "Different voices must be assigned different IDs");

        var afterPause = tracker.Open("meeting-a", "microphone", "capture-a");
        var pauseAt = 15 * 60 * 16000;
        var returned = await afterPause.Feed(pauseAt, new byte[] { 1, 0 }.Repeat(8000), default);
        Require(returned.Turns.Single().SpeakerId == firstId, "A speaker keeps their ID after reconnect and silence");
        var replay = await tracker.Open("meeting-a", "microphone", "capture-a").Feed(pauseAt, new byte[] { 1, 0 }.Repeat(8000), default);
        Require(replay.Id == returned.Id && store.AllWindows.Count == 3, "Retry must reuse the saved turn");

        Require(await profiles.Edit("meeting-a", "owner-a", firstId, "Alice", null, true, default), "Rename and remember failed");
        var labels = await profiles.Labels("meeting-a", "owner-a", default);
        Require(labels.Single(s => s.Id == firstId).Name == "Alice", "Stable ID must resolve to the new name");
        var another = await tracker.Open("meeting-b", "microphone", "capture-b").Feed(0, new byte[] { 1, 0 }.Repeat(8000), default);
        var newId = another.Turns.Single().SpeakerId!;
        var candidates = (await profiles.Labels("meeting-b", "owner-a", default)).Single().Candidates;
        Require(newId != firstId && candidates.Single().Name == "Alice", "The next meeting suggests the saved identity");
        Require((await profiles.Labels("meeting-b", "owner-b", default)).Single().Candidates.Length == 0,
            "Voice candidates must be scoped to the owner");
        Require(await profiles.Edit("meeting-b", "owner-a", newId, "Alice", candidates[0].Id, false, default),
            "Confirming an existing profile failed");
        Require((await profiles.Labels("meeting-b", "owner-a", default)).Single().ProfileId == candidates[0].Id,
            "Confirmation must survive a fresh read");

        store.Groups["meeting-a"] = "group-a";
        Require(await profiles.Edit("meeting-a", "owner-a", firstId, "Team Alice", null, true, default), "Remember in a new group failed");
        var groupSpeaker = (await profiles.Group("owner-a", "group-a", default)).Single();
        Require((await profiles.Group("owner-a", "group-b", default)).Length == 0, "Groups must list their own voices");
        Require(!await profiles.RenameGroupSpeaker("owner-a", "group-b", groupSpeaker.Id, "Wrong group", default), "Wrong group must not rename a voice");
        Require(!await profiles.RenameGroupSpeaker("owner-b", "group-a", groupSpeaker.Id, "Wrong owner", default), "Wrong owner must not rename a voice");
        Require(await profiles.RenameGroupSpeaker("owner-a", "group-a", groupSpeaker.Id, "Alice Chen", default), "Group speaker rename failed");
        Require((await profiles.Labels("meeting-a", "owner-a", default)).Single(s => s.Id == firstId).Name == "Alice Chen",
            "A linked session must show the new group name");
        Require(await profiles.Edit("meeting-a", "owner-a", firstId, "Chair", null, false, default), "Session alias failed");
        Require((await profiles.Labels("meeting-a", "owner-a", default)).Single(s => s.Id == firstId).Name == "Chair" &&
            (await profiles.Group("owner-a", "group-a", default)).Single().Name == "Alice Chen", "An alias only renames the speaker in this session");

        store.Groups["meeting-b"] = "group-b";
        var moved = (await profiles.Labels("meeting-b", "owner-a", default)).Single();
        Require(moved.Name == "Alice" && moved.ProfileId is null && moved.Candidates.Length == 0,
            "Moving a session keeps its historical name and switches the matching scope");
        Require(!await profiles.Edit("meeting-b", "owner-a", newId, "Alice Chen", groupSpeaker.Id, false, default),
            "A session must refuse to link a voice from a different group");
        store.Groups["meeting-b"] = "group-a";
        Require((await profiles.Labels("meeting-b", "owner-a", default)).Single().Candidates.Single().Id == groupSpeaker.Id,
            "Meetings in the same group must see the group's voice");
        Console.WriteLine("Speaker checks passed: reconnect, rename, matching, group and owner isolation, and historical names after moving");
    }

    public static async Task Replay(string path)
    {
        var store = new SpeakerMemory();
        using var model = new DiarizationWorkerClient();
        var tracker = new SpeakerTracking(store, model);
        var stream = tracker.Open("replay", "microphone", "fixture");
        using var wav = new WaveFileReader(path);
        Require(wav.WaveFormat.SampleRate == 16000 && wav.WaveFormat.BitsPerSample == 16 && wav.WaveFormat.Channels == 1,
            "Expected 16 kHz mono PCM16 WAV");
        var block = new byte[SpeakerTracking.HopSamples * 2];
        var intervals = new List<SpeakerTurn>();
        long position = 0;
        int count;
        while ((count = wav.Read(block, 0, block.Length)) > 0)
        {
            var window = await stream.Feed(position, block.AsMemory(0, count), default);
            intervals.AddRange(window.Turns);
            position += count / 2;
        }
        var names = store.AllSpeakers.ToDictionary(s => s.Id, s => s.Number);
        var merged = intervals.GroupBy(t => t.SpeakerId ?? "").SelectMany(group =>
        {
            var spans = new List<SpeakerTurn>();
            foreach (var turn in group.OrderBy(t => t.StartMs))
            {
                if (spans.Count > 0 && turn.StartMs - spans[^1].EndMs <= 100)
                    spans[^1] = spans[^1] with { EndMs = Math.Max(turn.EndMs, spans[^1].EndMs) };
                else spans.Add(turn);
            }
            return spans;
        });
        foreach (var turn in merged.OrderBy(t => t.StartMs))
        {
            var label = turn.SpeakerId is { } id ? $"Speaker {names[id]}" : "Unconfirmed";
            Console.WriteLine($"{turn.StartMs / 1000d:F2}–{turn.EndMs / 1000d:F2}s {label}");
        }
        Require(names.Count > 1, "Expected multiple speakers from the reference recording");
        Console.WriteLine($"Real ONNX replay: {names.Count} speaker IDs across {position / 16000d:F1}s");
    }

    static byte[] Repeat(this byte[] sample, int count) => Enumerable.Range(0, count).SelectMany(_ => sample).ToArray();

    static void Require(bool condition, string message)
    {
        if (!condition) throw new Exception(message);
    }

    sealed class FixtureModel : IDiarizationModel
    {
        public bool Enabled => true;
        public Task<DiarizationResult> Predict(byte[] pcm, CancellationToken ct)
        {
            var vector = new float[512];
            vector[pcm[^2]] = 1;
            return Task.FromResult(new DiarizationResult("fixture", [new(0, [[-8000, 0]], vector)]));
        }
    }

    sealed class SpeakerMemory : ISpeakerStore
    {
        public List<SessionSpeaker> AllSpeakers { get; } = [];
        public Dictionary<string, SpeakerWindow> AllWindows { get; } = [];
        readonly Dictionary<string, SpeakerProfile> profiles = [];
        public Dictionary<string, string> Groups { get; } = [];
        public Task<IReadOnlyList<SessionSpeaker>> Speakers(string id, CancellationToken ct)
            => Task.FromResult<IReadOnlyList<SessionSpeaker>>(AllSpeakers.Where(s => s.SessionId == id).ToList());
        public Task<string?> SessionGroup(string sessionId, CancellationToken ct) => Task.FromResult<string?>(Groups.GetValueOrDefault(sessionId));
        public Task<IReadOnlyList<SpeakerProfile>> Profiles(string owner, string? groupId, CancellationToken ct)
            => Task.FromResult<IReadOnlyList<SpeakerProfile>>(profiles.Values.Where(p => p.OwnerId == owner && p.GroupId == groupId).ToList());
        public Task<IReadOnlyDictionary<string, string>> ProfileNames(string owner, string[] ids, CancellationToken ct)
            => Task.FromResult<IReadOnlyDictionary<string, string>>(profiles.Values.Where(p => p.OwnerId == owner && ids.Contains(p.Id)).ToDictionary(p => p.Id, p => p.Name));
        public Task SaveSpeaker(SessionSpeaker speaker, CancellationToken ct)
        {
            if (AllSpeakers.All(s => s.Id != speaker.Id)) AllSpeakers.Add(speaker);
            return Task.CompletedTask;
        }
        public Task RenameSpeaker(string sessionId, string speakerId, string? name, string? profileId, CancellationToken ct)
        {
            var speaker = AllSpeakers.Single(s => s.SessionId == sessionId && s.Id == speakerId);
            speaker.Name = name;
            speaker.ProfileId = profileId;
            return Task.CompletedTask;
        }
        public Task SaveProfile(SpeakerProfile profile, CancellationToken ct)
        {
            profiles[profile.Id] = profile;
            return Task.CompletedTask;
        }
        public Task<bool> RenameProfile(string owner, string groupId, string id, string name, CancellationToken ct)
        {
            if (!profiles.TryGetValue(id, out var profile) || profile.OwnerId != owner || profile.GroupId != groupId)
                return Task.FromResult(false);
            profile.Name = name;
            return Task.FromResult(true);
        }
        public Task<SpeakerWindow?> Window(string id, CancellationToken ct) => Task.FromResult(AllWindows.GetValueOrDefault(id));
        public Task SaveWindow(SpeakerWindow window, CancellationToken ct)
        {
            AllWindows[window.Id] = window;
            return Task.CompletedTask;
        }
        public Task<IReadOnlyList<SpeakerWindow>> Windows(string id, CancellationToken ct)
            => Task.FromResult<IReadOnlyList<SpeakerWindow>>(AllWindows.Values.Where(w => w.SessionId == id).ToList());
    }
}

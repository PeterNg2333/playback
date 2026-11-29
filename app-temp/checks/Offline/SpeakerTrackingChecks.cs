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

        Require(await profiles.Edit("meeting-a", "owner-a", firstId, "Alice Chen", null, false, default) &&
            await profiles.RenameGroupSpeaker("owner-a", "group-a", groupSpeaker.Id, "Alice C.", default), "Returning to the group name failed");
        Require((await profiles.Labels("meeting-a", "owner-a", default)).Single(s => s.Id == firstId).Name == "Alice C.",
            "Saving the group's own name must not stop later group renames");

        Require(await profiles.Edit("meeting-b", "owner-a", newId, "Alice C.", groupSpeaker.Id, false, default), "Linking in the group failed");
        store.AllSpeakers.Single(s => s.Id == newId).Samples.Add(Axis(9));
        Require(await profiles.Edit("meeting-b", "owner-a", newId, "Alice C.", groupSpeaker.Id, false, default), "Adding a sample failed");
        store.Groups["meeting-a"] = "group-b";
        Require(await profiles.Edit("meeting-a", "owner-a", firstId, "Alice in B", null, true, default), "Remember in group B failed");
        store.Groups["meeting-a"] = "group-a";
        Require(await profiles.Edit("meeting-a", "owner-a", firstId, "Robert", null, true, default), "Remember after returning failed");
        Require((await profiles.Labels("meeting-a", "owner-a", default)).Single(s => s.Id == firstId).Name == "Robert" &&
            (await profiles.Group("owner-a", "group-a", default)).Single().Name == "Robert", "Remembering after a return must keep the typed name");
        Require((await store.Profiles("owner-a", "group-a", default)).Single().Samples.Any(s => s.SessionId == "meeting-b"),
            "Remembering after a return must keep other meetings' samples");
        Require((await profiles.Group("owner-a", "group-b", default)).Single().Name == "Alice in B", "The other group's voice must not change");
        await CaptureGap();
        await CaptureClose();
        Console.WriteLine("Speaker checks passed: reconnect, rename, matching, group and owner isolation, historical names after moving, unchanged names, remembering after a return, silent gaps in system audio, and closing beside a failing or stuck worker");
    }

    // System audio on Windows: no packets while nothing plays, some without a timestamp, and timestamps that jitter.
    static async Task CaptureGap()
    {
        var store = new SpeakerMemory();
        var capture = new LiveSpeakerCapture(new SpeakerTracking(store, new FixtureModel()).Open("meeting", "system", "capture"), 1_000);
        void Second(long fromMs, int jitterMs)
        {
            for (var ms = 0; ms < 1_000; ms += 10)
                capture.Feed(Enumerable.Repeat(.1f, 480).ToArray(), 48_000, ms % 50 == 10 ? null : fromMs + ms + (ms % 20 == 0 ? jitterMs : -jitterMs));
        }
        Second(3_000, 5);
        Second(60_000, 40);
        await capture.DisposeAsync();
        var ends = store.AllWindows.Values.Select(w => w.EndSample * 1000 / 16_000).Order().ToArray();
        Require(ends.Length is 4 or 5 && Math.Abs(ends[1] - 4_000) <= 50 && Math.Abs(ends[^1] - 61_000) <= 100 && ends.All(end => end is < 4_100 or > 60_000),
            $"Silence must move later speech, not close the gap: {string.Join(", ", ends)}");
    }

    // Stop and Pause wait for these, so a worker that fails must not hold them and no failure may reach them.
    static async Task CaptureClose()
    {
        async Task<(TimeSpan Took, string? Error)> Close(Func<CancellationToken, Task> worker)
        {
            var capture = new LiveSpeakerCapture(new SpeakerTracking(new SpeakerMemory(), new FailingModel(worker)).Open("meeting", "microphone", "capture"), 0);
            for (var i = 0; i < 12; i++) capture.Feed(Enumerable.Repeat(.1f, 8000).ToArray(), 16000);
            await Task.Delay(200);
            var watch = System.Diagnostics.Stopwatch.StartNew();
            await capture.DisposeAsync();
            await capture.DisposeAsync();
            return (watch.Elapsed, capture.Error);
        }
        var calls = 0;
        // As a closed port on Windows: every attempt takes about two seconds.
        var failing = await Close(async ct => { await Task.Delay(calls++ == 0 ? 50 : 2000, ct); throw new HttpRequestException("refused"); });
        Require(failing.Error is not null && failing.Took < TimeSpan.FromSeconds(1), $"A failing worker held Stop for {failing.Took}");
        var firstFailure = await Close(async ct => { await Task.Delay(1000, ct); throw new HttpRequestException("refused"); });
        Require(firstFailure.Took < TimeSpan.FromSeconds(2), $"The first failure during Stop did not end it: {firstFailure.Took}");
        var stuck = await Close(ct => Task.Delay(Timeout.Infinite, ct));
        Require(stuck.Took < TimeSpan.FromSeconds(4), $"A stuck worker held Stop for {stuck.Took}");
        // Ends with a failure that is not a cancellation, after the capture gave up waiting.
        await Close(async _ => { await Task.Delay(3500, CancellationToken.None); throw new HttpRequestException("reset"); });
    }

    static byte[] Axis(int index)
    {
        var vector = new float[512];
        vector[index] = 1;
        return SpeakerVectors.Encode(vector);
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

    sealed class FailingModel(Func<CancellationToken, Task> run) : IDiarizationModel
    {
        public bool Enabled => true;
        public async Task<DiarizationResult> Predict(byte[] pcm, CancellationToken ct)
        {
            await run(ct);
            return new("fixture", []);
        }
    }

    // Reads return copies and SaveProfile keeps a saved name, as MongoDB does.
    sealed class SpeakerMemory : ISpeakerStore
    {
        static SpeakerProfile Copy(SpeakerProfile p) => new() { Id = p.Id, OwnerId = p.OwnerId, GroupId = p.GroupId, Name = p.Name, Model = p.Model, Samples = [.. p.Samples] };
        public List<SessionSpeaker> AllSpeakers { get; } = [];
        public Dictionary<string, SpeakerWindow> AllWindows { get; } = [];
        readonly Dictionary<string, SpeakerProfile> profiles = [];
        public Dictionary<string, string> Groups { get; } = [];
        public Task<IReadOnlyList<SessionSpeaker>> Speakers(string id, CancellationToken ct)
            => Task.FromResult<IReadOnlyList<SessionSpeaker>>(AllSpeakers.Where(s => s.SessionId == id).ToList());
        public Task<string?> SessionGroup(string sessionId, CancellationToken ct) => Task.FromResult<string?>(Groups.GetValueOrDefault(sessionId));
        public Task<IReadOnlyList<SpeakerProfile>> Profiles(string owner, string? groupId, CancellationToken ct)
            => Task.FromResult<IReadOnlyList<SpeakerProfile>>(profiles.Values.Where(p => p.OwnerId == owner && p.GroupId == groupId).Select(Copy).ToList());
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
        public Task SaveProfile(SpeakerProfile profile, string sessionId, CancellationToken ct)
        {
            if (profiles.TryGetValue(profile.Id, out var saved)) saved.Samples = [.. profile.Samples];
            else profiles[profile.Id] = Copy(profile);
            return Task.CompletedTask;
        }
        public Task<bool> RenameProfile(string owner, string? groupId, string id, string name, CancellationToken ct)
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

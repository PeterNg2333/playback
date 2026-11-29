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

        // One voice for the account; its groups only decide which meetings suggest it.
        var voice = (await profiles.Voices("owner-a", default)).Single();
        Require(voice.GroupIds.SequenceEqual([SpeakerProfile.Ungrouped]) && voice.CanMatch, "A voice starts where it was remembered");
        async Task<SpeakerLabel> Label(string meeting, string id) => (await profiles.Labels(meeting, "owner-a", default)).Single(s => s.Id == id);
        store.Groups["meeting-a"] = "group-a";
        var movedLabel = await Label("meeting-a", firstId);
        Require(movedLabel is { Name: "Alice", SuggestedHere: false } && movedLabel.ProfileId == voice.Id && movedLabel.Candidates.Length == 0,
            "Moving a meeting keeps its link and does not suggest the voice in the new group");
        Require((await profiles.Group("owner-a", "group-a", default)).Length == 0, "A group must list only its own voices");
        Require(await profiles.Edit("meeting-a", "owner-a", firstId, "Alice", null, true, default), "Remember in a new group failed");
        Require((await profiles.Voices("owner-a", default)).Single().GroupIds.SequenceEqual([SpeakerProfile.Ungrouped, "group-a"]) &&
            (await Label("meeting-a", firstId)).SuggestedHere, "Remembering in another group must add the group, not a second voice");

        Require(!await profiles.RenameGroupSpeaker("owner-a", "group-b", voice.Id, "Wrong group", default), "Wrong group must not rename a voice");
        Require(!await profiles.RenameGroupSpeaker("owner-b", "group-a", voice.Id, "Wrong owner", default), "Wrong owner must not rename a voice");
        Require(!await profiles.EditVoice("owner-b", voice.Id, "Wrong owner", ["group-b"], default) && !await profiles.DeleteVoice("owner-b", voice.Id, default) &&
            (await profiles.Voices("owner-b", default)).Length == 0, "Voices must be scoped to the owner");
        Require(await profiles.RenameGroupSpeaker("owner-a", "group-a", voice.Id, "Alice Chen", default), "Group speaker rename failed");
        Require((await Label("meeting-a", firstId)).Name == "Alice Chen" && (await Label("meeting-b", newId)).Name == "Alice Chen",
            "A rename must reach every linked meeting, whatever its group");
        Require(await profiles.Edit("meeting-a", "owner-a", firstId, "Chair", null, false, default), "Session alias failed");
        Require((await Label("meeting-a", firstId)).Name == "Chair" && (await profiles.Voices("owner-a", default)).Single().Name == "Alice Chen",
            "An alias only renames the speaker in this session");
        Require(await profiles.Edit("meeting-a", "owner-a", firstId, "Alice Chen", null, false, default) &&
            await profiles.EditVoice("owner-a", voice.Id, "Alice C.", null, default), "Returning to the voice's name failed");
        Require((await Label("meeting-a", firstId)).Name == "Alice C.", "Saving the voice's own name must not stop later renames");

        var third = await tracker.Open("meeting-c", "microphone", "capture-c").Feed(0, new byte[] { 1, 0 }.Repeat(8000), default);
        var thirdId = third.Turns.Single().SpeakerId!;
        store.Groups["meeting-c"] = "group-b";
        Require((await Label("meeting-c", thirdId)).Candidates.Length == 0, "A group must not be offered a voice it was not given");
        Require(!await profiles.Edit("meeting-c", "owner-a", thirdId, "Alice", voice.Id, false, default), "A meeting must refuse a voice its group was not given");
        Require(await profiles.EditVoice("owner-a", voice.Id, null, ["group-b"], default), "Choosing groups failed");
        Require((await Label("meeting-c", thirdId)).Candidates.Single().Id == voice.Id && (await Label("meeting-a", firstId)) is { Name: "Alice C.", SuggestedHere: false },
            "Choosing groups decides where a voice is suggested and keeps every link");
        Require(await profiles.Edit("meeting-c", "owner-a", thirdId, "Alice C.", voice.Id, false, default), "Linking a suggested voice failed");

        Require(await profiles.DeleteVoice("owner-a", voice.Id, default) && (await profiles.Voices("owner-a", default)).Length == 0, "Deleting a voice failed");
        var kept = await Label("meeting-a", firstId);
        Require(kept is { Name: "Alice C.", ProfileId: null, CanRemember: true } && (await Label("meeting-c", thirdId)).Name == "Alice C.",
            "Deleting a voice must keep the names meetings show");
        Require(await profiles.Edit("meeting-a", "owner-a", firstId, "Alice again", null, true, default) &&
            (await Label("meeting-a", firstId)) is { Name: "Alice again", ProfileId: not null } && (await Label("meeting-c", thirdId)) is { Name: "Alice C.", ProfileId: null },
            "A deleted voice can be remembered again without the old links");

        // A voice saved while each one belonged to a single group.
        store.AddLegacy(new() { Id = "old-x-group-a", OwnerId = "owner-a", GroupId = "group-a", Name = "Legacy", Model = "fixture", Samples = [new("old", "x", Axis(2))] });
        store.AddLegacy(new() { Id = "old-y-ungrouped", OwnerId = "owner-a", Name = "Loose", Model = "fixture", Samples = [new("old", "y", Axis(3))] });
        var legacy = (await profiles.Voices("owner-a", default)).ToDictionary(v => v.Name);
        Require(legacy["Legacy"].GroupIds.SequenceEqual(["group-a"]) && legacy["Loose"].GroupIds.SequenceEqual([SpeakerProfile.Ungrouped]) &&
            (await profiles.Group("owner-a", "group-a", default)).Any(v => v.Name == "Legacy"), "Voices saved per group must stay where they were");
        await CaptureGap();
        await CaptureClose();
        Console.WriteLine("Speaker checks passed: reconnect, rename, matching, group and owner isolation, one voice per account suggested in chosen groups, links kept after moving, unchanged names, deleted and older voices, silent gaps in system audio, and closing beside a failing or stuck worker");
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
        static SpeakerProfile Copy(SpeakerProfile p) => new() { Id = p.Id, OwnerId = p.OwnerId, GroupIds = p.GroupIds?.ToList(), GroupId = p.GroupId, Name = p.Name, Model = p.Model, Samples = [.. p.Samples] };
        public List<SessionSpeaker> AllSpeakers { get; } = [];
        public Dictionary<string, SpeakerWindow> AllWindows { get; } = [];
        readonly Dictionary<string, SpeakerProfile> profiles = [];
        public Dictionary<string, string> Groups { get; } = [];
        public Task<IReadOnlyList<SessionSpeaker>> Speakers(string id, CancellationToken ct)
            => Task.FromResult<IReadOnlyList<SessionSpeaker>>(AllSpeakers.Where(s => s.SessionId == id).ToList());
        public Task<string?> SessionGroup(string sessionId, CancellationToken ct) => Task.FromResult<string?>(Groups.GetValueOrDefault(sessionId));
        public void AddLegacy(SpeakerProfile profile) => profiles[profile.Id] = profile;
        public Task<IReadOnlyList<SpeakerProfile>> Profiles(string owner, string? groupId, IEnumerable<string> ids, CancellationToken ct)
            => Task.FromResult<IReadOnlyList<SpeakerProfile>>(profiles.Values.Where(p => p.OwnerId == owner && (p.SuggestedIn(groupId) || ids.Contains(p.Id))).Select(Copy).ToList());
        public Task<IReadOnlyList<SpeakerProfile>> AllProfiles(string owner, CancellationToken ct)
            => Task.FromResult<IReadOnlyList<SpeakerProfile>>(profiles.Values.Where(p => p.OwnerId == owner).Select(Copy).ToList());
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
            if (profiles.TryGetValue(profile.Id, out var saved)) (saved.Samples, saved.GroupIds) = ([.. profile.Samples], profile.GroupIds?.ToList());
            else profiles[profile.Id] = Copy(profile);
            return Task.CompletedTask;
        }
        Task<bool> Change(string owner, string id, Action<SpeakerProfile> change)
        {
            if (!profiles.TryGetValue(id, out var profile) || profile.OwnerId != owner) return Task.FromResult(false);
            change(profile);
            return Task.FromResult(true);
        }
        public Task<bool> RenameProfile(string owner, string id, string name, CancellationToken ct) => Change(owner, id, p => p.Name = name);
        public Task<bool> SetProfileGroups(string owner, string id, List<string> groupIds, CancellationToken ct) => Change(owner, id, p => p.GroupIds = groupIds);
        public Task<bool> DeleteProfile(string owner, string id, CancellationToken ct) => Change(owner, id, p =>
        {
            foreach (var speaker in AllSpeakers.Where(s => s.ProfileId == id)) (speaker.Name, speaker.ProfileId) = (speaker.Name ?? p.Name, null);
            profiles.Remove(id);
        });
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

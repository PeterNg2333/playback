using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Playback.Application.Audio;
using Playback.Infrastructure.Audio;

static class AudioProjectionChecks
{
    public static async Task Run()
    {
        var folder = Path.Combine("output", "audio-check-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var session = new string('a', 32);
        var paths = new Dictionary<string, string>();
        var parts = new List<AudioPart>();
        var payloads = new List<byte[]>();
        for (var i = 0; i < 3; i++)
        {
            var payload = Enumerable.Range(0, 32000).Select(x => (byte)(x + i)).ToArray(); payloads.Add(payload);
            var path = Path.Combine(folder, $"original-{i}.wav"); paths.Add($"child-{i}", path);
            using (var stream = File.Create(path)) using (var writer = new BinaryWriter(stream))
            {
                writer.Write("RIFF"u8); writer.Write(36 + payload.Length); writer.Write("WAVEfmt "u8); writer.Write(16);
                writer.Write((short)1); writer.Write((short)1); writer.Write(16000); writer.Write(32000); writer.Write((short)2); writer.Write((short)16);
                writer.Write("data"u8); writer.Write(payload.Length); writer.Write(payload);
            }
            var hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();
            parts.Add(new($"child-{i}", session, "microphone", "stream", i, hash, i * 1000, (i + 1) * 1000, "vad-silence", null, true));
        }
        var files = new WavCombinedAudioFiles(folder, id => Task.FromResult(paths.GetValueOrDefault(id)));
        var repo = new Repository { Items = parts };
        var workflow = new CombinedAudioWorkflow(repo, files);
        await workflow.Run(session, true, 60, "policy", default);
        var published = repo.Segments.Values.Single();
        Expect.That(published.State == "published" && published.Children.Select(x => x.FrameOffset).SequenceEqual(new long[] { 0, 16000, 32000 }), "Child sample offsets missing");
        var combined = File.ReadAllBytes(files.PathFor(session, published.Id));
        Expect.That(combined.AsSpan(44).SequenceEqual(payloads.SelectMany(x => x).ToArray()) && BitConverter.ToInt32(combined, 4) == combined.Length - 8, "Combined WAV lost samples or has invalid header");
        var writes = repo.Writes; await workflow.Run(session, true, 60, "policy", default);
        Expect.That(repo.Writes == writes, "Idempotent retry republished an intact segment");
        File.WriteAllBytes(files.PathFor(session, published.Id), [1, 2]);
        await workflow.Run(session, true, 60, "policy", default);
        Expect.That(await files.Valid(repo.Segments.Values.Single(), default), "Corrupt derived file did not recover");
        repo.Segments.Clear(); repo.FailPublicationOnce = true;
        try { await workflow.Run(session, true, 60, "policy", default); throw new CheckFailed("Crash fixture did not fail"); }
        catch (IOException) { }
        Expect.That(repo.Segments.Values.Single().State != "published", "Failed publication exposed a completed manifest");
        await workflow.Run(session, true, 60, "policy", default);
        Expect.That(repo.Segments.Count == 1 && await files.Valid(repo.Segments.Values.Single(), default), "Recovery duplicated or lost segment");
        foreach (var part in parts) Expect.That(Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(paths[part.Id]))).ToLowerInvariant() == part.OriginalHash, "An original WAV was modified");
        var inspected = await files.Inspect(parts[0].Id, default);
        var ready = parts.Select(x => x with { Format = inspected.Format, Frames = inspected.Frames }).ToList();
        Expect.That(QuietAudio.Plan(ready.Select(x => x with { StreamClosed = false }), 60, "r").Count == 0, "Growing quiet tail was published");
        foreach (var changed in new[] { ready[1] with { Status = "asr-empty" }, ready[1] with { StreamId = "resume" }, ready[1] with { StartMs = 1001 }, ready[1] with { SourceId = "system" }, ready[1] with { Format = inspected.Format with { Channels = 2 } } })
        {
            var plan = QuietAudio.Plan([ready[0], changed, ready[2]], 60, "r");
            Expect.That(plan.All(x => x.Children.Count < 3), "Speech, pause, gap, source or format boundary was crossed");
        }
        var longQuiet = Enumerable.Range(0, 20).Select(i => ready[0] with { Id = "q" + i, Sequence = i, StartMs = i * 1000, EndMs = (i + 1) * 1000 });
        Expect.That(QuietAudio.Plan(longQuiet, 10, "r").Select(x => x.Children.Count).SequenceEqual(new[] { 10, 10 }), "Maximum combined duration not enforced");
        Expect.That(!SpeechBoundaryPolicy.Ready([new("mic", 0, 2000), new("system", 1000, 2000)], 2000, 2, -1), "Dual-source speech ended too early");
        Expect.That(SpeechBoundaryPolicy.Ready([new("mic", 0, 3000), new("system", 1000, 3000)], 3000, 2, -1), "Dual-source quiet boundary missing");
        Expect.That(!SpeechBoundaryPolicy.Ready([new("mic", 0, 1000)], 3000, 2, -1), "Stale capture established silence");
        await RepeatedRebuildsReadOnlyNewFiles(folder);
        RebuildsAreThrottled();
        Console.WriteLine("Audio projection checks passed: valid streamed WAV/sample offsets, immutable originals, duration/source/format/pause/gap splitting, idempotent crash/corruption recovery, dual-source boundary, " +
            "a finished session's repeated rebuild reads no audio file, a new quiet chunk inspects only itself and republishes only its segment, deleted sessions are forgotten, at most one rebuild per session per minute while recording");
    }
    static void WriteWav(string path, byte[] payload)
    {
        using var stream = File.Create(path); using var writer = new BinaryWriter(stream);
        writer.Write("RIFF"u8); writer.Write(36 + payload.Length); writer.Write("WAVEfmt "u8); writer.Write(16);
        writer.Write((short)1); writer.Write((short)1); writer.Write(16000); writer.Write(32000); writer.Write((short)2); writer.Write((short)16);
        writer.Write("data"u8); writer.Write(payload.Length); writer.Write(payload);
    }
    // Each rebuild creates a new file adapter, as PlaybackStore.RebuildCombinedAudio does; only the cache is shared.
    // CountingFiles sees every call that would reach the real files (on Cloud Run: the bucket mount).
    static async Task RepeatedRebuildsReadOnlyNewFiles(string folder)
    {
        var session = new string('b', 32);
        var other = new string('c', 32);
        var paths = new Dictionary<string, string>();
        var parts = new List<AudioPart>();
        var pathLookups = 0;
        void Add(string sessionId, int sequence, string status)
        {
            var path = Path.Combine(folder, $"{sessionId[..1]}-{sequence}.wav");
            WriteWav(path, Enumerable.Range(0, 32000).Select(x => (byte)(x * 7 + sequence)).ToArray());
            var hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();
            var id = Playback.Domain.Audio.ChunkIdentity.Id(sessionId, "microphone", sequence, hash);
            paths[id] = path;
            parts.Add(new(id, sessionId, "microphone", "stream", sequence, hash, sequence * 1000, (sequence + 1) * 1000, status, null, true));
        }
        // Quiet, quiet, speech, quiet: two quiet segments, split by the speech.
        Add(session, 0, "vad-silence"); Add(session, 1, "silent"); Add(session, 2, "transcribed"); Add(session, 3, "vad-silence");
        Add(other, 0, "vad-silence");
        var cache = new CombinedAudioFileCache();
        var repo = new Repository { Items = parts };
        var counted = new CountingFiles();
        Task Rebuild(string id)
        {
            var real = new WavCombinedAudioFiles(folder, chunk => { pathLookups++; return Task.FromResult(paths.GetValueOrDefault(chunk)); });
            counted.Files = real;
            repo.Items = parts.Where(x => x.SessionId == id).ToList();
            return new CombinedAudioWorkflow(repo, new CachedCombinedAudioFiles(counted, cache)).Run(id, true, 60, "policy", default);
        }
        await Rebuild(session); await Rebuild(other);
        Expect.That(counted.Inspected.Count == 4 && counted.Published.Count == 3, "First rebuild did not inspect each quiet chunk and publish each quiet segment");

        counted.Clear(); pathLookups = 0;
        await Rebuild(session);
        Expect.That(counted.Inspected.Count == 0 && counted.Validated.Count == 0 && counted.Published.Count == 0 && pathLookups == 0,
            $"Finished session rebuilt again read files: inspect {counted.Inspected.Count}, valid {counted.Validated.Count}, publish {counted.Published.Count}, original lookups {pathLookups}");

        Add(session, 4, "silent");
        counted.Clear();
        await Rebuild(session);
        var changed = repo.Segments.Values.Single(x => x.Children.Select(c => c.Sequence).SequenceEqual(new long[] { 3, 4 }));
        Expect.That(counted.Inspected.SequenceEqual([parts[^1].Id]), "A new quiet chunk did not inspect only itself");
        Expect.That(counted.Validated.Count == 0 && counted.Published.SequenceEqual([changed.Id]), "Unchanged quiet segment was read or republished");

        cache.Forget(session);
        counted.Clear();
        await Rebuild(session); await Rebuild(other);
        Expect.That(counted.Inspected.Count == 4 && counted.Inspected.All(x => x.StartsWith(session, StringComparison.Ordinal)), "Deleted session's cache was kept or another session's was lost");

        var bounded = new CombinedAudioFileCache();
        for (var i = 0; i <= CombinedAudioFileCache.MaxEntries; i++) bounded.Verified(session, "quiet_" + i, "hash");
        Expect.That(bounded.Count == 1, "Cache grew past its limit");
    }
    // The worker drains the schedule once a second; changes arrive every 0.1 s here.
    static void RebuildsAreThrottled()
    {
        const string recording = "recording", burst = "burst", later = "later";
        var clock = new TestClock();
        var schedule = new CombinedAudioRebuildSchedule(clock);
        var rebuilds = new List<(double At, string Id)>();
        for (var tenth = 0; tenth <= 1800; tenth++)
        {
            var at = tenth / 10.0;
            if (at < 1) schedule.Request(burst); // Ten AudioChanged within one second.
            if (tenth % 10 == 0) schedule.Request(recording); // A chunk saved every second for three minutes.
            if (tenth == 50) schedule.Request(later);
            if (tenth % 10 == 0) rebuilds.AddRange(schedule.TakeDue().Select(id => (at, id)));
            clock.Advance(0.1);
        }
        var minimum = CombinedAudioRebuildSchedule.MinimumInterval.TotalSeconds;
        Expect.That(rebuilds.Count(x => x.Id == burst && x.At < minimum) == 1, "Ten changes within a second rebuilt more than once within a minute");
        Expect.That(rebuilds.Where(x => x.Id == burst).Select(x => x.At).SequenceEqual([0, minimum]), "Changes after the first rebuild were dropped instead of rebuilt once the minute passed");
        Expect.That(rebuilds.Where(x => x.Id == recording).Select(x => x.At).SequenceEqual([0, minimum, 2 * minimum, 3 * minimum]), "A recording session did not keep updating once a minute");
        Expect.That(rebuilds.Where(x => x.Id == later).Select(x => x.At).SequenceEqual([5.0]), "One session's interval delayed another session");
    }
    sealed class CountingFiles : ICombinedAudioFiles
    {
        public ICombinedAudioFiles Files = null!;
        public List<string> Inspected = [], Validated = [], Published = [];
        public void Clear() { Inspected.Clear(); Validated.Clear(); Published.Clear(); }
        public Task<(Playback.Domain.Audio.AudioFormat Format, long Frames)> Inspect(string chunkId, CancellationToken ct) { Inspected.Add(chunkId); return Files.Inspect(chunkId, ct); }
        public Task<bool> Valid(Playback.Domain.Audio.CombinedAudioSegment segment, CancellationToken ct) { Validated.Add(segment.Id); return Files.Valid(segment, ct); }
        public Task<(string Hash, string StorageKey)> Publish(Playback.Domain.Audio.CombinedAudioSegment segment, CancellationToken ct) { Published.Add(segment.Id); return Files.Publish(segment, ct); }
    }
    sealed class Repository : ICombinedAudioRepository
    {
        public List<AudioPart> Items = [];
        public Dictionary<string, CombinedAudioSegment> Segments = [];
        public int Writes;
        public bool FailPublicationOnce;
        public Task<List<AudioPart>> Parts(string id) => Task.FromResult(Items);
        public Task<CombinedAudioSegment?> Find(string id) => Task.FromResult(Segments.GetValueOrDefault(id));
        public Task Save(CombinedAudioSegment item)
        {
            if (item.State == "published" && FailPublicationOnce) { FailPublicationOnce = false; throw new IOException("Simulated crash after file rename"); }
            Segments[item.Id] = JsonSerializer.Deserialize<CombinedAudioSegment>(JsonSerializer.Serialize(item))!; Writes++;
            return Task.CompletedTask;
        }
    }
}

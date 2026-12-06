using System.Collections.Concurrent;
using Playback.Domain.Audio;

namespace Playback.Application.Audio;

// What this process already learned from audio files, so a repeated quiet-audio rebuild reads
// no file at all. On a Cloud Storage FUSE mount every exists/open/read is a billed bucket
// operation, and a rebuild otherwise re-reads every quiet chunk and combined file of the session.
// - A chunk WAV's path names its sequence and SHA-256, so its format and frame count never change.
// - A combined file this process published or verified keeps its hash until republished.
// One instance lives as long as the process (held by the singleton store); rebuilds wrap their
// file adapter with it through CachedCombinedAudioFiles.
public sealed class CombinedAudioFileCache
{
    // Past this many entries the cache starts over rather than grow without bound;
    // the next rebuild of each session simply reads its files once more.
    public const int MaxEntries = 100_000;

    readonly ConcurrentDictionary<string, (AudioFormat Format, long Frames)> inspected = new();
    readonly ConcurrentDictionary<(string SessionId, string SegmentId, string Hash), byte> verified = new();

    public bool TryInspected(string chunkId, out (AudioFormat Format, long Frames) audio) => inspected.TryGetValue(chunkId, out audio);
    public void Inspected(string chunkId, (AudioFormat Format, long Frames) audio)
    {
        StartOverIfFull();
        inspected[chunkId] = audio;
    }
    public bool IsVerified(CombinedAudioSegment segment) => verified.ContainsKey((segment.SessionId, segment.Id, segment.DerivedHash));
    public void Verified(string sessionId, string segmentId, string hash)
    {
        StartOverIfFull();
        verified[(sessionId, segmentId, hash)] = 0;
    }
    // A deleted session's files are gone; chunk IDs begin with their session ID.
    public void Forget(string sessionId)
    {
        foreach (var key in inspected.Keys.Where(x => x.StartsWith(sessionId + "-", StringComparison.Ordinal))) inspected.TryRemove(key, out _);
        foreach (var key in verified.Keys.Where(x => x.SessionId == sessionId)) verified.TryRemove(key, out _);
    }
    public int Count => inspected.Count + verified.Count;
    void StartOverIfFull()
    {
        if (Count < MaxEntries) return;
        inspected.Clear();
        verified.Clear();
    }
}

// Answers Inspect and Valid from the cache when it can and records what the real files said.
// Only successful answers are remembered: a missing or invalid file is asked again next time.
public sealed class CachedCombinedAudioFiles(ICombinedAudioFiles files, CombinedAudioFileCache cache) : ICombinedAudioFiles
{
    public async Task<(AudioFormat Format, long Frames)> Inspect(string chunkId, CancellationToken ct)
    {
        if (cache.TryInspected(chunkId, out var known)) return known;
        var audio = await files.Inspect(chunkId, ct);
        cache.Inspected(chunkId, audio);
        return audio;
    }
    public async Task<bool> Valid(CombinedAudioSegment segment, CancellationToken ct)
    {
        if (cache.IsVerified(segment)) return true;
        var valid = await files.Valid(segment, ct);
        if (valid) cache.Verified(segment.SessionId, segment.Id, segment.DerivedHash);
        return valid;
    }
    public async Task<(string Hash, string StorageKey)> Publish(CombinedAudioSegment segment, CancellationToken ct)
    {
        var result = await files.Publish(segment, ct);
        cache.Verified(segment.SessionId, segment.Id, result.Hash);
        return result;
    }
}

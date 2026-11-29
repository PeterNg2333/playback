using Playback.Domain.Models;

namespace Playback.Application.Speakers;

public sealed record DiarizationSlot(int Slot, int[][] Spans, float[]? Embedding);
public sealed record DiarizationResult(string Version, DiarizationSlot[] Slots);

public interface IDiarizationModel
{
    bool Enabled { get; }
    Task<DiarizationResult> Predict(byte[] pcm, CancellationToken ct);
}

public sealed class SpeakerTracking(ISpeakerStore store, IDiarizationModel model)
{
    public const int SampleRate = 16_000;
    public const int HopSamples = SampleRate / 2;
    public const int WindowSamples = SampleRate * 10;
    readonly ISpeakerStore repository = store;
    readonly IDiarizationModel diarizer = model;
    readonly SemaphoreSlim[] sessionLocks = CreateLocks();
    readonly SemaphoreSlim[] profileLocks = CreateLocks();

    static SemaphoreSlim[] CreateLocks() => Enumerable.Range(0, 32).Select(_ => new SemaphoreSlim(1)).ToArray();
    public bool Enabled => diarizer.Enabled;

    public async Task<IDisposable> Lock(string key, bool profile, CancellationToken ct)
    {
        var locks = profile ? profileLocks : sessionLocks;
        var gate = locks[(key.GetHashCode(StringComparison.Ordinal) & int.MaxValue) % locks.Length];
        await gate.WaitAsync(ct);
        return new Lease(gate);
    }

    sealed class Lease(SemaphoreSlim gate) : IDisposable { public void Dispose() => gate.Release(); }

    public Stream Open(string sessionId, string sourceId, string recordingId) => new(this, sessionId, sourceId, recordingId);

    public sealed class Stream(SpeakerTracking tracking, string sessionId, string sourceId, string recordingId)
    {
        readonly byte[] pcm = new byte[WindowSamples * 2];
        readonly List<SpeakerTurn> recent = [];
        long endSample = -1;

        public async Task<SpeakerWindow> Feed(long startSample, ReadOnlyMemory<byte> block, CancellationToken ct)
        {
            if (startSample < 0 || startSample > SampleRate * 60L * 60 * 24 || startSample < endSample ||
                block.Length is < 2 or > HopSamples * 2 || block.Length % 2 != 0)
                throw new ArgumentException("Expected ordered, bounded 16 kHz mono PCM16 audio");

            if (startSample != endSample) { Array.Clear(pcm); recent.Clear(); }
            pcm.AsSpan(block.Length).CopyTo(pcm);
            block.Span.CopyTo(pcm.AsSpan(pcm.Length - block.Length));
            endSample = startSample + block.Length / 2;
            var from = startSample * 1000 / SampleRate;
            var to = endSample * 1000 / SampleRate;
            var window = new SpeakerWindow { Id = $"{sessionId}:{sourceId}:{recordingId}:{endSample:D12}", SessionId = sessionId,
                SourceId = sourceId, EndSample = endSample, AudioHash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(block.Span)) };
            recent.RemoveAll(turn => turn.EndMs <= from - 1_000);

            var result = await tracking.diarizer.Predict(pcm, ct);
            var slots = result.Slots.Select(slot => (Slot: slot, Spans: slot.Spans.Select(span =>
                new SpeakerTurn(null, (endSample + span[0]) * 1000 / SampleRate, (endSample + span[1]) * 1000 / SampleRate)).ToArray()))
                .Where(slot => slot.Spans.Any(span => span.EndMs > from)).ToArray();
            if (slots.Length == 0) return window;

            using var lease = await tracking.Lock(sessionId, profile: false, ct);
            if (await tracking.repository.Window(window.Id, ct) is { } saved)
            {
                if (saved.AudioHash != window.AudioHash) throw new ArgumentException("Speaker frame already has different audio");
                recent.AddRange(saved.Turns);
                return saved;
            }
            var speakers = (await tracking.repository.Speakers(sessionId, ct)).ToList();
            var assigned = new HashSet<string>();
            foreach (var (slot, spans) in slots.OrderByDescending(item => item.Slot.Embedding is not null))
            {
                var vector = slot.Embedding is { Length: 512 } v ? SpeakerVectors.Encode(v) : null;
                var available = speakers.Where(s => s.Model == result.Version && !assigned.Contains(s.Id)).ToArray();
                var ranked = vector is null ? [] : available.Where(s => s.Samples.Count > 0)
                    .Select(s => (Speaker: s, Score: s.Samples.Max(sample => SpeakerVectors.Score(sample, vector))))
                    .OrderByDescending(item => item.Score).ToArray();
                var continuation = recent.Where(turn => turn.SpeakerId is not null && !assigned.Contains(turn.SpeakerId))
                    .GroupBy(turn => turn.SpeakerId).Select(group => (Id: group.Key, Overlap: group.Sum(turn =>
                        spans.Sum(span => Math.Max(0, Math.Min(span.EndMs, turn.EndMs) - Math.Max(span.StartMs, turn.StartMs))))))
                    .Where(item => item.Overlap >= 120).OrderByDescending(item => item.Overlap).ToArray();

                SessionSpeaker? speaker = null;
                if (continuation.Length > 0 && (continuation.Length == 1 || continuation[0].Overlap - continuation[1].Overlap >= 100))
                {
                    var id = continuation[0].Id;
                    if (vector is null || ranked.Any(candidate => candidate.Speaker.Id == id && candidate.Score >= .40f))
                        speaker = available.FirstOrDefault(s => s.Id == id);
                }
                if (speaker is null && ranked.Length > 0 && ranked[0].Score >= .58f &&
                    (ranked.Length == 1 || ranked[0].Score - ranked[1].Score >= .05f))
                    speaker = ranked[0].Speaker;
                if (speaker is null && vector is not null && (ranked.Length == 0 || ranked[0].Score < .46f) && speakers.Count < 64)
                {
                    speaker = new SessionSpeaker { Id = Guid.NewGuid().ToString("N"), SessionId = sessionId,
                        Number = speakers.Count == 0 ? 1 : speakers.Max(s => s.Number) + 1, Model = result.Version, Samples = [vector] };
                    await tracking.repository.SaveSpeaker(speaker, ct);
                    speakers.Add(speaker);
                }
                else if (speaker is not null && vector is not null && speaker.Samples.Count < 5)
                {
                    var similarity = speaker.Samples.Max(sample => SpeakerVectors.Score(sample, vector));
                    if (similarity is >= .65f and < .94f)
                    {
                        speaker.Samples.Add(vector);
                        await tracking.repository.SaveSpeaker(speaker, ct);
                    }
                }

                if (speaker is not null) assigned.Add(speaker.Id);
                window.Turns.AddRange(spans.Where(span => span.EndMs > from && span.StartMs < to)
                    .Select(span => new SpeakerTurn(speaker?.Id, Math.Max(from, span.StartMs), Math.Min(to, span.EndMs))));
            }
            await tracking.repository.SaveWindow(window, ct);
            recent.AddRange(window.Turns);
            return window;
        }
    }
}

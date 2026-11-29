using System.Buffers.Binary;
using System.Threading.Channels;
using Playback.Application.Speakers;

namespace Playback.Infrastructure.Audio.Diarization;

// Device callbacks write bounded PCM packets. Model or database failures never stop recording.
public sealed class LiveSpeakerCapture : IAsyncDisposable
{
    readonly Channel<Packet> input = Channel.CreateBounded<Packet>(new BoundedChannelOptions(12)
    {
        SingleReader = true, SingleWriter = true, FullMode = BoundedChannelFullMode.DropOldest
    });
    // Shorter differences are timestamp jitter, not missing audio.
    const int GapSamples = SpeakerTracking.SampleRate / 5;
    readonly CancellationTokenSource cancel = new();
    readonly Task inference;
    byte[] block = new byte[SpeakerTracking.HopSamples * 2];
    int bytes, phase, count;
    long startSample;
    float sum;
    int disposed;
    volatile bool closing;
    string? error;
    public string? Error => Volatile.Read(ref error);

    sealed record Packet(long Start, byte[] Pcm);

    public LiveSpeakerCapture(SpeakerTracking.Stream tracking, long startMs)
    {
        startSample = startMs * SpeakerTracking.SampleRate / 1000;
        inference = Task.Run(async () =>
        {
            try
            {
                await foreach (var packet in input.Reader.ReadAllAsync(cancel.Token))
                {
                    try
                    {
                        await tracking.Feed(packet.Start, packet.Pcm, cancel.Token);
                        Volatile.Write(ref error, null);
                    }
                    catch (Exception) when (!cancel.IsCancellationRequested)
                    {
                        Volatile.Write(ref error, "Speaker tracking unavailable. Audio is still recording.");
                        if (closing) return;
                    }
                }
            }
            catch (Exception) when (cancel.IsCancellationRequested) { }
        });
    }

    // Windows sends no system audio while nothing plays: a packet captured later than the last one ended starts after the gap.
    public void Feed(ReadOnlySpan<float> mono, int inputRate, long? capturedAtMs = null)
    {
        if (capturedAtMs * SpeakerTracking.SampleRate / 1000 is { } at && at - startSample - bytes / 2 > GapSamples)
        {
            Send();
            startSample = at;
            phase = count = 0;
            sum = 0;
        }
        foreach (var sample in mono)
        {
            phase += SpeakerTracking.SampleRate;
            sum += float.IsFinite(sample) ? sample : 0;
            count++;
            if (phase < inputRate) continue;
            var value = (short)Math.Round(Math.Clamp(sum / count, -1f, 1f) * short.MaxValue);
            while (phase >= inputRate)
            {
                phase -= inputRate;
                BinaryPrimitives.WriteInt16LittleEndian(block.AsSpan(bytes), value);
                bytes += 2;
                if (bytes == block.Length) Send();
            }
            sum = 0;
            count = 0;
        }
    }

    void Send()
    {
        if (bytes == 0) return;
        input.Writer.TryWrite(new(startSample, bytes == block.Length ? block : block.AsSpan(0, bytes).ToArray()));
        startSample += bytes / 2;
        block = new byte[block.Length];
        bytes = 0;
    }

    // Stop waits for this, so a worker that is already failing gets no time to finish the queue.
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref disposed, 1) != 0) return;
        closing = true;
        Send();
        input.Writer.TryComplete();
        if (Error is null) cancel.CancelAfter(TimeSpan.FromSeconds(3));
        else cancel.Cancel();
        try { await inference; }
        finally { cancel.Dispose(); }
    }
}

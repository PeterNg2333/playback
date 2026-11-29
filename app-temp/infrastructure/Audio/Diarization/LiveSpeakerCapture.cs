using System.Buffers.Binary;
using System.Threading.Channels;
using Playback.Application.Speakers;

namespace Playback.Infrastructure.Audio.Diarization;

// Device callbacks write bounded PCM packets. Model or database failures never stop recording.
internal sealed class LiveSpeakerCapture : IAsyncDisposable
{
    readonly Channel<Packet> input = Channel.CreateBounded<Packet>(new BoundedChannelOptions(12)
    {
        SingleReader = true, SingleWriter = true, FullMode = BoundedChannelFullMode.DropOldest
    });
    readonly CancellationTokenSource cancel = new();
    readonly Task inference;
    byte[] block = new byte[SpeakerTracking.HopSamples * 2];
    int bytes, phase, count;
    long startSample;
    float sum;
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
                    }
                }
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        });
    }

    public void Feed(ReadOnlySpan<float> mono, int inputRate)
    {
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
                if (bytes != block.Length) continue;
                input.Writer.TryWrite(new(startSample, block));
                startSample += bytes / 2;
                block = new byte[block.Length];
                bytes = 0;
            }
            sum = 0;
            count = 0;
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (bytes > 0) input.Writer.TryWrite(new(startSample, block.AsSpan(0, bytes).ToArray()));
        input.Writer.TryComplete();
        cancel.CancelAfter(TimeSpan.FromSeconds(3));
        try { await inference; }
        finally { cancel.Dispose(); }
    }
}

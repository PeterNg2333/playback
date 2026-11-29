using System.Net.Http.Json;
using Playback.Application.Speakers;

namespace Playback.Infrastructure.Audio.Diarization;

public sealed class DiarizationWorkerClient : IDiarizationModel, IDisposable
{
    readonly HttpClient client = new(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false })
        { BaseAddress = new Uri("http://127.0.0.1:5092"), Timeout = TimeSpan.FromSeconds(5), MaxResponseContentBufferSize = 128 * 1024 };

    public bool Enabled { get; } = Environment.GetEnvironmentVariable("PLAYBACK_DIARIZATION") == "yes";

    public async Task<DiarizationResult> Predict(byte[] pcm, CancellationToken ct)
    {
        using var input = new ByteArrayContent(pcm);
        using var response = await client.PostAsync("/infer", input, ct);
        response.EnsureSuccessStatusCode();
        var result = await response.Content.ReadFromJsonAsync<DiarizationResult>(cancellationToken: ct);
        if (result is null || result.Version.Length > 80 || result.Slots.Length > 3 || result.Slots.Any(slot =>
            slot.Spans.Length > 100 || slot.Spans.Any(span => span.Length != 2 || span[0] < -SpeakerTracking.HopSamples * 3 ||
                span[1] > 0 || span[1] <= span[0]) || slot.Embedding is { Length: not 512 }))
            throw new InvalidDataException("Invalid response from diarization worker");
        return result;
    }

    public void Dispose() => client.Dispose();
}

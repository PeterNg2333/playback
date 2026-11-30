using System.Buffers.Binary;
using System.Net.WebSockets;
using System.Text.Json;
using Playback.Application.Speakers;
using Playback.Domain.Audio;
using Playback.Domain.Models;
using Playback.Infrastructure.Storage;

namespace Playback.Api.Endpoints;

public static class SpeakersEndpoints
{
    static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static void MapSpeakers(this WebApplication app)
    {
        app.MapGet("/api/speakers", async (PlaybackStore store, SpeakerProfiles profiles, CancellationToken ct) =>
            await profiles.Voices(store.SpeakerOwner, ct));
        app.MapPut("/api/speakers/{voiceId}", async (string voiceId, VoiceEdit edit, PlaybackStore store, SpeakerProfiles profiles, CancellationToken ct) =>
        {
            if (edit.GroupIds is { Length: > 500 }) return Results.BadRequest(new { error = "Too many groups" });
            foreach (var groupId in (edit.GroupIds ?? []).Distinct())
                if (groupId != SpeakerProfile.Ungrouped) await store.RequireSpeakerGroup(groupId, ct);
            return await profiles.EditVoice(store.SpeakerOwner, voiceId, edit.Name, edit.GroupIds, ct)
                ? Results.Ok(await profiles.Voices(store.SpeakerOwner, ct)) : Results.NotFound();
        });
        app.MapDelete("/api/speakers/{voiceId}", async (string voiceId, PlaybackStore store, SpeakerProfiles profiles, CancellationToken ct) =>
            await profiles.DeleteVoice(store.SpeakerOwner, voiceId, ct) ? Results.NoContent() : Results.NotFound());
        app.MapGet("/api/groups/{id}/speakers", async (string id, PlaybackStore store, SpeakerProfiles profiles, CancellationToken ct) =>
        {
            await store.RequireSpeakerGroup(id, ct);
            return Results.Ok(await profiles.Group(store.SpeakerOwner, id, ct));
        });
        app.MapPut("/api/groups/{id}/speakers/{speakerId}", async (string id, string speakerId, GroupSpeakerEdit edit,
            PlaybackStore store, SpeakerProfiles profiles, CancellationToken ct) =>
        {
            await store.RequireSpeakerGroup(id, ct);
            if (edit.Name is null) return Results.BadRequest(new { error = "Speaker name is required" });
            return await profiles.RenameGroupSpeaker(store.SpeakerOwner, id, speakerId, edit.Name, ct)
                ? Results.Ok(await profiles.Group(store.SpeakerOwner, id, ct)) : Results.NotFound();
        });
        app.MapGet("/api/sessions/{id}/speakers/status", (SpeakerTracking tracking) => Results.Ok(new { enabled = tracking.Enabled }));
        app.MapGet("/api/sessions/{id}/speakers", async (string id, long? after, PlaybackStore store, SpeakerProfiles profiles,
            SpeakerTracking tracking, CancellationToken ct) =>
        {
            await store.RequireSessionOwner(id);
            var labels = await profiles.Labels(id, store.SpeakerOwner, ct);
            var windows = await store.WindowsAfter(id, Math.Max(0, after ?? 0), ct);
            return Results.Ok(new { enabled = tracking.Enabled, speakers = labels, windows = windows.Select(w => new { w.Id, w.SourceId, w.EndSample, w.Turns }) });
        });
        app.MapPut("/api/sessions/{id}/speakers/{speakerId}", async (string id, string speakerId, SpeakerEdit edit,
            PlaybackStore store, SpeakerProfiles profiles, CancellationToken ct) =>
        {
            await store.RequireSessionOwner(id);
            if (edit.Name is null) return Results.BadRequest(new { error = "Speaker name is required" });
            return await profiles.Edit(id, store.SpeakerOwner, speakerId, edit.Name, edit.ProfileId, edit.Remember, ct)
                ? Results.Ok(await profiles.Labels(id, store.SpeakerOwner, ct)) : Results.NotFound();
        });
        app.MapGet("/api/sessions/{id}/speakers/live/{sourceId}", Live);
    }

    static async Task Live(string id, string sourceId, HttpContext http, PlaybackStore store, SpeakerTracking tracking,
        SpeakerProfiles profiles, IHostApplicationLifetime lifetime, ILogger<SpeakerTracking> logger)
    {
        await store.RequireSessionOwner(id);
        var recordingId = http.Request.Query["recording"].ToString();
        if (!tracking.Enabled || !http.WebSockets.IsWebSocketRequest || sourceId is not ("microphone" or "system") ||
            http.Request.Query["mode"] != "meeting" || !ChunkIdentity.IsStreamId(recordingId))
        {
            http.Response.StatusCode = 400;
            return;
        }

        if (!await store.SessionExists(id, http.RequestAborted))
        {
            http.Response.StatusCode = 404;
            return;
        }

        using var socket = await http.WebSockets.AcceptWebSocketAsync();
        // An open stream would otherwise hold up an API shutdown until the host gives up waiting.
        using var stopping = CancellationTokenSource.CreateLinkedTokenSource(http.RequestAborted, lifetime.ApplicationStopping);
        var ct = stopping.Token;
        var stream = tracking.Open(id, sourceId, recordingId);
        var buffer = new byte[8 + SpeakerTracking.HopSamples * 2];
        var known = new HashSet<string>();
        try
        {
            while (socket.State == WebSocketState.Open)
            {
                var length = 0;
                ValueWebSocketReceiveResult received;
                do
                {
                    received = await socket.ReceiveAsync(buffer.AsMemory(length), ct);
                    if (received.MessageType == WebSocketMessageType.Close) break;
                    length += received.Count;
                    if (received.MessageType != WebSocketMessageType.Binary || (length == buffer.Length && !received.EndOfMessage))
                        throw new ArgumentException("Invalid speaker audio frame");
                } while (!received.EndOfMessage);
                if (received.MessageType == WebSocketMessageType.Close) break;
                if (length <= 8) throw new ArgumentException("Missing speaker audio frame");
                var start = BinaryPrimitives.ReadInt64LittleEndian(buffer);
                var window = await stream.Feed(start, buffer.AsMemory(8, length - 8), ct);
                // Send labels when the client has not seen a speaker ID, and windows only for detected speech.
                var hasNew = window.Turns.Where(t => t.SpeakerId is not null).Select(t => t.SpeakerId!).Any(id => !known.Contains(id));
                var labels = hasNew ? await profiles.Labels(id, store.SpeakerOwner, ct) : null;
                if (labels is not null) known.UnionWith(labels.Select(label => label.Id));
                var data = window.Turns.Count > 0 ? new { window.Id, window.SourceId, window.EndSample, window.Turns } : null;
                await socket.SendAsync(JsonSerializer.SerializeToUtf8Bytes(new { through = window.EndSample, window = data, speakers = labels }, Json),
                    WebSocketMessageType.Text, endOfMessage: true, ct);
            }
            if (socket.State == WebSocketState.CloseReceived)
                await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, "Recording stopped", ct);
        }
        catch (Exception ex) when (ex is WebSocketException or OperationCanceledException && ct.IsCancellationRequested) { }
        catch (ArgumentException)
        {
            if (socket.State == WebSocketState.Open)
                await socket.CloseOutputAsync(WebSocketCloseStatus.InvalidPayloadData, "Invalid speaker audio", ct);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Live speaker processing unavailable for {SessionId}", id);
            if (socket.State == WebSocketState.Open)
                await socket.CloseOutputAsync(WebSocketCloseStatus.InternalServerError, "Speaker processing unavailable", ct);
        }
    }

    sealed record SpeakerEdit(string? Name, string? ProfileId, bool Remember);
    sealed record GroupSpeakerEdit(string? Name);
    sealed record VoiceEdit(string? Name, string[]? GroupIds);
}

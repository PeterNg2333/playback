using System.Text.Json;
using MongoDB.Bson;
using MongoDB.Driver;
using Playback.Application.Speakers;
using Playback.Domain.Models;
using Playback.Infrastructure;
using Playback.Infrastructure.Storage;

// Speaker data against local MongoDB (playback_e2e): nothing is saved for a deleted session, a deleted group's voices stay
// with its sessions, and data left by an API version without speakers is repaired. The check removes what it creates.
static class SpeakerStoreChecks
{
    public static async Task Run()
    {
        var uri = PlaybackEnvironment.MongoUri;
        if (!uri.StartsWith("mongodb://127.0.0.1:") && !uri.StartsWith("mongodb://localhost:")) throw new InvalidOperationException("Store checks require localhost MongoDB");
        Environment.SetEnvironmentVariable("PLAYBACK_MONGO_DATABASE", "playback_e2e");
        Environment.SetEnvironmentVariable("PLAYBACK_OFFLINE_TEST", "yes");
        var store = new PlaybackStore();
        if (!await store.IsReady()) { Console.WriteLine("NOT VERIFIED: MongoDB is unavailable. No data was created or removed."); Environment.ExitCode = 2; return; }
        var db = new MongoClient(uri).GetDatabase("playback_e2e");
        var speakers = db.GetCollection<SessionSpeaker>("session_speakers");
        var windows = db.GetCollection<SpeakerWindow>("speaker_windows");
        var saved = db.GetCollection<SpeakerProfile>("speaker_profiles");
        var tracking = new SpeakerTracking(store, new VoiceModel());
        var profiles = new SpeakerProfiles(store, tracking);
        var owner = store.SpeakerOwner;
        var ct = CancellationToken.None;

        async Task<string> Session(string? group) => JsonSerializer.SerializeToElement(
            await store.CreateSession("E2E demo speakers " + Guid.NewGuid().ToString("N")[..8], group), new JsonSerializerOptions(JsonSerializerDefaults.Web)).GetProperty("id").GetString()!;
        Task<SpeakerWindow> Say(SpeakerTracking.Stream stream, long at, byte voice) =>
            stream.Feed(at, Enumerable.Range(0, 8000).SelectMany(_ => new byte[] { voice, 0 }).ToArray(), ct);
        async Task<string> Speaker(string session, byte voice) => (await Say(tracking.Open(session, "microphone", "check"), 0, voice)).Turns.Single().SpeakerId!;
        async Task<long> Rows(string session) => await speakers.CountDocumentsAsync(s => s.SessionId == session) + await windows.CountDocumentsAsync(s => s.SessionId == session);
        async Task<SpeakerLabel> Label(string session) => (await profiles.Labels(session, owner, ct)).Single();

        var group = (await store.CreateGroup("E2E group speakers")).Id;
        var source = await Session(group);
        var linked = await Session(group);
        var gone = await Session(group);
        Expect.That(!(await db.GetCollection<BsonDocument>("sessions").Find(new BsonDocument("_id", await Session(null))).FirstAsync()).Contains("GroupId"), "An ungrouped session should have no GroupId field");

        // An open stream and an open edit cannot bring back a deleted session's voice.
        var live = tracking.Open(gone, "microphone", "check");
        await Say(live, 0, 1);
        var goneSpeaker = (await store.Speakers(gone, ct)).Single();
        await store.DeleteSession(gone);
        await Expect.RejectsAsync(() => Say(live, 8000, 1), "A live stream saved a window for a deleted session");
        await Expect.RejectsAsync(() => store.SaveSpeaker(goneSpeaker, ct), "A speaker was saved for a deleted session");
        await Expect.RejectsAsync(() => store.SaveProfile(new() { Id = "late-" + gone, OwnerId = owner, Name = "Late", Model = "m" }, gone, ct), "A profile was saved for a deleted session");
        Expect.That(await Rows(gone) == 0 && !await saved.Find(p => p.Id == "late-" + gone).AnyAsync(), "Deleted session kept speaker data");

        // Names follow the group, and an unchanged save keeps following it.
        var sourceSpeaker = await Speaker(source, 2);
        var linkedSpeaker = await Speaker(linked, 2);
        Expect.That(await profiles.Edit(source, owner, sourceSpeaker, "Alice", null, true, ct), "Remember failed");
        var profile = (await Label(source)).ProfileId!;
        Expect.That(await profiles.Edit(linked, owner, linkedSpeaker, "Alice", profile, false, ct) &&
            await profiles.Edit(source, owner, sourceSpeaker, "Alice", null, false, ct) &&
            await profiles.RenameGroupSpeaker(owner, group, profile, "Alice Chen", ct), "Link and rename failed");
        Expect.That((await Label(source)).Name == "Alice Chen" && (await Label(linked)).Name == "Alice Chen", "A group rename did not reach every linked session");

        // Leave the group, remember elsewhere, return and remember again.
        await store.MoveSession(source, null);
        Expect.That((await Label(source)) is { Name: "Alice Chen", ProfileId: null }, "A moved session lost its historical name");
        Expect.That(await profiles.Edit(source, owner, sourceSpeaker, "Alice away", null, true, ct), "Remember outside the group failed");
        var away = (await Label(source)).ProfileId!;
        await store.MoveSession(source, group);
        await saved.UpdateOneAsync(p => p.Id == profile, Builders<SpeakerProfile>.Update.Push(p => p.Samples, new(linked, linkedSpeaker, Vector(9))));
        Expect.That(await profiles.Edit(source, owner, sourceSpeaker, "Robert", null, true, ct), "Remember after returning failed");
        var returned = await saved.Find(p => p.Id == profile).SingleAsync();
        Expect.That(returned.Name == "Robert" && returned.Samples.Any(s => s.SessionId == linked), "Returning overwrote the remembered voice");
        Expect.That((await Label(source)) is { Name: "Robert" } label && label.ProfileId == profile && (await Label(linked)).Name == "Robert", "Returning lost the typed name");

        // A deleted group's voices stay with its sessions.
        await store.DeleteGroup(group);
        Expect.That((await Label(linked)) is { Name: "Robert" } ungrouped && ungrouped.ProfileId == profile, "Deleting the group stranded its voices");
        Expect.That(await profiles.RenameGroupSpeaker(owner, null!, profile, "Robert C.", ct) && (await Label(linked)).Name == "Robert C.", "An ungrouped voice could not be renamed");

        // A profile lives while it has a sample or names a speaker.
        await saved.UpdateOneAsync(p => p.Id == profile, Builders<SpeakerProfile>.Update.PullFilter(p => p.Samples, s => s.SessionId == linked));
        await store.DeleteSession(source);
        Expect.That((await Label(linked)).Name == "Robert C.", "Deleting the meeting a voice came from lost its name in another meeting");
        Expect.That(!await saved.Find(p => p.Id == away).AnyAsync(), "A profile without samples or speakers was kept");
        await store.DeleteSession(linked);
        Expect.That(!await saved.Find(p => p.Id == profile).AnyAsync(), "The last linked session kept an unusable profile");

        // What an API version without speakers leaves behind: the session and group documents only.
        var oldGroup = (await store.CreateGroup("E2E group speakers old")).Id;
        var oldSession = await Session(oldGroup);
        var kept = await Session(oldGroup);
        var oldSpeaker = await Speaker(oldSession, 3);
        var keptSpeaker = await Speaker(kept, 4);
        await profiles.Edit(oldSession, owner, oldSpeaker, "Carol", null, true, ct);
        await profiles.Edit(kept, owner, keptSpeaker, "Dan", null, true, ct);
        var carol = (await Label(oldSession)).ProfileId!;
        var dan = (await Label(kept)).ProfileId!;
        await db.GetCollection<SessionRecord>("sessions").DeleteOneAsync(s => s.Id == oldSession);
        await db.GetCollection<GroupRecord>("groups").DeleteOneAsync(g => g.Id == oldGroup);
        await db.GetCollection<SessionRecord>("sessions").UpdateManyAsync(s => s.GroupId == oldGroup, Builders<SessionRecord>.Update.Set(s => s.GroupId, null));
        var keptRows = await Rows(kept);
        var oldRows = await Rows(oldSession);
        var report = await store.RepairSpeakers(apply: false, ct);
        Expect.That(report.DeletedSessions.Contains(oldSession) && !report.DeletedSessions.Contains(kept) && report.DeletedGroups.Contains(oldGroup) &&
            await Rows(oldSession) == oldRows && (await saved.Find(p => p.Id == dan).SingleAsync()).GroupId == oldGroup, "A dry run changed data or missed what is left over");
        await store.RepairSpeakers(apply: true, ct);
        report = await store.RepairSpeakers(apply: true, ct);
        Expect.That(report.DeletedSessions.Count == 0 && report.DeletedGroups.Count == 0, "A second repair still found work");
        Expect.That(await Rows(oldSession) == 0 && !await saved.Find(p => p.Id == carol).AnyAsync(), "A session deleted by an older version kept its voice");
        Expect.That(await Rows(kept) == keptRows && (await Label(kept)) is { Name: "Dan" } repaired && repaired.ProfileId == dan, "Repair changed a session that still exists");
        await store.DeleteSession(kept);
        Expect.That(!await saved.Find(p => p.Id == dan).AnyAsync(), "Cleanup left a profile");
        foreach (var session in await db.GetCollection<SessionRecord>("sessions").Find(s => s.Title.StartsWith("E2E demo speakers ")).ToListAsync())
            await store.DeleteSession(session.Id);
        Console.WriteLine("Mongo speaker checks passed: no writes after session deletion, rename propagation, return to a group, group deletion, unused profiles, and a dry-run or applied repair after an older API version");
    }

    static byte[] Vector(int index)
    {
        var vector = new float[512];
        vector[index] = 1;
        return SpeakerVectors.Encode(vector);
    }

    // The last sample of the window picks the voice.
    sealed class VoiceModel : IDiarizationModel
    {
        public bool Enabled => true;
        public Task<DiarizationResult> Predict(byte[] pcm, CancellationToken ct)
        {
            var vector = new float[512];
            vector[pcm[^2]] = 1;
            return Task.FromResult(new DiarizationResult("fixture", [new(0, [[-8000, 0]], vector)]));
        }
    }
}

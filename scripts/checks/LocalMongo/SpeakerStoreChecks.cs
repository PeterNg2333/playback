using System.Text.Json;
using MongoDB.Bson;
using MongoDB.Driver;
using Playback.Application.Speakers;
using Playback.Domain.Models;
using Playback.Infrastructure;
using Playback.Infrastructure.Storage;

// Speaker data against local MongoDB (playback_e2e): nothing is saved for a deleted session, a voice belongs to the account
// and is suggested in chosen groups, and data left by older API versions is read and repaired. The check removes what it creates.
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

        // A run that failed leaves its sessions, groups and voices; the voices go with the sessions.
        async Task Clean()
        {
            foreach (var session in await db.GetCollection<SessionRecord>("sessions").Find(s => s.Title.StartsWith("E2E demo speakers ")).ToListAsync())
                await store.DeleteSession(session.Id);
            foreach (var old in await db.GetCollection<GroupRecord>("groups").Find(g => g.Name.StartsWith("E2E group speakers")).ToListAsync())
                await store.DeleteGroup(old.Id);
            await store.RepairSpeakers(apply: true, ct);
        }
        await Clean();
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

        // A rename reaches every linked meeting, and an unchanged save keeps following it.
        var sourceSpeaker = await Speaker(source, 2);
        var linkedSpeaker = await Speaker(linked, 2);
        Expect.That(await profiles.Edit(source, owner, sourceSpeaker, "Alice", null, true, ct), "Remember failed");
        var profile = (await Label(source)).ProfileId!;
        Expect.That((await Label(linked)).Candidates.Any(c => c.Id == profile), "The group's other meeting was not offered the voice");
        Expect.That(await profiles.Edit(linked, owner, linkedSpeaker, "Alice", profile, false, ct) &&
            await profiles.Edit(source, owner, sourceSpeaker, "Alice", null, false, ct) &&
            await profiles.EditVoice(owner, profile, "Alice Chen", null, ct), "Link and rename failed");
        Expect.That((await Label(source)).Name == "Alice Chen" && (await Label(linked)).Name == "Alice Chen", "A rename did not reach every linked session");
        // Labels written by a live stream must not undo an edit made meanwhile.
        var stale = (await store.Speakers(source, ct)).Single();
        Expect.That(await profiles.Edit(source, owner, sourceSpeaker, "Chair", null, false, ct), "Alias failed");
        stale.Samples.Add(Vector(7));
        await store.SaveSpeaker(stale, ct);
        Expect.That((await Label(source)).Name == "Chair" && (await store.Speakers(source, ct)).Single().Samples.Count == 2, "A live sample undid an edit");
        Expect.That(await profiles.Edit(source, owner, sourceSpeaker, "Alice Chen", null, false, ct), "Removing the alias failed");

        // Moving keeps the link; remembering in the new place adds the place to the same voice.
        var elsewhere = (await store.CreateGroup("E2E group speakers two")).Id;
        await store.MoveSession(source, elsewhere);
        Expect.That((await Label(source)) is { Name: "Alice Chen", SuggestedHere: false, Candidates.Length: 0 } moved && moved.ProfileId == profile, "Moving a session lost its link");
        var newcomer = await Session(elsewhere);
        var newcomerSpeaker = await Speaker(newcomer, 2);
        Expect.That((await Label(newcomer)).Candidates.Length == 0 && !await profiles.Edit(newcomer, owner, newcomerSpeaker, "Alice", profile, false, ct), "A group was offered a voice it was not given");
        Expect.That(await profiles.Edit(source, owner, sourceSpeaker, "Alice Chen", null, true, ct) && (await Label(newcomer)).Candidates.Any(c => c.Id == profile) &&
            (await profiles.Voices(owner, ct)).Single(v => v.Id == profile).GroupIds.SequenceEqual([group, elsewhere]), "Remembering in another group made a second voice");
        Expect.That(await profiles.EditVoice(owner, profile, null, [group], ct) && (await Label(newcomer)).Candidates.Length == 0 && (await Label(source)).ProfileId == profile &&
            !await profiles.EditVoice("someone-else", profile, "Theirs", [elsewhere], ct) && !await profiles.DeleteVoice("someone-else", profile, ct), "Choosing groups failed");
        Expect.That(await profiles.EditVoice(owner, profile, null, [group, elsewhere], ct), "Choosing groups failed");

        // A deleted group leaves the list; a voice suggested nowhere else goes with the group's sessions.
        await store.DeleteGroup(elsewhere);
        Expect.That((await profiles.Voices(owner, ct)).Single(v => v.Id == profile).GroupIds.SequenceEqual([group]) && (await Label(source)).ProfileId == profile, "A deleted group stayed on the list or broke a link");
        await store.DeleteGroup(group);
        Expect.That((await profiles.Voices(owner, ct)).Single(v => v.Id == profile).GroupIds.SequenceEqual([SpeakerProfile.Ungrouped]) &&
            (await Label(linked)) is { Name: "Alice Chen", SuggestedHere: true } && (await Label(newcomer)).Candidates.Any(c => c.Id == profile), "Deleting the last group made the voice unusable");
        await store.DeleteSession(newcomer);

        // Deleting a voice keeps the names meetings show.
        var spare = await Session(null);
        var spareSpeaker = await Speaker(spare, 5);
        Expect.That(await profiles.Edit(spare, owner, spareSpeaker, "Eve", null, true, ct) && await profiles.DeleteVoice(owner, (await Label(spare)).ProfileId!, ct) &&
            (await Label(spare)) is { Name: "Eve", ProfileId: null, CanRemember: true }, "Deleting a voice lost a name");
        await store.DeleteSession(spare);

        // A profile lives while it has a sample or names a speaker.
        await store.DeleteSession(source);
        Expect.That((await Label(linked)).Name == "Alice Chen" && (await saved.Find(p => p.Id == profile).SingleAsync()).Samples.Count == 0, "Deleting the meeting a voice came from lost its name in another meeting");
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
        // As API versions with one profile per group saved them: no GroupIds, and a copy for another group.
        var copyGroup = (await store.CreateGroup("E2E group speakers copy")).Id;
        var copyId = $"{kept}-{keptSpeaker}-{copyGroup}";
        await saved.UpdateManyAsync(p => p.Samples.Any(s => s.SessionId == kept || s.SessionId == oldSession), Builders<SpeakerProfile>.Update.Unset(p => p.GroupIds).Set(p => p.GroupId, oldGroup));
        await saved.InsertOneAsync(new() { Id = copyId, OwnerId = owner, GroupId = copyGroup, Name = "Daniel", Model = "fixture", Samples = [new(kept, keptSpeaker, Vector(8))] });
        Expect.That((await Label(kept)) is { Name: "Dan", SuggestedHere: true } && (await profiles.Group(owner, oldGroup, ct)).Length == 2 &&
            (await profiles.Group(owner, copyGroup, ct)).Single().Id == copyId && (await profiles.Voices(owner, ct)).Single(v => v.Id == copyId).GroupIds.SequenceEqual([copyGroup]), "Voices saved per group were not read");
        var copyLinked = await Session(copyGroup);
        var copySpeaker = await Speaker(copyLinked, 8);
        Expect.That(await profiles.Edit(copyLinked, owner, copySpeaker, "Daniel", copyId, false, ct), "Linking a voice saved per group failed");
        await saved.UpdateOneAsync(p => p.Id == copyId, Builders<SpeakerProfile>.Update.Unset(p => p.GroupIds));
        var carol = (await Label(oldSession)).ProfileId!;
        var dan = (await Label(kept)).ProfileId!;
        await db.GetCollection<SessionRecord>("sessions").DeleteOneAsync(s => s.Id == oldSession);
        await db.GetCollection<GroupRecord>("groups").DeleteOneAsync(g => g.Id == oldGroup);
        await db.GetCollection<SessionRecord>("sessions").UpdateManyAsync(s => s.GroupId == oldGroup, Builders<SessionRecord>.Update.Set(s => s.GroupId, null));
        var keptRows = await Rows(kept);
        var oldRows = await Rows(oldSession);
        var report = await store.RepairSpeakers(apply: false, ct);
        Expect.That(report.DeletedSessions.Contains(oldSession) && !report.DeletedSessions.Contains(kept) && report.DeletedGroups.Contains(oldGroup) && report.Copies >= 1 &&
            await Rows(oldSession) == oldRows && (await saved.Find(p => p.Id == dan).SingleAsync()).GroupId == oldGroup, "A dry run changed data or missed what is left over");
        await store.RepairSpeakers(apply: true, ct);
        report = await store.RepairSpeakers(apply: true, ct);
        Expect.That(report.DeletedSessions.Count == 0 && report.DeletedGroups.Count == 0 && report.Copies == 0, "A second repair still found work");
        Expect.That(await Rows(oldSession) == 0 && !await saved.Find(p => p.Id == carol).AnyAsync(), "A session deleted by an older version kept its voice");
        Expect.That(await Rows(kept) == keptRows && (await Label(kept)) is { Name: "Dan" } repaired && repaired.ProfileId == dan, "Repair changed a session that still exists");
        var joined = await saved.Find(p => p.Id == dan).SingleAsync();
        Expect.That(joined.GroupIds!.ToHashSet().SetEquals([SpeakerProfile.Ungrouped, copyGroup]) && joined.Samples.Count == 2 && !await saved.Find(p => p.Id == copyId).AnyAsync() &&
            (await Label(copyLinked)) is { Name: "Daniel" } relinked && relinked.ProfileId == dan, "Merging copies lost a group, a sample, a name or a link");
        await store.DeleteSession(copyLinked);
        await store.DeleteGroup(copyGroup);
        await store.DeleteSession(kept);
        Expect.That(!await saved.Find(p => p.Id == dan).AnyAsync(), "Cleanup left a profile");
        await Clean();
        Console.WriteLine("Mongo speaker checks passed: no writes after session deletion, one voice per account with chosen groups, rename propagation, moves, group and voice deletion, unused profiles, voices saved per group, and a dry-run or applied repair");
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

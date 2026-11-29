using Playback.Infrastructure;
using Playback.Infrastructure.Storage;

// Reports, and with --apply repairs, speaker data whose session or group an API version without speakers deleted, and voices
// saved more than once while each one belonged to a single group.
static class SpeakerRepairPatch
{
    public static async Task Run(string[] options)
    {
        var uri = PlaybackEnvironment.MongoUri;
        if (!uri.StartsWith("mongodb://127.0.0.1:") && !uri.StartsWith("mongodb://localhost:")) throw new InvalidOperationException("Speaker repair requires localhost MongoDB");
        if (options is not ([] or ["--apply"])) throw new InvalidOperationException("Use --speaker-repair [--apply]");
        var apply = options.Length == 1;
        var store = new PlaybackStore();
        if (!await store.IsReady()) { Console.WriteLine("MongoDB is unavailable. Nothing was changed."); Environment.ExitCode = 2; return; }
        var found = await store.RepairSpeakers(apply, CancellationToken.None);
        Console.WriteLine($"{(apply ? "Repaired" : "Dry run, nothing changed")}: database {PlaybackEnvironment.Database}");
        Console.WriteLine($"  {(apply ? "Deleted" : "Would delete")} the voice data of {found.DeletedSessions.Count} deleted sessions: {found.Speakers} speakers, {found.Windows} label windows, samples in {found.ProfilesWithSamples} remembered voices");
        Console.WriteLine($"  {(apply ? "Moved" : "Would move")} the voices of {found.DeletedGroups.Count} deleted groups to the ungrouped set");
        Console.WriteLine($"  {(apply ? "Merged" : "Would merge")} {found.Copies} copies of a voice saved once per group");
        foreach (var id in found.DeletedSessions) Console.WriteLine($"  session {id}");
        foreach (var id in found.DeletedGroups) Console.WriteLine($"  group {id}");
        if (!apply && found.DeletedSessions.Count + found.DeletedGroups.Count + found.Copies > 0) Console.WriteLine("Add --apply to make these changes. Deleted voice data cannot be restored.");
    }
}

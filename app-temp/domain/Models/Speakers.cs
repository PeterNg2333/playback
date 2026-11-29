namespace Playback.Domain.Models;

public sealed class SessionSpeaker
{
    public string Id { get; set; } = "";
    public string SessionId { get; set; } = "";
    public int Number { get; set; }
    public string? Name { get; set; }
    public string? ProfileId { get; set; }
    public string Model { get; set; } = "";
    public List<byte[]> Samples { get; set; } = [];
}

// A remembered voice. It belongs to the account; its groups only decide which meetings suggest it.
public sealed class SpeakerProfile
{
    // Stands for the sessions without a group.
    public const string Ungrouped = "ungrouped";

    public string Id { get; set; } = "";
    public string OwnerId { get; set; } = "";
    // Null for voices saved while each one belonged to a single group, GroupId.
    public List<string>? GroupIds { get; set; }
    public string? GroupId { get; set; }
    public string Name { get; set; } = "";
    public string Model { get; set; } = "";
    public List<SpeakerSample> Samples { get; set; } = [];

    public IReadOnlyList<string> Places() => GroupIds ?? [GroupId ?? Ungrouped];
    public bool SuggestedIn(string? groupId) => Places().Contains(groupId ?? Ungrouped);
}

public sealed record SpeakerSample(string SessionId, string SpeakerId, byte[] Vector);
public sealed record SpeakerTurn(string? SpeakerId, long StartMs, long EndMs);

public sealed class SpeakerWindow
{
    public string Id { get; set; } = "";
    public string SessionId { get; set; } = "";
    public string SourceId { get; set; } = "";
    public long EndSample { get; set; }
    public string AudioHash { get; set; } = "";
    public List<SpeakerTurn> Turns { get; set; } = [];
}

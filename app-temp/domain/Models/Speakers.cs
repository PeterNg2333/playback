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

public sealed class SpeakerProfile
{
    public string Id { get; set; } = "";
    public string OwnerId { get; set; } = "";
    public string? GroupId { get; set; }
    public string Name { get; set; } = "";
    public string Model { get; set; } = "";
    public List<SpeakerSample> Samples { get; set; } = [];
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

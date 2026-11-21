namespace HeartLink.Core;

/// <summary>Fills placeholders like {bpm}, {min}, {max} and {game} in user-editable text.</summary>
public static class TextTemplate
{
    public static string Fill(string template, HeartSnapshot s, string game = "")
    {
        return template
            .Replace("{bpm}", s.Bpm.ToString())
            .Replace("{min}", s.SessionMin?.ToString() ?? "-")
            .Replace("{max}", s.SessionMax?.ToString() ?? "-")
            .Replace("{game}", game)
            .Trim();
    }
}

/// <summary>Constants shared by the hub and the watch (see docs/protocol.md).</summary>
public static class Protocol
{
    public const int DefaultPort = 8765;
    public const int DiscoveryPort = 8766;
    public const string DiscoverRequest = "HEARTLINK?";
    public const string DiscoverReplyPrefix = "HEARTLINK!";
    public const string WebSocketPath = "/ws";
}

using System.Text.RegularExpressions;

namespace HeartLink.Core;

/// <summary>
/// Fills placeholders in user-editable text (chatbox, Discord status):
/// <c>/heartrate</c> = live BPM, <c>/min</c> and <c>/max</c> = lowest and highest this session,
/// <c>/game</c> = "in VRChat" while VRChat runs. The older <c>{bpm}</c>, <c>{min}</c>, <c>{max}</c>, <c>{game}</c> still work.
/// </summary>
public static partial class TextTemplate
{
    public const string Help = "/heartrate = live heart rate · /min · /max";

    [GeneratedRegex(@"/heartrate|/min|/max|/game|\{bpm\}|\{min\}|\{max\}|\{game\}", RegexOptions.IgnoreCase)]
    private static partial Regex Placeholder();

    public static string Fill(string template, HeartSnapshot s, string game = "")
    {
        return Placeholder().Replace(template ?? "", m => m.Value.ToLowerInvariant() switch
        {
            "/heartrate" or "{bpm}" => s.Bpm.ToString(),
            "/min" or "{min}" => s.SessionMin?.ToString() ?? "-",
            "/max" or "{max}" => s.SessionMax?.ToString() ?? "-",
            _ => game,
        }).Trim();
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

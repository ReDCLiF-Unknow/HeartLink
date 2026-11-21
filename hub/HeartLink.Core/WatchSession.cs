using System.Text.Json;
using System.Text.Json.Nodes;

namespace HeartLink.Core;

/// <summary>
/// The hub side of one watch connection, independent of the socket so it can be tested.
/// See docs/protocol.md for the messages.
/// </summary>
public sealed class WatchSession
{
    public const int ProtocolVersion = 1;

    readonly HeartState _state;
    readonly PairingManager _pairing;
    readonly string _pcName;

    public WatchSession(HeartState state, PairingManager pairing, string pcName)
    {
        _state = state;
        _pairing = pairing;
        _pcName = pcName;
    }

    public bool Authenticated { get; private set; }
    public string? DeviceName { get; private set; }
    public long Readings { get; private set; }

    public readonly record struct Reply(string? Json, bool Close);

    public Reply Handle(string text)
    {
        JsonNode? node;
        try { node = JsonNode.Parse(text); }
        catch (JsonException) { return Error("bad_json", "Message is not valid JSON", close: false); }
        if (node is not JsonObject msg) return Error("bad_json", "Message must be a JSON object", close: false);

        string? type = Str(msg, "type");
        if (type == null && msg.ContainsKey("bpm")) type = "hr"; // short form: {"bpm":97,...}

        switch (type)
        {
            case "pair":
            {
                var result = _pairing.TryPair(Str(msg, "code"), Str(msg, "device"), out var token);
                if (result == PairResult.Ok)
                {
                    Authenticated = true;
                    DeviceName = Str(msg, "device") ?? "Watch";
                    return Ok(new JsonObject { ["type"] = "paired", ["token"] = token, ["pc"] = _pcName, ["v"] = ProtocolVersion });
                }
                return result == PairResult.LockedOut
                    ? Error("locked", "Too many wrong codes. Wait a minute, then try again.", close: true)
                    : Error("wrong_code", "Wrong pairing code", close: true);
            }
            case "hello":
            {
                var device = _pairing.Validate(Str(msg, "token"));
                if (device == null) return Error("unknown_token", "This watch is not paired with this PC. Pair again.", close: true);
                Authenticated = true;
                DeviceName = device.Name;
                return Ok(new JsonObject { ["type"] = "welcome", ["pc"] = _pcName, ["v"] = ProtocolVersion });
            }
            case "hr":
            {
                if (!Authenticated) return Error("not_paired", "Send hello or pair first", close: true);
                if (!TryInt(msg["bpm"], out int bpm)) return Error("bad_reading", "bpm missing", close: false);
                List<int>? ibi = null;
                if (msg["ibi"] is JsonArray arr)
                {
                    ibi = new List<int>(arr.Count);
                    foreach (var v in arr.Take(16))
                        if (TryInt(v, out int ms)) ibi.Add(ms);
                }
                _state.AddReading(bpm, ibi);
                Readings++;
                return new Reply(null, false);
            }
            case "ping":
                return Ok(new JsonObject { ["type"] = "pong" });
            case "bye":
                return new Reply(null, true);
            default:
                return Error("unknown_type", $"Unknown message type '{type}'", close: false);
        }
    }

    static Reply Ok(JsonObject o) => new(o.ToJsonString(), false);

    static Reply Error(string code, string message, bool close) =>
        new(new JsonObject { ["type"] = "error", ["code"] = code, ["message"] = message }.ToJsonString(), close);

    static string? Str(JsonObject o, string key) =>
        o[key] is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    static bool TryInt(JsonNode? n, out int value)
    {
        value = 0;
        if (n is not JsonValue v) return false;
        if (v.TryGetValue<int>(out value)) return true;
        if (v.TryGetValue<double>(out var d) && double.IsFinite(d) && Math.Abs(d) < 100000) { value = (int)Math.Round(d); return true; }
        if (v.TryGetValue<long>(out var l) && l is > int.MinValue and < int.MaxValue) { value = (int)l; return true; }
        return false;
    }
}

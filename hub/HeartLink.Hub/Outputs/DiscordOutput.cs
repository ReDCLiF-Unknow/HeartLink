using System.Buffers.Binary;
using System.IO.Pipes;
using System.Text;
using System.Text.Json.Nodes;
using HeartLink.Core;

namespace HeartLink.Hub.Outputs;

/// <summary>
/// Sets your Discord status (Rich Presence) through the Discord desktop app's local IPC pipe
/// (\\.\pipe\discord-ipc-0). Needs only a free Application ID from the Discord Developer Portal.
/// Discord allows about 5 updates per 20 s, so the status updates every 15 s by default.
/// </summary>
public sealed class DiscordOutput : IOutput
{
    const int OpHandshake = 0, OpFrame = 1, OpClose = 2;

    readonly CancellationTokenSource _cts = new();
    readonly Task _loop;
    volatile AppConfig _config = new();
    volatile HeartSnapshot? _snap;
    readonly long _pid = Environment.ProcessId;

    NamedPipeClientStream? _pipe;
    string? _connectedId;
    DateTime? _liveSince;

    public DiscordOutput() => _loop = Task.Run(Loop);

    public string Name => "Discord";
    public string Status { get; private set; } = "Starting";
    public OutputHealth Health { get; private set; } = OutputHealth.Idle;
    public string? LastActivityText { get; private set; }

    public void Apply(AppConfig config) => _config = config;
    public void Tick(HeartSnapshot snapshot) => _snap = snapshot;
    public void OnBeat(BeatInfo beat, HeartSnapshot snapshot) { }

    async Task Loop()
    {
        var ct = _cts.Token;
        DateTime lastUpdate = DateTime.MinValue;
        string? lastSent = null;

        while (!ct.IsCancellationRequested)
        {
            try
            {
                var c = _config;
                if (!c.DiscordEnabled)
                {
                    await DisconnectAsync(clear: true);
                    Set("Off", OutputHealth.Off);
                    await Task.Delay(1000, ct);
                    continue;
                }
                if (!ulong.TryParse(c.DiscordClientId, out _))
                {
                    await DisconnectAsync(clear: true);
                    Set("Add your Application ID in Settings", OutputHealth.Problem);
                    await Task.Delay(1000, ct);
                    continue;
                }
                if (_pipe == null || _connectedId != c.DiscordClientId)
                {
                    await DisconnectAsync(clear: true);
                    var error = await ConnectAsync(c.DiscordClientId, ct);
                    if (error != null)
                    {
                        Set(error, OutputHealth.Problem);
                        await Task.Delay(10_000, ct);
                        continue;
                    }
                    lastSent = null;
                    lastUpdate = DateTime.MinValue;
                }

                var s = _snap;
                bool live = s?.IsLive == true;
                if (live) _liveSince ??= DateTime.UtcNow;
                else _liveSince = null;

                var now = DateTime.UtcNow;
                if ((now - lastUpdate).TotalSeconds >= c.DiscordUpdateSec)
                {
                    var activity = live ? BuildActivity(c, s!) : null;
                    var key = activity?.ToJsonString() ?? "null";
                    if (key != lastSent)
                    {
                        await SetActivityAsync(activity, ct);
                        lastSent = key;
                        lastUpdate = now;
                        LastActivityText = activity == null ? null : $"{activity["details"]} | {activity["state"]}";
                    }
                }

                Set(live ? $"Showing {s!.Bpm} BPM · updates every {c.DiscordUpdateSec} s" : "Connected · waiting for heart rate",
                    live ? OutputHealth.Ok : OutputHealth.Idle);
                await Task.Delay(500, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { break; }
            catch (Exception ex)
            {
                Log.Write($"Discord: {ex.Message}");
                await DisconnectAsync(clear: false);
                Set("Lost connection to Discord, retrying", OutputHealth.Problem);
                try { await Task.Delay(5000, ct); } catch { break; }
            }
        }
    }

    JsonObject BuildActivity(AppConfig c, HeartSnapshot s)
    {
        var game = GameDetector.VrChatRunning ? "in VRChat" : "";
        var activity = new JsonObject();
        var details = Limit(TextTemplate.Fill(c.DiscordDetails, s, game));
        var state = Limit(TextTemplate.Fill(c.DiscordState, s, game));
        if (details != null) activity["details"] = details;
        if (state != null) activity["state"] = state;
        if (_liveSince is DateTime since)
            activity["timestamps"] = new JsonObject { ["start"] = new DateTimeOffset(since).ToUnixTimeSeconds() };
        if (!string.IsNullOrWhiteSpace(c.DiscordImageKey))
            activity["assets"] = new JsonObject { ["large_image"] = c.DiscordImageKey.Trim(), ["large_text"] = $"{s.Bpm} BPM · HeartLink" };
        activity["instance"] = false;
        return activity;
    }

    // Discord rejects texts shorter than 2 or longer than 128 characters.
    static string? Limit(string text) => text.Length < 2 ? null : text.Length > 128 ? text[..128] : text;

    async Task<string?> ConnectAsync(string clientId, CancellationToken ct)
    {
        for (int i = 0; i < 10; i++)
        {
            var pipe = new NamedPipeClientStream(".", $"discord-ipc-{i}", PipeDirection.InOut, PipeOptions.Asynchronous);
            try
            {
                await pipe.ConnectAsync(200, ct);
            }
            catch (Exception ex) when (ex is TimeoutException or IOException)
            {
                pipe.Dispose();
                continue;
            }

            try
            {
                await WriteFrameAsync(pipe, OpHandshake, new JsonObject { ["v"] = 1, ["client_id"] = clientId }, ct);
                var (op, body) = await ReadFrameAsync(pipe, ct);
                if (op == OpFrame && body?["evt"]?.GetValue<string>() == "READY")
                {
                    _pipe = pipe;
                    _connectedId = clientId;
                    Log.Write($"Discord connected on discord-ipc-{i}");
                    return null;
                }
                pipe.Dispose();
                var msg = body?["message"]?.GetValue<string>();
                Log.Write($"Discord refused the handshake: {body?.ToJsonString()}");
                return op == OpClose ? $"Discord rejected the Application ID{(msg != null ? $" ({msg})" : "")}" : "Unexpected reply from Discord";
            }
            catch (Exception ex) when (ex is IOException or TimeoutException or OperationCanceledException && !ct.IsCancellationRequested)
            {
                pipe.Dispose();
            }
        }
        return "Discord app not running (retrying)";
    }

    async Task SetActivityAsync(JsonObject? activity, CancellationToken ct)
    {
        var pipe = _pipe ?? throw new IOException("Not connected");
        var payload = new JsonObject
        {
            ["cmd"] = "SET_ACTIVITY",
            ["args"] = new JsonObject { ["pid"] = _pid, ["activity"] = activity },
            ["nonce"] = Guid.NewGuid().ToString(),
        };
        await WriteFrameAsync(pipe, OpFrame, payload, ct);
        var (op, body) = await ReadFrameAsync(pipe, ct);
        if (op == OpClose) throw new IOException($"Discord closed the connection: {body?.ToJsonString()}");
        if (body?["evt"]?.GetValue<string>() == "ERROR")
            Log.Write($"Discord rejected the status: {body.ToJsonString()}");
    }

    static async Task WriteFrameAsync(Stream pipe, int op, JsonObject payload, CancellationToken ct)
    {
        var json = Encoding.UTF8.GetBytes(payload.ToJsonString());
        var frame = new byte[8 + json.Length];
        BinaryPrimitives.WriteInt32LittleEndian(frame, op);
        BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(4), json.Length);
        json.CopyTo(frame, 8);
        await pipe.WriteAsync(frame, ct);
        await pipe.FlushAsync(ct);
    }

    static async Task<(int op, JsonNode? body)> ReadFrameAsync(Stream pipe, CancellationToken outer)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(outer);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        var header = new byte[8];
        await pipe.ReadExactlyAsync(header, timeout.Token);
        int op = BinaryPrimitives.ReadInt32LittleEndian(header);
        int len = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(4));
        if (len < 0 || len > 1 << 20) throw new IOException("Bad frame from Discord");
        var body = new byte[len];
        await pipe.ReadExactlyAsync(body, timeout.Token);
        return (op, len == 0 ? null : JsonNode.Parse(body));
    }

    async Task DisconnectAsync(bool clear)
    {
        var pipe = _pipe;
        if (pipe == null) return;
        _pipe = null;
        _connectedId = null;
        if (clear)
        {
            try
            {
                using var cts = new CancellationTokenSource(1500);
                _pipe = pipe;
                await SetActivityAsync(null, cts.Token);
            }
            catch { }
            finally { _pipe = null; }
        }
        pipe.Dispose();
    }

    void Set(string status, OutputHealth health)
    {
        Status = status;
        Health = health;
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { _loop.Wait(1000); } catch { }
        try { DisconnectAsync(clear: true).Wait(2000); } catch { }
    }
}

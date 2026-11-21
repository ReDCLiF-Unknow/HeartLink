using System.Text.Json.Nodes;
using HeartLink.Core;
using HeartLink.Hub.Outputs;

namespace HeartLink.Hub;

/// <summary>
/// Owns everything that is not UI: the receiver, the heart state, the beat clock and the outputs.
/// The hub is the only program that talks to VRChat, so all outputs run side by side without port fights.
/// The heartbeat sound itself is played by the avatar, triggered by the beat toggle/pulse parameters.
/// </summary>
public sealed class HubEngine : IAsyncDisposable
{
    readonly System.Threading.Timer _tick;
    readonly DateTime _startedUtc = DateTime.UtcNow;

    public AppConfig Config { get; private set; }
    public HeartState State { get; } = new();
    public PairingManager Pairing { get; }
    public BeatClock Clock { get; }
    public Receiver Receiver { get; }
    public Discovery Discovery { get; }
    public VrcOutput Vrc { get; } = new();
    public DiscordOutput Discord { get; } = new();
    public IReadOnlyList<IOutput> Outputs { get; }

    /// <summary>Raised on the beat clock thread for every beat.</summary>
    public event Action<BeatInfo>? Beat;

    HubEngine(AppConfig config)
    {
        Config = config;
        Pairing = new PairingManager(config.PairedDevices);
        Pairing.DevicesChanged += () => Config.Save();
        Clock = new BeatClock(State) { UseIbi = config.UseIbi };
        Receiver = new Receiver(State, Pairing, StatusJson);
        Discovery = new Discovery(config.Port);
        Outputs = [Vrc, Discord];
        foreach (var o in Outputs) o.Apply(config);

        Clock.Beat += b =>
        {
            var s = State.Snapshot();
            foreach (var o in Outputs) o.OnBeat(b, s);
            Beat?.Invoke(b);
        };
        _tick = new System.Threading.Timer(_ => Tick(), null, 250, 250);
    }

    public static async Task<HubEngine> StartAsync(AppConfig config)
    {
        var engine = new HubEngine(config);
        await engine.Receiver.StartAsync(config.Port);
        return engine;
    }

    int _ticking;
    void Tick()
    {
        if (Interlocked.Exchange(ref _ticking, 1) == 1) return; // never overlap
        try
        {
            var s = State.Snapshot();
            foreach (var o in Outputs)
            {
                try { o.Tick(s); }
                catch (Exception ex) { Log.Write($"{o.Name} tick failed: {ex}"); }
            }
        }
        finally { Volatile.Write(ref _ticking, 0); }
    }

    /// <summary>Applies and saves new settings (called from the Settings window).</summary>
    public void ApplyConfig(AppConfig config)
    {
        config.Normalized();
        config.PairedDevices = Config.PairedDevices;
        Config = config;
        Clock.UseIbi = config.UseIbi;
        foreach (var o in Outputs) o.Apply(config);
        config.Save();
    }

    public string StatusJson()
    {
        var s = State.Snapshot();
        var o = new JsonObject
        {
            ["status"] = s.Status.ToString(),
            ["bpm"] = s.Bpm,
            ["smoothedBpm"] = Math.Round(s.SmoothedBpm, 1),
            ["min"] = s.SessionMin,
            ["max"] = s.SessionMax,
            ["readings"] = s.ReadingCount,
            ["device"] = s.DeviceName,
            ["watchConnections"] = s.WatchConnections,
            ["hasIbi"] = s.HasIbi,
            ["beats"] = Clock.BeatCount,
            ["beatIntervalMs"] = Math.Round(Clock.CurrentIntervalMs, 1),
            ["lastBeatFromIbi"] = Clock.LastBeatFromIbi,
            ["pairedDevices"] = Pairing.Devices.Count,
            ["receiverError"] = Receiver.Error,
            ["uptimeSec"] = (int)(DateTime.UtcNow - _startedUtc).TotalSeconds,
            ["vrchat"] = new JsonObject { ["status"] = Vrc.Status, ["packets"] = Vrc.PacketsSent, ["chatbox"] = Vrc.LastChatboxText },
            ["discord"] = new JsonObject { ["status"] = Discord.Status, ["activity"] = Discord.LastActivityText },
        };
        return o.ToJsonString();
    }

    public async ValueTask DisposeAsync()
    {
        await _tick.DisposeAsync();
        Clock.Dispose();
        Discovery.Dispose();
        await Receiver.DisposeAsync();
        foreach (var o in Outputs)
        {
            try { o.Dispose(); } catch { }
        }
        Config.Save();
    }
}

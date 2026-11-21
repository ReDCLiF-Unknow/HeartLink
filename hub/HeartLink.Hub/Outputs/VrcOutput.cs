using System.Net;
using System.Net.Sockets;
using HeartLink.Core;

namespace HeartLink.Hub.Outputs;

/// <summary>
/// Sends the heart rate to VRChat over OSC (UDP, 127.0.0.1:9000 by default):
/// the chatbox text and avatar parameters, including a beat toggle/pulse on every beat.
/// Sending to UDP 9000 never conflicts with other OSC apps; only listening on 9001 would.
/// </summary>
public sealed class VrcOutput : IOutput
{
    public enum ParamKind { Int, Float01, Float11, Ones, Tens, Hundreds, Connected, Toggle, Pulse }
    public readonly record struct AvatarParam(string Name, ParamKind Kind)
    {
        public string Address => "/avatar/parameters/" + Name;
    }

    readonly UdpClient _udp = new(AddressFamily.InterNetwork);
    volatile AppConfig _config = new();
    volatile IPEndPoint? _endpoint;
    volatile AvatarParam[] _params = [];
    string? _endpointError;

    long _lastReadingSent = -1;
    bool? _lastLive;
    DateTime _lastChatbox = DateTime.MinValue;
    bool _chatboxCleared = true;
    bool _toggle;
    long _packets;
    string? _sendError;

    public string Name => "VRChat";
    public string Status { get; private set; } = "Starting";
    public OutputHealth Health { get; private set; } = OutputHealth.Idle;
    public long PacketsSent => Interlocked.Read(ref _packets);
    public string LastChatboxText { get; private set; } = "";

    public void Apply(AppConfig config)
    {
        _config = config;
        _params = ParseParams(config.AvatarParams, out _);
        _endpointError = null;
        try
        {
            var ip = IPAddress.TryParse(config.VrcHost, out var parsed)
                ? parsed
                : Dns.GetHostAddresses(config.VrcHost).First(a => a.AddressFamily == AddressFamily.InterNetwork);
            _endpoint = new IPEndPoint(ip, config.VrcPort);
        }
        catch
        {
            _endpoint = null;
            _endpointError = $"Unknown OSC host '{config.VrcHost}'";
        }
        _lastReadingSent = -1; // resend everything with the new settings
        _lastLive = null;
    }

    public static AvatarParam[] ParseParams(IEnumerable<string>? lines, out List<string> errors)
    {
        errors = new List<string>();
        var list = new List<AvatarParam>();
        foreach (var raw in lines ?? [])
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            var parts = line.Split('=', 2, StringSplitOptions.TrimEntries);
            if (parts.Length != 2 || parts[0].Length == 0 || !Enum.TryParse<ParamKind>(parts[1], true, out var kind))
            {
                errors.Add(line);
                continue;
            }
            list.Add(new AvatarParam(parts[0], kind));
        }
        return list.ToArray();
    }

    public void Tick(HeartSnapshot s)
    {
        var c = _config;
        if (!c.VrcEnabled)
        {
            Set("Off", OutputHealth.Off);
            return;
        }
        if (_endpoint == null)
        {
            Set(_endpointError ?? "No OSC address", OutputHealth.Problem);
            return;
        }

        bool live = s.IsLive;
        if (c.AvatarParamsEnabled)
        {
            if (live && s.ReadingCount != _lastReadingSent)
            {
                SendValues(s.Bpm, connected: true);
                _lastReadingSent = s.ReadingCount;
            }
            else if (!live && _lastLive != false)
            {
                SendValues(0, connected: false);
            }
        }
        _lastLive = live;

        if (c.ChatboxEnabled)
        {
            var now = DateTime.UtcNow;
            if (live && (now - _lastChatbox).TotalSeconds >= c.ChatboxIntervalSec)
            {
                LastChatboxText = TextTemplate.Fill(c.ChatboxFormat, s);
                Send(Osc.Message("/chatbox/input", LastChatboxText, true, false)); // send now, no notification sound
                _lastChatbox = now;
                _chatboxCleared = false;
            }
            else if (!live && !_chatboxCleared && c.ChatboxClearWhenLost)
            {
                Send(Osc.Message("/chatbox/input", "", true, false));
                LastChatboxText = "";
                _chatboxCleared = true;
            }
        }

        if (_sendError != null) Set(_sendError, OutputHealth.Problem);
        else if (!live) Set(c.ChatboxEnabled || c.AvatarParamsEnabled ? "Waiting for heart rate" : "Chatbox and avatar parameters are both off", OutputHealth.Idle);
        else
        {
            var what = (c.ChatboxEnabled, c.AvatarParamsEnabled) switch
            {
                (true, true) => "chatbox + avatar",
                (true, false) => "chatbox",
                (false, true) => "avatar parameters",
                _ => "nothing (both off)",
            };
            Set(GameDetector.VrChatRunning ? $"Sending {what}" : $"Sending {what} · VRChat not running",
                GameDetector.VrChatRunning ? OutputHealth.Ok : OutputHealth.Idle);
        }
    }

    public void OnBeat(BeatInfo beat, HeartSnapshot s)
    {
        var c = _config;
        if (!c.VrcEnabled || !c.AvatarParamsEnabled || _endpoint == null) return;
        _toggle = !_toggle;
        bool anyPulse = false;
        foreach (var p in _params)
        {
            if (p.Kind == ParamKind.Toggle) Send(Osc.Message(p.Address, _toggle));
            else if (p.Kind == ParamKind.Pulse) { Send(Osc.Message(p.Address, true)); anyPulse = true; }
        }
        if (anyPulse)
        {
            var pulses = _params.Where(p => p.Kind == ParamKind.Pulse).ToArray();
            _ = Task.Delay(100).ContinueWith(_ =>
            {
                foreach (var p in pulses) Send(Osc.Message(p.Address, false));
            });
        }
    }

    void SendValues(int bpm, bool connected)
    {
        foreach (var p in _params)
        {
            object? value = p.Kind switch
            {
                ParamKind.Int => Math.Clamp(bpm, 0, 255),
                ParamKind.Float01 => Math.Clamp(bpm / 255f, 0f, 1f),
                ParamKind.Float11 => Math.Clamp(bpm / 255f * 2f - 1f, -1f, 1f),
                ParamKind.Ones => bpm % 10,
                ParamKind.Tens => bpm / 10 % 10,
                ParamKind.Hundreds => bpm / 100 % 10,
                ParamKind.Connected => connected,
                _ => null, // toggle and pulse are sent on beats
            };
            if (value != null) Send(Osc.Message(p.Address, value));
        }
    }

    void Send(byte[] packet)
    {
        var ep = _endpoint;
        if (ep == null) return;
        try
        {
            _udp.Send(packet, packet.Length, ep);
            Interlocked.Increment(ref _packets);
            _sendError = null;
        }
        catch (SocketException ex) when (ex.SocketErrorCode == SocketError.ConnectionReset)
        {
            // ICMP "port unreachable" from an earlier packet: VRChat simply isn't listening yet.
        }
        catch (Exception ex) { _sendError = $"OSC send failed: {ex.Message}"; }
    }

    void Set(string status, OutputHealth health)
    {
        Status = status;
        Health = health;
    }

    public void Dispose()
    {
        try
        {
            if (_config.VrcEnabled && _config.ChatboxEnabled && !_chatboxCleared) Send(Osc.Message("/chatbox/input", "", true, false));
            if (_config.VrcEnabled && _config.AvatarParamsEnabled) SendValues(0, connected: false);
        }
        catch { }
        _udp.Dispose();
    }
}

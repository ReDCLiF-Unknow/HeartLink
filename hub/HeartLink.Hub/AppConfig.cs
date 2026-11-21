using System.ComponentModel;
using System.Text.Json;
using System.Text.Json.Serialization;
using HeartLink.Core;

namespace HeartLink.Hub;

/// <summary>All settings. Shown in the Settings window through a PropertyGrid, saved as JSON.</summary>
public sealed class AppConfig
{
    // ---- General ----
    [Category("1 General"), DisplayName("Watch port"), Description("WebSocket port the watch connects to. Restart HeartLink after changing it.")]
    public int Port { get; set; } = Protocol.DefaultPort;

    [Category("1 General"), DisplayName("Start with Windows")]
    public bool StartWithWindows { get; set; }

    [Category("1 General"), DisplayName("Start minimized to tray")]
    public bool StartMinimized { get; set; }

    [Category("1 General"), DisplayName("Close button hides to tray"), Description("When off, closing the window quits HeartLink.")]
    public bool CloseToTray { get; set; } = true;

    // ---- VRChat ----
    [Category("2 VRChat"), DisplayName("VRChat output on")]
    public bool VrcEnabled { get; set; } = true;

    [Category("2 VRChat"), DisplayName("OSC host")]
    public string VrcHost { get; set; } = "127.0.0.1";

    [Category("2 VRChat"), DisplayName("OSC port"), Description("VRChat listens on 9000.")]
    public int VrcPort { get; set; } = 9000;

    [Category("2 VRChat"), DisplayName("Chatbox on"), Description("Shows the heart rate in the chatbox above your head. Works with any avatar.")]
    public bool ChatboxEnabled { get; set; } = true;

    [Category("2 VRChat"), DisplayName("Chatbox text"), Description("Also editable in the main window. /heartrate = live heart rate, /min and /max = lowest and highest this session.")]
    public string ChatboxFormat { get; set; } = "❤ /heartrate bpm";

    [Category("2 VRChat"), DisplayName("Chatbox interval (s)"), Description("VRChat throttles the chatbox; 2 s or more is safe. Minimum 1.5.")]
    public double ChatboxIntervalSec { get; set; } = 2.0;

    [Category("2 VRChat"), DisplayName("Clear chatbox when signal is lost")]
    public bool ChatboxClearWhenLost { get; set; } = true;

    [Category("2 VRChat"), DisplayName("Avatar parameters on"), Description("Sends /avatar/parameters/... for heart rate avatars and prefabs.")]
    public bool AvatarParamsEnabled { get; set; } = true;

    [Category("2 VRChat"), DisplayName("Avatar parameters"),
     Description("One per line: Name=kind. Kinds: int (BPM), float01 (BPM/255), float11 (BPM/255 mapped to -1..1), " +
                 "ones, tens, hundreds (BPM digits), connected (bool), toggle (bool, flips each beat), pulse (bool, true for 100 ms on each beat). " +
                 "To trigger a heartbeat sound on the avatar, toggle is the safest: every beat is a change other players' clients see.")]
    public string[] AvatarParams { get; set; } = DefaultAvatarParams.ToArray();

    [Category("2 VRChat"), DisplayName("Follow real beats (IBI)"),
     Description("When the watch sends beat-to-beat timing, the beat toggle/pulse follows each real beat instead of a steady beat from the BPM.")]
    public bool UseIbi { get; set; } = true;

    public static readonly string[] DefaultAvatarParams =
    [
        "HeartRateInt=int",
        "HeartRateFloat=float11",
        "HeartRateFloat01=float01",
        "HeartBeatToggle=toggle",
        "isHRBeat=pulse",
        "isHRConnected=connected",
        "HR=int",
        "onesHR=ones",
        "tensHR=tens",
        "hundredsHR=hundreds",
    ];

    // ---- Discord ----
    [Category("3 Discord"), DisplayName("Discord status on")]
    public bool DiscordEnabled { get; set; }

    [Category("3 Discord"), DisplayName("Application ID"),
     Description("Create a free application at discord.com/developers/applications and paste its Application ID here. Its name is what Discord shows as \"Playing ...\".")]
    public string DiscordClientId { get; set; } = "";

    [Category("3 Discord"), DisplayName("Top line"), Description("/heartrate = live heart rate, /min, /max, /game.")]
    public string DiscordDetails { get; set; } = "❤ /heartrate BPM";

    [Category("3 Discord"), DisplayName("Second line"), Description("/game becomes \"in VRChat\" while VRChat is running.")]
    public string DiscordState { get; set; } = "/game";

    [Category("3 Discord"), DisplayName("Image"),
     Description("A https:// link to a picture, or the name of an image uploaded under Rich Presence > Art Assets in your Discord application. Leave empty for none.")]
    public string DiscordImageKey { get; set; } = DefaultDiscordImage;

    /// <summary>The HeartLink heart, served from the public repository, so no upload to Discord is needed.</summary>
    public const string DefaultDiscordImage = "https://raw.githubusercontent.com/ReDCLiF-Unknow/HeartLink/main/docs/heart.png";

    [Category("3 Discord"), DisplayName("Update every (s)"), Description("Discord allows about 5 updates per 20 s. Minimum 5.")]
    public int DiscordUpdateSec { get; set; } = 15;


    // ---- Not shown ----
    [Browsable(false)]
    public List<PairedDevice> PairedDevices { get; set; } = new();

    // ---------------------------------------------------------------------
    /// <summary>%APPDATA%\HeartLink, or the HEARTLINK_HOME environment variable (handy for testing).</summary>
    public static string Folder =>
        Environment.GetEnvironmentVariable("HEARTLINK_HOME") is { Length: > 0 } home
            ? home
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "HeartLink");
    static string FilePath => Path.Combine(Folder, "config.json");

    static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static AppConfig Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return (JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(FilePath), Json) ?? new AppConfig()).Normalized();
        }
        catch (Exception ex)
        {
            Log.Write($"Config could not be read, using defaults: {ex.Message}");
            try { File.Copy(FilePath, FilePath + ".broken", overwrite: true); } catch { }
        }
        return new AppConfig();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Folder);
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, Json));
            File.Move(tmp, FilePath, overwrite: true);
        }
        catch (Exception ex) { Log.Write($"Config could not be saved: {ex.Message}"); }
    }

    public AppConfig Clone()
    {
        var c = JsonSerializer.Deserialize<AppConfig>(JsonSerializer.Serialize(this, Json), Json)!;
        c.PairedDevices = PairedDevices; // shared list, owned by the pairing manager
        return c;
    }

    public AppConfig Normalized()
    {
        Port = Math.Clamp(Port, 1024, 65535);
        VrcPort = Math.Clamp(VrcPort, 1, 65535);
        ChatboxIntervalSec = Math.Clamp(ChatboxIntervalSec, 1.5, 60);
        DiscordUpdateSec = Math.Clamp(DiscordUpdateSec, 5, 300);
        AvatarParams ??= DefaultAvatarParams.ToArray();
        PairedDevices ??= new();
        ChatboxFormat ??= "";
        DiscordDetails ??= "";
        DiscordState ??= "";
        DiscordImageKey ??= "";
        if (DiscordImageKey == "heart") DiscordImageKey = DefaultDiscordImage; // old default needed an uploaded asset
        if (ChatboxFormat == "❤ {bpm} bpm") ChatboxFormat = "❤ /heartrate bpm"; // old defaults, same output
        if (DiscordDetails == "❤ {bpm} BPM") DiscordDetails = "❤ /heartrate BPM";
        if (DiscordState == "{game}") DiscordState = "/game";
        DiscordClientId = (DiscordClientId ?? "").Trim();
        VrcHost = string.IsNullOrWhiteSpace(VrcHost) ? "127.0.0.1" : VrcHost.Trim();
        return this;
    }
}

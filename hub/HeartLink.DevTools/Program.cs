using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Net;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;
using HeartLink.Core;

// HeartLink developer tools:
//   heartlink-dev fakewatch [--code 123456] [--host IP] [--port 8765] [--bpm 80] [--ibi] [--seconds N] [--discover] [--device NAME]
//   heartlink-dev oscdump [--port 9000] [--seconds N] [--quiet]
//   heartlink-dev icon <path.ico>

var cmd = args.FirstOrDefault() ?? "";
var opts = ParseOptions(args.Skip(1).ToArray());
try
{
    return cmd switch
    {
        "fakewatch" => await FakeWatch(opts),
        "oscdump" => await OscDump(opts),
        "icon" => MakeIcon(args.ElementAtOrDefault(1) ?? "heartlink.ico"),
        _ => Usage(),
    };
}
catch (Exception ex)
{
    Console.Error.WriteLine($"error: {ex.Message}");
    return 1;
}

static int Usage()
{
    Console.WriteLine("""
        HeartLink developer tools

          fakewatch   Pretends to be the watch: pairs with the hub and streams a simulated heart rate.
                        --code 123456   pairing code shown in the hub (needed the first time)
                        --host IP       hub address (default: find it with discovery, else 127.0.0.1)
                        --port 8765     hub port
                        --bpm 80        base heart rate (it drifts +-15 around this)
                        --ibi           also send beat-to-beat intervals
                        --seconds N     stop after N seconds (default: run until Ctrl+C)
                        --device NAME   device name to pair with (default "Fake Watch")
                        --forget        drop the saved token and pair again
          oscdump     Listens for OSC (what VRChat would receive) and prints it. VRChat must be closed.
                        --port 9000  --seconds N  --quiet (only print a summary)
          icon PATH   Writes the HeartLink heart icon (.ico)
        """);
    return 2;
}

static Dictionary<string, string> ParseOptions(string[] a)
{
    var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    for (int i = 0; i < a.Length; i++)
    {
        if (!a[i].StartsWith("--")) continue;
        var key = a[i][2..];
        d[key] = i + 1 < a.Length && !a[i + 1].StartsWith("--") ? a[++i] : "true";
    }
    return d;
}

static async Task<int> FakeWatch(Dictionary<string, string> o)
{
    var tokenFile = Path.Combine(Path.GetTempPath(), "heartlink-fakewatch-token.txt");
    if (o.ContainsKey("forget") && File.Exists(tokenFile)) File.Delete(tokenFile);
    int port = int.Parse(o.GetValueOrDefault("port", Protocol.DefaultPort.ToString()));
    string? host = o.GetValueOrDefault("host");
    if (host == null || o.ContainsKey("discover"))
    {
        var found = await Discover();
        if (found != null) { (host, port) = found.Value; Console.WriteLine($"Found hub at {host}:{port}"); }
        else { host ??= "127.0.0.1"; Console.WriteLine($"No hub answered discovery; trying {host}:{port}"); }
    }

    int baseBpm = int.Parse(o.GetValueOrDefault("bpm", "80"));
    bool sendIbi = o.ContainsKey("ibi");
    double seconds = double.Parse(o.GetValueOrDefault("seconds", "0"));
    var device = o.GetValueOrDefault("device", "Fake Watch");

    using var ws = new ClientWebSocket();
    await ws.ConnectAsync(new Uri($"ws://{host}:{port}{Protocol.WebSocketPath}"), CancellationToken.None);

    JsonObject hello;
    if (o.TryGetValue("code", out var code))
        hello = new JsonObject { ["type"] = "pair", ["code"] = code, ["device"] = device };
    else if (File.Exists(tokenFile))
        hello = new JsonObject { ["type"] = "hello", ["token"] = File.ReadAllText(tokenFile).Trim() };
    else
    {
        Console.Error.WriteLine("Not paired yet: pass --code with the 6-digit code shown in the HeartLink window.");
        return 1;
    }
    await Send(ws, hello);
    var reply = await Receive(ws);
    Console.WriteLine($"hub: {reply}");
    var node = JsonNode.Parse(reply ?? "{}");
    var type = node?["type"]?.GetValue<string>();
    if (type == "paired") File.WriteAllText(tokenFile, node!["token"]!.GetValue<string>());
    else if (type != "welcome") return 1;

    var rng = new Random();
    var sw = Stopwatch.StartNew();
    double beatClock = 0; // ms of simulated beats already emitted
    using var cts = new CancellationTokenSource();
    Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };
    _ = Task.Run(async () => { while (ws.State == WebSocketState.Open && await Receive(ws) is string r) Console.WriteLine($"hub: {r}"); });

    while (!cts.IsCancellationRequested && (seconds <= 0 || sw.Elapsed.TotalSeconds < seconds))
    {
        double t = sw.Elapsed.TotalSeconds;
        double bpmExact = baseBpm + 15 * Math.Sin(2 * Math.PI * t / 40) + (rng.NextDouble() - 0.5) * 3;
        int bpm = (int)Math.Round(bpmExact);
        var msg = new JsonObject { ["type"] = "hr", ["bpm"] = bpm, ["t"] = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() };
        if (sendIbi)
        {
            var ibis = new JsonArray();
            double nowMs = sw.Elapsed.TotalMilliseconds;
            while (beatClock < nowMs)
            {
                int ibi = (int)Math.Round(60000 / bpmExact * (1 + (rng.NextDouble() - 0.5) * 0.06));
                beatClock += ibi;
                ibis.Add(ibi);
            }
            msg["ibi"] = ibis;
        }
        await Send(ws, msg);
        Console.WriteLine($"sent {msg.ToJsonString()}");
        try { await Task.Delay(1000, cts.Token); } catch (OperationCanceledException) { }
    }

    if (ws.State == WebSocketState.Open)
    {
        await Send(ws, new JsonObject { ["type"] = "bye" });
        try { await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", CancellationToken.None); } catch { }
    }
    return 0;
}

static async Task<(string host, int port)?> Discover()
{
    using var udp = new UdpClient(AddressFamily.InterNetwork) { EnableBroadcast = true };
    udp.Client.Bind(new IPEndPoint(IPAddress.Any, 0));
    var req = Encoding.UTF8.GetBytes(Protocol.DiscoverRequest);
    await udp.SendAsync(req, new IPEndPoint(IPAddress.Broadcast, Protocol.DiscoveryPort));
    await udp.SendAsync(req, new IPEndPoint(IPAddress.Loopback, Protocol.DiscoveryPort));
    using var cts = new CancellationTokenSource(2000);
    try
    {
        var r = await udp.ReceiveAsync(cts.Token);
        var parts = Encoding.UTF8.GetString(r.Buffer).Split(' ', 3);
        if (parts.Length >= 2 && parts[0] == Protocol.DiscoverReplyPrefix && int.TryParse(parts[1], out int p))
        {
            Console.WriteLine($"Discovery reply from {r.RemoteEndPoint}: PC \"{(parts.Length > 2 ? parts[2] : "?")}\"");
            return (r.RemoteEndPoint.Address.ToString(), p);
        }
    }
    catch (OperationCanceledException) { }
    return null;
}

static async Task Send(ClientWebSocket ws, JsonObject o) =>
    await ws.SendAsync(Encoding.UTF8.GetBytes(o.ToJsonString()), WebSocketMessageType.Text, true, CancellationToken.None);

static async Task<string?> Receive(ClientWebSocket ws)
{
    var buf = new byte[8192];
    try
    {
        var r = await ws.ReceiveAsync(buf, CancellationToken.None);
        return r.MessageType == WebSocketMessageType.Close ? null : Encoding.UTF8.GetString(buf, 0, r.Count);
    }
    catch (WebSocketException) { return null; }
}

static async Task<int> OscDump(Dictionary<string, string> o)
{
    int port = int.Parse(o.GetValueOrDefault("port", "9000"));
    double seconds = double.Parse(o.GetValueOrDefault("seconds", "0"));
    bool quiet = o.ContainsKey("quiet");
    using var udp = new UdpClient(new IPEndPoint(IPAddress.Loopback, port));
    Console.WriteLine($"Listening for OSC on 127.0.0.1:{port}");
    var counts = new SortedDictionary<string, int>();
    var last = new Dictionary<string, string>();
    using var cts = seconds > 0 ? new CancellationTokenSource(TimeSpan.FromSeconds(seconds)) : new CancellationTokenSource();
    Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };
    var sw = Stopwatch.StartNew();
    while (!cts.IsCancellationRequested)
    {
        UdpReceiveResult r;
        try { r = await udp.ReceiveAsync(cts.Token); }
        catch (OperationCanceledException) { break; }
        if (!Osc.TryParse(r.Buffer, out var address, out var values)) { Console.WriteLine("(unparseable packet)"); continue; }
        var text = string.Join(", ", values.Select(v => v is string s ? $"\"{s}\"" : Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture)));
        counts[address] = counts.GetValueOrDefault(address) + 1;
        last[address] = text;
        if (!quiet) Console.WriteLine($"{sw.Elapsed.TotalSeconds,8:F3}  {address}  {text}");
    }
    Console.WriteLine("\nSummary (address: count, last value)");
    foreach (var (addr, n) in counts) Console.WriteLine($"  {addr}: {n}, last {last[addr]}");
    return 0;
}

static int MakeIcon(string path)
{
    int[] sizes = [16, 24, 32, 48, 64, 256];
    var images = new List<byte[]>();
    foreach (var size in sizes)
    {
        using var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float x = size * 0.06f, y = size * 0.1f, w = size * 0.88f, h = size * 0.8f;
            using var p = new GraphicsPath();
            p.AddBezier(x + w * 0.5f, y + h * 0.25f, x + w * 0.5f, y, x, y, x, y + h * 0.3f);
            p.AddBezier(x, y + h * 0.3f, x, y + h * 0.6f, x + w * 0.35f, y + h * 0.75f, x + w * 0.5f, y + h);
            p.AddBezier(x + w * 0.5f, y + h, x + w * 0.65f, y + h * 0.75f, x + w, y + h * 0.6f, x + w, y + h * 0.3f);
            p.AddBezier(x + w, y + h * 0.3f, x + w, y, x + w * 0.5f, y, x + w * 0.5f, y + h * 0.25f);
            p.CloseFigure();
            using var brush = new LinearGradientBrush(new RectangleF(0, 0, size, size), Color.FromArgb(0xFF, 0x6B, 0x86), Color.FromArgb(0xE0, 0x2A, 0x4E), 90f);
            g.FillPath(brush, p);
        }
        using var ms = new MemoryStream();
        bmp.Save(ms, ImageFormat.Png);
        images.Add(ms.ToArray());
    }

    using var f = File.Create(path);
    using var bw = new BinaryWriter(f);
    bw.Write((short)0); bw.Write((short)1); bw.Write((short)sizes.Length);
    int offset = 6 + 16 * sizes.Length;
    for (int i = 0; i < sizes.Length; i++)
    {
        bw.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
        bw.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
        bw.Write((byte)0); bw.Write((byte)0);
        bw.Write((short)1); bw.Write((short)32);
        bw.Write(images[i].Length);
        bw.Write(offset);
        offset += images[i].Length;
    }
    foreach (var img in images) bw.Write(img);
    Console.WriteLine($"Wrote {path}");
    return 0;
}

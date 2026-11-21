using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Net.WebSockets;
using System.Text;
using HeartLink.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace HeartLink.Hub;

/// <summary>
/// WebSocket server the watch connects to (ws://PC:8765/ws), plus a loopback-only /status page
/// for testing. Uses Kestrel, which ships with .NET, so no admin rights or URL reservations are needed.
/// </summary>
public sealed class Receiver : IAsyncDisposable
{
    const int MaxMessageBytes = 8 * 1024;
    static readonly TimeSpan AuthTimeout = TimeSpan.FromSeconds(15);

    readonly HeartState _state;
    readonly PairingManager _pairing;
    readonly Func<string> _statusJson;
    WebApplication? _app;
    int _sessions;

    public Receiver(HeartState state, PairingManager pairing, Func<string> statusJson)
    {
        _state = state;
        _pairing = pairing;
        _statusJson = statusJson;
    }

    public int Port { get; private set; }
    public string? Error { get; private set; }
    public int ActiveSessions => Volatile.Read(ref _sessions);

    public async Task StartAsync(int port)
    {
        Port = port;
        try
        {
            var builder = WebApplication.CreateSlimBuilder();
            builder.Logging.ClearProviders();
            builder.WebHost.ConfigureKestrel(k => k.ListenAnyIP(port));
            var app = builder.Build();
            app.UseWebSockets(new WebSocketOptions { KeepAliveInterval = TimeSpan.FromSeconds(10) });
            app.Map(Protocol.WebSocketPath, HandleWatch);
            app.MapGet("/status", (HttpContext ctx) =>
                IPAddress.IsLoopback(ctx.Connection.RemoteIpAddress ?? IPAddress.None)
                    ? Results.Text(_statusJson(), "application/json")
                    : Results.StatusCode(403));
            app.MapGet("/", () => Results.Text("HeartLink hub is running. Pair your watch from the HeartLink window.\n"));
            await app.StartAsync();
            _app = app;
            Error = null;
            Log.Write($"Receiver listening on port {port}");
        }
        catch (Exception ex)
        {
            Error = ex is IOException || ex.InnerException is SocketException
                ? $"Port {port} is already in use. Close the other program or change the port in Settings."
                : ex.Message;
            Log.Write($"Receiver failed to start: {ex}");
        }
    }

    async Task HandleWatch(HttpContext ctx)
    {
        if (!ctx.WebSockets.IsWebSocketRequest)
        {
            ctx.Response.StatusCode = 400;
            await ctx.Response.WriteAsync("WebSocket only");
            return;
        }

        using var ws = await ctx.WebSockets.AcceptWebSocketAsync();
        var remote = ctx.Connection.RemoteIpAddress?.ToString() ?? "?";
        var session = new WatchSession(_state, _pairing, Environment.MachineName);
        Interlocked.Increment(ref _sessions);
        bool counted = false;
        var buffer = new byte[MaxMessageBytes];
        Log.Write($"Watch connecting from {remote}");

        try
        {
            using var authCts = new CancellationTokenSource(AuthTimeout);
            using var preAuth = CancellationTokenSource.CreateLinkedTokenSource(ctx.RequestAborted, authCts.Token);
            while (ws.State == WebSocketState.Open)
            {
                var ct = session.Authenticated ? ctx.RequestAborted : preAuth.Token;
                var text = await ReceiveText(ws, buffer, ct);
                if (text == null) break;

                bool wasAuth = session.Authenticated;
                var reply = session.Handle(text);
                if (!wasAuth && session.Authenticated)
                {
                    counted = true;
                    _state.WatchConnected(session.DeviceName);
                    Log.Write($"Watch '{session.DeviceName}' authenticated from {remote}");
                }
                if (reply.Json != null)
                    await ws.SendAsync(Encoding.UTF8.GetBytes(reply.Json), WebSocketMessageType.Text, true, ctx.RequestAborted);
                if (reply.Close)
                {
                    if (reply.Json != null) Log.Write($"Closing {remote}: {reply.Json}");
                    await ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None);
                    break;
                }
            }
        }
        catch (OperationCanceledException) { Log.Write($"Watch at {remote} timed out or went away"); }
        catch (WebSocketException ex) { Log.Write($"Watch at {remote} dropped: {ex.Message}"); }
        catch (Exception ex) { Log.Write($"Watch session error ({remote}): {ex}"); }
        finally
        {
            Interlocked.Decrement(ref _sessions);
            if (counted) _state.WatchDisconnected();
            Log.Write($"Watch at {remote} disconnected after {session.Readings} readings");
        }
    }

    static async Task<string?> ReceiveText(WebSocket ws, byte[] buffer, CancellationToken ct)
    {
        int count = 0;
        while (true)
        {
            if (count >= buffer.Length) throw new WebSocketException("Message too large");
            var r = await ws.ReceiveAsync(new ArraySegment<byte>(buffer, count, buffer.Length - count), ct);
            if (r.MessageType == WebSocketMessageType.Close) return null;
            count += r.Count;
            if (r.EndOfMessage) break;
        }
        return Encoding.UTF8.GetString(buffer, 0, count);
    }

    public async ValueTask DisposeAsync()
    {
        if (_app != null)
        {
            try { using var cts = new CancellationTokenSource(2000); await _app.StopAsync(cts.Token); } catch { }
            await _app.DisposeAsync();
        }
    }
}

/// <summary>
/// Answers the watch's UDP broadcast "HEARTLINK?" on port 8766 with "HEARTLINK! &lt;port&gt; &lt;pc name&gt;",
/// so the watch can find the PC without typing an IP address.
/// </summary>
public sealed class Discovery : IDisposable
{
    readonly UdpClient? _udp;
    readonly CancellationTokenSource _cts = new();
    readonly int _wsPort;

    public string? Error { get; }

    public Discovery(int wsPort)
    {
        _wsPort = wsPort;
        try
        {
            _udp = new UdpClient(AddressFamily.InterNetwork);
            _udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            _udp.Client.Bind(new IPEndPoint(IPAddress.Any, Protocol.DiscoveryPort));
            _ = Task.Run(Loop);
        }
        catch (Exception ex)
        {
            Error = $"Auto-discovery is off (UDP {Protocol.DiscoveryPort} busy): enter the PC address on the watch.";
            Log.Write($"Discovery failed: {ex.Message}");
        }
    }

    async Task Loop()
    {
        var reply = Encoding.UTF8.GetBytes($"{Protocol.DiscoverReplyPrefix} {_wsPort} {Environment.MachineName}");
        while (!_cts.IsCancellationRequested)
        {
            try
            {
                var r = await _udp!.ReceiveAsync(_cts.Token);
                if (Encoding.UTF8.GetString(r.Buffer).Trim() == Protocol.DiscoverRequest)
                    await _udp.SendAsync(reply, r.RemoteEndPoint, _cts.Token);
            }
            catch (OperationCanceledException) { break; }
            catch (SocketException) { /* e.g. ICMP port unreachable from a previous reply; keep going */ }
            catch (ObjectDisposedException) { break; }
        }
    }

    public void Dispose()
    {
        _cts.Cancel();
        _udp?.Dispose();
    }
}

public static class NetInfo
{
    static readonly string[] VirtualHints = ["virtual", "vethernet", "hyper-v", "vmware", "vbox", "loopback", "tailscale", "zerotier", "wsl", "bluetooth"];

    /// <summary>The PC's LAN IPv4 addresses, the most likely home-network address first.</summary>
    public static List<string> LocalAddresses()
    {
        var result = new List<(string ip, int score)>();
        foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (ni.OperationalStatus != OperationalStatus.Up) continue;
            if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel) continue;
            var props = ni.GetIPProperties();
            bool hasGateway = props.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any));
            bool isVirtual = VirtualHints.Any(h => ni.Description.Contains(h, StringComparison.OrdinalIgnoreCase) || ni.Name.Contains(h, StringComparison.OrdinalIgnoreCase));
            foreach (var ua in props.UnicastAddresses)
            {
                if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                var ip = ua.Address.ToString();
                if (ip.StartsWith("169.254.")) continue;
                int score = (hasGateway ? 2 : 0) + (isVirtual ? 0 : 1) + (ip.StartsWith("192.168.") || ip.StartsWith("10.") ? 1 : 0);
                result.Add((ip, score));
            }
        }
        return result.OrderByDescending(r => r.score).Select(r => r.ip).Distinct().ToList();
    }
}

using System.Diagnostics;
using HeartLink.Core;

namespace HeartLink.Hub.Outputs;

public enum OutputHealth { Off, Idle, Ok, Problem }

/// <summary>One destination for the heart rate (VRChat, Discord).</summary>
public interface IOutput : IDisposable
{
    string Name { get; }
    string Status { get; }
    OutputHealth Health { get; }
    /// <summary>Called on the UI thread when settings change.</summary>
    void Apply(AppConfig config);
    /// <summary>Called about 4 times a second on a background thread.</summary>
    void Tick(HeartSnapshot snapshot);
    /// <summary>Called on the beat clock thread for every beat. Must be quick.</summary>
    void OnBeat(BeatInfo beat, HeartSnapshot snapshot);
}

/// <summary>Checks (at most every 5 s) whether VRChat is running.</summary>
public static class GameDetector
{
    static long _checkedAt = -10_000;
    static volatile bool _vrchat;

    public static bool VrChatRunning
    {
        get
        {
            long now = Environment.TickCount64;
            if (now - Interlocked.Read(ref _checkedAt) > 5000)
            {
                Interlocked.Exchange(ref _checkedAt, now);
                try
                {
                    var procs = Process.GetProcessesByName("VRChat");
                    _vrchat = procs.Length > 0;
                    foreach (var p in procs) p.Dispose();
                }
                catch { _vrchat = false; }
            }
            return _vrchat;
        }
    }
}

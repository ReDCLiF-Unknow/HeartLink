using System.Diagnostics;

namespace HeartLink.Core;

public readonly record struct BeatInfo(long Index, double IntervalMs, double Bpm, bool FromIbi);

/// <summary>
/// Runs on its own thread and raises <see cref="Beat"/> once per heartbeat while the signal is live.
/// Uses <see cref="BeatPlanner"/> for the timing; sleeps most of the gap and spins the last
/// couple of milliseconds so beats land within about a millisecond of the plan.
/// </summary>
public sealed class BeatClock : IDisposable
{
    readonly HeartState _state;
    readonly BeatPlanner _planner = new();
    readonly Thread _thread;
    volatile bool _running = true;
    long _beatCount;

    public BeatClock(HeartState state)
    {
        _state = state;
        _state.IbiReceived += _planner.AddIbi;
        _thread = new Thread(Run) { IsBackground = true, Name = "HeartLink beat clock", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
    }

    /// <summary>Raised on the beat clock thread. Handlers must return quickly.</summary>
    public event Action<BeatInfo>? Beat;

    public bool UseIbi { get => _planner.UseIbi; set => _planner.UseIbi = value; }
    public long BeatCount => Interlocked.Read(ref _beatCount);
    public double CurrentIntervalMs => _planner.CurrentInterval;
    public bool LastBeatFromIbi => _planner.LastFromIbi;

    void Run()
    {
        var sw = Stopwatch.StartNew();
        double next = -1;
        while (_running)
        {
            var snap = _state.Snapshot();
            if (!snap.IsLive || snap.SmoothedBpm <= 0)
            {
                if (next >= 0) _planner.Reset();
                next = -1;
                Thread.Sleep(50);
                continue;
            }

            double now = sw.Elapsed.TotalMilliseconds;
            if (next < 0) next = now + 30; // first beat right after the signal appears

            double wait = next - now;
            if (wait > 3)
            {
                Thread.Sleep((int)Math.Min(wait - 2, 50));
                continue; // re-check the signal at least every 50 ms
            }
            while (sw.Elapsed.TotalMilliseconds < next) Thread.SpinWait(40);

            double interval = _planner.NextInterval(snap.SmoothedBpm);
            next += interval;
            double after = sw.Elapsed.TotalMilliseconds;
            if (next < after) next = after + interval; // fell behind (PC stalled): don't fire a burst

            long index = Interlocked.Increment(ref _beatCount);
            var info = new BeatInfo(index, interval, snap.SmoothedBpm, _planner.LastFromIbi);
            var handlers = Beat;
            if (handlers == null) continue;
            foreach (Action<BeatInfo> h in handlers.GetInvocationList())
            {
                try { h(info); }
                catch (Exception ex) { Debug.WriteLine($"Beat handler failed: {ex}"); }
            }
        }
    }

    public void Dispose()
    {
        _running = false;
        _state.IbiReceived -= _planner.AddIbi;
        _thread.Join(500);
    }
}

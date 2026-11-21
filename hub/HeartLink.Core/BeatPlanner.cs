namespace HeartLink.Core;

/// <summary>
/// Decides how long to wait until the next beat. Pure logic, no timers, so it can be tested.
/// <list type="bullet">
/// <item>With IBI (beat-to-beat intervals from the watch): each real interval is played back in order,
/// so the rhythm follows the heart beat for beat.</item>
/// <item>Without IBI: a steady beat at 60 000 / BPM ms that glides towards a new tempo a step per beat.
/// The interval only changes at a beat, so a tempo change can never skip or double a beat.</item>
/// </list>
/// </summary>
public sealed class BeatPlanner
{
    /// <summary>How far one beat moves the interval towards the target tempo (0..1).</summary>
    public const double GlideFactor = 0.35;
    /// <summary>An IBI further than this from the BPM-based interval is treated as a sensor glitch.</summary>
    public const double IbiTolerance = 0.35;
    /// <summary>Queued IBIs above this are dropped (oldest first) so the delay cannot build up.</summary>
    public const int MaxQueuedIbi = 6;
    /// <summary>With more than this many queued, beats are played slightly faster to catch up.</summary>
    public const int CatchUpAbove = 3;

    readonly object _lock = new();
    readonly Queue<int> _ibi = new();
    double _interval;

    public bool UseIbi { get; set; } = true;

    /// <summary>The interval used for the last planned beat, in ms (0 before the first).</summary>
    public double CurrentInterval { get { lock (_lock) return _interval; } }

    /// <summary>True when the last interval came from a real IBI.</summary>
    public bool LastFromIbi { get; private set; }

    public int QueuedIbi { get { lock (_lock) return _ibi.Count; } }

    public void AddIbi(IEnumerable<int> intervalsMs)
    {
        lock (_lock)
        {
            foreach (var v in intervalsMs) _ibi.Enqueue(v);
            while (_ibi.Count > MaxQueuedIbi) _ibi.Dequeue();
        }
    }

    public void Reset()
    {
        lock (_lock)
        {
            _ibi.Clear();
            _interval = 0;
            LastFromIbi = false;
        }
    }

    /// <summary>Called at a beat: returns the time in ms until the following beat.</summary>
    public double NextInterval(double bpm)
    {
        bpm = Math.Clamp(bpm, HeartState.MinBpm, HeartState.MaxBpm);
        double target = 60000.0 / bpm;
        lock (_lock)
        {
            if (UseIbi)
            {
                while (_ibi.Count > 0)
                {
                    double ibi = _ibi.Dequeue();
                    if (Math.Abs(ibi - target) / target > IbiTolerance) continue; // glitch, skip it
                    if (_ibi.Count > CatchUpAbove) ibi *= 0.92;
                    _interval = ibi;
                    LastFromIbi = true;
                    return ibi;
                }
            }
            else
            {
                _ibi.Clear();
            }

            LastFromIbi = false;
            _interval = _interval <= 0 ? target : _interval + (target - _interval) * GlideFactor;
            return _interval;
        }
    }
}

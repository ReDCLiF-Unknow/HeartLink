namespace HeartLink.Core;

/// <summary>What the hub knows about the watch right now.</summary>
public enum SignalStatus
{
    /// <summary>No watch is connected and no recent data.</summary>
    NoWatch,
    /// <summary>A watch is connected but has not sent a heart rate yet.</summary>
    Waiting,
    /// <summary>Data arrived within the last few seconds.</summary>
    Live,
    /// <summary>Data stopped arriving (more than <see cref="HeartState.LostAfter"/> ago).</summary>
    Lost,
}

public readonly record struct HeartSample(DateTime Utc, int Bpm);

/// <summary>An immutable copy of the heart state, safe to read from any thread.</summary>
public sealed record HeartSnapshot(
    SignalStatus Status,
    int Bpm,
    double SmoothedBpm,
    int? SessionMin,
    int? SessionMax,
    long ReadingCount,
    DateTime LastDataUtc,
    string? DeviceName,
    int WatchConnections,
    bool HasIbi)
{
    public bool IsLive => Status == SignalStatus.Live;
}

/// <summary>
/// Keeps the current heart rate, a smoothed value and the connection status.
/// Every reading from the watch goes through <see cref="AddReading"/>, which rejects
/// out-of-range values and short spikes (wrist sensors glitch during fast arm movement).
/// </summary>
public sealed class HeartState
{
    /// <summary>
    /// No data for this long means the signal is lost. 8 s, because a watch saving battery may deliver
    /// its readings in batches every few seconds instead of once a second.
    /// </summary>
    public static readonly TimeSpan LostAfter = TimeSpan.FromSeconds(8);
    public static readonly TimeSpan HistoryLength = TimeSpan.FromSeconds(120);

    public const int MinBpm = 30;
    public const int MaxBpm = 240;
    /// <summary>A jump larger than this from the smoothed value is treated as a possible spike.</summary>
    public const int SpikeJump = 30;
    /// <summary>Two readings within this distance of each other confirm a real jump.</summary>
    public const int SpikeConfirmWindow = 12;
    const double SmoothingFactor = 0.35;

    readonly object _lock = new();
    readonly List<HeartSample> _history = new();
    readonly Func<DateTime> _now;

    int _bpm;
    double _smoothed;
    int? _min, _max;
    long _readings;
    DateTime _lastData = DateTime.MinValue;
    DateTime _lastConnect = DateTime.MinValue;
    string? _device;
    int _connections;
    int? _pendingSpike;
    DateTime _lastIbi = DateTime.MinValue;

    public HeartState(Func<DateTime>? utcNow = null) => _now = utcNow ?? (() => DateTime.UtcNow);

    /// <summary>Raised after a reading is accepted or the watch connects or disconnects.</summary>
    public event Action? Changed;

    /// <summary>Raised with the beat-to-beat intervals (ms) that came with a reading.</summary>
    public event Action<IReadOnlyList<int>>? IbiReceived;

    public void WatchConnected(string? deviceName)
    {
        lock (_lock)
        {
            _connections++;
            _lastConnect = _now();
            if (!string.IsNullOrWhiteSpace(deviceName)) _device = deviceName;
        }
        Changed?.Invoke();
    }

    public void WatchDisconnected()
    {
        lock (_lock) _connections = Math.Max(0, _connections - 1);
        Changed?.Invoke();
    }

    /// <summary>Adds one reading. Returns true if the BPM was accepted as the new value.</summary>
    public bool AddReading(int bpm, IReadOnlyList<int>? ibi = null)
    {
        bool accepted;
        List<int>? goodIbi = null;
        lock (_lock)
        {
            var now = _now();
            if (bpm < MinBpm || bpm > MaxBpm) return false;

            bool wasLive = StatusLocked(now) == SignalStatus.Live;
            // Any plausible reading proves the watch is still talking.
            _lastData = now;

            if (wasLive && _readings > 0 && Math.Abs(bpm - _smoothed) > SpikeJump)
            {
                // Hold a sudden jump until a second reading confirms it.
                if (_pendingSpike is int p && Math.Abs(bpm - p) <= SpikeConfirmWindow)
                {
                    _pendingSpike = null;
                    accepted = Accept(bpm, now, resetSmoothing: true); // real change: follow it at once
                }
                else
                {
                    _pendingSpike = bpm;
                    accepted = false;
                }
            }
            else
            {
                _pendingSpike = null;
                accepted = Accept(bpm, now, resetSmoothing: !wasLive || _readings == 0);
            }

            if (accepted && ibi is { Count: > 0 })
            {
                goodIbi = ibi.Where(v => v >= 250 && v <= 2000).ToList();
                if (goodIbi.Count == 0) goodIbi = null;
                else _lastIbi = now;
            }
        }

        if (goodIbi != null) IbiReceived?.Invoke(goodIbi);
        if (accepted) Changed?.Invoke();
        return accepted;
    }

    bool Accept(int bpm, DateTime now, bool resetSmoothing)
    {
        _bpm = bpm;
        _smoothed = resetSmoothing ? bpm : _smoothed + (bpm - _smoothed) * SmoothingFactor;
        _readings++;
        _min = _min is int mn ? Math.Min(mn, bpm) : bpm;
        _max = _max is int mx ? Math.Max(mx, bpm) : bpm;
        _history.Add(new HeartSample(now, bpm));
        var cutoff = now - HistoryLength;
        int drop = 0;
        while (drop < _history.Count && _history[drop].Utc < cutoff) drop++;
        if (drop > 0) _history.RemoveRange(0, drop);
        return true;
    }

    SignalStatus StatusLocked(DateTime now)
    {
        if (_lastData != DateTime.MinValue && now - _lastData < LostAfter) return SignalStatus.Live;
        if (_connections > 0) return _lastData < _lastConnect ? SignalStatus.Waiting : SignalStatus.Lost;
        return SignalStatus.NoWatch;
    }

    public SignalStatus Status { get { lock (_lock) return StatusLocked(_now()); } }

    public HeartSnapshot Snapshot()
    {
        lock (_lock)
        {
            var now = _now();
            return new HeartSnapshot(StatusLocked(now), _bpm, _smoothed, _min, _max, _readings,
                _lastData, _device, _connections, now - _lastIbi < TimeSpan.FromSeconds(10));
        }
    }

    /// <summary>Readings from the last <paramref name="span"/>, oldest first.</summary>
    public HeartSample[] History(TimeSpan span)
    {
        lock (_lock)
        {
            var cutoff = _now() - span;
            return _history.Where(h => h.Utc >= cutoff).ToArray();
        }
    }

    public void ResetSession()
    {
        lock (_lock)
        {
            _min = _max = null;
            _history.Clear();
        }
        Changed?.Invoke();
    }
}

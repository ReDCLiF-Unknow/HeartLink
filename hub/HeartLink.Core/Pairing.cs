using System.Security.Cryptography;
using System.Text;

namespace HeartLink.Core;

public sealed class PairedDevice
{
    public string Name { get; set; } = "Watch";
    /// <summary>SHA-256 of the device token (hex). The token itself is only stored on the watch.</summary>
    public string TokenHash { get; set; } = "";
    public DateTime PairedUtc { get; set; }
    public DateTime? LastSeenUtc { get; set; }

    public override string ToString() => Name;
}

public enum PairResult { Ok, WrongCode, LockedOut }

/// <summary>
/// Pairing: the hub shows a 6-digit one-time code; a watch that sends the right code gets a long
/// random token, which it uses for every later connection. Only the token's hash is kept on the PC.
/// After <see cref="MaxFailures"/> wrong codes, pairing is locked for <see cref="LockoutTime"/>.
/// </summary>
public sealed class PairingManager
{
    public const int MaxFailures = 5;
    public static readonly TimeSpan LockoutTime = TimeSpan.FromSeconds(60);

    readonly object _lock = new();
    readonly List<PairedDevice> _devices;
    readonly Func<DateTime> _now;
    int _failures;
    DateTime _lockedUntil = DateTime.MinValue;

    public PairingManager(List<PairedDevice> devices, Func<DateTime>? utcNow = null)
    {
        _devices = devices;
        _now = utcNow ?? (() => DateTime.UtcNow);
        Code = NewCodeValue();
    }

    /// <summary>The current one-time pairing code (6 digits).</summary>
    public string Code { get; private set; }

    /// <summary>Raised when devices are added, removed or seen (so the config can be saved).</summary>
    public event Action? DevicesChanged;
    public event Action? CodeChanged;

    public IReadOnlyList<PairedDevice> Devices { get { lock (_lock) return _devices.ToList(); } }

    public bool IsLockedOut { get { lock (_lock) return _now() < _lockedUntil; } }

    public void NewCode()
    {
        lock (_lock) Code = NewCodeValue();
        CodeChanged?.Invoke();
    }

    static string NewCodeValue() => RandomNumberGenerator.GetInt32(0, 1_000_000).ToString("D6");

    public PairResult TryPair(string? code, string? deviceName, out string? token)
    {
        token = null;
        lock (_lock)
        {
            var now = _now();
            if (now < _lockedUntil) return PairResult.LockedOut;

            var given = Encoding.ASCII.GetBytes((code ?? "").Replace(" ", "").Replace("-", ""));
            var expected = Encoding.ASCII.GetBytes(Code);
            if (!CryptographicOperations.FixedTimeEquals(given, expected))
            {
                if (++_failures >= MaxFailures)
                {
                    _failures = 0;
                    _lockedUntil = now + LockoutTime;
                    return PairResult.LockedOut;
                }
                return PairResult.WrongCode;
            }

            _failures = 0;
            token = Convert.ToHexString(RandomNumberGenerator.GetBytes(24)).ToLowerInvariant();
            var name = string.IsNullOrWhiteSpace(deviceName) ? "Watch" : deviceName.Trim();
            if (name.Length > 40) name = name[..40];
            _devices.Add(new PairedDevice { Name = name, TokenHash = Hash(token), PairedUtc = now, LastSeenUtc = now });
            Code = NewCodeValue(); // one-time code
        }
        DevicesChanged?.Invoke();
        CodeChanged?.Invoke();
        return PairResult.Ok;
    }

    /// <summary>Returns the device that owns this token, or null.</summary>
    public PairedDevice? Validate(string? token)
    {
        if (string.IsNullOrEmpty(token) || token.Length > 128) return null;
        var hash = Encoding.ASCII.GetBytes(Hash(token));
        PairedDevice? found = null;
        lock (_lock)
        {
            foreach (var d in _devices)
            {
                if (CryptographicOperations.FixedTimeEquals(hash, Encoding.ASCII.GetBytes(d.TokenHash)))
                    found = d;
            }
            if (found != null) found.LastSeenUtc = _now();
        }
        if (found != null) DevicesChanged?.Invoke();
        return found;
    }

    public void Remove(PairedDevice device)
    {
        lock (_lock) _devices.Remove(device);
        DevicesChanged?.Invoke();
    }

    public static string Hash(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token))).ToLowerInvariant();
}

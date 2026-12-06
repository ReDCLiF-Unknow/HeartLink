using System.Text.Json.Nodes;
using HeartLink.Core;

namespace HeartLink.Tests;

sealed class FakeClock
{
    public DateTime Now = new(2026, 11, 21, 12, 0, 0, DateTimeKind.Utc);
    public void Advance(double seconds) => Now = Now.AddSeconds(seconds);
}

public class HeartStateTests
{
    readonly FakeClock _clock = new();
    HeartState NewState() => new(() => _clock.Now);

    [Fact]
    public void Starts_without_watch()
    {
        var s = NewState();
        Assert.Equal(SignalStatus.NoWatch, s.Status);
    }

    [Fact]
    public void Connected_watch_without_data_is_waiting_then_live()
    {
        var s = NewState();
        s.WatchConnected("Galaxy Watch8");
        Assert.Equal(SignalStatus.Waiting, s.Status);
        Assert.True(s.AddReading(72));
        var snap = s.Snapshot();
        Assert.Equal(SignalStatus.Live, snap.Status);
        Assert.Equal(72, snap.Bpm);
        Assert.Equal("Galaxy Watch8", snap.DeviceName);
    }

    [Fact]
    public void Signal_is_lost_after_eight_seconds_without_data()
    {
        var s = NewState();
        s.WatchConnected("w");
        s.AddReading(80);
        _clock.Advance(7.9);
        Assert.Equal(SignalStatus.Live, s.Status);
        _clock.Advance(0.2);
        Assert.Equal(SignalStatus.Lost, s.Status);
        s.WatchDisconnected();
        Assert.Equal(SignalStatus.NoWatch, s.Status);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(29)]
    [InlineData(241)]
    public void Rejects_impossible_values(int bpm)
    {
        var s = NewState();
        Assert.False(s.AddReading(bpm));
        Assert.Equal(0, s.Snapshot().ReadingCount);
    }

    [Fact]
    public void Single_spike_is_ignored_but_a_confirmed_jump_is_followed()
    {
        var s = NewState();
        s.AddReading(70);
        _clock.Advance(1);
        Assert.False(s.AddReading(150)); // one-off glitch
        Assert.Equal(70, s.Snapshot().Bpm);
        _clock.Advance(1);
        Assert.True(s.AddReading(72));   // back to normal
        _clock.Advance(1);
        Assert.False(s.AddReading(120)); // real jump, first reading held
        _clock.Advance(1);
        Assert.True(s.AddReading(124));  // confirmed
        var snap = s.Snapshot();
        Assert.Equal(124, snap.Bpm);
        Assert.Equal(124, snap.SmoothedBpm);
    }

    [Fact]
    public void Smoothing_moves_part_of_the_way()
    {
        var s = NewState();
        s.AddReading(80);
        _clock.Advance(1);
        s.AddReading(90);
        var snap = s.Snapshot();
        Assert.Equal(90, snap.Bpm);
        Assert.InRange(snap.SmoothedBpm, 83, 84);
    }

    [Fact]
    public void Tracks_session_min_max_and_history()
    {
        var s = NewState();
        foreach (var v in new[] { 70, 75, 68, 80 }) { s.AddReading(v); _clock.Advance(1); }
        var snap = s.Snapshot();
        Assert.Equal(68, snap.SessionMin);
        Assert.Equal(80, snap.SessionMax);
        Assert.Equal(4, s.History(TimeSpan.FromSeconds(60)).Length);
        Assert.Equal(2, s.History(TimeSpan.FromSeconds(2.5)).Length);
    }

    [Fact]
    public void Passes_valid_ibi_on()
    {
        var s = NewState();
        IReadOnlyList<int>? got = null;
        s.IbiReceived += v => got = v;
        s.AddReading(100, [600, 100, 610, 5000]);
        Assert.Equal([600, 610], got);
        Assert.True(s.Snapshot().HasIbi);
    }
}

public class BeatPlannerTests
{
    [Fact]
    public void Steady_beat_from_bpm()
    {
        var p = new BeatPlanner { UseIbi = false };
        Assert.Equal(1000, p.NextInterval(60), 3);
        Assert.Equal(1000, p.NextInterval(60), 3);
    }

    [Fact]
    public void Glides_to_a_new_tempo_without_jumping()
    {
        var p = new BeatPlanner { UseIbi = false };
        p.NextInterval(60);
        double prev = 1000;
        for (int i = 0; i < 12; i++)
        {
            double next = p.NextInterval(120);
            Assert.True(next < prev, "interval must shrink every beat");
            Assert.True(next > 500, "never overshoots the target");
            Assert.True(prev - next <= 0.35 * (prev - 500) + 0.001, "moves at most 35% of the gap per beat");
            prev = next;
        }
        Assert.InRange(prev, 500, 505);
    }

    [Fact]
    public void Plays_real_intervals_in_order()
    {
        var p = new BeatPlanner();
        p.AddIbi([600, 640, 620]);
        Assert.Equal(600, p.NextInterval(97));
        Assert.True(p.LastFromIbi);
        Assert.Equal(640, p.NextInterval(97));
        Assert.Equal(620, p.NextInterval(97));
        // queue empty: falls back to BPM, gliding from the last real interval
        double fallback = p.NextInterval(100);
        Assert.False(p.LastFromIbi);
        Assert.InRange(fallback, 600, 620);
    }

    [Fact]
    public void Skips_implausible_intervals()
    {
        var p = new BeatPlanner();
        p.AddIbi([1500, 610]); // 1500 ms is far from 100 BPM (600 ms)
        Assert.Equal(610, p.NextInterval(100));
    }

    [Fact]
    public void Bounded_queue_catches_up()
    {
        var p = new BeatPlanner();
        p.AddIbi(Enumerable.Repeat(600, 10));
        Assert.Equal(BeatPlanner.MaxQueuedIbi, p.QueuedIbi);
        Assert.True(p.NextInterval(100) < 600, "with a backlog, beats come slightly faster");
    }

    [Fact]
    public void Ibi_ignored_when_off()
    {
        var p = new BeatPlanner { UseIbi = false };
        p.AddIbi([700]);
        Assert.Equal(600, p.NextInterval(100), 3);
        Assert.False(p.LastFromIbi);
    }
}

public class OscTests
{
    [Fact]
    public void Encodes_int_message_exactly()
    {
        var bytes = Osc.Message("/a", 1);
        Assert.Equal(new byte[] { (byte)'/', (byte)'a', 0, 0, (byte)',', (byte)'i', 0, 0, 0, 0, 0, 1 }, bytes);
    }

    [Fact]
    public void Round_trips_chatbox_message()
    {
        var bytes = Osc.Message("/chatbox/input", "❤ 97 bpm", true, false);
        Assert.Equal(0, bytes.Length % 4);
        Assert.True(Osc.TryParse(bytes, out var addr, out var args));
        Assert.Equal("/chatbox/input", addr);
        Assert.Equal(["❤ 97 bpm", true, false], args);
    }

    [Fact]
    public void Round_trips_float_and_bool()
    {
        Assert.True(Osc.TryParse(Osc.Message("/avatar/parameters/HR", 0.5f, true), out _, out var args));
        Assert.Equal(0.5f, args[0]);
        Assert.Equal(true, args[1]);
    }

    [Fact]
    public void String_of_exact_multiple_of_four_gets_padding()
    {
        var bytes = Osc.Message("/abc"); // 4 chars -> 4 null bytes after it
        Assert.Equal(12, bytes.Length);
    }
}

public class PairingTests
{
    [Fact]
    public void Right_code_gives_a_token_that_validates_and_code_is_one_time()
    {
        var devices = new List<PairedDevice>();
        var p = new PairingManager(devices);
        var code = p.Code;
        Assert.Matches("^[0-9]{6}$", code);
        Assert.Equal(PairResult.Ok, p.TryPair(code, "Galaxy Watch8", out var token));
        Assert.NotNull(token);
        Assert.Single(devices);
        Assert.NotEqual(token, devices[0].TokenHash); // only the hash is stored
        Assert.Same(devices[0], p.Validate(token));
        Assert.Null(p.Validate("nope"));
        Assert.NotEqual(code, p.Code);
        Assert.Equal(PairResult.WrongCode, p.TryPair(code, "x", out _));
    }

    [Fact]
    public void Locks_out_after_five_wrong_codes()
    {
        var clock = new FakeClock();
        var p = new PairingManager(new List<PairedDevice>(), () => clock.Now);
        var wrong = p.Code == "000000" ? "111111" : "000000";
        for (int i = 0; i < 4; i++) Assert.Equal(PairResult.WrongCode, p.TryPair(wrong, "x", out _));
        Assert.Equal(PairResult.LockedOut, p.TryPair(wrong, "x", out _));
        Assert.Equal(PairResult.LockedOut, p.TryPair(p.Code, "x", out _)); // even the right code
        clock.Advance(61);
        Assert.Equal(PairResult.Ok, p.TryPair(p.Code, "x", out _));
    }

    [Fact]
    public void Accepts_code_with_spaces()
    {
        var p = new PairingManager(new List<PairedDevice>());
        var spaced = p.Code[..3] + " " + p.Code[3..];
        Assert.Equal(PairResult.Ok, p.TryPair(spaced, "x", out _));
    }
}

public class WatchSessionTests
{
    readonly HeartState _state = new();
    readonly PairingManager _pairing = new(new List<PairedDevice>());
    WatchSession NewSession() => new(_state, _pairing, "PC");

    static JsonNode Json(string? s) => JsonNode.Parse(s!)!;

    [Fact]
    public void Pair_then_stream()
    {
        var w = NewSession();
        var r = w.Handle($$"""{"type":"pair","code":"{{_pairing.Code}}","device":"Galaxy Watch8"}""");
        Assert.False(r.Close);
        Assert.Equal("paired", Json(r.Json)["type"]!.GetValue<string>());
        Assert.True(w.Authenticated);

        r = w.Handle("""{"type":"hr","bpm":97,"ibi":[612,618],"t":1763736000123}""");
        Assert.Null(r.Json);
        Assert.Equal(97, _state.Snapshot().Bpm);
    }

    [Fact]
    public void Concept_short_form_without_type_works_after_hello()
    {
        _pairing.TryPair(_pairing.Code, "w", out var token);
        var w = NewSession();
        var r = w.Handle($$"""{"type":"hello","token":"{{token}}"}""");
        Assert.Equal("welcome", Json(r.Json)["type"]!.GetValue<string>());
        w.Handle("""{"bpm": 97, "ibi": [612, 618], "t": 1763736000123}""");
        Assert.Equal(97, _state.Snapshot().Bpm);
    }

    [Fact]
    public void Data_before_auth_is_refused_and_closed()
    {
        var w = NewSession();
        var r = w.Handle("""{"type":"hr","bpm":97}""");
        Assert.True(r.Close);
        Assert.Equal("not_paired", Json(r.Json)["code"]!.GetValue<string>());
        Assert.Equal(0, _state.Snapshot().ReadingCount);
    }

    [Fact]
    public void Unknown_token_and_wrong_code_are_refused()
    {
        Assert.True(NewSession().Handle("""{"type":"hello","token":"abc"}""").Close);
        var r = NewSession().Handle("""{"type":"pair","code":"x","device":"w"}""");
        Assert.True(r.Close);
        Assert.Equal("wrong_code", Json(r.Json)["code"]!.GetValue<string>());
    }

    [Fact]
    public void Garbage_does_not_crash()
    {
        var w = NewSession();
        Assert.False(w.Handle("not json").Close);
        Assert.False(w.Handle("[1,2]").Close);
        Assert.False(w.Handle("""{"type":"zzz"}""").Close);
    }
}

public class TemplateTests
{
    [Fact]
    public void Fills_placeholders()
    {
        var snap = new HeartSnapshot(SignalStatus.Live, 97, 96, 60, 130, 5, DateTime.UtcNow, "w", 1, false);
        Assert.Equal("❤ 97 bpm (60-130)", TextTemplate.Fill("❤ {bpm} bpm ({min}-{max})", snap));
        Assert.Equal("in VRChat", TextTemplate.Fill("{game}", snap, "in VRChat"));
    }

    [Fact]
    public void Fills_slash_placeholders_case_insensitively()
    {
        var snap = new HeartSnapshot(SignalStatus.Live, 97, 96, 60, 130, 5, DateTime.UtcNow, "w", 1, false);
        Assert.Equal("Heart: 97 (low 60, high 130)", TextTemplate.Fill("Heart: /heartrate (low /min, high /max)", snap));
        Assert.Equal("97 bpm in VRChat", TextTemplate.Fill("/HeartRate bpm /game", snap, "in VRChat"));
        Assert.Equal("no placeholders", TextTemplate.Fill("no placeholders", snap));
    }
}

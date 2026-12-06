# HeartLink

Free, local heart rate streaming: a **Galaxy Watch8 app** measures your heart rate and sends it over home Wi-Fi to a
**PC hub**, which shows it in **VRChat** and in your **Discord status**, and tells your avatar exactly when each beat
happens, so the avatar can play its own heartbeat sound in time with your pulse.
No Pulsoid, HypeRate, account or cloud server. See [docs/HeartLink-concept.md](docs/HeartLink-concept.md) for the idea and
[docs/protocol.md](docs/protocol.md) for the wire format.

```
watch/   Wear OS app (Kotlin, Compose for Wear OS, Health Services)
hub/     PC hub (C# / .NET 10, WinForms)
  HeartLink.Core       heart state, beat clock, OSC, pairing, protocol (no UI, unit-tested)
  HeartLink.Hub        the Windows app: receiver, VRChat / Discord outputs, window + tray
  HeartLink.DevTools   fake watch, OSC monitor, icon generator
  HeartLink.Tests      xUnit tests
docs/
```

## Status

| Part | State |
| --- | --- |
| PC hub | Built and tested on this PC with a simulated watch: pairing, discovery, VRChat OSC incl. beat triggers (checked with an OSC listener), Discord IPC handshake, lost-signal handling. 29 unit tests pass. |
| Watch app | Built and running on a Galaxy Watch8 (Wear OS 6): pairing by discovery + code, live streaming with the screen off (raw sensor mode). |
| Tested for real | Real watch → hub → VRChat chatbox and Discord status. Not yet: an avatar reacting to the beat parameter. |

### Version 1 features (from the concept)

| Feature | Where |
| --- | --- |
| Live BPM watch → PC over Wi-Fi (WebSocket) | watch `HeartService`, hub `Receiver` |
| Pairing with code + token (and auto-discovery of the PC) | hub `PairingManager`, watch `HubApi` |
| VRChat chatbox BPM (`/chatbox/input`, every 2 s) | hub `VrcOutput` |
| VRChat avatar parameters + beat trigger (toggle/pulse) for the avatar's heartbeat sound | hub `VrcOutput`, `BeatClock` |
| Discord status (Rich Presence, every 15 s) | hub `DiscordOutput` |
| Lost signal after 8 s → outputs clear/hide | hub `HeartState` |
| Tray app, start with Windows | hub `MainForm`, `Autostart` |

Some "later" items are already in: the beat trigger follows **real beat intervals (IBI)** when the watch sends them,
the chatbox/Discord text has `/heartrate` `/min` `/max`, and there is a 60-second graph. Still to do: IBI on the watch
(Samsung Health Sensor SDK), QR pairing, OBS overlay, phone relay, Discord channel bot.

**Changed from the concept:** the hub does not play sound itself. The avatar plays the heartbeat, triggered by the hub's
beat parameter, so everyone near you hears it in 3D without any audio routing. Without IBI, the beat follows a steady
60 000 / BPM rhythm that glides to a new tempo and never skips or doubles a beat.

**Changed from the concept:** the hub is C#/.NET instead of Python, because .NET 10 is already installed here
and it ships as one small `.exe`. Same design: one hub feeds VRChat, Discord and audio, so nothing fights over ports.

---

## PC hub

### Run it

```powershell
dotnet run --project hub\HeartLink.Hub
```

or build the single-file app (needs the .NET 10 Desktop + ASP.NET Core runtimes, which this PC has):

```powershell
dotnet publish hub\HeartLink.Hub -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o dist
```

The result is `dist\HeartLink.exe`. Add `--self-contained true` for an exe that runs on PCs without .NET (it gets larger).

**First start:** Windows Firewall asks whether HeartLink may use the network. Allow **Private networks**, or the watch can't
connect. Settings and the log are in `%APPDATA%\HeartLink`.

### VRChat

1. In VRChat: Action menu → Options → OSC → **Enabled**.
2. The chatbox works on any avatar. Type its text in the **Chatbox text** box in the main window:
   `/heartrate` is the live heart rate, `/min` and `/max` the lowest and highest this session
   (e.g. `❤ /heartrate bpm (max /max)`). The line under the box previews what VRChat shows.
   Changes are saved as you type. For heart rate avatars and prefabs, HeartLink sends these by default (edit them in Settings → Avatar parameters):

| Parameter | Type | Value |
| --- | --- | --- |
| `HeartRateInt`, `HR` | int | BPM (0–255) |
| `HeartRateFloat` | float | BPM/255 mapped to −1…1 |
| `HeartRateFloat01` | float | BPM/255 (0…1) |
| `onesHR`, `tensHR`, `hundredsHR` | int | BPM digits |
| `isHRConnected` | bool | live signal |
| `HeartBeatToggle` | bool | flips on every beat |
| `isHRBeat` | bool | true for 100 ms on every beat |

These follow the names used by Pulsoid-style and HRtoVRChat-style prefabs. Check your avatar's parameter list. If it
uses other names, add a line like `MyHeartRate=int`.

**Heartbeat sound on the avatar:** make the avatar's animator play the sound whenever the beat parameter changes.
`HeartBeatToggle` (flips each beat) is the safest choice: other players' clients see every flip even though VRChat syncs
parameters only a few times a second, while a short `isHRBeat` pulse can be missed remotely. The parameter must be in
the avatar's Expression Parameters (synced) for others to hear it. The sound arrives a moment after your real beat
(optical sensor + Wi-Fi + VRChat sync), so it follows your rhythm but isn't medical-grade sync.

HeartLink only *sends* to port 9000. It doesn't listen on 9001, so it runs fine next to other OSC apps.

### Discord

1. Go to <https://discord.com/developers/applications> → **New Application** and name it what friends should see (e.g. "Heart rate").
2. Copy the **Application ID**, then in HeartLink go to Discord → **Set up** → paste it into *Application ID* → OK, and switch Discord on.

The Discord desktop app must be running. The status shows like "❤ 97 BPM · in VRChat" and updates about every 15 s
(Discord's limit). The heart picture comes from [docs/heart.png](docs/heart.png) in this repository through a web link,
so nothing needs uploading to Discord. Settings → *Image* takes any other `https://` picture link, or the name of an image
uploaded under Rich Presence → Art Assets. The texts use the same `/heartrate`, `/min`, `/max` placeholders, plus `/game`
("in VRChat" while VRChat runs).

---

## Watch app (Galaxy Watch8)

### One-time setup

1. Install **Android Studio** (free). It brings its own JDK and the Android SDK.
2. On the watch: Settings → About watch → Software → tap **Software version** 5× to unlock Developer options.
   Then Settings → Developer options → turn on **ADB debugging** and **Wireless debugging**.
3. Put the watch and PC on the **same Wi-Fi**.
4. In Android Studio: **Open** the `watch` folder. Let Gradle sync; if it offers to upgrade the Android Gradle Plugin, that's fine.
5. Pair the watch: Device Manager → **Pair Devices Using Wi-Fi** → use the pairing code shown under
   Wireless debugging → *Pair new device* on the watch.
6. Pick the watch in the device list and press **Run ▶**. HeartLink is now installed on the watch.

### Use

1. Start HeartLink on the PC. The window shows a 6-digit **pair code**.
2. On the watch, open HeartLink → **Pair with PC**. It finds your PC on its own; tap it.
   (No PC found? Use **Enter address** with the address shown in the PC window.)
3. Enter the code → "Paired". From then on, just press **Start**.
4. Allow the heart rate and notification permissions when asked.
5. On the watch, set battery use for HeartLink to **Unrestricted** (Settings → Apps → HeartLink → Battery), or Samsung may pause it.

While streaming, a notification and a watch-face indicator show the current BPM. You can turn the screen off.
By default the app reads the heart sensor directly (**Raw sensor mode**). Tested on a Galaxy Watch8 with Wear OS 6, this
keeps sending about one reading per second with the screen off. Health Services mode (Raw sensor mode off) paused
whenever the screen dimmed on that watch.

### Beat-to-beat timing (IBI), later

The hub already plays real beat intervals when it receives `ibi`. To send them from the watch, add Samsung's
**Health Sensor SDK** (download from Samsung Developers; it's an `.aar`, not on Maven) and read its heart rate tracker's
IBI list, then put it into the `hr` message in `HeartService.onBpm`. For personal use this works in Samsung's developer mode.
Publishing would need Samsung's approval.

---

## Developing

```powershell
dotnet test HeartLink.sln
```

Simulate a watch without the real one (shows what VRChat would receive):

```powershell
dotnet run --project hub\HeartLink.DevTools -- oscdump --seconds 30
```

```powershell
dotnet run --project hub\HeartLink.DevTools -- fakewatch --code 123456 --ibi
```

`fakewatch` finds the hub by broadcast, pairs with the code from the hub window, saves the token, and streams a drifting heart rate.
Later runs don't need `--code`. `http://127.0.0.1:8765/status` shows the hub's live state as JSON. Set the
`HEARTLINK_HOME` environment variable to use a separate settings folder for testing.

## Limits

- **Battery:** measured on a Galaxy Watch8, streaming drains about 10–12 % per hour (roughly 8 hours from full). Nearly
  all of it is the heart sensor's light running nonstop, not HeartLink's own work: letting the processor sleep between
  sensor batches (hidden `keepCpuAwake = false` option) left the watch's total drain unchanged and caused gaps of up to 14 s,
  so steady readings stay the default. Tap Stop when you don't need it.
- **Same network:** routers with "AP isolation" / "client isolation" (often guest networks) block the watch from reaching the PC.
- **Accuracy:** wrist sensors lose the beat during fast arm movement. The hub ignores single spikes and needs two readings to accept a big jump.
- **Sideloading:** the watch app is installed from Android Studio, not the Play Store.

# HeartLink — Live Heart Rate App Concept

*2026-11-21*

## Overview

HeartLink is a free, self-made app pair: a Galaxy Watch8 app measures heart rate live and sends it over home Wi-Fi to a PC app, which shows it in VRChat, in Discord, and plays a heartbeat sound in time with the real pulse.

Goals:

- **Free forever** – no Pulsoid, HypeRate or any paid account; no cloud server.
- **Local-first** – data goes watch → PC on your own network only; low lag and private.
- **One hub** – the PC app feeds VRChat, Discord and audio at the same time, so there is no port fight between tools.
- **Heartbeat sound** – a "thump" for each beat, following your real rhythm, which you and others can hear.

## How it works

```mermaid
flowchart LR
    W["Galaxy Watch8 app<br/>reads the heart sensor<br/>BPM + beat timing (IBI)<br/>about 1 reading / sec"]
    subgraph HUB["PC hub app"]
        R["Receiver<br/>checks the pairing token"] --> S["Heart state<br/>BPM, smoothing, status"]
        S --> C["Beat clock<br/>predicts the next beat"]
    end
    W -- "home Wi-Fi / WebSocket" --> R
    S --> V["VRChat<br/>OSC to port 9000<br/>chatbox + avatar"]
    S --> D["Discord<br/>Rich Presence status<br/>updates every ~15 s"]
    C --> H["Heartbeat sound<br/>thump on each beat<br/>headset or voice chat"]
```

```
                         ┌──────────── PC hub app ────────────┐
┌───────────────────┐    │  ┌──────────────────────────┐      │    ┌──────────────────┐
│ Galaxy Watch8 app │ Wi-Fi │ Receiver                 │      │ ┌─▶│ VRChat (OSC)     │
│ heart sensor      │───────▶ checks the pairing token │      │ │  └──────────────────┘
│ BPM + IBI, ~1/sec │    │  └────────────┬─────────────┘      │ │  ┌──────────────────┐
└───────────────────┘    │  ┌────────────▼─────────────┐      │ ├─▶│ Discord status   │
                         │  │ Heart state              │──────┼─┘  └──────────────────┘
                         │  └────────────┬─────────────┘      │    ┌──────────────────┐
                         │  ┌────────────▼─────────────┐      │ ┌─▶│ Heartbeat sound  │
                         │  │ Beat clock               │──────┼─┘  └──────────────────┘
                         │  └──────────────────────────┘      │
                         └────────────────────────────────────┘
```

The PC hub is the only program talking to VRChat, so Discord and the heartbeat sound run alongside it with no port conflicts and no paid service in between.

## Part 1: Watch app (Galaxy Watch8, Wear OS)

The watch app reads the heart sensor and streams each reading straight to the PC over Wi-Fi.

**What it does**

1. Reads live heart rate about once per second with Wear OS **Health Services** (`MeasureClient`, `HEART_RATE_BPM`).
2. Optionally reads **beat-to-beat timing (IBI, inter-beat interval)** with the **Samsung Health Sensor SDK**, which gives the exact gap between real beats. This makes the sound follow your true rhythm. Check that the SDK supports the Watch8; for personal use it runs in developer mode.
3. Runs as a **foreground service** with an ongoing notification, so the system doesn't stop it while you play.
4. Sends a small JSON message per reading to the PC over a **WebSocket**, for example `{"bpm": 97, "ibi": [612, 618], "t": 1763736000123}`.
5. Auto-reconnects if Wi-Fi drops.

**Pairing with the PC**

- The PC app shows a QR code or a short code with its IP address and a secret token.
- You enter the code on the watch once; it remembers the PC.
- Only devices with the token are accepted, so nobody else on the network can send fake data.

**Watch screen**

- Big BPM number, a "Connected to PC" dot, and one Start/Stop button.
- Optional: keep the screen off while streaming to save battery.

**Fallback:** if direct Wi-Fi is unreliable, the watch can send through the phone instead (Wear OS Data Layer → small phone app → PC). That's a later option, not part of the first version.

## Part 2: PC hub app (Windows)

The PC app receives the watch's data and fans it out to every output. It's the only program that talks to VRChat, so nothing fights over ports.

**Core pieces**

| Piece | Job |
| --- | --- |
| Receiver | WebSocket server on the home network (e.g. port 8765); checks the pairing token |
| Heart state | Keeps the current BPM, the last beat time, a smoothed BPM, and whether the watch is connected |
| Beat clock | Predicts when the next beat happens, from IBI if available or from 60 000 / BPM ms |
| Outputs | VRChat OSC, Discord status, heartbeat sound (next section); each can be switched on or off |
| Tray app | Runs in the system tray; starts with Windows if you want |

**Lost signal:** if no data arrives for 5 seconds, the outputs show "disconnected" (or hide) instead of freezing on an old number.

## Outputs

### VRChat (OSC)

The hub sends OSC messages over UDP to VRChat at 127.0.0.1:9000.

- **Chatbox:** `/chatbox/input` with text like `❤ 97 bpm`. Works on any avatar. Send at most about every 2 seconds, because VRChat throttles the chatbox.
- **Avatar parameters:** `/avatar/parameters/...` for avatars built for heart rate, for example a BPM number (int), a 0–1 value (float), "connected" (bool) and a **beat pulse** (bool that flips on each beat). Use the parameter names common heart rate avatars already expect, so store-bought avatars work without changes.
- The beat pulse lets the avatar itself play a heartbeat sound or flash a heart on every beat, and everyone near you sees and hears it.

### Discord

The hub sets your **Discord status (Rich Presence)** through the Discord app running on your PC.

- Shows something like "❤ 97 BPM · in VRChat" under your name, visible to friends and servers.
- Needs a free app made at the Discord Developer Portal (just for its ID and the heart icon).
- Discord only lets a status change a few times per 20 seconds, so it updates roughly every 15 seconds. It's not beat-by-beat, and it doesn't need to be.
- Later option: a bot that posts or updates a live BPM message in a channel.

### Heartbeat sound

The hub plays a "lub-dub" sample on each beat, in time with your pulse.

**How the timing works**

1. **With IBI (best):** each real beat interval from the watch sets when the next sound plays, so the rhythm follows your heart beat-for-beat, including small natural variations.
2. **Without IBI:** a steady beat at 60 000 / BPM ms that glides smoothly to the new tempo when BPM changes, without jumping or doubling a beat.

**Honest limit:** the sound matches your *rhythm*, but it arrives a moment after the real beat. The watch's light sensor sees each beat slightly after it happens, and Wi-Fi adds a little delay. It feels in sync, but it's not a medical-grade, same-millisecond beat.

**Who can hear it**

| Listener | How |
| --- | --- |
| You | Plays through your PC headset or speakers; own volume slider |
| People in VRChat (way A) | Avatar plays the sound on the beat pulse parameter; 3D sound from your avatar, no mic tricks |
| People in VRChat or Discord voice (way B) | Hub sends the sound into a virtual audio cable (e.g. VB-Audio Virtual Cable) mixed with your mic; set that as your mic in VRChat or Discord |

**Sound options:** several heartbeat sounds, volume, low-pass filter (a muffled "in the chest" feel), on/off hotkey, and an optional mode that only plays above a set BPM.

## Features

| Feature | Version 1 | Later |
| --- | --- | --- |
| Live BPM from watch to PC over Wi-Fi | ✓ | |
| Pairing with code + token | ✓ | QR code |
| VRChat chatbox BPM | ✓ | |
| VRChat avatar parameters + beat pulse | ✓ | |
| Discord status | ✓ | Channel bot |
| Heartbeat sound from BPM | ✓ | |
| Heartbeat sound from real IBI | | ✓ |
| Sound into mic via virtual cable | | ✓ |
| Custom chatbox text ("❤ {bpm}", min/max of session) | | ✓ |
| Session graph and stats | | ✓ |
| OBS overlay (browser source) | | ✓ |
| Phone relay fallback | | ✓ |

**PC app layout (one window)**

- **Top:** big live BPM, a beating heart icon in time with the beat clock, and the watch connection status.
- **Middle:** three cards – VRChat, Discord, Sound – each with an on/off switch and a status line ("Sending", "Discord not running"...).
- **Bottom:** pairing code, settings, and a 60-second BPM graph.

## Tech stack and build plan

| Part | Suggested tech | Why |
| --- | --- | --- |
| Watch app | Kotlin + Jetpack Compose for Wear OS, Health Services (+ Samsung Health Sensor SDK for IBI) | Official way to read the heart sensor on Galaxy Watch |
| PC hub | Python (`websockets`, `python-osc`, `pypresence`, `sounddevice`) | Fastest to build and change; every output has a ready library |
| PC UI | Tray icon + small window (e.g. PySide6) | Simple; can be packed into one .exe with PyInstaller |
| Dev tools | Android Studio (watch), VS Code (PC) | Free |

**Build order**

1. **PC receiver + chatbox:** a test script on the PC that sends fake BPM into VRChat's chatbox. Proves the VRChat side works.
2. **Watch app, basic:** measure BPM and send it to the PC. Install it on the Watch8 from Android Studio with Wi-Fi debugging.
3. **Discord status:** add Rich Presence to the hub.
4. **Heartbeat sound:** beat clock + sample playback from BPM.
5. **Avatar parameters + beat pulse;** test with a heart rate avatar.
6. **IBI mode, virtual cable output, UI polish,** then pack as an .exe.

**Risks and limits**

- **Battery:** continuous heart rate plus Wi-Fi drains the watch faster. Expect a few hours of streaming, not a full day.
- **Background killing:** Samsung may pause the app; the foreground service and "unrestricted" battery setting are needed.
- **Same network:** the watch and PC must be on the same Wi-Fi (or use the phone relay later). Some routers block devices from talking to each other ("AP isolation"); turn it off if so.
- **Accuracy:** wrist sensors lose the beat during fast arm movement (dancing, boxing in VR); the app should smooth spikes.
- **Samsung SDK:** IBI needs the Samsung Health Sensor SDK in developer mode; publishing the app publicly would need Samsung's approval. For personal use this is fine.
- **Sideloading:** the watch app is installed from your PC, not from the Play Store, unless you publish it later.

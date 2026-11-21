# HeartLink watch ↔ hub protocol (v1)

Everything stays on the home network. No cloud, no accounts.

## Finding the PC (UDP, port 8766)

The watch broadcasts the ASCII text `HEARTLINK?` to `255.255.255.255:8766`.
Each hub answers the sender with:

```
HEARTLINK! <websocket port> <PC name>
```

If broadcast is blocked, type the PC address on the watch instead (the hub window shows it).

## Streaming (WebSocket)

URL: `ws://<pc>:8765/ws` (port can be changed in the hub settings).
Every message is one JSON object in a text frame.

### 1. First message: pair or hello

**First time: pair with the 6-digit code shown in the hub window**

```json
{"type": "pair", "code": "311840", "device": "Galaxy Watch8"}
```

→ `{"type": "paired", "token": "<48 hex chars>", "pc": "DESKTOP-1", "v": 1}`

The code works once. After 5 wrong codes, pairing is locked for 60 s.
The hub keeps only the SHA-256 of the token; the watch stores the token.

**Later connections: say hello with the token**

```json
{"type": "hello", "token": "<token>", "device": "Galaxy Watch8"}
```

→ `{"type": "welcome", "pc": "DESKTOP-1", "v": 1}`

Errors close the connection:
`{"type": "error", "code": "wrong_code" | "locked" | "unknown_token" | "not_paired", "message": "..."}`.
`unknown_token` means the watch was removed on the PC, so pair again.
If neither message arrives within 15 s, the hub closes the socket.

### 2. Readings (about 1 per second)

```json
{"type": "hr", "bpm": 97, "ibi": [612, 618], "t": 1763736000123}
```

- `bpm`: required, 30–240. Values outside that range are ignored.
- `ibi`: optional, the beat-to-beat intervals in ms since the last message (250–2000 ms each). When present, the
  avatar beat trigger follows these real intervals.
- `t`: watch time in Unix ms. Informational only.

The short form from the concept, `{"bpm": 97, "ibi": [...], "t": ...}` (no `type`), is accepted too.

Other messages: `{"type":"ping"}` → `{"type":"pong"}`; `{"type":"bye"}` closes cleanly.
WebSocket pings keep the connection alive (the hub pings every 10 s).

## Hub status (loopback only)

`GET http://127.0.0.1:8765/status` returns the live state as JSON (BPM, beats, output statuses).
It answers only requests from the PC itself.

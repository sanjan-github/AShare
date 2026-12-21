# AShare protocol

## Phase 3a: USB connection check

The first connection check uses one TCP connection forwarded over USB by ADB. The Android listener binds to `127.0.0.1:39081`; it does not listen on Wi-Fi or other network interfaces. The Windows app chooses an unused local port and forwards it to the phone with `adb forward`.

Messages are UTF-8 text lines terminated by LF. Protocol names and values are case-sensitive.

| Order | Sender | Message | Meaning |
|---|---|---|---|
| 1 | Windows | `HELLO ASHARE/1` | Start protocol version 1 handshake. |
| 2 | Android | `HELLO ASHARE/1` | Accept protocol version 1. |
| 3 | Android | `CONNECTED ASHARE/1` | Connection is ready. |
| 4 | Android | `PING` | Keepalive, sent every two seconds. |
| 5 | Windows | `PONG` | Keepalive acknowledgment. |
| End | Either | Close the TCP connection | End the session. |

Only one phone session is accepted at a time.

## Phase 3b: Video stream over USB

Immediately after Android sends `CONNECTED ASHARE/1`, both sides switch from UTF-8 text lines to length-prefixed binary frames on the same TCP connection:

```
+----------+--------------------+-------------------------+
| Type (1B)| Length (4B, BE)    | Payload (Length bytes)  |
+----------+--------------------+-------------------------+
```

| Type | Name | Sender | Payload |
|---|---|---|---|
| `0x01` | `VIDEO_CONFIG` | Windows | `width` (4B BE int) + `height` (4B BE int) + `fps` (4B BE int) |
| `0x02` | `VIDEO_FRAME` | Windows | H.264 Annex-B encoded frame (NAL units with `00 00 00 01` start codes) |
| `0x03` | `PING` | Android | Empty (0 bytes), sent every two seconds |
| `0x04` | `PONG` | Windows | Empty (0 bytes), keepalive acknowledgment |
| `0x05` | `DISCONNECT` | Either | Empty (0 bytes), clean session end |
| `0x06` | `AUDIO_CONFIG` | Windows | `sampleRate` (4B BE int) + `channels` (4B BE int) + `bitsPerSample` (4B BE int) |
| `0x07` | `AUDIO_PCM` | Windows | Signed 16-bit little-endian PCM audio samples |

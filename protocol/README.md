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
| `0x08` | `TOUCH_EVENT` | Android | `action` (1B: `0`=down, `1`=move, `2`=up) + `normX` (4B BE float `0..1`) + `normY` (4B BE float `0..1`) |
| `0x09` | `AUDIO_ROUTE` | Either | `mode` (1B: `0`=Phone + Laptop, `1`=Laptop only) |
| `0x0A` | `CLIPBOARD_TEXT` | Either | UTF-8 plain text (max 1 MB) |
| `0x0B` | `FILE_START` | Either | `transferId` (4B BE int) + `fileSize` (8B BE long) + `fileNameLen` (2B BE ushort) + UTF-8 leaf filename + `mimeLen` (2B BE ushort) + UTF-8 MIME type |
| `0x0C` | `FILE_CHUNK` | Either | `transferId` (4B BE int) + up to 65,536 raw file bytes |
| `0x0D` | `FILE_END` | Either | `transferId` (4B BE int) + `status` (1B: `0`=complete, `1`=cancelled/error) |
| `0x0E` | `SESSION_MODE` | Windows | `mode` (1B: `0`=Second Screen + Share, `1`=Share only / keep single screen) |

## Phase 5: Wi-Fi and QR pairing

For wireless sessions, Windows hosts a TLS 1.2/1.3 server on TCP port `39082` (`0.0.0.0`) using an ephemeral self-signed ECDSA P-256 certificate, and listens on UDP port `39083` for local discovery.

1. **Discovery (UDP `39083`)**: Android sends `ASHARE_DISCOVER/1`; Windows replies `ASHARE_HOST/1|<hostName>|<port>|<sha256FingerprintHex>`.
2. **QR Payload**: Windows displays a QR code containing `ashare://pair?ips=<ip1,ip2,...>&port=<port>&code=<6digits>&fp=<sha256FingerprintHex>`, alongside the 6-digit pairing code and candidate IPv4 addresses.
3. **TLS Handshake**: Android connects over TLS, verifies the server certificate's SHA-256 fingerprint, and sends `HELLO ASHARE/1 <6digits>\n`.
4. **Session**: Windows verifies the 6-digit code, replies `HELLO ASHARE/1\n` and `CONNECTED ASHARE/1\n`, sends `0x0E` (`SESSION_MODE`), and then both sides use the same binary frames (`0x01`–`0x0E`) as USB.

## Phase 10: Reverse-ADB Share Channel (`Control Phone` / `Music Share`)

When **Control Phone** or background ADB sharing is active without an open Second Screen session, Windows runs a local loopback receiver and configures `adb -s <serial> reverse tcp:39084 tcp:<localPort>`.

- When Android receives **Share -> AShare** (`ACTION_SEND` / `ACTION_SEND_MULTIPLE`) or a user sends a file without an active session, Android connects to `127.0.0.1:39084`, performs the `HELLO ASHARE/1` -> `CONNECTED ASHARE/1` handshake, streams binary frames (`0x0A`–`0x0D`), sends `0x05` (`DISCONNECT`), and closes the connection.

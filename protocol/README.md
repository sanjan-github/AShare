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

Only one phone session is accepted at a time. Phase 3a verifies USB connection and protocol reachability; it does not send screen video yet.

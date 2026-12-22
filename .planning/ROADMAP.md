# Roadmap

## Completed Phases
- [x] **Phase 1: Repo & App Scaffolds** — Android Compose + Windows WPF starters, Apache 2.0 license, docs.
- [x] **Phase 2: Virtual Display Driver** — In-app signed driver setup (`MttVDD 26.12.3`) and display detection.
- [x] **Phase 3a: USB Handshake** — Bundled ADB + `HELLO ASHARE/1` loopback TCP protocol.
- [x] **Phase 3b: Video Stream over USB** — 1080p virtual display capture, H.264 Media Foundation encode, Android `MediaCodec` decode, automatic landscape, `PerMonitorV2` cursor.
- [x] **Phase 4: High-FPS & Laptop Audio** — 60/120 fps selector, `unsafe` parallel NV12 conversion, WASAPI loopback audio to Android `AudioTrack`.
- [x] **Phase 5: Wi-Fi & QR Pairing** — TLS over TCP, UDP discovery, ephemeral ECDSA cert fingerprint pinning, in-app ZXing QR scanner + 6-digit code.
- [x] **Phase 6 (Core): Touch, Audio Routing & Background Service** — Touch-to-mouse injection, `Phone + Laptop` / `Laptop only` audio selector + ongoing notification, `AShare.Service` zero-Admin UX, clean UI redesign.

## Active & Upcoming Phases
- [x] **Phase 8: Control Phone Mode** — Use laptop mouse & keyboard to control the phone (`scrcpy` v5.1 UHID Mirror + Mouse-only modes, USB & wireless debugging pairing).
- [x] **Phase 08.1: Seamless Mouse Raw Input Fix for Control Phone**
- [x] **Phase 7: UI Design Polish, Installer & Signed APK (v1.0)** — Impeccable design (60:30:10 rule, Golden Ratio proportions, Light/Dark/System/AMOLED themes, anti-AI-slop), Windows installer + service packaging, Android release APK, docs.
- [x] **Phase 9: Music Share (v1.2)** — Phone audio to laptop (`scrcpy` audio), media control keys across devices.
- [x] **Phase 10: Clipboard Sync & Drag-and-Drop File Sharing** — Copy/paste text sync and drag-and-drop file transfer between laptop and phone (Link to Windows style).

### Phase 9: Music Share (v1.2)
- Stream phone audio to Windows speakers (`--audio-source=output` or `--audio-source=playback --audio-dup`) over USB or Wireless debugging.
- Provide media playback & volume keys (`Prev`, `Play / Pause`, `Next`, `Vol -`, `Vol +`) plus optional laptop media hotkey forwarding.

### Phase 10: Clipboard Sync & Drag-and-Drop File Sharing
- Binary frames `0x0A`–`0x0E` shared across USB (`UsbPhoneConnection`) and Wi-Fi TLS (`WifiPhoneHost`), supporting standalone Share mode (`SESSION_MODE = 1`, single laptop screen kept) and active Second Screen sessions.
- Two-way plain-text clipboard sync via `AddClipboardFormatListener`/`WM_CLIPBOARDUPDATE` on Windows and `ClipboardManager` + foreground/notification **Send clip** on Android with echo-loop suppression.
- Chunked drag-and-drop file sharing (`ShareDropZone` -> Android `MediaStore` `Pictures/AShare`, `Movies/AShare`, `Downloads/AShare`; Android `ACTION_SEND` / `ACTION_SEND_MULTIPLE` + picker -> Windows `Downloads\AShare\` draggable cards; `--push-target=/sdcard/Download/` in Mirror mode).

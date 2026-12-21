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
- [ ] **Phase 8: Control Phone Mode** — Use laptop mouse & keyboard to control the phone (`scrcpy` v5.1 UHID Mirror + Mouse-only modes, USB & wireless debugging pairing).
- [ ] **Phase 7: Installer, Signed APK & Final Polish** — Clean Windows installer + service packaging, Android release APK, full UI theme polish (Light/Dark/AMOLED/System), README & v1.0 docs.
- [ ] **Phase 9: Music Share** — Phone audio to laptop (`scrcpy` audio), media control keys across devices.

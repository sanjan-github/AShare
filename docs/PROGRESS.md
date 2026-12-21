# Progress

## Current phase: 6 — Touch, themes, settings, and audio routing

- [x] Create repository and project documentation.
- [x] Create Android Compose starter app.
- [x] Create Windows WPF starter app.
- [x] Build Android debug APK.
- [x] Build and open Windows app.
- [x] Open Android app on a phone or emulator. Owner confirmed it opens; blank screen is expected for the empty starter app.
- [x] Commit the completed source scaffold.

## Phase 2

- [x] Add Windows app status check for the Virtual Display Driver.
- [x] Add controls to request one virtual screen or zero screens over the driver's named pipe.
- [x] Add AShare-managed setup for the signed x64 driver. It verifies the release SHA-256 and asks Windows for administrator approval.
- [x] Check the exact `Root\MttVDD` hardware ID before setup; skip setup when an existing virtual display device is found.
- [x] Build the Windows app with no warnings or errors; check setup script syntax and PowerShell 5.1 embedded C# compilation.
- [x] Fix pipe health check to find `PONG` inside the driver's streamed log reply and show reply details on failure.
- [x] Start reading the driver's pipe response before writing commands, preventing an immediate driver disconnect from racing the client read.
- [x] Confirm Windows Display settings add and remove the virtual screen; owner confirmed the secondary display appears in Windows Display settings.
- [x] Define a versioned USB hello and keepalive protocol.
- [x] Build the Android loopback TCP listener and connection status into an APK.
- [x] Bundle ADB in the Windows app and add USB phone detection, port forwarding, handshake, and disconnect controls.
- [x] Check Phase 3a on the owner's phone; owner confirmed Windows shows the phone connected over USB.
- [x] Implement video streaming; Phase 3a only proves the apps can connect.
- [x] Build Phase 3b Windows virtual display capture + Media Foundation H.264 streamer and Android MediaCodec player.
- [x] Confirm on-device that the Windows virtual display appears on the phone over USB. Owner confirmed 1080p @ 60 fps streaming, automatic landscape, and aligned cursor.
- [x] Request 1920×1080 @ 120 Hz on the virtual display (falling back to 60 Hz if unsupported).

## Phase 4

- [x] Upgrade Windows H.264 encoder to prefer hardware Media Foundation MFTs (`MFTEnumEx`) with zero-copy `unsafe` BGRA-to-NV12 conversion and 12 Mbps bitrate.
- [x] Add Windows WASAPI loopback audio capture (`WasapiAudioStreamer`) and Android low-latency `AudioTrack` playback (`AudioStreamPlayer`) over the USB protocol (`AUDIO_CONFIG`, `AUDIO_PCM`).
- [x] Add 60 fps (battery/network saver) and 120 fps (smooth) selector in the Windows UI.
- [x] Confirm on-device that 1080p @ 60/120 fps video and laptop audio play smoothly and in sync; owner confirmed Phase 4 is working properly.

## Phase 5

- [x] Document Wi-Fi TLS + UDP discovery + QR pairing protocol in `protocol/README.md`.
- [x] Add Windows TLS Wi-Fi host (`WifiPhoneHost`), pure C# QR code generator (`QrCodeGenerator`), and Wi-Fi pairing UI.
- [x] Add Android Wi-Fi prompt on launch/connect (`Settings.Panel.ACTION_WIFI`), UDP LAN discovery across Wi-Fi and hotspots (`WifiClient`), TLS fingerprint pinning, 6-digit pairing code entry, and auto-reconnect.
- [x] Confirm on-device wireless streaming over Wi-Fi/hotspot. Owner confirmed QR pairing opens AShare and connects over Wi-Fi.

## Blockers

- Phase 5 (Wi-Fi + TLS + UDP discovery + `ashare://pair` QR deep-link pairing) is confirmed working.
- Next: Phase 6 (touch input, themes, settings, audio output routing + ongoing Android notification, and UI polish).
- This workspace has a local .NET 10 SDK in `.dotnet/`; it is ignored by Git.

Phase 5 is complete. Ready for Phase 6 planning.

# Progress

## Current phase: 7 — UI Design Polish, Installer & Signed APK (v1.0)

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

## Phase 6 (UI polish deferred to final step)

- [x] Add touch-to-mouse forwarding from phone `SurfaceView` to Windows virtual display (`WindowsInputInjector`, `TOUCH_EVENT`).
- [x] Add Audio output selector (**Phone + Laptop** / **Laptop only**) on both Windows and Android before and during sessions (`AUDIO_ROUTE`).
- [x] Add ongoing Android session notification (`SessionNotification`) showing active transport and audio output with **Switch audio** and **Disconnect** actions.
- [x] Highlight the selected laptop card in Android **Find laptop** list.
- [x] Add in-app QR code scanner (`zxing-android-embedded`, Apache 2.0) and remove manual IP entry on Android; **Connect over Wi-Fi** now auto-discovers the laptop using only the 6-digit code.
- [x] Add Developer options & USB debugging detection with brand-specific guides (`UsbDebuggingHelper`).
- [x] Add `AShare.Service` background Windows Service (`AShareService`) so normal users run AShare with zero Admin prompts after one-time setup, and auto-recover Code 43 safely without spamming the driver pipe.
- [x] Redesign Windows and Android home screens to a clean, calm layout with Settings panels and remove the incompatible `Virtual-Audio-Driver` (`Code 52` / `0xC0000428`).
- [x] Confirm one-time Windows service setup, zero-Admin launch, Wi-Fi QR pairing, touch input, and audio routing (**Phone + Laptop** / **Laptop only**) on-device. Owner confirmed everything is working well.
- [x] Automatically revert Windows to single-screen internal mode and disable `Root\MttVDD` via `AShareService` (`SET_OFF` v2 + `HasActiveVirtualMonitor()` + session-only `TrySetPreferredMode`) immediately on USB/Wi-Fi phone disconnect (keeping USB cable untouched for file sharing/charging), unexpected stream drop, idle launch, and exit so Windows removes `DISPLAY\MTT1337` completely like `spacedesk`.

## Phase 8 — Control Phone mode

- [x] Extract shared `AdbClient` (`adb.exe` runner, device parser, Android 11+ wireless `pair` and `connect`) and refactor `UsbPhoneConnection` to reuse it.
- [x] Add `ScrcpyInstaller` for on-demand SHA-256 verified `Genymobile/scrcpy` `v5.1` setup into `%LocalAppData%\AShare\scrcpy\v5.1`.
- [x] Add `ScrcpyController` (`Mirror + Control` with `--mouse=sdk --mouse-bind=++++:bhsn --keyboard=uhid` no-Alt cursor, plus separated `Mouse & Keyboard only (Alt capture)` with native `--no-video --no-audio --keyboard=uhid --mouse=uhid`) and `SeamlessPhoneControlBridge` (`Mouse & Keyboard only (Seamless edge)` with zero-alloc `unsafe` Raw Input `WM_INPUT` + cached screen bounds, 125 Hz paced 5-byte UHID mouse, no background ADB polling, `0.35x–1.5x` speed scaling, `240 px` return-edge margin, and `Esc = Back` / `Win = Home` / `Win+Tab = Recents` navigation).
- [x] Add the **Control your phone** card, `Alt` mouse-release tip, and collapsible **Wireless debugging** UI (with public Wi-Fi warning) to `MainWindow`, plus `THIRD_PARTY_NOTICES.md` attribution.
- [x] Confirm Control Phone mode (Mirror + Control, Mouse & Keyboard only, `Alt` mouse release, Stop cleanup, and USB / Wireless debugging) on the owner's phone. Owner confirmed it works very well.

## Phase 9 — Music Share (v1.2)

- [x] Add `MusicShareController` using headless `scrcpy` audio-only streaming (`--no-video --no-window --require-audio`, `output` and `playback --audio-dup` modes) and ADB media/volume keyevent dispatch.
- [x] Add the **Music Share** tab (`MusicSharePanel`) with **Prev**, **Play / Pause**, **Next**, **Vol -**, **Vol +**, optional laptop media hotkey forwarding (`RegisterHotKey`), `SessionBar` integration, and `settings.json` persistence.

## Phase 7 — UI Design Polish, Installer & Signed APK (v1.0)

- [x] Apply 60:30:10 color system (`Light`, `Dark`, `AMOLED black`, and `Follow system`) and Golden Ratio proportions/typography to Windows (`App.xaml`, `MainWindow.xaml`, `MainWindow.xaml.cs`) with JSON settings persistence (`%LocalAppData%\AShare\settings.json`), top segmented mode switcher, sticky `SessionBar`, and dismissible `FirstLaunchGuideCard`.
- [x] Apply 60:30:10 Material 3 themes (`SYSTEM`, `LIGHT`, `DARK`, `AMOLED`), Golden Ratio typography & spacing, `safeDrawingPadding()`, system bar contrast sync, `SharedPreferences` persistence, dismissible Quick Guide card, and sibling in-stream controls pill to Android (`Color.kt`, `Type.kt`, `Theme.kt`, `MainActivity.kt`).
- [x] Add Windows release publishing & installer pipeline (`windows/installer/AShareSetup.iss`, `windows/installer/Build-AShareInstaller.ps1`, `CopyServiceOnPublish` in `AShare.Windows.csproj`) producing `dist\publish\`, portable ZIP, and `dist\SHA256SUMS.txt`.
- [x] Add `android/app/proguard-rules.pro`, env-var release signing config in `android/app/build.gradle.kts`, and build `assembleRelease` + `assembleDebug`.
- [x] Write `docs/SETUP.md` and update `README.md` for v1.0 release.

## Next / Future Milestones

- [x] **Phase 10:** Link-to-Windows style Clipboard Sync & Drag-and-Drop File Sharing (`protocol` `0x0A`–`0x0E`, standalone single-screen `Share` mode + active Second Screen sync, `WM_CLIPBOARDUPDATE` + Android focus/notification clipboard sync, Control Phone Seamless edge bidirectional `scrcpy-server` clipboard sync + edge file drop bar, `ExtendedScreenDropDock` on virtual extended monitor, `ReverseShareReceiver` ADB port `39084` for Gallery **Share -> AShare** during Control Phone, `MediaStore` scoped storage on Android, and draggable Windows cards in `Downloads\AShare`).
- [x] **Final Audit, Review & Documentation:** Cleaned stale `.planning/` artifacts, resolved code-review findings across `windows/` and `android/` (without altering UI layouts), updated `README.md` / `protocol/README.md` / `.gitignore`, verified Debug/Release builds and live USB phone launch, and added B.Tech Final Year Project Report ([docs/PROJECT_REPORT.md](PROJECT_REPORT.md)).
- [x] Rewrote the README for users and developers with direct Windows installer access, simple APK installation and Wi-Fi/USB connection steps, and optional collapsed source build instructions.
- [x] Reworked beginner setup docs around Wi-Fi Second Screen, with verified v1.0 asset links, Android APK installation prompts, USB/security notes, file destinations, and recovery tips.
- [x] Changed Windows release publishing to include the .NET 10 runtime in both the app and service. Built the Windows x64 portable ZIP locally; the Release app build completed with 0 warnings and 0 errors. Inno Setup is not installed here, so no installer was produced.
- [x] Replaced Control Phone mode labels with plain-language choices, added a two-step explanation to the collapsed wireless connection panel, and renamed file actions to **Send files to phone** / **Open received files**.
- [x] Fixed the first-launch guide numbering and clarified the Wi-Fi setup, one-time Windows approval, successful connection cue, and what each mode does.
- [x] Improved Android first-run guidance for QR/Wi-Fi, pairing-code, and USB setup; deferred the notification prompt until the first session. Built the debug APK with JDK 25, installed it over the matching-signature app on a Samsung SM-M346B, and launched it successfully.
- [x] Replaced the static Windows first-launch guide with a 4-step wizard (`Step X of 4`, progress bar, Wi-Fi Second Screen as primary path, inline QR code + 6-digit code + help tips, auto-advance to Connected step).
- [x] Renamed Windows top navigation around user outcomes (`Extend screen`, `Control phone`, `Send files & text`, `More`), moved **Share phone audio** (Music Share) into **More**, collapsed USB extend setup behind **Use USB instead**, and made `SessionBar` persistent across all 4 states (not connected, connecting, connected, failed). Built Windows Release (`0` warnings, `0` errors).
- [x] Simplified Android home screen around **Scan QR code** as the single primary button, tucked **Find laptop with 6-digit code** and **Connect with USB** (plus Developer options / USB debugging instructions) into **Other options**, promoted a clear **Connected to AShare on Windows** card with quick actions, and added a plain-language **Allow notifications?** dialog before requesting `POST_NOTIFICATIONS`. Built Android debug APK cleanly with Android Studio JBR.
- [x] Added a dynamic **How control works** preview box above **Start control** on Windows (`Alt` release / edge crossing / no-Alt mirror), plus a transfer confirmation banner showing the exact save folder (`Pictures/AShare` / `Downloads\AShare` with **Open folder**) and a **Recent transfers** history list. Built Windows Release (`0` warnings, `0` errors).
- [x] Installed Inno Setup 6.7.3 and built the self-contained Windows single-click installer (`dist\AShare-Setup-1.0.0.exe`), portable ZIP (`dist\AShare-Windows-1.0.0-win-x64-portable.zip`), and updated `dist\SHA256SUMS.txt`.
- [x] Updated `README.md` and `docs/SETUP.md` to match the outcome-based labels, 4-step Windows wizard, task-based Android home screen, and Inno Setup installer output; removed dead `SessionSwitchModeButton_Click` handler and wired USB status transitions into the persistent status bar; rebuilt `dist\AShare-Setup-1.0.0.exe` and regenerated `dist\SHA256SUMS.txt`.
- [x] Added exact destination paths on transfer confirmations (`Pictures/AShare/<file>`, `Movies/AShare/<file>`, `Downloads/AShare/<file>`, and `Downloads\AShare\<file>`), added explicit **Clipboard sync: On / Off** status text, aligned `README.md` / `docs/SETUP.md` to point to `AShare-Setup-1.0.0.exe` (no separate .NET download required), and rebuilt `dist\AShare-Setup-1.0.0.exe` + `dist\SHA256SUMS.txt`.
- [ ] Release readiness follow-up (requires maintainer/external devices): clean-machine check and upload `AShare-Setup-1.0.0.exe` / self-contained ZIP to GitHub Releases (`v1.0.1` draft), sign the Android APK with the maintainer's release keystore, and run usability tests with 3–5 nontechnical testers (including Windows 100%/125%/150% scaling and Android font scaling).
- This workspace has a local .NET 10 SDK in `.dotnet/`; it is ignored by Git.

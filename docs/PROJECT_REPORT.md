# AShare: Cross-Device Virtual Display, HID Control, Audio Routing, and Seamless Clipboard & File Sharing System

**Project Report — Bachelor of Technology (B.Tech.) Final Year Major Project**  
**License:** Apache License 2.0 (see [LICENSE](../LICENSE) and [THIRD_PARTY_NOTICES.md](../THIRD_PARTY_NOTICES.md))  
**Target Platforms:** Windows 10 / 11 (x64, .NET 10 WPF + Windows Service) and Android 11+ (API 30–36, Kotlin + Jetpack Compose)

---

## Abstract

Modern mobile and desktop workflows often span both a Windows laptop and an Android smartphone. Existing commercial utilities solve subsets of this problem—such as wireless display extension, remote cursor control, or cloud-backed clipboard/file sync—but typically require separate third-party installations, background cloud accounts, elevated daily permissions, or telemetry-heavy proprietary software.

**AShare** is an open-source, peer-to-peer cross-device companion suite that integrates four cohesive capabilities into a single lightweight Windows + Android application:
1. **Second Screen Extension (USB & Encrypted Wi-Fi):** Converts the Android device into a low-latency `1920×1080` (`60` / `120 fps`) extended Windows monitor backed by an Indirect Display Driver (`Root\MttVDD`), DXGI Desktop Duplication, Microsoft Media Foundation H.264 encoding, Android `MediaCodec` hardware decoding, WASAPI loopback audio streaming (`AudioTrack`), and touch-to-mouse input injection. A dedicated privileged Windows Service (`AShareService`) eliminates daily UAC administrator prompts and disables the virtual display device on disconnect so no phantom second display persists.
2. **Control Phone Mode (Multi-Control Parity):** Controls the Android smartphone using the laptop's physical mouse and keyboard via `scrcpy-server` UHID virtual input devices over USB or Android 11+ Wireless debugging, featuring **Mirror + Control (no Alt)**, **Alt-capture**, and a dedicated high-priority Raw Input (`WM_INPUT` + `WH_MOUSE_LL`, 125 Hz paced) **Seamless edge** cursor handoff with `Esc = Back`, `Win = Home`, and `Win+Tab = Recent apps`.
3. **Music Share Mode:** Routes phone media audio to Windows speakers (`Laptop speakers only` or `Phone + Laptop` on Android 13+) with on-screen media controls and optional global keyboard media hotkey forwarding (`RegisterHotKey`).
4. **Seamless Cross-Pasting & Drag-and-Drop File Sharing:** Synchronizes plain-text clipboards bidirectionally (Windows `WM_CLIPBOARDUPDATE` paired with `Android ClipboardManager` and `scrcpy-server` background clipboard monitoring) and transfers files across a chunked `64 KB` binary frame protocol, Windows `ShareDropZone` / `ExtendedScreenDropDock` / screen-edge drop bars, `DoDragDrop` draggable cards, Android `ACTION_SEND` / `ACTION_SEND_MULTIPLE` Share sheet integration, and scoped `MediaStore` storage (`Pictures/AShare`, `Movies/AShare`, `Downloads/AShare`).

---

## Table of Contents

1. [Chapter 1: Introduction](#chapter-1-introduction)
2. [Chapter 2: Literature Survey & Comparative Analysis](#chapter-2-literature-survey--comparative-analysis)
3. [Chapter 3: System Requirements Specification](#chapter-3-system-requirements-specification)
4. [Chapter 4: System Architecture & Protocol Design](#chapter-4-system-architecture--protocol-design)
5. [Chapter 5: Module-by-Module Implementation](#chapter-5-module-by-module-implementation)
6. [Chapter 6: UI/UX Design System & Accessibility](#chapter-6-uiux-design-system--accessibility)
7. [Chapter 7: Security, Privacy & Licensing Compliance](#chapter-7-security-privacy--licensing-compliance)
8. [Chapter 8: System Testing & Verification](#chapter-8-system-testing--verification)
9. [Chapter 9: Conclusion & Future Enhancements](#chapter-9-conclusion--future-enhancements)
10. [References](#references)

---

## Chapter 1: Introduction

### 1.1 Background
Multi-screen productivity and phone-PC convergence have become central to developer, student, and creator workflows. Extending a Windows desktop onto an existing Android tablet or phone improves multitasking without purchasing portable hardware monitors. Similarly, seamless keyboard/mouse handoff and instant copy-paste/file drop eliminate the friction of reaching for the phone or transferring media through messaging apps and cloud drives.

### 1.2 Problem Statement
Users attempting to build a unified laptop-phone workstation currently face fragmented tools:
- Virtual display utilities often bundle closed-source drivers, install persistent background bloat, or leave phantom monitors attached after closing the viewer.
- Screen-extension tools do not let the laptop mouse natively drive Android apps when the user prefers viewing the phone's own OLED screen directly.
- Cross-device clipboard and file-sharing suites frequently require Microsoft/OEM ecosystem accounts, internet connectivity, or manufacturer-locked laptops.
- Running system driver/pipe operations directly from a desktop UI forces annoying Windows administrator (UAC) elevation prompts on every launch.

### 1.3 Objectives
The AShare project establishes the following engineering objectives:
- Deliver a **zero-account, local-only (USB and LAN/Hotspot TLS)** Windows + Android companion suite under the permissive Apache 2.0 license.
- Achieve **single-installer / single-app onboarding**, automating signed driver (`MttVDD 26.12.3`) verification and privileged Windows service registration once so daily usage requires zero administrator prompts.
- Ensure **immediate clean display teardown** (zero phantom monitor in Windows Display Settings after disconnect/exit, matching commercial tools such as spacedesk while keeping USB available for MTP file transfers and charging).
- Support **high-refresh (`60` / `120 fps`) 1080p video** and low-latency audio routing (`Phone + Laptop` / `Laptop only`).
- Provide **zero-stutter seamless cursor/keyboard control** (`125 Hz` UHID bridge) alongside **automatic cross-pasting** and **screen-edge / extended-display drag-and-drop file sharing**.

### 1.4 Scope of the Project
AShare covers:
- **Windows Host Application (`AShare.Windows`):** C# / WPF `.NET 10` desktop app (`win-x64`) + background `LocalSystem` Windows Service (`AShareService`) + Inno Setup installer script and portable zip builder.
- **Android Client Application (`com.ashare.app`):** Kotlin + Jetpack Compose application targeting Android 11 through Android 16 (`minSdk 30`, `targetSdk 36`).
- **Custom Multiplexed Framing Protocol:** Bidirectional TCP protocol (`HELLO ASHARE/1`, binary frames `0x01`–`0x0E`) over both ADB loopback forwarding and TLS 1.2/1.3 over Wi-Fi/Hotspot, plus reverse-ADB Share listener port `39084`.

---

## Chapter 2: Literature Survey & Comparative Analysis

| Feature / Property | **spacedesk** | **Link to Windows** | **Samsung Multi Control** | **Genymobile scrcpy** | **AShare (Proposed System)** |
|---|---|---|---|---|---|
| **Extended Second Monitor (Windows -> Phone)** | Yes | No | Second Screen (tablet only) | No (mirrors Android only) | **Yes (1080p @ 60/120 fps USB & Wi-Fi TLS)** |
| **Native HID Phone Control (Phone OS screen)** | No | Phone Screen (OEM limited) | Yes (Samsung Book + One UI only) | Yes (Mirror / `--mouse=uhid`) | **Yes (Mirror, Alt-capture, & Seamless Edge 125 Hz)** |
| **Cross-Device Audio Routing** | Basic | No | No | Phone -> PC audio | **Both directions (Second Screen PC->Phone + Music Share Phone->PC)** |
| **Automatic Cross-Pasting & Drag-and-Drop** | No | Cloud / Microsoft account | Samsung ecosystem only | Clipboard + drag APK/file | **Local USB & TLS clipboard + DropZone / Edge Drop / Share sheet** |
| **Cloud Account / OEM Lock-in Required** | Proprietary freeware | Microsoft Account required | Samsung Galaxy Book required | None | **None (Open-source Apache 2.0, works across OEMs)** |
| **Zero Daily Admin Prompts** | Service-based | Store app | Preinstalled driver | No admin needed | **Yes (`AShareService` handles driver pipe/PnP as `LocalSystem`)** |

---

## Chapter 3: System Requirements Specification

### 3.1 Hardware Requirements
- **Host PC:** x64 Windows PC/Laptop with DirectX 11 / DXGI Desktop Duplication support, WDDM display adapter, USB port (for wired mode) or Wi-Fi adapter / Mobile Hotspot capability.
- **Mobile Device:** Android smartphone (`ARM64` / `x86_64`) running Android 11 (API 30) or higher, hardware H.264 `MediaCodec` decoder, and USB cable (or shared Wi-Fi/Hotspot).

### 3.2 Software & Toolchain Requirements
- **Windows Runtime & SDK:** `.NET 10.0` Desktop Runtime (`win-x64`), WPF UI framework, Windows 10/11 SDK / Win32 APIs (`user32.dll`, `advapi32.dll`, `winmm.dll`, `dwmapi.dll`, `wtsapi32.dll`), Media Foundation (`mfplat.dll`, `mf.dll`).
- **Android SDK & Libraries:** Android Gradle Plugin `9.0.1`, Kotlin `2.3.20`, Java `25` (`minSdk 30`, `compileSdk 36`, `targetSdk 36`), Jetpack Compose BOM `2026.03.01` + Material 3, ZXing Android Embedded `4.3.0` (`Apache 2.0`).
- **Integrated System Components:**
  - `VirtualDrivers/Virtual-Display-Driver` (`MttVDD 26.12.3`, MIT License) — signed Indirect Display Driver (`IddCx`).
  - Android SDK Platform-Tools `37.0.1` (`adb.exe`, Apache 2.0) — bundled for USB forwarding, reverse forwarding, and ADB device management.
  - `Genymobile/scrcpy` `v5.1` (`scrcpy-win64-v5.1.zip`, Apache 2.0, SHA-256 verified on demand) — provides `scrcpy.exe` & `scrcpy-server` for UHID phone control and audio capture.

### 3.3 Non-Functional Requirements
- **Responsiveness & Zero Stutter:** Dedicated `AboveNormal` native message/Raw Input thread (`WM_INPUT`) and paced `8 ms` (`125 Hz`) writer loop in Seamless Control mode; zero heap allocations inside the mouse hook hot path.
- **Security & Privacy:** Strictly local peer-to-peer communication; SHA-256 digest checks on downloaded binaries (`MttVDD` driver archive & `scrcpy` archive); ephemeral ECDSA P-256 TLS 1.2/1.3 certificates with mandatory 64-hex SHA-256 fingerprint pinning on Android; filename & path traversal sanitization.
- **Display Cleanliness:** Guaranteed removal of `DISPLAY\MTT1337` via `AShareService` `pnputil /disable-device` upon phone disconnect, idle launch, and window exit.

---

## Chapter 4: System Architecture & Protocol Design

### 4.1 High-Level System Architecture

```mermaid
flowchart TD
    subgraph Windows ["Windows Host (AShare.Windows + AShareService)"]
        UI["MainWindow WPF (4 Modes + Settings + SessionBar)"]
        SVC["AShareService (LocalSystem Pipe: AShareControlPipe)"]
        VDD["Virtual Display Driver (Root\MttVDD / Pipe: MTTVirtualDisplayPipe)"]
        CAP["H264ScreenStreamer (DXGI Duplication + MF H.264) & WasapiAudioStreamer"]
        TRANS["UsbPhoneConnection (ADB TCP) & WifiPhoneHost (TLS 39082 / UDP 39083)"]
        CTRL["ScrcpyController & SeamlessPhoneControlBridge (Raw Input / WH_MOUSE_LL / 125Hz UHID)"]
        SHARE_W["ShareTransferCoordinator, ReverseShareReceiver (39084), & ExtendedScreenDropDock"]

        UI -->|"Control Pipe"| SVC
        SVC -->|"pnputil enable/disable + SETDISPLAYCOUNT"| VDD
        VDD -->|"Virtual Display Surface"| CAP
        CAP -->|"0x01/0x02 Video, 0x06/0x07 Audio"| TRANS
        UI -->|"Clipboard WM_CLIPBOARDUPDATE & DragDrop"| SHARE_W
        SHARE_W -->|"0x0A-0x0E Frames"| TRANS
        UI --> CTRL
        CTRL -->|"Reverse Port 39084"| SHARE_W
    end

    subgraph Android ["Android Device (com.ashare.app + scrcpy-server)"]
        ACT["MainActivity (Compose UI + Intent Receiver + ScopedClipboard)"]
        DEC["H264StreamPlayer (MediaCodec Surface) & AudioStreamPlayer (AudioTrack)"]
        STOR["ShareStorageHelper (MediaStore Images/Video/Downloads)"]
        SCR_SRV["scrcpy-server (shell UID 2000 UHID + IClipboard)"]

        TRANS <-->|"USB ADB 39081 or Wi-Fi TLS 39082"| ACT
        SHARE_W <-->|"ADB Reverse 39084"| ACT
        ACT --> DEC
        ACT <--> STOR
        CTRL <-->|"ADB Forwarded Socket (UHID + Clipboard)"| SCR_SRV
    end
```

### 4.2 Connection & Control Sequence Flows

```mermaid
sequenceDiagram
    participant U as User
    participant W as AShare Windows
    participant S as AShareService (LocalSystem)
    participant A as AShare Android

    U->>W: Connect USB / Scan Wi-Fi QR (Second Screen)
    W->>A: TCP / TLS Handshake ("HELLO ASHARE/1" -> "CONNECTED ASHARE/1")
    W->>A: 0x0E SESSION_MODE (0 = Second Screen, 1 = Share Only)
    alt Second Screen Mode (0)
        W->>S: ENSURE_ON
        S->>S: pnputil /enable-device + SETDISPLAYCOUNT 1
        W->>W: SetDisplayConfig(Extend) + Show ExtendedScreenDropDock
        W->>A: 0x01 VIDEO_CONFIG, 0x02 VIDEO_FRAME, 0x06/0x07 AUDIO
        A->>W: 0x08 TOUCH_EVENT, 0x03 PING, 0x0A-0x0D Clipboard/Files
    end
    U->>W: Click Disconnect (or tap Disconnect on Android)
    W->>S: SET_OFF (SETDISPLAYCOUNT 0 + pnputil /disable-device)
    W->>W: SetDisplayConfig(Internal) -> Windows returns cleanly to 1 screen
```

### 4.3 Multiplexed Binary Frame Protocol (`protocol/README.md`)
All USB (`127.0.0.1:39081` via `adb forward`), Wi-Fi TLS (`0.0.0.0:39082`), and Reverse-ADB (`127.0.0.1:39084` via `adb reverse`) streams use a uniform 5-byte big-endian frame envelope after the `HELLO ASHARE/1` handshake:

```text
+-----------+------------------------+----------------------------------+
| Type (1B) | Length (4B Big-Endian) | Payload (Length bytes)           |
+-----------+------------------------+----------------------------------+
```

| Type | Name | Direction | Payload & Purpose |
|---|---|---|---|
| `0x01` | `VIDEO_CONFIG` | Windows -> Android | `width` (4B) + `height` (4B) + `fps` (4B) H.264 decoder config |
| `0x02` | `VIDEO_FRAME` | Windows -> Android | H.264 Annex-B NAL units (`00 00 00 01` start codes) |
| `0x03` | `PING` | Android -> Windows | Empty keepalive every 2 seconds |
| `0x04` | `PONG` | Windows -> Android | Empty keepalive acknowledgment |
| `0x05` | `DISCONNECT` | Either | Clean session termination |
| `0x06` | `AUDIO_CONFIG` | Windows -> Android | `sampleRate` (4B) + `channels` (4B) + `bitsPerSample` (4B) |
| `0x07` | `AUDIO_PCM` | Windows -> Android | Signed 16-bit little-endian PCM samples |
| `0x08` | `TOUCH_EVENT` | Android -> Windows | `action` (`0/1/2`) + normalized float `x, y` (`0..1`) |
| `0x09` | `AUDIO_ROUTE` | Either | `0` = `Phone + Laptop`, `1` = `Laptop only` |
| `0x0A` | `CLIPBOARD_TEXT` | Either | UTF-8 plain text (capped at `1 MB`) |
| `0x0B` | `FILE_START` | Either | `transferId` (4B) + `fileSize` (8B) + sanitized filename + MIME |
| `0x0C` | `FILE_CHUNK` | Either | `transferId` (4B) + up to `64 KB` file chunk bytes |
| `0x0D` | `FILE_END` | Either | `transferId` (4B) + `status` (`0` = complete, `1` = cancelled/error) |
| `0x0E` | `SESSION_MODE` | Windows -> Android | `0` = Second Screen + Share, `1` = Share only (single laptop screen kept) |

---

## Chapter 5: Module-by-Module Implementation

### 5.1 Virtual Display Lifecycle & Background Service
- **`windows/service/Program.cs` (`AShareService`):** Native Win32 service binary (`SERVICE_WIN32_OWN_PROCESS`) running under `LocalSystem` with explicit `PipeSecurity` ACLs allowing `AuthenticatedUserSid` read/write access on `\\.\pipe\AShareControlPipe`. Implements `VERSION`, `STATUS`, `ENSURE_ON`, `SET_OFF`, and `REPAIR`. Disables all `Root\MttVDD` device instances during `SET_OFF` so Windows immediately unplugs `DISPLAY\MTT1337`.
- **`windows/VirtualDisplayLocator.cs`:** Enumerates active Windows displays (`EnumDisplayDevices`, `EnumDisplaySettingsEx`) specifically matching `Virtual Display` / `MttVDD` / `MTT1337`, performs session-only dynamic resolution/refresh rate switches (`1920×1080` @ `60`/`120 Hz`, `dwFlags = 0` without registry persistence), and executes `SetDisplayConfig` (`SdcTopologyExtend` / `SdcTopologyInternal`).
- **`windows/VirtualDisplayDriverInstaller.cs` & `InstallVirtualDisplayDriver.ps1`:** Fetches `MttVDD 26.12.3` from GitHub over HTTPS, verifies the `SHA-256` digest incrementally while reporting percentage progress, extracts into an isolated temp directory (cleaned up in `finally`), and runs PnPUtil + `SetupDi` device creation only when `Root\MttVDD` is absent.

### 5.2 Screen Capture, Video Encoding & Audio Streaming
- **`windows/H264ScreenStreamer.cs`:** Uses DXGI Desktop Duplication (`IDXGIOutputDuplication`), converts captured BGRA desktop frames to `NV12` using `unsafe` parallel pointer loops, and feeds Microsoft's synchronous Media Foundation H.264 encoder (`CLSID_CMSH264EncoderMFT`) configured for low latency (`CODECAPI_AVLowLatencyMode`). Handles desktop access loss, mode changes, and COM resource cleanup safely.
- **`windows/WasapiAudioStreamer.cs`:** Captures Windows default playback endpoint via WASAPI Loopback (`IMMDeviceEnumerator`, `IAudioCaptureClient`), parses `WAVEFORMATEX` with `Pack = 1` so `WAVE_FORMAT_EXTENSIBLE` IEEE-float endpoints convert cleanly to 16-bit PCM, and skips sending audio packets when `Laptop only` route is active.
- **`android/app/.../H264StreamPlayer.kt` & `AudioStreamPlayer.kt`:** Renders decoded H.264 NAL units onto an Android `SurfaceView` using `MediaCodec` (`KEY_LOW_LATENCY`) without unnecessary teardown on layout `surfaceChanged`, and plays queued PCM audio frames on a dedicated low-latency `AudioTrack` thread.

### 5.3 Wi-Fi TLS Pairing, Discovery & QR Integration
- **`windows/WifiPhoneHost.cs` & `QrCodeGenerator.cs`:** Generates an ephemeral ECDSA P-256 self-signed X.509 certificate per session, hosts a TLS 1.2/1.3 listener (`39082`) alongside UDP discovery (`39083`), renders pairing QR bitmaps in pure C#, compares pairing codes in constant time (`CryptographicOperations.FixedTimeEquals`), and throttles repeated failed guesses.
- **`android/app/.../WifiClient.kt` & `MainActivity.kt`:** Integrates in-app QR scanning (`zxing-android-embedded`), deep link handling (`ashare://pair?...`), broadcast UDP host discovery across Wi-Fi and mobile hotspots, and strict 64-hex SHA-256 TLS certificate fingerprint validation inside `X509TrustManager`.

### 5.4 Control Phone & High-Performance Seamless Bridge
- **`windows/ScrcpyInstaller.cs` & `ScrcpyController.cs`:** Downloads `Genymobile/scrcpy` `v5.1` on demand into `%LocalAppData%\AShare\scrcpy\v5.1`, enforces hardcoded SHA-256 verification (`c605b06a5875f54dcceecc499dcee0eca0e3102ecfacf738660c12dbcbdc78d4`), and manages **Mirror + Control** (`--mouse=sdk --mouse-bind=++++:bhsn --keyboard=uhid --push-target=/sdcard/Download/`) and **Alt-capture** (`--no-video --no-audio --mouse=uhid --keyboard=uhid`).
- **`windows/SeamlessPhoneControlBridge.cs`:** Runs an isolated Win32 message thread with `WH_MOUSE_LL`, `WH_KEYBOARD_LL`, `WM_INPUT` (Raw Input) and `AboveNormal` thread priority, streaming `5-byte` UHID mouse and `8-byte` HID keyboard reports at `125 Hz` (`WriterPaceMs = 8 ms`) directly to `scrcpy-server`. Maps `Esc` to Android Back (`MsgTypeBackOrScreenOn`), `Win` to Home, `Win+Tab` to Recent apps, syncs clipboard bidirectionally via `scrcpy-server` (`DEVICE_MSG_TYPE_CLIPBOARD` & `SC_CONTROL_MSG_TYPE_SET_CLIPBOARD`), and displays an edge drop target when dragging files toward the phone boundary.

### 5.5 Music Share & Bidirectional Clipboard / File Sharing
- **`windows/MusicShareController.cs`:** Streams Android audio to laptop speakers (`--audio-source=output` or `--audio-source=playback --audio-dup`), injects `KEYCODE_MEDIA_*` / `KEYCODE_VOLUME_*` via `adb`, and forwards physical keyboard media keys via `RegisterHotKey`.
- **`windows/ShareSessionSupport.cs`, `windows/ExtendedScreenDropDock.cs`, & `android/app/.../ShareStorageHelper.kt`:**
  - `ClipboardSyncGuard` prevents loopback echo loops and rapid duplicate sends; Windows `WM_CLIPBOARDUPDATE` retries transient `COMException` locks; Android sets clipboard on UI thread (`setPrimaryClip`) and reads foreground clipboard safely using `primaryClipDescription?.timestamp` checks to avoid Android 12+ paste-toast spam.
  - Files stream in `64 KB` chunks through ordered FIFO queues (`Channel` on Windows, `Executors.newSingleThreadExecutor` on Android), enforce leaf-filename sanitization & containment (`GetFullPath`), clean up `.part` and `IS_PENDING` entries on cancellation/disconnect, and integrate `ACTION_SEND` / `ACTION_SEND_MULTIPLE` + `MediaStore` (`Pictures/AShare`, `Movies/AShare`, `Downloads/AShare`).

---

## Chapter 6: UI/UX Design System & Accessibility

As specified in [DESIGN.md](../DESIGN.md), both Windows and Android follow calm `Operate` utility design principles:
- **60 : 30 : 10 Color Hierarchy:** `60%` neutral canvas (`#F4F7F7` Light / `#111616` Dark / `#000000` AMOLED), `30%` card surfaces (`#FFFFFF` / `#1A2121` / `#0B0E0E`), and `10%` teal accent (`#0D7A75` Light / `#3FD0C7` Dark & AMOLED).
- **Golden Ratio ($\varphi \approx 1.618$) Scale:** Spacing increments (`5 / 8 / 13 / 21 / 34`), typography hierarchy (`12 / 13–14 / 21 / 34`), and a `38.2% : 61.8%` QR/info split on pairing cards.
- **Themes & Navigation:** Supports **Follow system**, **Light**, **Dark**, and **AMOLED black** (`MainWindow.xaml.cs` DWM titlebar sync; Android Material 3 `Color.kt`, `Type.kt`, `Theme.kt` with edge-to-edge system bar icon contrast), sequential keyboard `TabIndex` order, sticky `SessionBar`, and dismissible quick guides.

---

## Chapter 7: Security, Privacy & Licensing Compliance

1. **Zero Cloud Telemetry / Zero Credential Storage:** No external backend servers, analytics SDKs, or user accounts; signing secrets are strictly excluded via `.gitignore` and environment variables (`ASHARE_KEYSTORE_*`).
2. **Binary & Driver Integrity:** Both external runtime downloads (`VirtualDisplayDriver-x64.Driver.Only.zip` and `scrcpy-win64-v5.1.zip`) verify SHA-256 hashes before extraction or execution, and validate HTTPS `github.com` origins.
3. **Authenticated Local Transport:** Wi-Fi pairing generates an ephemeral ECDSA P-256 TLS certificate per session, enforces 64-hex fingerprint pinning on Android (`WifiClient.kt`), compares 6-digit pairing secrets in fixed time, and throttles failed handshake attempts; USB connections bind strictly to `127.0.0.1` loopback (`adb forward` / `adb reverse`).
4. **Scoped Storage & Traversal Defense:** Android uses scoped `MediaStore` APIs (`IS_PENDING = 1` until verified complete) requiring zero `WRITE_EXTERNAL_STORAGE` permissions; Windows sanitizes `/` & `\`, control characters, and reserved device names (`CON`, `PRN`, `NUL`, etc.), verifies `Path.GetFullPath` containment inside `%USERPROFILE%\Downloads\AShare`, and rejects oversized frames or handshake lines (`4096 B` cap).
5. **License Hygiene:** AShare source is Apache 2.0 ([LICENSE](../LICENSE)), with MIT attribution for `Virtual-Display-Driver` ([VirtualDisplayDriver-LICENSE.txt](../licenses/VirtualDisplayDriver-LICENSE.txt)) and Apache 2.0 / component notices documented in [THIRD_PARTY_NOTICES.md](../THIRD_PARTY_NOTICES.md) and `windows/tools/platform-tools/NOTICE.txt`.

---

## Chapter 8: System Testing & Verification

All phases of AShare were incrementally built and verified against the live toolchain and physical test hardware (`SM_M346B` Android device over USB & Wi-Fi, x64 Windows 11 laptop):

| Phase / Scope | Verification Performed | Observed Result |
|---|---|---|
| **Windows Build & Service Packaging** | `dotnet build windows\AShare.Windows.csproj --no-restore --nologo` + `windows\installer\Build-AShareInstaller.ps1 -SkipInstallerCompile` | Compiled Debug & Release (`AShare.Windows.dll` + `AShare.Service.dll`) with **0 warnings, 0 errors**; generated `dist\publish\`, portable ZIP, and `dist\SHA256SUMS.txt`. |
| **Android Debug & Release APKs** | `gradlew.bat --no-configuration-cache --no-daemon --console=plain assembleDebug assembleRelease` | `BUILD SUCCESSFUL`; `lintVitalRelease` passed cleanly; produced `app-debug.apk` and `app-release-unsigned.apk`. |
| **Virtual Display Lifecycle** | Live Windows inspection (`pnputil /enum-devices`, `WmiMonitorBasicDisplayParams`, `QueryDisplayConfig`) + `AShareService` v2 | Verified `ROOT\DISPLAY\0000` disables cleanly on disconnect/idle so `DISPLAY\MTT1337` disappears from Windows Display Settings immediately while USB remains usable for file transfer/charging. |
| **Share Engine Unit Harness** | Standalone .NET test harness against `ShareSessionSupport.cs` | Passed filename sanitization (`../../evil\..\CON.txt` -> `_CON.txt`, `..` -> `shared-file.bin`), `ClipboardSyncGuard` loop/burst suppression, 0-byte & multi-chunk (`>128 KB`) file round-trip, duplicate disambiguation, and aborted `.part` temp cleanup. |
| **On-Device Deployment** | `adb -s RZCW82182GR install -r app-debug.apk` + `am start -W com.ashare.app/.MainActivity` | Installed cleanly; cold launch `Status: ok`, running process confirmed (`com.ashare.app`), zero `AndroidRuntime:E` fatal exceptions in `logcat`; owner verified Second Screen, Control Phone, Music Share, Clipboard Sync, and Drag-and-Drop on-device. |
| **Final Code Review Audit** | Full 34-file static review (`windows/`, `android/`, `protocol/`) | Resolved 31 critical/major/minor findings (self-await deadlock in `SeamlessPhoneControlBridge`, `WAVEFORMATEX` `Pack = 1` audio float bug, strict Wi-Fi TLS pinning requirement, multi-monitor `fallbackSecondary` guard, Compose `remember` touch coordinates, socket/timeout error guards). |

---

## Chapter 9: Conclusion & Future Enhancements

### 9.1 Conclusion
AShare successfully demonstrates that a cohesive, open-source, locally operated cross-device system can unify virtual display extension, low-latency audio streaming, zero-stutter HID peripheral control, and bidirectional clipboard/file sharing across Windows and Android without relying on cloud accounts, OEM lock-in, or recurring administrator prompts. Rigorous static review and real-device validation across all ten phases resolved subtle systems-level challenges spanning WDDM indirect display teardown, `WAVEFORMATEX` struct packing, Raw Input HID pacing, and Android scoped storage.

### 9.2 Future Enhancements
- **Windows-on-ARM (`arm64`) Driver Support:** Add native ARM64 virtual display driver installation once upstream `Virtual-Display-Driver` ARM64 signing stabilizes.
- **Inno Setup CI Pipeline & Signed Releases:** Automate Inno Setup `AShare-Setup-1.0.0.exe` and code-signed/Play-signed release artifacts via GitHub Actions.
- **Rich Clipboard Formats (Images / HTML):** Extend frame `0x0A` (or add a dedicated image clip frame) to cross-paste screenshots and bitmap images directly between Snipping Tool and Android apps.
- **Multi-Monitor Touch Mapping & Hardware MF H.264 Async Pipeline:** Support async GPU hardware encoders (`MFT` Direct3D11 surfaces) alongside multi-device selection on the home screen.

---

## References

1. Microsoft Learn — *Windows Display Configuration (`SetDisplayConfig`, `QueryDisplayConfig`)*: <https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-setdisplayconfig>
2. Microsoft Learn — *DXGI Desktop Duplication API & Media Foundation H.264 Video Encoder*: <https://learn.microsoft.com/en-us/windows/win32/direct3ddxgi/desktop-dup-api>
3. Microsoft Learn — *WASAPI Loopback Recording & `AddClipboardFormatListener` (`WM_CLIPBOARDUPDATE`)*: <https://learn.microsoft.com/en-us/windows/win32/api/winuser/nf-winuser-addclipboardformatlistener>
4. Microsoft Learn — *PnPUtil Command Syntax*: <https://learn.microsoft.com/en-us/windows/hardware/drivers/devtest/pnputil-command-syntax>
5. Android Developers — *Jetpack Compose, `MediaCodec`, `AudioTrack`, Scoped Storage (`MediaStore`), & `ClipboardManager`*: <https://developer.android.com/develop>
6. VirtualDrivers — *Virtual Display Driver (IddCx `26.12.3`, MIT License)*: <https://github.com/VirtualDrivers/Virtual-Display-Driver>
7. Genymobile — *scrcpy (`v5.1`, Apache License 2.0) Control & Device Protocol*: <https://github.com/Genymobile/scrcpy>
8. JourneyApps — *ZXing Android Embedded (`4.3.0`, Apache License 2.0)*: <https://github.com/journeyapps/zxing-android-embedded>

# Phase 8: Control Phone Mode - Research

**Researched:** 2026-12-21
**Domain:** Windows 11 (.NET 10 WPF) process/ADB orchestration with `Genymobile/scrcpy` v5.1 UHID input control
**Confidence:** HIGH

<phase_requirements>
## Phase Requirements

| ID | Description | Research Support |
|----|-------------|------------------|
| CTRL-01 | User can launch **Mirror + Control** (phone shown in a laptop window with `--keyboard=uhid --mouse=uhid`) over USB or wireless ADB. | Official `scrcpy` v5.1 flags `--keyboard=uhid --mouse=uhid` + `-s <serial>` (`[CITED: github.com/Genymobile/scrcpy/v5.1/doc/mouse.md]`, `[CITED: github.com/Genymobile/scrcpy/v5.1/doc/connection.md]`); target selection across USB and TCP/IP `adb devices -l` rows (`[VERIFIED: windows/UsbPhoneConnection.cs:453-481]`). |
| CTRL-02 | User can launch **Mouse & Keyboard only** (`--no-video --no-audio --keyboard=uhid --mouse=uhid`) with a clear hint on how to release the captured mouse (`Alt`). | Official `scrcpy` v5.1 flags `--no-video --no-audio --keyboard=uhid --mouse=uhid` keep a lightweight SDL control focus window (`[CITED: github.com/Genymobile/scrcpy/v5.1/doc/video.md]`, `[CITED: github.com/Genymobile/scrcpy/v5.1/doc/audio.md]`); pressing `Alt` (or `Super`) toggles mouse capture/release (`[CITED: github.com/Genymobile/scrcpy/v5.1/doc/mouse.md]`). |
| CTRL-03 | AShare manages `scrcpy-win64-v5.1.zip` automatically (downloads from official GitHub release, verifies SHA-256 `c605b06a5875f54dcceecc499dcee0eca0e3102ecfacf738660c12dbcbdc78d4`, extracts locally, reuses AShare's bundled `adb.exe` via `ADB` env var). | Verified release asset metadata (`scrcpy-win64-v5.1.zip`, size `11573911`, `sha256:c605b06a5875f54dcceecc499dcee0eca0e3102ecfacf738660c12dbcbdc78d4`) (`[VERIFIED: api.github.com/repos/Genymobile/scrcpy/releases/tags/v5.1]`); reuse `VirtualDisplayDriverInstaller` HTTPS + `IncrementalHash` SHA-256 + `ZipFile` pattern (`[VERIFIED: windows/VirtualDisplayDriverInstaller.cs:81-155]`); pass full `adb.exe` path via `ProcessStartInfo.Environment["ADB"]` (`[CITED: github.com/Genymobile/scrcpy/v5.1/FAQ.md]`). |
| CTRL-04 | User can pair and connect over Android 11+ wireless debugging (`adb pair` + `adb connect`) directly from AShare's UI, with a clear security warning not to leave wireless debugging enabled on public Wi-Fi. | Verified bundled `adb.exe` 37.0.1 supports `pair HOST[:PORT] [PAIRING CODE]` and `connect HOST[:PORT]` (`[VERIFIED: windows/tools/platform-tools/adb.exe --help]`); pairing port differs from connection port (`[CITED: developer.android.com/tools/adb#wireless]`). |
| CTRL-05 | Clear, beginner-friendly error messages for missing phone, USB debugging off, or Xiaomi *USB debugging (Security settings)* required. | Parse `adb devices -l` states (`unauthorized`, `offline`, empty) and `scrcpy` stderr patterns (`Could not find any ADB device`, `Device is unauthorized`, `INJECT_EVENTS` / `SecurityException`, `/dev/uhid` `EACCES`) into actionable guidance (`[CITED: github.com/Genymobile/scrcpy/v5.1/FAQ.md]`). |
| CTRL-06 | Clean stop/cleanup on disconnect or window close, and credit `scrcpy` (Apache 2.0) in `THIRD_PARTY_NOTICES.md`. | Graceful SDL shutdown (`CloseMainWindow()` with short timeout, then `Kill(entireProcessTree: true)`) hooked into Stop button, `Exited` event, and `MainWindow_Closing` (`[VERIFIED: windows/MainWindow.xaml.cs:412-429]`); update `THIRD_PARTY_NOTICES.md` (`[VERIFIED: THIRD_PARTY_NOTICES.md:22]`). |

</phase_requirements>

## Summary

Phase 8 adds **Control Phone Mode** to the Windows WPF app (`net10.0-windows`) so users can control an Android phone using the laptop's mouse and keyboard over USB or Android 11+ wireless debugging, without adding any third-party NuGet packages or bundling `scrcpy` in the repository. On demand, AShare downloads the official `Genymobile/scrcpy` `v5.1` Windows x64 archive (`scrcpy-win64-v5.1.zip`), verifies its SHA-256 digest (`c605b06a5875f54dcceecc499dcee0eca0e3102ecfacf738660c12dbcbdc78d4`) before extraction, extracts it into `%LocalAppData%\AShare\scrcpy\v5.1`, and launches `scrcpy.exe` with `ADB` pointed directly to AShare's bundled `adb.exe` (Android Platform-Tools `37.0.1`) so `scrcpy` shares the single existing ADB server.

Two launch modes cover the feature: **Mirror + Control** (`--keyboard=uhid --mouse=uhid`) displays the phone screen in a `scrcpy` window with physical HID mouse/keyboard simulation, and **Mouse & Keyboard only** (`--no-video --no-audio --keyboard=uhid --mouse=uhid`) opens `scrcpy`'s lightweight SDL capture window with zero video/audio overhead so the user can look directly at their phone while moving the cursor onto it. In both UHID modes, pressing **`Alt`** (or `Super`) toggles mouse capture so the user can return the cursor to Windows. AShare also exposes an in-app Android 11+ wireless debugging pairing flow (`adb pair <ip:port> <code>` followed by `adb connect <ip:port>`) alongside an explicit security warning against leaving wireless debugging enabled on public Wi-Fi, plus beginner-friendly error translation for missing/unauthorized devices and Xiaomi MIUI/HyperOS *USB debugging (Security settings)* restrictions.

**Primary recommendation:** Extract shared ADB execution/device-enumeration into a dedicated `AdbClient` helper (reused by `UsbPhoneConnection`, wireless debugging pairing, and `ScrcpyController`), implement `ScrcpyManager` using `VirtualDisplayDriverInstaller`'s HTTPS + streaming SHA-256 verification pattern with staged atomic extraction into `%LocalAppData%\AShare\scrcpy\v5.1`, and wire a **Control Phone** card into `MainWindow.xaml` / `MainWindow.xaml.cs` with graceful process teardown in `MainWindow_Closing`.

## Architectural Responsibility Map

| Capability | Primary Tier | Secondary Tier | Rationale |
|------------|-------------|----------------|-----------|
| `scrcpy-win64-v5.1.zip` download, SHA-256 verification, and local extraction | Windows WPF App (`ScrcpyManager`) | Local File System (`%LocalAppData%\AShare\scrcpy\v5.1`) | Runs unprivileged in user profile; no driver/service elevation needed (`AShare.Service` stays scoped to virtual display recovery). |
| ADB server lifecycle, device enumeration, `adb pair`, `adb connect` | Windows WPF App (`AdbClient`) | Bundled `windows/tools/platform-tools/adb.exe` (`37.0.1`) | Single ADB binary avoids server version mismatches; `UsbPhoneConnection` already depends on this exact binary. |
| `scrcpy.exe` process launch, stderr parsing, graceful stop/cleanup | Windows WPF App (`ScrcpyController`) | `MainWindow` (`Closing` + UI state) | `MainWindow` owns user-facing session lifecycle and must terminate child `scrcpy` processes before exiting. |
| HID mouse/keyboard injection & screen mirroring on phone | External `scrcpy.exe` + on-device `scrcpy-server` | Android kernel UHID (`/dev/uhid`) | Handled natively by `Genymobile/scrcpy` v5.1 over ADB; no changes required in the AShare Android Kotlin app. |

## Standard Stack

### Core
| Library / Tool | Version | Purpose | Why Standard |
|----------------|---------|---------|--------------|
| .NET WPF (`net10.0-windows`) | 10.0 (`SDK 10.0.405`) | Desktop UI, `HttpClient`, `IncrementalHash`, `ZipFile`, `Process` | Existing Windows app stack; zero external NuGet dependencies (`[VERIFIED: windows/AShare.Windows.csproj:1-11]`, `[VERIFIED: THIRD_PARTY_NOTICES.md:16]`). |
| `Genymobile/scrcpy` (`scrcpy-win64-v5.1.zip`) | `v5.1` (Apache-2.0) | Phone screen mirroring + UHID mouse/keyboard control | Official upstream release; supports `--keyboard=uhid`, `--mouse=uhid`, `--no-video`, `--no-audio`, `-s`, and `ADB` env var (`[VERIFIED: api.github.com/repos/Genymobile/scrcpy/releases/tags/v5.1]`). |
| Bundled `adb.exe` | `37.0.1` (Android SDK Platform-Tools) | USB/Wi-Fi device discovery, `adb pair`, `adb connect`, ADB server shared with `scrcpy` | Already bundled and copied to `$(OutDir)tools\platform-tools\` (`[VERIFIED: windows/AShare.Windows.csproj:14]`, `[VERIFIED: THIRD_PARTY_NOTICES.md:18]`). |

### Supporting
| Component | Source | Purpose | When to Use |
|-----------|--------|---------|-------------|
| `System.Security.Cryptography.IncrementalHash` | BCL (.NET 10) | Streaming SHA-256 verification during zip download | Always during download before touching `ZipFile.ExtractToDirectory` (`[VERIFIED: windows/VirtualDisplayDriverInstaller.cs:128-147]`). |
| `System.IO.Compression.ZipFile` | BCL (.NET 10) | Extracting `scrcpy-win64-v5.1.zip` | Only after SHA-256 matches `c605b06a5875f54dcceecc499dcee0eca0e3102ecfacf738660c12dbcbdc78d4`. |

### Alternatives Considered
| Instead of | Could Use | Tradeoff |
|------------|-----------|----------|
| `ADB` env var pointing to bundled `adb.exe` | Letting `scrcpy` run its own `scrcpy\v5.1\adb.exe` | Using `scrcpy`'s copy can trigger ADB server version mismatch / kill-and-restart cycles that drop active `UsbPhoneConnection` sessions (`[CITED: github.com/Genymobile/scrcpy/v5.1/FAQ.md]`). |
| Pinning exact `scrcpy-win64-v5.1.zip` URL + SHA-256 | Querying `api.github.com` release JSON on every install | Pinned download URL + hardcoded SHA-256 avoids unauthenticated GitHub API rate limits (60/hr) and guarantees exact binary integrity (`[VERIFIED: api.github.com/repos/Genymobile/scrcpy/releases/tags/v5.1]`). |
| Staged extraction into `%LocalAppData%\AShare\scrcpy\v5.1` | Bundling `scrcpy-win64-v5.1.zip` inside git/installer | Keeps repo lightweight and avoids bundling LGPL/GPL FFmpeg/SDL DLLs in AShare's repository (`[VERIFIED: THIRD_PARTY_NOTICES.md:22]`). |

**Installation:** No NuGet packages to install. `scrcpy-win64-v5.1.zip` (`11,573,911` bytes) is downloaded at runtime on first use from `https://github.com/Genymobile/scrcpy/releases/download/v5.1/scrcpy-win64-v5.1.zip`.

## Package Legitimacy Audit

Not applicable for NuGet/npm/PyPI — AShare Windows uses zero third-party NuGet packages (`[VERIFIED: windows/AShare.Windows.csproj:1-23]`). External binary provenance verified directly from official upstream GitHub release:

| Artifact | Source | Release Date | Size | SHA-256 | License | Disposition |
|----------|--------|--------------|------|---------|---------|-------------|
| `scrcpy-win64-v5.1.zip` | `https://github.com/Genymobile/scrcpy/releases/tags/v5.1` | 2026-12-11 | `11573911` bytes | `c605b06a5875f54dcceecc499dcee0eca0e3102ecfacf738660c12dbcbdc78d4` | Apache-2.0 | Approved (`[VERIFIED: api.github.com/repos/Genymobile/scrcpy/releases/tags/v5.1]`) |

## Architecture Patterns

### System Architecture Diagram

```text
+-------------------------------------------------------------------------+
| MainWindow (WPF UI)                                                     |
|  - Mode: [Mirror + Control] | [Mouse & Keyboard only]                   |
|  - Target selector (USB / Wireless ADB devices) + Alt-release hint      |
|  - Wireless Debugging expander (Pair ip:port+code -> Connect ip:port    |
|    + public Wi-Fi security warning)                                     |
+--------------------+-------------------------------+--------------------+
                     |                               |
                     v                               v
+----------------------------------+   +----------------------------------+
| AdbClient (shared with           |   | ScrcpyInstaller                  |
| UsbPhoneConnection)              |   |  - Check %LocalAppData%\AShare\  |
|  - Uses bundled tools\           |   |    scrcpy\v5.1\scrcpy.exe        |
|    platform-tools\adb.exe        |   |  - Download from github.com      |
|  - devices -l (USB + TCP/IP)     |   |  - Streaming SHA-256 check       |
|  - pair <ip:port> <code>         |   |  - Staged extract + atomic move  |
|  - connect <ip:port>             |   +----------------+-----------------+
+--------------------+-------------+                    |
                     |                                  |
                     +----------------+-----------------+
                                      |
                                      v
+-------------------------------------------------------------------------+
| ScrcpyController                                                        |
|  - Sets env ADB=<AppContext.BaseDirectory>\tools\platform-tools\adb.exe |
|  - Launches scrcpy.exe -s <serial> [mode flags]                         |
|    * Mirror + Control: --keyboard=uhid --mouse=uhid                     |
|    * Mouse & KB only:  --no-video --no-audio --keyboard=uhid            |
|                        --mouse=uhid                                     |
|  - Redirects stdout/stderr -> friendly error mapper                     |
|  - StopAsync / MainWindow_Closing: CloseMainWindow() -> Kill tree       |
+-------------------------------------------------------------------------+
```

### Recommended Project Structure
```text
windows/
├── AdbClient.cs                  # Shared adb.exe locator, runner, device list (USB + Wi-Fi), pair/connect
├── ScrcpyInstaller.cs            # Safe HTTPS download, SHA-256 verification, atomic extract to %LocalAppData%\AShare\scrcpy\v5.1
├── ScrcpyController.cs           # Process lifecycle, ADB env var, flags, stderr error mapping, graceful stop
├── UsbPhoneConnection.cs         # Refactored to delegate RunAdbAsync / bundled adb.exe path to AdbClient
├── MainWindow.xaml               # Control Phone card + Wireless Debugging pairing expander + Alt-release hint
└── MainWindow.xaml.cs            # UI handlers, device refresh, error display, MainWindow_Closing cleanup
THIRD_PARTY_NOTICES.md            # Updated to credit Genymobile/scrcpy v5.1 (Apache 2.0) on-demand download
```

### Pattern 1: Safe Download, SHA-256 Verification, and Atomic Extraction
**What:** Download `scrcpy-win64-v5.1.zip` over HTTPS from `github.com`, compute SHA-256 incrementally while streaming to disk, verify exact hex match before extracting, and extract into a temporary staging folder before moving into `%LocalAppData%\AShare\scrcpy\v5.1`.
**When to use:** Before launching `scrcpy.exe` whenever `%LocalAppData%\AShare\scrcpy\v5.1\scrcpy.exe` (and companion `scrcpy-server`) does not already exist.
**Details:**
- Reuses `VirtualDisplayDriverInstaller.cs` safeguards (`[VERIFIED: windows/VirtualDisplayDriverInstaller.cs:81-155]`):
  - Enforce x64 Windows: `Environment.Is64BitOperatingSystem && RuntimeInformation.OSArchitecture == Architecture.X64`.
  - Validate initial URI is `https://` and host is `github.com`.
  - Stream to temp file via `IncrementalHash.CreateHash(HashAlgorithmName.SHA256)` and compare `Convert.ToHexString(hash.GetHashAndReset())` case-insensitively against `"c605b06a5875f54dcceecc499dcee0eca0e3102ecfacf738660c12dbcbdc78d4"`.
  - Delete temp zip if hash fails so a corrupted file is never left behind or extracted.
- **Zip layout handling:** Official `scrcpy-win64-vX.X.zip` archives contain a single top-level folder (`scrcpy-win64-v5.1/scrcpy.exe`, `scrcpy-server`, `adb.exe`, DLLs, `doc/`) (`[CITED: github.com/Genymobile/scrcpy/v5.1/doc/windows.md]`). Extract to `%LocalAppData%\AShare\scrcpy\.staging-<guid>`, locate `scrcpy.exe` via `Directory.EnumerateFiles(stagingExtractDir, "scrcpy.exe", SearchOption.AllDirectories).SingleOrDefault()`, verify `scrcpy-server` is in the same directory, then move that directory to `%LocalAppData%\AShare\scrcpy\v5.1` (replacing any incomplete partial folder) and clean up `.staging-<guid>`. This guarantees `%LocalAppData%\AShare\scrcpy\v5.1\scrcpy.exe` is always at a predictable path and never half-extracted if canceled mid-run.
- Guard concurrent clicks/installs with a `SemaphoreSlim(1, 1)`.

### Pattern 2: `scrcpy` v5.1 Flags, `ADB` Env Var, and Target Selection
**What:** Launch `scrcpy.exe` with `ProcessStartInfo` configured to hide the Windows console window (`CreateNoWindow = true`, `UseShellExecute = false`), capture `stdout`/`stderr`, set `ADB` to AShare's bundled `adb.exe`, and pass exact mode + serial arguments via `ArgumentList`.
**Verified command arguments (`Genymobile/scrcpy` v5.1):**
- **Mirror + Control (CTRL-01):**
  `-s <serial> --keyboard=uhid --mouse=uhid` (`[CITED: github.com/Genymobile/scrcpy/v5.1/doc/mouse.md]`, `[CITED: github.com/Genymobile/scrcpy/v5.1/doc/keyboard.md]`, `[CITED: github.com/Genymobile/scrcpy/v5.1/doc/connection.md]`)
- **Mouse & Keyboard only (CTRL-02):**
  `-s <serial> --no-video --no-audio --keyboard=uhid --mouse=uhid` (`[CITED: github.com/Genymobile/scrcpy/v5.1/doc/video.md]`, `[CITED: github.com/Genymobile/scrcpy/v5.1/doc/audio.md]`)
  - Note: `--no-video --no-audio` still opens `scrcpy`'s small SDL window because SDL requires a focused window to capture mouse/keyboard events; clicking inside captures the cursor onto the phone, and pressing **`Alt`** (or `Super`) releases the cursor back to Windows (`[CITED: github.com/Genymobile/scrcpy/v5.1/doc/mouse.md]`).
- **`ADB` environment variable (CTRL-03):**
  `startInfo.Environment["ADB"] = Path.Combine(AppContext.BaseDirectory, "tools", "platform-tools", "adb.exe");`
  - Crucial: `ADB` MUST point to the full `adb.exe` file path, **not** its parent directory (`[CITED: github.com/Genymobile/scrcpy/v5.1/FAQ.md]`).
- **Target serial (`-s <serial>`):**
  - `adb devices -l` outputs rows `<serial> <state> [model:...]`.
  - USB serials do not contain `:` (and ignore `emulator-*`); wireless ADB serials look like `192.168.1.42:37123` (contain `:`) (`[VERIFIED: windows/UsbPhoneConnection.cs:468-473]`).
  - Passing `-s <serial>` explicitly prevents `ERROR: Multiple ADB devices` when both a USB cable and wireless ADB (or emulator) are present (`[CITED: github.com/Genymobile/scrcpy/v5.1/doc/connection.md]`).

### Pattern 3: Android 11+ Wireless Debugging Pair & Connect (CTRL-04)
**What:** Expose two clear inputs in AShare's Control Phone card (collapsed/expandable or tabbed under **Wireless debugging**):
1. **Pair (one-time per network/computer):** `IP:Port` + `6-digit pairing code` -> runs `adb pair <ip:port> <code>`.
2. **Connect:** `IP:Port` (the *different* connection port shown on the main **Wireless debugging** screen, NOT the pairing popup port) -> runs `adb connect <ip:port>`.
**Verified behavior (`adb.exe` 37.0.1):**
- `adb pair HOST[:PORT] [PAIRING CODE]` accepts the 6-digit code directly as the second positional argument, avoiding interactive stdin prompts (`[VERIFIED: windows/tools/platform-tools/adb.exe --help]`).
- Validate input before invoking `adb`: valid IPv4/host + port `1..65535` (regex/IPEndPoint parsing) and 6-digit numeric pairing code, passed via `ProcessStartInfo.ArgumentList` (no shell interpolation).
- Parse `adb connect` stdout/stderr carefully: `adb connect` can exit `0` even when returning `"failed to connect to ..."` or `"cannot connect to ..."`, whereas `"connected to "` / `"already connected to "` indicates success (`[ASSUMED — verify against adb.exe output format during execution]`).
- Always show a visible inline security warning in the Wireless Debugging UI: *"Only enable Wireless debugging on trusted private Wi-Fi. Turn it off before joining public Wi-Fi."*

### Pattern 4: Error Mapping & Clean Process Termination (CTRL-05, CTRL-06)
**What:** Map `adb` and `scrcpy` failure outputs to beginner-friendly messages, and guarantee clean process shutdown.
**Error translation matrix:**

| Condition / Stderr / Output Signal | Friendly User Message |
|------------------------------------|-----------------------|
| No rows with `device` state in `adb devices -l` (and none `unauthorized`) | `"No phone found. Connect a USB cable (set to File Transfer) or connect over Wireless debugging, and make sure USB debugging is turned on in Developer options."` |
| Row with state `unauthorized` or stderr contains `Device is unauthorized` | `"Unlock your phone and tap Allow on the \"Allow USB debugging?\" prompt."` (`[VERIFIED: windows/UsbPhoneConnection.cs:462-466]`) |
| Row with state `offline` | `"Phone connection is offline. Unplug and replug the USB cable, or toggle Wireless debugging off and on."` |
| Stderr contains `USB debugging` / `no permissions` / `Could not find any ADB device` | `"Phone did not allow control yet. Check that USB debugging is enabled in Developer options and approve this computer."` |
| Stderr contains `INJECT_EVENTS` or `SecurityException` | `"Xiaomi / MIUI / HyperOS phones require an extra setting: open Developer options -> turn on \"USB debugging (Security settings)\" (SIM card & Mi Account may be needed), then reboot your phone."` (`[CITED: github.com/Genymobile/scrcpy/v5.1/FAQ.md]`) |
| Stderr contains `/dev/uhid` and (`Permission denied` or `EACCES`) | `"This phone blocked UHID virtual mouse/keyboard access. Try enabling \"USB debugging (Security settings)\" on Xiaomi/HyperOS and rebooting, or update Android."` |
| `adb pair` fails (`protocol fault`, `Failed: Wrong password`, timeout) | `"Wireless pairing failed. Re-open \"Pair device with pairing code\" on your phone and enter the current IP:port and 6-digit code (both change each time)."` |
| `adb connect` fails (`cannot connect`, `failed to connect`, `refused`) | `"Could not connect to wireless debugging. Use the IP:port shown on the main Wireless debugging screen (not the pairing code port) and check both devices are on the same Wi-Fi."` |

**Clean termination (CTRL-06):**
- On **Stop** button click or `MainWindow_Closing`:
  1. Call `process.CloseMainWindow()` so `scrcpy` receives `WM_CLOSE` and tears down SDL + UHID virtual input devices cleanly on Android.
  2. Wait up to `1500 ms` (`WaitForExitAsync` with `CancellationTokenSource`); if still running, call `process.Kill(entireProcessTree: true)` and `await process.WaitForExitAsync()`.
  3. Hook `process.Exited` (`EnableRaisingEvents = true`) so closing the `scrcpy` window manually resets AShare's Control Phone UI state and surfaces any non-zero exit error.
  4. `MainWindow_Closing` already cancels the close (`e.Cancel = true`), awaits async cleanup, sets `closeAfterCleanup = true`, and re-invokes `Close` (`[VERIFIED: windows/MainWindow.xaml.cs:412-429]`); add `await scrcpyController.StopAsync();` right alongside `phoneConnection.DisconnectAsync()` and `wifiHost.StopHostingAsync()`.

### Anti-Patterns to Avoid
- **Setting `ADB` to a directory path:** `ADB` must be `...\adb.exe`, not `...\platform-tools\`. A directory path causes `scrcpy` startup failure (`CreateProcessW() error 2`) (`[CITED: github.com/Genymobile/scrcpy/v5.1/FAQ.md]`).
- **Passing `--no-window` in Mouse & Keyboard only mode:** `--no-window` disables video AND control in `scrcpy` (`[CITED: github.com/Genymobile/scrcpy/v5.1/doc/audio.md]`). Use `--no-video --no-audio --keyboard=uhid --mouse=uhid` so the SDL capture window still opens.
- **Extracting directly into `%LocalAppData%\AShare\scrcpy\v5.1` without staging:** A canceled or failed extract leaves a broken `v5.1` directory that subsequent runs mistake for an installed copy.
- **Using `UseShellExecute = true` or string-concatenated command arguments:** Always use `UseShellExecute = false` and `ProcessStartInfo.ArgumentList.Add(...)` so IP/serial/pairing inputs cannot inject shell syntax and `Environment["ADB"]` works.

## Don't Hand-Roll

| Problem | Don't Build | Use Instead | Why |
|---------|-------------|-------------|-----|
| Phone screen decode, H.264/HEVC mirror, and kernel HID mouse/keyboard injection | Custom ADB socket + `scrcpy-server` protocol client | `Genymobile/scrcpy` `v5.1` (`scrcpy.exe`) | Protocol, codec negotiation, UHID descriptors, and SDL input capture are non-trivial and already maintained upstream. |
| Zip integrity & extraction | External PowerShell `Expand-Archive` or `curl.exe` | `.NET HttpClient` + `IncrementalHash(SHA256)` + `ZipFile.ExtractToDirectory` | Already proven in `VirtualDisplayDriverInstaller.cs`; no shell spawning or encoding pitfalls (`[VERIFIED: windows/VirtualDisplayDriverInstaller.cs:121-150]`). |
| Separate ADB daemon | Using `scrcpy`'s internal `adb.exe` | Shared `windows/tools/platform-tools/adb.exe` via `ADB` env var | Prevents port 5037 server kills/restarts that break active `UsbPhoneConnection` streams. |

## Common Pitfalls

### Pitfall 1: Two Different Ports in Android 11+ Wireless Debugging
**What goes wrong:** Users enter the pairing port from the *"Pair device with pairing code"* popup into `adb connect`, which fails with connection refused.
**Why it happens:** Android's Wireless debugging uses one ephemeral port while the pairing dialog is open (`adb pair`), and a *different* ephemeral port on the main Wireless debugging screen (`adb connect`) (`[CITED: developer.android.com/tools/adb#wireless]`).
**How to avoid:** Label the two fields clearly in `MainWindow.xaml` (e.g., **Pairing IP:port + 6-digit code** vs **Connect IP:port**), and show an actionable error message if `adb connect` fails.

### Pitfall 2: Mouse Trapped in Control Window
**What goes wrong:** Users click inside the `scrcpy` window (especially in `--no-video --no-audio` mode where the window is blank/small) and think their laptop mouse froze.
**Why it happens:** `--mouse=uhid` captures the host cursor and sends relative HID motion to Android (`[CITED: github.com/Genymobile/scrcpy/v5.1/doc/mouse.md]`).
**How to avoid:** Display a prominent, persistent hint in the Control Phone card (and `MainStatus` while active): *"Press Alt to release your mouse back to Windows."*

### Pitfall 3: Xiaomi / MIUI / HyperOS Input Restrictions
**What goes wrong:** Phone connects and mirrors, or UHID/injection fails silently / throws `SecurityException: INJECT_EVENTS` or `EACCES`.
**Why it happens:** MIUI/HyperOS requires the separate **USB debugging (Security settings)** toggle (plus reboot, and often active SIM/Mi Account to flip) (`[CITED: github.com/Genymobile/scrcpy/v5.1/FAQ.md]`).
**How to avoid:** Detect `INJECT_EVENTS`, `SecurityException`, and `/dev/uhid` `Permission denied` / `EACCES` in `scrcpy` stderr and display the exact Xiaomi remediation steps.

### Pitfall 4: `AShare.Windows.exe` File Lock During `dotnet build`
**What goes wrong:** `dotnet build` fails with `MSB3026` / `The process cannot access the file ... AShare.Windows.exe` if AShare is currently running.
**Why it happens:** Observed in this workspace during baseline check (`AShare.Windows` process held a lock on `windows\bin\Debug\net10.0-windows\AShare.Windows.exe`).
**How to avoid:** Ensure any running `AShare.Windows.exe` instance is closed before running `dotnet build`.

## Code Examples

### Resolving Bundled `adb.exe` & Launching `scrcpy.exe`
```csharp
// Bundled ADB path pattern verified at windows/UsbPhoneConnection.cs:494
var adbPath = Path.Combine(AppContext.BaseDirectory, "tools", "platform-tools", "adb.exe");
if (!File.Exists(adbPath))
{
    throw new IOException("AShare could not find its bundled Android USB component.");
}

var startInfo = new ProcessStartInfo(scrcpyExePath)
{
    WorkingDirectory = Path.GetDirectoryName(scrcpyExePath)!,
    UseShellExecute = false,
    CreateNoWindow = true,
    RedirectStandardOutput = true,
    RedirectStandardError = true
};
// Must point to adb.exe file path, not its parent folder
startInfo.Environment["ADB"] = adbPath;

startInfo.ArgumentList.Add("-s");
startInfo.ArgumentList.Add(serial);

if (mouseKeyboardOnly)
{
    startInfo.ArgumentList.Add("--no-video");
    startInfo.ArgumentList.Add("--no-audio");
}

startInfo.ArgumentList.Add("--keyboard=uhid");
startInfo.ArgumentList.Add("--mouse=uhid");
```

### Safe Download + SHA-256 + Staged Extraction Pattern
```csharp
// Mirrors windows/VirtualDisplayDriverInstaller.cs:81-150
private const string Version = "v5.1";
private const string DownloadUrl =
    "https://github.com/Genymobile/scrcpy/releases/download/v5.1/scrcpy-win64-v5.1.zip";
private const string ExpectedSha256 =
    "c605b06a5875f54dcceecc499dcee0eca0e3102ecfacf738660c12dbcbdc78d4";

// Install root: %LocalAppData%\AShare\scrcpy\v5.1
var scrcpyRoot = Path.Combine(
    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
    "AShare", "scrcpy");
var targetDir = Path.Combine(scrcpyRoot, Version);
```

## State of the Art

| Old Approach | Current Approach | When Changed | Impact |
|--------------|------------------|--------------|--------|
| Default SDK/AOA input (`--mouse=sdk` / `--keyboard=sdk`) | UHID physical HID simulation (`--mouse=uhid --keyboard=uhid`) | scrcpy 2.4+ / active in v5.1 | Full physical keyboard layouts/IMEs and relative mouse capture over USB or wireless ADB without OTG-only USB restriction. |
| `adb tcpip 5555` (required USB cable first) | Android 11+ Wireless debugging (`adb pair` + `adb connect`) | Android 11 (API 30, minSdk of AShare) | Fully cable-free pairing and control on every Android version AShare supports (`[VERIFIED: .planning/PROJECT.md:11]`). |

## Assumptions Log

| # | Claim | Section | Risk if Wrong |
|---|-------|---------|---------------|
| A1 | `adb connect <ip:port>` exits `0` even on `"failed to connect to ..."` / `"cannot connect to ..."` so stdout/stderr text must be checked in addition to exit code. | Pattern 3: Wireless Debugging Pair & Connect | Low — checking both `ExitCode != 0` and `"failed to connect"` / `"cannot connect"` / `"unable to connect"` in stdout+stderr handles both cases safely. |
| A2 | `scrcpy-win64-v5.1.zip` contains a single nested `scrcpy-win64-v5.1/` folder holding `scrcpy.exe` and `scrcpy-server` (matching standard `scrcpy-win64-vX.X.zip` layout). | Pattern 1: Safe Download & Extraction | Low — locating `scrcpy.exe` via `Directory.EnumerateFiles(..., "scrcpy.exe", SearchOption.AllDirectories)` handles both nested and flat zip layouts. |

## Open Questions (RESOLVED)

1. **Simultaneous Second Screen + Control Phone over USB (RESOLVED)**
   - What we know: Both `UsbPhoneConnection` and `ScrcpyController` share the bundled `adb.exe` via `ADB` env var, so running both won't kill the ADB server.
   - Resolution: Keep Control Phone in its own card and pass `-s <serial>` so either feature works standalone or side by side without interfering with `UsbPhoneConnection`.

## Environment Availability

| Dependency | Required By | Available | Version | Fallback |
|------------|------------|-----------|---------|----------|
| .NET 10 SDK | Building `windows/AShare.Windows.csproj` | ✓ (repo-local) | `10.0.405` at `.dotnet\dotnet.exe` | Global `dotnet` on `PATH` has runtime only (`No .NET SDKs were found`); always invoke `.\.dotnet\dotnet.exe` (`[VERIFIED: docs/PROGRESS.md:62]`). |
| Bundled `adb.exe` | USB/Wi-Fi ADB & `scrcpy` `ADB` env var | ✓ | `37.0.1-15733141` (`adb 1.0.41`) | None needed (`[VERIFIED: windows/tools/platform-tools/adb.exe]`). |
| `git` | `git diff --check` | ✓ | `2.55.0.vfs.0.10` | — |
| GitHub HTTPS access | Runtime download of `scrcpy-win64-v5.1.zip` | ✓ (verified reachable) | — | Show clear offline error message if download fails. |

## Security Domain

### Applicable ASVS Categories

| ASVS Category | Applies | Standard Control |
|---------------|---------|-----------------|
| V2 Authentication | yes (Android Wireless Debugging) | Explicit 6-digit pairing code via `adb pair` + visible UI warning against public Wi-Fi use (`CTRL-04`). |
| V5 Input Validation | yes | Validate `ip:port` (`IPAddress` / host + port `1..65535`) and 6-digit pairing code; use `ProcessStartInfo.ArgumentList` (never `cmd /c` or shell string interpolation). |
| V10 Malicious Code / Supply Chain | yes | Pin HTTPS URL on `github.com` and verify exact SHA-256 (`c605b06a5875f54dcceecc499dcee0eca0e3102ecfacf738660c12dbcbdc78d4`) before extraction. |

### Known Threat Patterns for Windows Process & Download Orchestration

| Pattern | STRIDE | Standard Mitigation |
|---------|--------|---------------------|
| Tampered or spoofed `scrcpy` binary | Tampering | Pin official `github.com/Genymobile/scrcpy` HTTPS URL + verify SHA-256 before extracting; delete temp zip on mismatch. |
| Command/argument injection via IP:port or pairing code | Tampering / Elevation | Strict `ip:port` & 6-digit validation + `ProcessStartInfo.ArgumentList` with `UseShellExecute = false`. |
| Leaving Wireless Debugging exposed on untrusted network | Spoofing / Info Disclosure | Persistent UI warning in Wireless Debugging panel reminding users to turn off Wireless debugging on public Wi-Fi (`CTRL-04`). |
| Zip path traversal (ZipSlip) | Tampering | .NET `ZipFile.ExtractToDirectory` path checks + staged extraction inside `%LocalAppData%\AShare\scrcpy\.staging-<guid>`. |

## Exact Files to Create / Modify & Verification Commands

### Files to Create
- `windows/AdbClient.cs` — Shared bundled `adb.exe` path resolver, `RunAdbAsync`, `ListDevicesAsync` (`adb devices -l` returning USB and Wi-Fi devices with `device`/`unauthorized`/`offline` status), `PairWirelessAsync(ipPort, code)`, `ConnectWirelessAsync(ipPort)`.
- `windows/ScrcpyInstaller.cs` — Ensures `%LocalAppData%\AShare\scrcpy\v5.1\scrcpy.exe` is installed; downloads `scrcpy-win64-v5.1.zip`, verifies SHA-256 `c605b06a5875f54dcceecc499dcee0eca0e3102ecfacf738660c12dbcbdc78d4`, atomically stages and extracts.
- `windows/ScrcpyController.cs` — Starts/stops `scrcpy.exe` with `ADB` env var, `-s <serial>`, mode flags (`--keyboard=uhid --mouse=uhid` or `--no-video --no-audio --keyboard=uhid --mouse=uhid`), stderr error translation, `Exited` notification, and graceful `CloseMainWindow()` -> `Kill(entireProcessTree: true)` teardown.

### Files to Modify
- `windows/UsbPhoneConnection.cs` — Reuse `AdbClient.RunAdbAsync` / `AdbClient.GetBundledAdbPath()` instead of duplicating `adb.exe` lookup and process runner.
- `windows/MainWindow.xaml` — Add **Control your phone** card (mode radio buttons: *Mirror + Control* / *Mouse & Keyboard only*, device selector + Refresh, Start/Stop button, `Alt` mouse-release hint, status/error text, and collapsible *Wireless debugging* pair/connect section with public Wi-Fi warning).
- `windows/MainWindow.xaml.cs` — Wire Control Phone UI handlers, device refresh, `ScrcpyInstaller` progress reporting, `ScrcpyController` status/exit events, and `await scrcpyController.StopAsync()` inside `MainWindow_Closing`.
- `THIRD_PARTY_NOTICES.md` — Replace `"FFmpeg and scrcpy are not bundled."` (`[VERIFIED: THIRD_PARTY_NOTICES.md:22]`) with a clear notice that `scrcpy` is not bundled in the repository and that AShare downloads `Genymobile/scrcpy` `v5.1` (`scrcpy-win64-v5.1.zip`, Apache License 2.0, `<https://github.com/Genymobile/scrcpy>`) on demand into `%LocalAppData%\AShare\scrcpy\v5.1` (while FFmpeg is not bundled directly by AShare).

### Verification Commands
```powershell
.\.dotnet\dotnet.exe build windows\AShare.Windows.csproj
git diff --check
```
*(Ensure any running `AShare.Windows.exe` process is closed before `dotnet build` so `apphost.exe` / `AShare.Windows.exe` is not locked.)*

## Sources

### Primary (HIGH confidence)
- `api.github.com/repos/Genymobile/scrcpy/releases/tags/v5.1` — Verified `v5.1` tag, `scrcpy-win64-v5.1.zip` (`11573911` bytes), `sha256:c605b06a5875f54dcceecc499dcee0eca0e3102ecfacf738660c12dbcbdc78d4`, Apache-2.0 license.
- `github.com/Genymobile/scrcpy/v5.1/doc/{mouse.md,keyboard.md,connection.md,video.md,audio.md,windows.md}` & `FAQ.md` — Verified `--keyboard=uhid`, `--mouse=uhid`, `--no-video`, `--no-audio`, `-s <serial>`, `Alt` capture toggle, `ADB` env var pointing to `adb.exe`, and Xiaomi *USB debugging (Security settings)*.
- `windows/tools/platform-tools/adb.exe --help` — Verified bundled Platform-Tools `37.0.1` `pair HOST[:PORT] [PAIRING CODE]` and `connect HOST[:PORT]`.
- In-repo files: `windows/VirtualDisplayDriverInstaller.cs`, `windows/UsbPhoneConnection.cs`, `windows/MainWindow.xaml`, `windows/MainWindow.xaml.cs`, `windows/AShare.Windows.csproj`, `THIRD_PARTY_NOTICES.md`.

### Secondary (MEDIUM confidence)
- `developer.android.com/tools/adb#wireless` — Android 11+ Wireless debugging workflow and separate pairing vs connection ports.

## Metadata

**Confidence breakdown:**
- Standard stack & `scrcpy` v5.1 release: HIGH — directly verified via GitHub API, official `v5.1` docs, and local `.dotnet` / `adb.exe`.
- Architecture & Windows integration: HIGH — mirrors existing `VirtualDisplayDriverInstaller.cs` and `UsbPhoneConnection.cs` patterns.
- Pitfalls & error handling: HIGH — verified from `scrcpy` `v5.1` `FAQ.md` and local baseline build test.

**Research date:** 2026-12-21
**Valid until:** 2027-01-20 (pinned to `scrcpy` `v5.1` release)

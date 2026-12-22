# Phase 10 Plan Review (`10-01-PLAN.md`)

**Verdict:** `ISSUES FOUND` — `10-01-PLAN.md` covers the right architecture, but requires targeted fixes across all 5 review areas before execution to prevent single-screen regressions, framing/executor starvation, broken Android 11+ clipboard reads, Wi-Fi disconnect bugs, file-drop edge cases, and tab clipping.

---

## 1. Protocol Framing Collisions & Ordering Hazards

### [BLOCKER] Separate `fileTransferExecutor` from `sendExecutor` on Android
- **Observed:** `MainActivity.kt` uses a single-threaded `sendExecutor` (`Executors.newSingleThreadExecutor()`, line 87) for `FRAME_TYPE_TOUCH_EVENT` and `FRAME_TYPE_AUDIO_ROUTE`, while `pingScheduler` acquires `sessionWriteLock` every 2s (lines 959–975).
- **Risk:** If `FILE_CHUNK` sends run on `sendExecutor` (or hold `sessionWriteLock` across multiple chunks), touch input, audio-route changes, and `0x0A` clipboard sync will stall behind large file transfers—or if all chunks are submitted at once, the entire file is buffered in RAM.
- **Improvement to `10-01-PLAN.md` (Task 3):** Add a dedicated `fileTransferExecutor` (single-threaded background executor) that streams 64 KB chunks sequentially from `InputStream`, acquiring `sessionWriteLock` **only per frame** (`header + chunk + flush`) so `PING`, `TOUCH_EVENT`, `AUDIO_ROUTE`, and `CLIPBOARD_TEXT` interleave cleanly without blocking.

### [BLOCKER] Fix `WifiPhoneHost` disconnect bug (`StopStreamingAsync` vs `DisconnectClientAsync`) & single-transport guard
- **Observed:** `MainWindow.xaml.cs` line 586 (`SessionDisconnectButton_Click`) calls `wifiHost.StopStreamingAsync()`, which in `WifiPhoneHost.cs` (lines 181–192) only stops `streamer`/`audioStreamer` and leaves `activeClient`/`activeStream` connected. Also, `MainActivity.kt` stores a single `@Volatile var sessionSocket` / `sessionOutput` (lines 92–93), so simultaneous USB + Wi-Fi connections overwrite each other and corrupt `finally` cleanup.
- **Risk:** In Share-only mode (no streamer running), clicking `Disconnect` in `SessionBar` does nothing to close the Wi-Fi socket; meanwhile, connecting USB while Wi-Fi is active (or vice versa) breaks Android's `sessionOutput`.
- **Improvement to `10-01-PLAN.md` (Tasks 1 & 2):**
  1. Add `WifiPhoneHost.DisconnectClientAsync()` that sends `FrameTypeDisconnect (0x05)` best-effort and calls `DisconnectClientCoreAsync()` while keeping `TcpListener` hosting alive for re-pairing, and call it from `SessionDisconnectButton_Click` (and add a Wi-Fi disconnect button or reuse `SessionDisconnectButton`).
  2. Reject/warn or cleanly disconnect an existing USB/Wi-Fi session before starting the other transport in Share/Second-Screen flows, and route Share sends deterministically to the active transport.

### [BLOCKER] Non-blocking read loops, per-direction `transferId` scoping, and frame bounds
- **Observed:** Both `UsbPhoneConnection.MonitorConnectionAsync` (lines 282–344) and `WifiPhoneHost.HandleClientAsync` (lines 287–341) process frames inline in the socket read loop. Both sides set `MAX_FRAME_BYTES = 16 * 1024 * 1024`.
- **Risk:** Awaiting `SendFileAsync` or slow disk/MediaStore work on the socket read thread blocks `PING`/`PONG` and causes TCP backpressure deadlocks. Both peers generating `transferId = 1` simultaneously would collide if stored in a single map. Relying only on the 16 MB ceiling allows oversized `0x0A` or `0x0B` metadata allocations.
- **Improvement to `10-01-PLAN.md` (Tasks 1 & 3 & `<protocol_design>`):**
  1. Keep `incomingTransfers` and `outgoingTransfers` in separate maps keyed by `transferId` so Windows and Android IDs (`1, 2, 3...`) never collide.
  2. Validate explicit bounds on receive & send: `0x0A` (`CLIPBOARD_TEXT`) `<= 1_048_576` bytes; `0x0B` (`FILE_START`) `fileSize >= 0`, `fileNameLen in 1..1024`, `mimeLen <= 256`; `0x0C` (`FILE_CHUNK`) `4..65540` bytes; `0x0D` (`FILE_END`) `5` bytes; `0x0E` (`SESSION_MODE`) `1` byte.
  3. Dispatch incoming `0x0A`–`0x0E` callbacks off the read loop (or via non-blocking queue/buffer) and support a Cancel transfer path (`FILE_END status=1`) + `CancellationToken` on `SendFileAsync` so a stalled Wi-Fi socket does not wedge `writeLock`.
  4. Update `protocol/README.md` line 49 (currently says `0x01–0x07`) to cover `0x01–0x0E` across both USB and Wi-Fi TLS.

---

## 2. Single-Screen Guarantee (`ModeShare` vs `MttVDD`)

### [BLOCKER] Guard `wifiHost.ClientConnected` and mode switching against turning on `MttVDD`
- **Observed:** `MainWindow.xaml.cs` lines 150–164 unconditionally invoke `TryStartWifiStreamingIfDisplayActiveAsync()` inside `wifiHost.ClientConnected`, which calls `EnsureVirtualDisplayActiveAsync()` (turns on `MttVDD`). Additionally, `SwitchMode` / `SessionSwitchModeButton_Click` (lines 549–557) cycles UI tabs, and `UpdateSessionBar()` (lines 351–389) treats `phoneConnection.IsConnected || wifiHost.IsConnected` as `"Second Screen active"` and shows `SessionSwitchAudioButton`.
- **Risk:** Connecting via Wi-Fi QR while on the `Share` tab will immediately turn on `MttVDD` and break the single-screen guarantee. Conversely, `<protocol_design>` line 61 says `SESSION_MODE` is *"updated if user switches mode"*, which—if tied to tab clicks—would kill an active Second Screen stream when the user clicks the `Share` tab to drop a file!
- **Improvement to `10-01-PLAN.md` (Tasks 1, 2 & 3):**
  1. Decouple **connection mode** (`IsShareOnly` on `UsbPhoneConnection` / `WifiPhoneHost`) from **focused UI tab** (`currentMode`).
  2. In `wifiHost.ClientConnected`: if `currentMode == ModeShare` (and not already streaming), set `wifiHost.IsShareOnly = true`, send `0x0E = 1`, update `SharePanel` / `WifiStatus`, and **return without calling `TryStartWifiStreamingIfDisplayActiveAsync()` or `EnsureVirtualDisplayActiveAsync()`**.
  3. Clicking `ModeShareButton` while a Second Screen session is active MUST leave `MttVDD` and video/audio streaming untouched (`IsShareOnly` stays `false`) so Share works during Second Screen. Only an explicit connect from `SharePanel` (when disconnected) or Settings `"Turn virtual screen off"` (`TurnScreenOffButton_Click`, lines 1369–1388) sets `IsShareOnly = true` + sends `0x0E = 1`.
  4. On disconnect in Share-only mode (`phoneConnection.StatusChanged`, `wifiHost.StatusChanged`, `DisconnectPhoneButton_Click`, `SessionDisconnectButton_Click`), **skip** `TurnVirtualScreenOffSafelyAsync()` when `IsShareOnly && !VirtualDisplayLocator.HasActiveVirtualMonitor()`.
  5. Update `UpdateSessionBar()` so Share-only connections display `"USB Share active"` / `"Wi-Fi Share active"` and keep `SessionSwitchAudioButton` `Collapsed`.
  6. On Android (`MainActivity.kt`), when `0x0E = 1` arrives: update `wifiStatus`/`connectionStatus` away from `"Waiting for virtual screen…"`, reset `streamingWidth = 0; streamingHeight = 0; player.reset(); audioPlayer.reset()` (in case transitioning from Second Screen to Share-only), and update `SessionNotification.show(..., shareOnly = true)`.

### [WARNING] Clarify `SetupView` first-run gate when user only wants Share mode
- **Observed:** `MainWindow.xaml.cs` `RefreshSystemReadinessAsync()` (lines 632–650) hides `MainView` behind `SetupView` whenever `MttVDD` or `AShare.Service` is not installed.
- **Improvement to `10-01-PLAN.md` (Task 2):** Explicitly state whether Share mode remains behind the existing one-time setup gate or offers a `"Continue in Share-only mode without virtual display"` escape hatch on `SetupView` (recommended if targeting single-screen users who skip driver setup).

---

## 3. Clipboard Echo Loops, Android 11+ Limits, WPF STA/Retry & Hook Cleanup

### [BLOCKER] `ACTION_SEND_CLIPBOARD` notification action cannot read clipboard in background (Android `minSdk = 30`, `targetSdk = 36`)
- **Observed:** `android/app/build.gradle.kts` sets `minSdk = 30` (Android 11) and `targetSdk = 36` (Android 16). `SessionNotification.kt` uses `PendingIntent.getBroadcast(...)` for notification actions. Task 3 item 3 proposes `ACTION_SEND_CLIPBOARD` on `SessionNotification`.
- **Risk:** On Android 10+, `ClipboardManager.primaryClip` returns `null` when the app lacks window focus; a `BroadcastReceiver` cannot read the clipboard while AShare is backgrounded. Additionally, calling `getPrimaryClip()` unconditionally on every `onWindowFocusChanged(true)` triggers Android 12+ system `"AShare pasted from your clipboard"` toast spam even when nothing changed.
- **Improvement to `10-01-PLAN.md` (Task 3):**
  1. Make `SessionNotification`'s `Send clip` action a `PendingIntent.getActivity(...)` with `EXTRA_SEND_CLIPBOARD = true` (handled in `onNewIntent` / `onWindowFocusChanged(true)` once focus is gained) instead of a background `BroadcastReceiver`.
  2. Gate `getPrimaryClip()` on `hasWindowFocus()` AND `primaryClipDescription?.timestamp != lastSeenClipTimestamp` (or `OnPrimaryClipChangedListener` while focused) so Android 12+ paste-toast spam is avoided.
  3. Run `ClipboardManager.setPrimaryClip` on `runOnUiThread` wrapped in `try/catch`, recording `(lastRemoteClipText, suppressUntilMs)` (~2000 ms) to suppress echo loops.

### [BLOCKER] WPF STA marshaling, `CLIPBRD_E_CANT_OPEN` retries, and `WM_CLIPBOARDUPDATE` cleanup
- **Observed:** `MainWindow.xaml.cs` hooks `WindowHotKeyHook` in `OnSourceInitialized` (line 217) and removes it in `MainWindow_Closing` (line 1706). Transport read loops run on ThreadPool threads.
- **Risk:** Calling `Clipboard.SetText` from a read thread throws `ThreadStateException`; calling `Clipboard.SetText` / `Clipboard.GetText` even on the UI thread throws `COMException` (`0x800401D0` `CLIPBRD_E_CANT_OPEN`) when another process holds the clipboard; non-text clipboard changes (`WM_CLIPBOARDUPDATE` for files/images) can throw or clear remote text; forgetting `RemoveClipboardFormatListener` leaks the Win32 listener.
- **Improvement to `10-01-PLAN.md` (Task 2):**
  1. Marshal `0x0A` receive to `Dispatcher.InvokeAsync`, check `Clipboard.ContainsText()` before reading on `WM_CLIPBOARDUPDATE`, and wrap both `Clipboard.GetText()` and `Clipboard.SetText()` in an async retry helper (e.g., 6 retries × 35 ms delay on `COMException` / `ExternalException`).
  2. Implement `ClipboardSyncGuard` using both content/hash equality and a time window (e.g., ignore `WM_CLIPBOARDUPDATE` if text matches `lastRemoteText` within 2s or equals `lastSyncedText`), plus enforce `<= 1 MB` UTF-8 limit before sending.
  3. Track `clipboardListenerRegistered` bool; call `AddClipboardFormatListener(hwnd)` in `OnSourceInitialized` and `RemoveClipboardFormatListener(hwnd)` in `MainWindow_Closing` (and `OnClosed` fallback) before `RemoveHook`.

---

## 4. Scoped Storage (`MediaStore`), Gallery Visibility, Path Traversal & Cleanup

### [BLOCKER] Path traversal sanitization across Windows/Android & `MediaStore` MIME fallback
- **Observed:** `<protocol_design>` specifies `Path.GetFileName` / regex strip of slashes & `..`, and Task 3 routes `image/*` -> `MediaStore.Images`, `video/*` -> `MediaStore.Video`, others -> `MediaStore.Downloads`.
- **Risk:**
  1. On Android (Linux), `File("..\\..\\evil.txt").name` does **not** strip backslashes (`\`). On Windows, NTFS reserved names (`CON`, `PRN`, `AUX`, `NUL`, `COM1`–`9`, `LPT1`–`9`), trailing dots/spaces, and invalid chars (`<>:"/\|?*`) cause `IOException` or unexpected paths.
  2. `MediaStore.Images.Media` / `MediaStore.Video.Media` throws `IllegalArgumentException` if inserted with a missing or generic MIME (`application/octet-stream`), or if `IS_PENDING = 1` is never deleted on disconnect.
- **Improvement to `10-01-PLAN.md` (Tasks 1 & 3):**
  1. Specify a shared strict leaf-name sanitizer on both Windows and Android: split on **both** `/` and `\`, take the final non-empty segment, strip `..`, control chars, and `<>:"/\|?*`, trim trailing dots/spaces, prefix/replace NTFS reserved names, clamp length (`<= 180` chars preserving extension), fallback to `"shared_file"`, and verify `Path.GetFullPath(target)` stays inside the `Downloads\AShare` root on Windows.
  2. In `ShareStorageHelper.kt`: infer MIME from extension via `MimeTypeMap` if missing/generic; wrap `Images`/`Video` `insert` with fallback to `MediaStore.Downloads` (`Environment.DIRECTORY_DOWNLOADS + "/AShare"`); set `IS_PENDING = 0` only on `FILE_END (status == 0)`; and in `FILE_END (status != 0)` + `runBinarySessionLoop` `finally`, close `OutputStream` and call `contentResolver.delete(uri, null, null)` for all unfinished `incomingTransfers`.
  3. On Windows (`IncomingFileReceiver`): name temp files `<sanitizedName>.<transferId>.<guid>.part` (prevents concurrent/duplicate `.part` collisions) and allocate unique final filenames (`name (1).ext`, `name (2).ext`) inside a lock right before atomic `File.Move`. Use `SHGetKnownFolderPath(FOLDERID_Downloads)` with `UserProfile\Downloads` fallback.
  4. Handle `0`-byte files cleanly (0 `FILE_CHUNK` frames between `FILE_START` and `FILE_END`) and skip directories in Windows `Drop` handler with a clear status message.

### [BLOCKER] Handle `ACTION_SEND` `EXTRA_TEXT` & `MainWindow` self-drop loopback
- **Observed:** Task 3 adds `ACTION_SEND` / `ACTION_SEND_MULTIPLE` (`*/*`) to `AndroidManifest.xml`, and Task 2 enables `AllowDrop="True"` on both `MainWindow`/`SecondScreenPanel` and `DoDragDrop` on `ReceivedFilesList` cards.
- **Risk:**
  1. Sharing a URL/text from Chrome/Notes sends `ACTION_SEND` (`text/plain`) with `Intent.EXTRA_TEXT` and `EXTRA_STREAM == null`; without handling `EXTRA_TEXT`, sharing text/links silently fails. Also, `getParcelableExtra` needs API 33+ typed overloads (`IntentCompat`) for `compileSdk = 36`, and `takePersistableUriPermission` must not be required for transient share-sheet URIs.
  2. Dragging a `ReceivedShareItem` card out of `ReceivedFilesList` (`DoDragDrop` with `DataFormats.FileDrop`) over `MainWindow` / `DropZone` (`AllowDrop="True"`) can re-drop and re-send the just-received file back to the phone!
- **Improvement to `10-01-PLAN.md` (Tasks 2 & 3):**
  1. On Windows `DoDragDrop`, include a custom marker format (e.g., `"AShare.InternalFileDrop"`) in the `DataObject` and ignore drops containing it in `DropZone` / `MainWindow` drag handlers; also skip drag start if `e.OriginalSource` is a `ButtonBase` or `!File.Exists(item.FilePath)`.
  2. On Android `handleShareIntent`, support `EXTRA_TEXT` (`text/plain` -> send/queue via `0x0A CLIPBOARD_TEXT`) in addition to `EXTRA_STREAM` URIs, and call `handleShareIntent(intent)` from both `onCreate` and `onNewIntent`.

---

## 5. `MainWindow.xaml` Layout Sizing, Golden Ratio / 60:30:10 & `TabIndex` Consistency

### [BLOCKER] Prevent 4-tab clipping at `MinWidth="500"` / 125% DPI & fix `TabIndex` collisions
- **Observed:** `MainWindow.xaml` has `Width="620" MinWidth="500"` (lines 4–5), `Grid Margin="21"` (line 10), `MainView MaxWidth="560"` (line 35), and `App.xaml` `SecondarySurfaceButton` `Padding="13,8" FontSize="13"` (lines 31–32). At `MinWidth="500"`, 4 equal `Width="*"` columns inside the mode switcher (`Padding="5"`, `3 × 5px` spacers) yield ~`107.7px` per button (`~79.7px` inner text width after `28px` padding+border), which clips `"Second Screen"` (`~94px`) and `"Control Phone"` (`~90px`). Additionally, `MainWindow.xaml` already has duplicate `TabIndex` collisions (`RestartWifiButton` & `ModeMusicShareButton` both `5`; `ControlModeInputOnlyRadio` & `ControlDeviceCombo` both `10`; `MusicSharePanel` has no `TabIndex`).
- **Improvement to `10-01-PLAN.md` (Task 2):**
  1. Increase `MinWidth` from `500` to `580` (and `Width="640"` or `MainView MaxWidth="580"`), use a dedicated segmented-tab button style with tighter horizontal padding (`Padding="8,8"`), or proportional/Auto columns so all 4 labels (`Second Screen`, `Control Phone`, `Music Share`, `Share`) render on one line with zero clipping at `MinWidth` and 125% DPI.
  2. Add a `Share` bullet to `FirstLaunchGuideCard` (lines 95–103) and place a compact Wi-Fi QR/code block (or synchronized pairing display) inside `SharePanel` so Wi-Fi Share works without switching to `SecondScreenPanel`.
  3. Enforce strict 60:30:10 & Fibonacci spacing (`5, 8, 13, 21`, `CornerRadius="13"` cards, `CornerRadius="8"` inner cards/DropZone): keep `DropZone` in `SurfaceSecondaryBrush` + dashed `BorderBrush`, switching to `AccentBrush` only during `DragEnter`.
  4. Renumber `TabIndex` cleanly without collisions across the whole window: Header/Mode bar (`1–6`, with `ModeShareButton` = `6`), `SessionBar` (`7–9`), `SecondScreenPanel` (`10–19`), `ControlPhonePanel` (`20–39`), `MusicSharePanel` (`40–49`), `SharePanel` (`50–59`), `SettingsPanel` (`60–69`).

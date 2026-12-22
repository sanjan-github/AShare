---
phase: 10-clipboard-and-file-sharing
plan: 01
subsystem: sharing-and-clipboard
tags: [clipboard, file-sharing, drag-and-drop, mediastore, wm-clipboardupdate, protocol]
provides:
  - Standalone Share mode (USB & Wi-Fi QR without virtual monitor) plus Second Screen sharing
  - Bidirectional text clipboard sync (Windows WM_CLIPBOARDUPDATE + Android ClipboardManager)
  - Chunked bidirectional file & photo sharing (Windows DropZone/draggable cards + Android MediaStore & ACTION_SEND)
  - Mirror + Control --push-target=/sdcard/Download/
affects:
  - protocol/README.md
  - windows/ShareSessionSupport.cs
  - windows/UsbPhoneConnection.cs
  - windows/WifiPhoneHost.cs
  - windows/ScrcpyController.cs
  - windows/MainWindow.xaml
  - windows/MainWindow.xaml.cs
  - android/app/src/main/AndroidManifest.xml
  - android/app/src/main/kotlin/com/ashare/app/ShareStorageHelper.kt
  - android/app/src/main/kotlin/com/ashare/app/SessionNotification.kt
  - android/app/src/main/kotlin/com/ashare/app/MainActivity.kt
  - docs/SETUP.md
  - docs/PROGRESS.md
  - .planning/ROADMAP.md
  - .planning/STATE.md
---

# Phase 10 Plan 01 Summary

Implemented Link-to-Windows style **Clipboard Sync** and **Drag-and-Drop File Sharing** across USB and encrypted Wi-Fi connections.

## Highlights
- **Protocol (`0x0A`–`0x0E`):** Added `CLIPBOARD_TEXT`, chunked `FILE_START`/`FILE_CHUNK`/`FILE_END` (64 KB streaming), and `SESSION_MODE` so **Share** mode runs standalone without enabling `MttVDD` while **Second Screen** sessions also keep Share active.
- **Windows:** Added `ShareSessionSupport.cs`, `Share` tab + `SharePanel` with Wi-Fi QR/USB connect, `AddClipboardFormatListener`/`WM_CLIPBOARDUPDATE` auto-sync with echo suppression and `COMException` retries, `ShareDropZone` (`AllowDrop`), draggable received file cards (`DoDragDrop` with internal self-drop tag), and `scrcpy` `--push-target=/sdcard/Download/`.
- **Android:** Added `ShareStorageHelper.kt` (`MediaStore.Images` -> `Pictures/AShare`, `MediaStore.Video` -> `Movies/AShare`, `MediaStore.Downloads` -> `Downloads/AShare`), `ACTION_SEND`/`ACTION_SEND_MULTIPLE` Share sheet integration, `OpenMultipleDocuments` picker, `SessionNotification` **Send clip** action (`PendingIntent.getActivity`), and `ClipboardManager` sync with timestamp & echo filtering.

## Verification
- `.\.dotnet\dotnet.exe build .\windows\AShare.Windows.csproj --no-restore --nologo`: passed (0 warnings, 0 errors).
- `.\gradlew.bat --no-configuration-cache --no-daemon --console=plain assembleDebug assembleRelease`: passed (`BUILD SUCCESSFUL`).
- `windows\installer\Build-AShareInstaller.ps1 -SkipInstallerCompile`: built `dist\publish\`, portable ZIP, and `dist\SHA256SUMS.txt`.
- Standalone verification of `ShareSessionSupport.cs`: passed filename sanitization (`_CON.txt`, `..` -> `shared-file.bin`), `ClipboardSyncGuard`, 0-byte & multi-chunk transfer round-trip, filename deduplication, and aborted `.part` cleanup.
- `adb -s RZCW82182GR install -r android\app\build\outputs\apk\debug\app-debug.apk` & launch: installed and running (`pidof com.ashare.app` returned `31536`, no `AndroidRuntime:E` crashes).

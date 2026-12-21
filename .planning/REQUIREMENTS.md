# Requirements — Phase 8: Control Phone Mode

- **CTRL-01**: User can launch **Mirror + Control** (phone shown in a laptop window with `--keyboard=uhid --mouse=uhid`) over USB or wireless ADB.
- **CTRL-02**: User can launch **Mouse & Keyboard only** (`--no-video --no-audio --keyboard=uhid --mouse=uhid`) with a clear hint on how to release the captured mouse (`Alt`).
- **CTRL-03**: AShare manages `scrcpy-win64-v5.1.zip` automatically (downloads from official GitHub release, verifies SHA-256 `c605b06a5875f54dcceecc499dcee0eca0e3102ecfacf738660c12dbcbdc78d4`, extracts locally, reuses AShare's bundled `adb.exe` via `ADB` env var).
- **CTRL-04**: User can pair and connect over Android 11+ wireless debugging (`adb pair` + `adb connect`) directly from AShare's UI, with a clear security warning not to leave wireless debugging enabled on public Wi-Fi.
- **CTRL-05**: Clear, beginner-friendly error messages for missing phone, USB debugging off, or Xiaomi *USB debugging (Security settings)* required.
- **CTRL-06**: Clean stop/cleanup on disconnect or window close, and credit `scrcpy` (Apache 2.0) in `THIRD_PARTY_NOTICES.md`.

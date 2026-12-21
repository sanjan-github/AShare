# Requirements

## Phase 8: Control Phone Mode (Completed)
- **CTRL-01**: User can launch **Mirror + Control** (phone shown in a laptop window with `--keyboard=uhid --mouse=uhid`) over USB or wireless ADB.
- **CTRL-02**: User can launch **Mouse & Keyboard only** (`--no-video --no-audio --keyboard=uhid --mouse=uhid`) with a clear hint on how to release the captured mouse (`Alt`).
- **CTRL-03**: AShare manages `scrcpy-win64-v5.1.zip` automatically (downloads from official GitHub release, verifies SHA-256 `c605b06a5875f54dcceecc499dcee0eca0e3102ecfacf738660c12dbcbdc78d4`, extracts locally, reuses AShare's bundled `adb.exe` via `ADB` env var).
- **CTRL-04**: User can pair and connect over Android 11+ wireless debugging (`adb pair` + `adb connect`) directly from AShare's UI, with a clear security warning not to leave wireless debugging enabled on public Wi-Fi.
- **CTRL-05**: Clear, beginner-friendly error messages for missing phone, USB debugging off, or Xiaomi *USB debugging (Security settings)* required.
- **CTRL-06**: Clean stop/cleanup on disconnect or window close, and credit `scrcpy` (Apache 2.0) in `THIRD_PARTY_NOTICES.md`.

## Phase 7: UI Design Polish, Installer & Signed APK (v1.0)
- **UI-01**: Apply `DESIGN.md`'s 60:30:10 color palette (60% neutral canvas, 30% card surfaces, 10% teal accent) and Golden Ratio ($\varphi \approx 1.618$) spacing (`5/8/13/21/34`) & typography (`12/13-14/21/34`) across Windows WPF (with explicit dark-compatible control templates) and Android Material 3 (`Type.kt`, `Color.kt`, `Theme.kt`, `safeDrawingPadding`).
- **UI-02**: Support all 4 themes (`Follow system`, `Light`, `Dark`, `AMOLED black`) persisted locally on both Windows (`settings.json`) and Android (`SharedPreferences`), syncing Android system bar icon contrast.
- **UI-03**: Unified Windows mode switcher (**Second Screen** | **Control Phone**), **Remember my choice**, active session bar (**Switch mode**, **Audio**, **Disconnect**), keyboard navigation (`TabIndex` / focus visuals), and dismissible first-launch quick guide on both platforms.
- **UI-04**: Clean Android first-launch guide, non-interfering in-stream corner controls pill (**Audio** / **Disconnect**) that does not conflict with `SurfaceView` touch forwarding, and remove stale admin text.
- **REL-01**: Windows Release publish + `AShare.Service` packaging (`windows/installer/Build-AShareInstaller.ps1`, `AShareSetup.iss`, `%ProgramData%\AShare\Service` consistency) and `SHA256SUMS.txt` checksums.
- **REL-02**: Verified Android `assembleRelease` APK build with optional env-var keystore signing (`proguard-rules.pro` present, zero keys/passwords committed).
- **REL-03**: Complete v1.0 documentation (`README.md`, `docs/SETUP.md`, `docs/PROGRESS.md`) and `.gitignore` hygiene (`dist/`, `*.jks`, `*.keystore`, `keystore.properties`).

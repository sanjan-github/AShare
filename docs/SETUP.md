# AShare Setup & User Guide (v1.0)

AShare turns your Android phone into a low-latency **Second Screen** for Windows (with optional audio streaming and touch input) and lets you **Control Phone** directly using your laptop mouse and keyboard.

---

## Requirements

- **Windows PC:** Windows 10 or Windows 11 (x64) with [.NET 10 Desktop Runtime (x64)](https://dotnet.microsoft.com/en-us/download/dotnet/10.0).
- **Android phone:** Android 11 or newer (`minSdk 30`), same Wi-Fi / mobile hotspot for wireless pairing, or a USB data cable for wired mode.
- **For USB screen or Control Phone:** Developer options and **USB debugging** enabled on the phone (AShare Android shows brand-specific steps and shortcuts for Samsung, Xiaomi, OnePlus, Oppo, Realme, Vivo, and Pixel/AOSP if disabled).

---

## 1. Install on Windows

### Option A: Windows Installer (`AShare-Setup-1.0.0.exe`)
1. Run `AShare-Setup-1.0.0.exe` and approve the installer prompt.
2. The installer copies AShare, bundles `adb.exe`, installs and starts the `AShareService` Windows background service in `%ProgramData%\AShare\Service`, and adds Start Menu / Desktop shortcuts.
3. Launch **AShare**. On first launch, if the signed Virtual Display Driver (`Root\MttVDD`) is not yet installed, click **Complete one-time setup** and approve the UAC prompt once. After setup finishes, daily launches require **no administrator prompts**.

### Option B: Portable Package (`dist/publish/`)
1. Extract `AShare-Windows-1.0.0-win-x64-portable.zip` (or run `dist\publish\AShare.Windows.exe`).
2. On first launch, click **Complete one-time setup** to install the Virtual Display Driver and register `AShareService` once.

---

## 2. Install on Android

1. Install the AShare APK (`app-release.apk` or `app-debug.apk`) on your phone.
2. Open **AShare** and allow notifications when prompted (used for the ongoing session bar with **Switch audio** and **Disconnect** actions).

---

## 3. Using Second Screen

### Over Wi-Fi (QR or 6-digit code)
1. Ensure both PC and phone are on the same Wi-Fi network or hotspot (either device's hotspot works).
2. On Windows, open the **Second Screen** tab — AShare displays a QR code and a 6-digit pairing code.
3. On Android, tap **Scan QR code** (or tap **Find laptop** / enter the 6-digit pairing code and tap **Connect over Wi-Fi**).
4. Drag any Windows app window across the right edge of your laptop screen onto your phone.

### Over USB
1. Enable **USB debugging** on your phone and connect it to Windows via USB (File Transfer mode).
2. Keep AShare open on Android, then click **Connect USB phone** on Windows.

### Settings (Frame rate, Audio, Themes)
- **Frame rate:** `60 fps (save battery)` or `120 fps (smooth)` (applied to 1920×1080 virtual display output, with automatic 60 Hz fallback if needed).
- **Audio:** `Phone + Laptop` (streams Windows loopback audio to your phone via `AudioTrack`) or `Laptop only`. Switch before or mid-session from Windows Settings, the Windows session bar, the Android floating pill, or the Android ongoing notification.
- **Themes:** `Follow system`, `Light`, `Dark`, or `AMOLED black` (persisted locally on both Windows and Android).

---

## 4. Using Control Phone (Mouse & Keyboard)

1. Switch to **Control Phone** on Windows and choose one of 3 modes:
   - **Mirror + Control (no Alt):** Phone screen window on Windows where your mouse glides in and out freely (`Shift + Right-click` or `Alt + B` = Back, `Win` = Home, `Win + Tab` = Recent apps).
   - **Mouse & Keyboard only (Alt capture):** Separated native `scrcpy` window with zero stutter/hooks — click inside the control window to control your phone directly, and press **`Alt`** to release the mouse back to Windows (`Alt + B` = Back, `Win` = Home, `Win + Tab` = Recent apps).
   - **Mouse & Keyboard only (Seamless edge):** Extended-screen-style edge handoff — pick **Phone side** (**Right edge** or **Left edge**) and **Mouse speed** (`0.35x`–`1.5x`). Move your mouse past the chosen Windows screen edge to jump onto your phone, and push back past the phone's inner edge to return (`Esc` = Back, `Win` = Home, `Win + Tab` = Recent apps, `Ctrl + Alt + Esc` = emergency exit).
2. Select your device (USB or Wireless debugging) and click **Start control**. On first use, AShare downloads and SHA-256-verifies `scrcpy` v5.1 into `%LocalAppData%\AShare\scrcpy\v5.1`.
5. **Wireless debugging (Android 11+):** Expand **Wireless debugging**, pair once with the pairing IP:port + 6-digit code shown on your phone, then connect using the main Wireless debugging IP:port. **Security warning:** Only enable Wireless debugging on trusted private Wi-Fi and turn it off before joining public Wi-Fi.

5. **Shortcuts & seamless cursor (Control Phone):**
   - Check the hint row under Control Phone for active shortcuts (`Esc = Back`, `Win = Home`, `Win + Tab = Recent apps`, `Shift + Right-click = Back` in Mirror, `Alt = release` in Alt capture).

---

## 5. Using Music Share (Phone Audio → Laptop)

1. Switch to **Music Share** on Windows.
2. Pick **Laptop speakers only** (routes all phone audio to Windows and mutes the phone) or **Phone + Laptop (Android 13+)** (plays on both simultaneously).
3. Select your phone (USB or Wireless debugging) and click **Start music share**.
4. Use **Prev**, **Play / Pause**, **Next**, **Vol -**, **Vol +** in AShare—or enable **Forward laptop media keys** to control phone music with your keyboard's physical media keys.

---

## 6. Using Cross-Pasting & Drag-and-Drop File Sharing

- **Automatic Cross-Pasting (Control Phone & Second Screen):**
  - In **Control Phone (Seamless edge, Mirror + Control, and Alt capture)**: copying text (`Ctrl+C`) on Windows or copying anywhere on your phone syncs automatically in both directions — press `Ctrl+V` on either screen immediately.
  - In **Second Screen (Extend mode)** and **Share**: Windows `Ctrl+C` updates your phone clipboard immediately; opening AShare or tapping **Send clip** in the ongoing notification sends your phone clipboard back to Windows.
- **Drag & Drop Files (Multi-Control / Screen-Share style):**
  - **Control Phone (Seamless edge):** Drag any file or photo to the phone screen edge — a **Drop to send -> Phone** bar lights up along that edge and pushes straight to `/sdcard/Download/AShare/`. In **Mirror + Control**, drop files straight onto the mirror window.
  - **Second Screen (Extend mode):** Drag files directly onto the **Drop files here -> Phone** pill docked at the top of the extended phone display (or onto the main AShare window).
  - **Phone Gallery / Files -> Laptop:** Tap **Share -> AShare** from Gallery or Files on your phone (works automatically during Control Phone via ADB reverse `39084` as well as in Second Screen / Share mode). Received files save into `%USERPROFILE%\Downloads\AShare\` and appear as draggable cards in AShare.
  - **Standalone Share tab:** Use the **Share** tab over USB or Wi-Fi QR whenever you want clipboard & file transfer while keeping Windows on 1 screen.

---

## 7. Building Release Artifacts from Source

### Windows Installer & Portable Package
From the repository root (PowerShell):
```powershell
powershell -ExecutionPolicy Bypass -File .\windows\installer\Build-AShareInstaller.ps1
```
- Publishes `dist\publish\` (including `service\AShare.Service.exe`, `tools\platform-tools\adb.exe`, and `InstallVirtualDisplayDriver.ps1`).
- Creates `dist\AShare-Windows-1.0.0-win-x64-portable.zip` and `dist\SHA256SUMS.txt`.
- If [Inno Setup 6](https://jrsoftware.org/isinfo.php) (`ISCC.exe`) is installed, compiles `dist\AShare-Setup-1.0.0.exe`.

### Android Release APK (Signed)
Never commit `.jks`/`.keystore` files or passwords to Git. Generate a local release keystore outside the repo (or in an ignored path), set the signing environment variables, and run Gradle:
```powershell
keytool -genkeypair -v -keystore C:\keys\ashare-release.jks -keyalg RSA -keysize 2048 -validity 10000 -alias ashare

$env:ASHARE_KEYSTORE_PATH = 'C:\keys\ashare-release.jks'
$env:ASHARE_KEYSTORE_PASSWORD = '<keystore-password>'
$env:ASHARE_KEY_ALIAS = 'ashare'
$env:ASHARE_KEY_PASSWORD = '<key-password>'

cd android
.\gradlew.bat assembleRelease
```
Output APK: `android/app/build/outputs/apk/release/app-release.apk` (or `app-release-unsigned.apk` when signing env vars are unset).

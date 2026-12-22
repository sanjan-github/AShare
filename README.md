# AShare

AShare turns an Android phone into a **Second Screen** for Windows (over USB or Wi-Fi QR) with touch input, 60/120 fps virtual display support, synchronized audio routing (**Phone + Laptop** / **Laptop only**), **Control Phone** mode (`scrcpy` UHID mouse & keyboard over USB or Wireless debugging), **Music Share**, and **Cross-Pasting & Drag-and-Drop File Sharing**.

See [PRODUCT.md](PRODUCT.md), [DESIGN.md](DESIGN.md), [docs/SETUP.md](docs/SETUP.md), and [docs/PROJECT_REPORT.md](docs/PROJECT_REPORT.md) for product architecture, design system tokens, setup instructions, and full B.Tech final-year project documentation.

## Project folders

- `android/` — Android app (Kotlin, Jetpack Compose, `MediaCodec`, `AudioTrack`, `MediaStore`, ZXing QR scanner)
- `windows/` — Windows app (C# / WPF), `windows/service/` (`AShareService`), and `windows/installer/` (publish & Inno Setup scripts)
- `protocol/` — USB & Wi-Fi TLS binary frame protocol (`0x01`–`0x0E`), QR payload, and reverse-ADB Share port specification
- `docs/` — [Setup & user guide](docs/SETUP.md), [project report](docs/PROJECT_REPORT.md), and [progress tracker](docs/PROGRESS.md)

## Features

- **Second Screen (USB & Wi-Fi):** Zero-admin daily launches via `AShareService`, clean virtual-device disable/enable teardown (`Root\MttVDD`), H.264 1080p @ 60/120 fps hardware-preferred encoding, touch-to-mouse injection, WASAPI loopback audio streaming, and a floating **Drop files here -> Phone** dock.
- **Control Phone (`scrcpy` UHID):** **Mirror + Control (no Alt)**, **Alt capture**, and zero-allocation Raw Input **Seamless edge** cursor handoff over USB or Android 11+ Wireless debugging, with automatic bidirectional cross-pasting and screen-edge file drops.
- **Music Share:** Phone-to-laptop audio streaming (**Laptop speakers only** / **Phone + Laptop**) with media playback and volume keys plus laptop media key forwarding.
- **Clipboard Sync & File Sharing:** Dedicated single-screen **Share** tab plus automatic clipboard & `ACTION_SEND` / `DragDrop` transfer across Windows `%USERPROFILE%\Downloads\AShare` and Android `MediaStore` (`Pictures/AShare`, `Movies/AShare`, `Downloads/AShare`).
- **Consistent UI & Themes:** 60:30:10 teal/neutral palette, Golden Ratio proportions, **Follow system / Light / Dark / AMOLED black** themes, dismissible first-launch quick guide, and sticky active-session controls on both Windows and Android.

## Build and run

### Android

Install Android Studio or the Android command-line tools, Android SDK Platform 36, and Java 25. From `android/`:

```powershell
.\gradlew.bat assembleDebug
```

For a release APK (set `ASHARE_KEYSTORE_PATH`, `ASHARE_KEYSTORE_PASSWORD`, `ASHARE_KEY_ALIAS`, `ASHARE_KEY_PASSWORD` first for signing):

```powershell
.\gradlew.bat assembleRelease
```

### Windows

Install the .NET 10 SDK. From the repository root:

```powershell
dotnet build .\windows\AShare.Windows.csproj
dotnet run --project .\windows\AShare.Windows.csproj
```

To build the release `dist\publish\` folder, portable ZIP, checksums, and (if Inno Setup 6 is installed) `AShare-Setup-1.0.0.exe`:

```powershell
powershell -ExecutionPolicy Bypass -File .\windows\installer\Build-AShareInstaller.ps1
```

## License

AShare source is licensed under Apache 2.0. See [LICENSE](LICENSE) and [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).

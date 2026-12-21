# AShare

AShare turns an Android phone into a **Second Screen** for Windows (over USB or Wi-Fi QR) with touch input, 60/120 fps virtual display support, synchronized audio routing (**Phone + Laptop** / **Laptop only**), and **Control Phone** mode (`scrcpy` UHID mouse & keyboard over USB or Wireless debugging).

See [PRODUCT.md](PRODUCT.md), [DESIGN.md](DESIGN.md), and [docs/SETUP.md](docs/SETUP.md) for product architecture, design system tokens, and full setup instructions.

## Project folders

- `android/` — Android app (Kotlin, Jetpack Compose, `MediaCodec`, `AudioTrack`, ZXing QR scanner)
- `windows/` — Windows app (C# / WPF), `windows/service/` (`AShareService`), and `windows/installer/` (publish & Inno Setup scripts)
- `protocol/` — USB & Wi-Fi TLS binary frame protocol and QR payload specification
- `docs/` — [Setup & user guide](docs/SETUP.md), [progress tracker](docs/PROGRESS.md)

## Features (v1.0)

- **Second Screen (USB & Wi-Fi):** Zero-admin daily launches via `AShareService`, automatic `SetDisplayConfig` extend/internal cleanup, H.264 1080p @ 60/120 fps hardware-preferred encoding, touch-to-mouse injection, and WASAPI loopback audio streaming.
- **Control Phone (`scrcpy` UHID):** Mirror + Control or Mouse & Keyboard only over USB or Android 11+ Wireless debugging, with `Alt` cursor release.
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

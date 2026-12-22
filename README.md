# AShare

**Use your Android phone as a second screen for Windows, control your phone with your PC, and share audio, text, and files between them.** Connect by USB or pair over Wi-Fi.

AShare is a free, open-source desktop and Android app. It is designed for everyday use and also provides source code, protocol documentation, and build instructions for developers.

**Platforms:** Windows 10/11 (64-bit) and Android 11 or later
**License:** Apache-2.0 · See [LICENSE](LICENSE) and [third-party notices](THIRD_PARTY_NOTICES.md)

## Download

Get the latest Windows and Android releases from the **[GitHub Releases page](https://github.com/sanjan-github/AShare/releases/latest)**. The release page lists the available downloads and version notes.

For Windows, choose the installer or portable package if both are listed. For Android, download the APK. Android may ask you to confirm installation from the source you used to download it.

## What you can do

- **Second Screen:** Extend your Windows desktop to your phone over USB or Wi-Fi. Use touch on the phone to control the extended display. AShare supports 1080p streaming at 60 or 120 fps when the hardware allows it, with a 60 Hz fallback when needed.
- **Control Phone:** Use your Windows mouse and keyboard on your Android phone. Choose mirrored control or a mouse-and-keyboard-only mode, including seamless cursor movement across the screen edge.
- **Music Share:** Play phone audio through your laptop, or on both devices where supported. Control playback and volume from Windows.
- **Share:** Transfer text and files between devices, including drag-and-drop file sharing and clipboard sync in supported modes.
- **Audio and appearance settings:** Choose audio routing and Follow system, Light, Dark, or AMOLED black themes.

## Get started

### Requirements

- A 64-bit PC running Windows 10 or Windows 11.
- A phone running Android 11 or later.
- For Wi-Fi, connect both devices to the same trusted Wi-Fi network or hotspot.
- For USB connections and phone control, enable **Developer options** and **USB debugging** on Android. Use a USB data cable.

### Install and connect

1. Install AShare on Windows and Android from the [latest release](https://github.com/sanjan-github/AShare/releases/latest).
2. Start AShare on both devices.
3. On Windows, select **Second Screen**, **Control Phone**, **Music Share**, or **Share**.
4. Connect by USB, or follow the Wi-Fi pairing instructions shown in AShare. For Second Screen, scan the QR code or use the pairing code.
5. On first Windows setup, AShare may ask for administrator approval to install its virtual display driver and background service. This is a one-time setup; normal launches do not need administrator approval.

See the step-by-step [Setup & User Guide](docs/SETUP.md) for connection details, controls, settings, and troubleshooting.

## Privacy and network use

AShare is built for direct connections between your devices and does not require a cloud account. Wi-Fi pairing uses TLS with a pinned certificate fingerprint. Use Wireless debugging only on a trusted private network, and turn it off before joining public Wi-Fi.

## For developers

### Repository layout

| Path | Contents |
| --- | --- |
| `android/` | Android app (Kotlin, Jetpack Compose) |
| `windows/` | Windows desktop app and background service (C# / WPF) |
| `protocol/` | USB and Wi-Fi protocol and pairing details |
| `docs/` | User setup guide, project report, and progress notes |

### Build from source

#### Android

Install Android Studio or Android command-line tools, Android SDK Platform 36, and a Java 25 toolchain. From the `android/` directory:

```powershell
.\gradlew.bat assembleDebug
```

For a signed release build, set `ASHARE_KEYSTORE_PATH`, `ASHARE_KEYSTORE_PASSWORD`, `ASHARE_KEY_ALIAS`, and `ASHARE_KEY_PASSWORD`, then run:

```powershell
.\gradlew.bat assembleRelease
```

Keep signing files and passwords out of Git.

#### Windows

Install the .NET 10 SDK. From the repository root:

```powershell
dotnet build .\windows\AShare.Windows.csproj
dotnet run --project .\windows\AShare.Windows.csproj
```

To publish the Windows package, portable ZIP, and checksums, run:

```powershell
powershell -ExecutionPolicy Bypass -File .\windows\installer\Build-AShareInstaller.ps1
```

The installer executable is generated when Inno Setup 6 is available.

### Project documentation

- [Setup & User Guide](docs/SETUP.md)
- [USB and Wi-Fi protocol](protocol/README.md)
- [Project report](docs/PROJECT_REPORT.md)
- [Contributing](CONTRIBUTING.md)
- [Third-party notices](THIRD_PARTY_NOTICES.md)

## License

AShare is licensed under the [Apache License 2.0](LICENSE). Third-party components and their notices are documented in [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).

# AShare

Use your Android phone as a second screen for your Windows PC. You can also control your phone from your PC, share music, and move text and files between your devices.

## Install AShare

1. On your Windows PC, download and run **[AShare-Setup-1.0.0.exe](https://github.com/sanjan-github/AShare/releases/latest/download/AShare-Setup-1.0.0.exe)**.
2. On your Android phone, download and install the **AShare APK** from the [latest release](https://github.com/sanjan-github/AShare/releases/latest).
3. Open AShare on both devices.

Windows may ask for permission while installing the background service. The first time you use **Second Screen**, choose **Complete one-time setup** in AShare and approve Windows' prompt to install the virtual display driver. After setup, everyday launches do not need administrator approval. You do not need to install developer tools or run commands.

## Connect your devices

### Wi-Fi

1. Connect your PC and phone to the same Wi-Fi network. You can use your home Wi-Fi, or turn on the hotspot on either device and connect the other device to it.
2. In AShare on Windows, choose **Second Screen** and show the QR code.
3. In AShare on Android, tap **Scan QR code** and scan the code on your PC.

Keep both devices connected to that network while using AShare. Wi-Fi pairing does not require USB debugging.

### USB

1. Connect your phone to the PC with a USB data cable.
2. If Android asks whether to allow USB debugging, approve the prompt for your PC. If USB debugging is not enabled, AShare guides you to the Android setting.
3. In AShare on Windows, choose the mode you want and connect to your phone.

## Choose what you want to do

- **Second Screen:** Extend your Windows desktop onto your phone and use the phone's touchscreen. Choose USB or Wi-Fi.
- **Control Phone:** Use your PC's mouse and keyboard on your phone, with screen mirroring or seamless cursor movement. Choose USB or Android Wireless debugging.
- **Music Share:** Play phone audio through your PC and control playback from Windows.
- **Share:** Move text and files between your devices with clipboard sync and file sharing.

For illustrated steps, controls, and troubleshooting, see the [Setup & User Guide](docs/SETUP.md).

## Requirements

- Windows 10 or 11, 64-bit.
- Android 11 or later.
- For Wi-Fi, both devices must be on the same Wi-Fi network or connected through one device's hotspot.
- For USB, use a data-capable cable. Android may ask you to allow USB debugging.

## For developers

The user installation steps above do not require these tools. To build AShare from source, install Android SDK Platform 36 and a Java 25 toolchain for Android, and the .NET 10 SDK for Windows.

<details>
<summary>Build instructions</summary>

### Android

From the `android/` directory:

```powershell
.\gradlew.bat assembleDebug
```

To build a signed release APK, set `ASHARE_KEYSTORE_PATH`, `ASHARE_KEYSTORE_PASSWORD`, `ASHARE_KEY_ALIAS`, and `ASHARE_KEY_PASSWORD`, then run:

```powershell
.\gradlew.bat assembleRelease
```

Keep signing files and passwords out of Git.

### Windows

From the repository root:

```powershell
dotnet build .\windows\AShare.Windows.csproj
dotnet run --project .\windows\AShare.Windows.csproj
```

To publish the Windows package, portable ZIP, and checksums:

```powershell
powershell -ExecutionPolicy Bypass -File .\windows\installer\Build-AShareInstaller.ps1
```

The installer executable is generated when Inno Setup 6 is available.

</details>

## Project and license

- [USB and Wi-Fi protocol](protocol/README.md)
- [Project report](docs/PROJECT_REPORT.md)
- [Contributing](CONTRIBUTING.md)
- [Third-party notices](THIRD_PARTY_NOTICES.md)

AShare is free and open-source software licensed under the [Apache License 2.0](LICENSE).

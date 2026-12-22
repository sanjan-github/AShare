# AShare

Use your Android phone as a second screen for your Windows PC. AShare can also help you control your phone, share music, and move text and files between the two devices.

## Get AShare

AShare is not currently available in Google Play. Download it from the project's [GitHub v1.0 release](https://github.com/sanjan-github/AShare/releases/tag/v1.0).

- **Windows:** [Download the portable ZIP](https://github.com/sanjan-github/AShare/releases/download/v1.0/AShare-Windows-1.0.0-win-x64-portable.zip). Extract the ZIP, then open `AShare.Windows.exe` inside the extracted folder. The v1.0 release does not include a Windows setup installer. If Windows says the app needs .NET, install the [Microsoft .NET 10 Desktop Runtime for Windows x64](https://dotnet.microsoft.com/en-us/download/dotnet/10.0), then open AShare again.
- **Android:** [Download `app-debug.apk`](https://github.com/sanjan-github/AShare/releases/download/v1.0/app-debug.apk), open the downloaded file, and follow Android's prompts to install it. Android may ask you to allow your browser or file manager to install apps. The v1.0 release APK is the debug build; the other APK on the release page is unsigned and cannot be installed directly.

## Recommended first setup: Wi-Fi Second Screen

1. Open AShare on your PC and phone.
2. Connect both devices to the same Wi-Fi network. If you do not have Wi-Fi, turn on the hotspot on either device and connect the other one to it.
3. On Windows, follow the 4-step first-run guide (**Set up Second Screen**), or choose **Extend screen**.
4. On your phone, tap **Scan QR code** and scan the code shown on your PC.
5. When Windows asks to complete AShare's one-time display setup, approve it. AShare needs this component to create an extra screen. After setup, you can use it without administrator approval.

You do not need to change Android's developer settings for this Wi-Fi setup. Keep both devices on the same Wi-Fi or hotspot while connected.

## Other ways to connect

- **USB:** Connect the phone with a USB data cable. AShare will guide you if USB debugging needs to be enabled. When Android asks whether to allow this PC, check that you initiated the connection and tap **Allow** on your phone.
- **Control Phone over Wi-Fi:** This uses Android's **Wireless debugging** setting and takes extra setup. Use AShare's on-screen guide; only enable it on a trusted private network and turn it off before joining public Wi-Fi. AShare needs internet once to download the phone-control component.

## What AShare can do

- **Extend screen:** Use your phone as a second Windows display with touch support.
- **Control phone:** Use your PC's mouse and keyboard on your phone, with optional screen mirroring.
- **Send files & text:** Transfer files and copied text between your devices, with recent transfer history and folder confirmations.
- **More → Share phone audio:** Play phone audio through your PC and control playback from Windows.

Files sent from Android to Windows are saved in `Downloads\AShare`. Files sent to Android are saved in the `AShare` folder under Downloads, Pictures, or Movies, depending on the file type. Transfers use the direct USB or local Wi-Fi connection between your devices; AShare does not send them through an AShare cloud service.

For more help, see the [Setup & User Guide](docs/SETUP.md).

## Requirements

- Windows 10 or 11, 64-bit. The current Windows package needs the [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/en-us/download/dotnet/10.0) if it is not already installed.
- Android 11 or later.
- For Wi-Fi, both devices must be on the same Wi-Fi network or connected through one device's hotspot.

## For developers

The steps above are for using AShare. To build from source, install Android SDK Platform 36 and a Java 25 toolchain for Android, and the .NET 10 SDK for Windows.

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

To publish the Windows package and checksums:

```powershell
powershell -ExecutionPolicy Bypass -File .\windows\installer\Build-AShareInstaller.ps1
```

This creates the self-contained Windows setup installer (`AShare-Setup-1.0.0.exe` when Inno Setup 6 is installed), a self-contained Windows x64 portable ZIP, and `SHA256SUMS.txt` in `dist\`. The current public v1.0 release still contains the older framework-dependent package until updated.

</details>

## Project and license

- [USB and Wi-Fi protocol](protocol/README.md)
- [Project report](docs/PROJECT_REPORT.md)
- [Contributing](CONTRIBUTING.md)
- [Third-party notices](THIRD_PARTY_NOTICES.md)

AShare is free and open-source software licensed under the [Apache License 2.0](LICENSE).

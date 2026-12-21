# AShare

AShare aims to make an Android phone a second screen for a Windows PC. The first release will focus on a local USB connection.

The project is in Phase 1. The apps are not ready for daily use.

## Project folders

- `android/` — Android app (Kotlin and Jetpack Compose)
- `windows/` — Windows app (C# and WPF)
- `protocol/` — connection message format
- `docs/` — setup, progress, and troubleshooting

## Build and run

### Android

Install Android Studio or the Android command-line tools, Android SDK Platform 36, and Java 25. The Compose BOM stays pinned to the version that builds with API 36. From the `android` folder, run:

```powershell
.\gradlew.bat assembleDebug
```

The debug APK is created at `android/app/build/outputs/apk/debug/app-debug.apk`. Connect an Android phone with USB debugging enabled, or start an Android emulator, then run `android run --apks=android/app/build/outputs/apk/debug/app-debug.apk` from the repository root.

### Windows

Install the .NET 10 SDK. From the repository root, build with:

```powershell
dotnet build .\windows\AShare.Windows.csproj
```

Run the app with:

```powershell
dotnet run --project .\windows\AShare.Windows.csproj
```

The Android project has built. Launch on Android still needs a connected phone or emulator. The Windows app has built and opened.

## License

AShare source is licensed under Apache 2.0. See [LICENSE](LICENSE) and [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).

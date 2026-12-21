# Phase 07-02 Summary: Windows Packaging, Release APK & v1.0 Documentation

## Completed
- **Git Exclusions & Project Metadata (`.gitignore`, `windows/AShare.Windows.csproj`):**
  - Added `dist/`, `windows/installer/dist/`, `*.jks`, `*.keystore`, and `keystore.properties` to `.gitignore` so release artifacts and Android signing secrets stay untracked.
  - Set `<Version>1.0.0</Version>` (`AssemblyVersion` / `FileVersion` `1.0.0.0`) and added `CopyServiceOnPublish` (`AfterTargets="Publish"`) in `windows/AShare.Windows.csproj`.
- **Windows Release Packaging & Installer (`windows/installer/AShareSetup.iss`, `windows/installer/Build-AShareInstaller.ps1`):**
  - Added `AShareSetup.iss` (Inno Setup 6 script) to install AShare desktop binaries to `{app}`, copy `service\*` to `{commonappdata}\AShare\Service` (matching `AShareServiceClient.cs`), stop/register/start `AShareService` in `[Run]`, and cleanly stop/delete it in `[UninstallRun]`.
  - Added `Build-AShareInstaller.ps1` to publish `AShare.Windows.csproj` (framework-dependent Release build) to `dist\publish\`, verify required binaries (`AShare.Windows.exe`, `service\AShare.Service.exe`, `tools\platform-tools\adb.exe`, `InstallVirtualDisplayDriver.ps1`), create `dist\AShare-Windows-1.0.0-win-x64-portable.zip`, generate `dist\SHA256SUMS.txt`, and invoke `ISCC.exe` when installed.
- **Android Release Configuration (`android/app/proguard-rules.pro`, `android/app/build.gradle.kts`):**
  - Added `proguard-rules.pro` and optional environment-variable release signing (`ASHARE_KEYSTORE_PATH`, `ASHARE_KEYSTORE_PASSWORD`, `ASHARE_KEY_ALIAS`, `ASHARE_KEY_PASSWORD`) in `android/app/build.gradle.kts`.
- **v1.0 Documentation (`docs/SETUP.md`, `README.md`, `docs/PROGRESS.md`):**
  - Wrote full end-user and source-build guide in `docs/SETUP.md` and updated `README.md` and `docs/PROGRESS.md`.

## Verification
- Windows Debug build: `.\.dotnet\dotnet.exe build windows\AShare.Windows.csproj --no-restore` -> 0 warnings, 0 errors.
- Windows Release publish: `Build-AShareInstaller.ps1` -> produced `dist\publish\`, `dist\AShare-Windows-1.0.0-win-x64-portable.zip`, and `dist\SHA256SUMS.txt` (`ISCC.exe` not installed locally, so `.exe` setup compiler skipped).
- Android Debug & Release builds: `.\gradlew.bat --offline --no-daemon --console=plain assembleRelease assembleDebug -x lintVitalAnalyzeRelease -x lintVitalReportRelease -x lintVitalRelease` -> `BUILD SUCCESSFUL` (unsigned release APK generated at `android/app/build/outputs/apk/release/app-release-unsigned.apk` when signing env vars are unset).

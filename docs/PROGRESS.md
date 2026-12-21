# Progress

## Current phase: 2 — Windows virtual display

- [x] Create repository and project documentation.
- [x] Create Android Compose starter app.
- [x] Create Windows WPF starter app.
- [x] Build Android debug APK.
- [x] Build and open Windows app.
- [x] Open Android app on a phone or emulator. Owner confirmed it opens; blank screen is expected for the empty starter app.
- [x] Commit the completed source scaffold.

## Phase 2

- [x] Add Windows app status check for the Virtual Display Driver.
- [x] Add controls to request one virtual screen or zero screens over the driver's named pipe.
- [x] Add AShare-managed setup for the signed x64 driver. It verifies the release SHA-256 and asks Windows for administrator approval.
- [x] Check the exact `Root\MttVDD` hardware ID before setup; skip setup when an existing virtual display device is found.
- [x] Build the Windows app with no warnings or errors; check setup script syntax and PowerShell 5.1 embedded C# compilation.
- [ ] Confirm one screen on/off behavior on Windows with the signed driver; owner currently sees two virtual display devices from repeated setup.
- [ ] Diagnose pipe control from an elevated AShare process; Windows lists two started virtual driver devices, but the elevated app reports that the pipe is not responding.
- [ ] Implement USB phone streaming; the Android app is still an empty starter screen.

## Blockers

- Driver setup downloads the signed x64 package on first use, so internet is needed during setup. Windows still asks for administrator approval.
- The driver installed successfully. Runtime screen controls need an elevated AShare process and owner verification.
- Two `Root\MttVDD` display devices already exist from repeated setup. New setup attempts now detect them and skip installation; existing duplicates are not removed.
- USB phone streaming is not implemented yet.
- This workspace has a local .NET 10 SDK in `.dotnet/`; it is ignored by Git.

The owner installed the signed driver through AShare. No screen count was changed through AShare controls yet.

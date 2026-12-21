# Progress

## Current phase: 3b — Video stream over USB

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
- [x] Fix pipe health check to find `PONG` inside the driver's streamed log reply and show reply details on failure.
- [x] Start reading the driver's pipe response before writing commands, preventing an immediate driver disconnect from racing the client read.
- [x] Confirm Windows Display settings add and remove the virtual screen; owner confirmed the secondary display appears in Windows Display settings.
- [x] Define a versioned USB hello and keepalive protocol.
- [x] Build the Android loopback TCP listener and connection status into an APK.
- [x] Bundle ADB in the Windows app and add USB phone detection, port forwarding, handshake, and disconnect controls.
- [x] Check Phase 3a on the owner's phone; owner confirmed Windows shows the phone connected over USB.
- [ ] Implement video streaming; Phase 3a only proves the apps can connect.

## Blockers

- Phase 2 (virtual display in Windows Display settings) and Phase 3a (USB phone handshake) are confirmed working.
- Next: Phase 3b (video stream over USB) so the virtual display's picture appears on the phone.
- This workspace has a local .NET 10 SDK in `.dotnet/`; it is ignored by Git.

Phase 2 and Phase 3a are complete. Ready for Phase 3b planning.

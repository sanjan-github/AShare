# AShare

## What This Is
AShare is a free, open-source (Apache 2.0) second-screen and phone-control app for Windows 11 and Android (API 30–36), with no user accounts, cloud servers, or telemetry.

## Core Value
Turn any Android phone into a low-latency extended Windows monitor over USB or encrypted Wi-Fi, or control the phone directly with the laptop's mouse and keyboard.

## Constraints
- Single-app experience for the end user: setup/dependencies managed inside AShare (`AShare.Service`, bundled ADB, managed `scrcpy`).
- Windows 11 x64 (.NET 10, WPF) + Android (Kotlin, Jetpack Compose, Material 3, minSdk 30, targetSdk 36).
- Apache 2.0 licensed; credit all third-party components in `THIRD_PARTY_NOTICES.md`.
- Offline-capable builds for Windows and Android (`android/.gradle-cache`).

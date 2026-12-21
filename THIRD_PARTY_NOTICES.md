# Third-party notices

## Android app

The starter project uses AndroidX Activity Compose, Jetpack Compose Material 3 and UI, the Android Gradle Plugin, Kotlin, and the Gradle Wrapper. The upstream AndroidX, Kotlin, and Gradle repositories identify these components as Apache License 2.0:

- AndroidX and Jetpack Compose: <https://github.com/androidx/androidx/blob/androidx-main/LICENSE.txt>
- Kotlin: <https://github.com/JetBrains/kotlin/blob/master/license/LICENSE.txt>
- Gradle: <https://github.com/gradle/gradle/blob/master/LICENSE>
- ZXing Android Embedded (`4.3.0`) & ZXing core (`3.4.1`), Apache License 2.0: <https://github.com/journeyapps/zxing-android-embedded/blob/master/COPYING>

The Android Gradle Plugin is published by Google. Verify its exact notices and the full resolved dependency list before distributing an app build.

## Windows app

The Windows app uses .NET and WPF, with no third-party NuGet packages. .NET components have component-specific licences. See <https://dotnet.microsoft.com/en-us/platform/open-source>.

AShare bundles `adb.exe`, `AdbWinApi.dll`, `AdbWinUsbApi.dll`, and `libwinpthread-1.dll` from Android SDK Platform-Tools 37.0.1. ADB source is Apache License 2.0. The package's full notices are included at `windows/tools/platform-tools/NOTICE.txt`. Upstream source and release notes: <https://android.googlesource.com/platform/packages/modules/adb/> and <https://developer.android.com/tools/releases/platform-tools>.

AShare uses the Virtual Display Driver named-pipe interface and can install its signed driver package from the upstream 26.12.3 release. The driver is MIT-licensed; its notice is in `licenses/VirtualDisplayDriver-LICENSE.txt`. Upstream source and release: <https://github.com/VirtualDrivers/Virtual-Display-Driver>.

`scrcpy` is not bundled inside this repository. For **Control Phone** mode, AShare downloads `Genymobile/scrcpy` `v5.1` (`scrcpy-win64-v5.1.zip`, SHA-256 verified) on demand into `%LocalAppData%\AShare\scrcpy\v5.1` and launches it using AShare's bundled `adb.exe`. `scrcpy` is Apache License 2.0; upstream source, releases, and bundled runtime notices are at <https://github.com/Genymobile/scrcpy>.

FFmpeg is not bundled directly by AShare.

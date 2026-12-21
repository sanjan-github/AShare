# Third-party notices

## Android app

The starter project uses AndroidX Activity Compose, Jetpack Compose Material 3 and UI, the Android Gradle Plugin, Kotlin, and the Gradle Wrapper. The upstream AndroidX, Kotlin, and Gradle repositories identify these components as Apache License 2.0:

- AndroidX and Jetpack Compose: <https://github.com/androidx/androidx/blob/androidx-main/LICENSE.txt>
- Kotlin: <https://github.com/JetBrains/kotlin/blob/master/license/LICENSE.txt>
- Gradle: <https://github.com/gradle/gradle/blob/master/LICENSE>

The Android Gradle Plugin is published by Google. Verify its exact notices and the full resolved dependency list before distributing an app build.

## Windows app

The Windows starter app uses .NET and WPF, with no third-party NuGet packages. .NET components have component-specific licences. See <https://dotnet.microsoft.com/en-us/platform/open-source>.

AShare uses the Virtual Display Driver named-pipe interface and can install its signed driver package from the upstream 26.12.3 release. The driver is MIT-licensed; its notice is in `licenses/VirtualDisplayDriver-LICENSE.txt`. Upstream source and release: <https://github.com/VirtualDrivers/Virtual-Display-Driver>.

No adb, FFmpeg, or scrcpy binaries are bundled.

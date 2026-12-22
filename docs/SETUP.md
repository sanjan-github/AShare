# AShare Setup & User Guide

## Start here

The easiest way to try AShare is **Second Screen over Wi-Fi**. You do not need a USB cable or Android developer settings for this option.

### 1. Download AShare

Open the [AShare v1.0 release page](https://github.com/sanjan-github/AShare/releases/tag/v1.0).

- On Windows, download `AShare-Windows-1.0.0-win-x64-portable.zip`. Right-click it, choose **Extract All**, then open `AShare.Windows.exe` in the extracted folder. There is no Windows setup installer in this release. If Windows says .NET is missing, install the [Microsoft .NET 10 Desktop Runtime for Windows x64](https://dotnet.microsoft.com/en-us/download/dotnet/10.0) and try again.
- On Android, download `app-debug.apk` and open it. Android may ask you to allow the app you used to download the file to install apps. Follow the on-screen prompt, return to the APK, and finish installing AShare. The v1.0 release also lists `app-release-unsigned.apk`; do not choose that file because it is unsigned and cannot be installed directly.

The Android app is not currently in Google Play. Only download it from the AShare GitHub release above. The APK in v1.0 is a debug build, not a production-signed build.

### 2. Connect over Wi-Fi (recommended)

1. Open AShare on your Windows PC and Android phone.
2. Put both devices on the same Wi-Fi network. If there is no Wi-Fi network nearby, turn on the hotspot on your PC or phone and connect the other device to it.
3. In AShare on Windows, follow the 4-step guide (**Set up Second Screen**) or select **Extend screen**. Windows may ask permission for AShare to communicate on your network; allow it on your private home or hotspot network so the phone can connect.
4. On Android, tap **Scan QR code** and scan the code displayed by AShare on Windows.
5. The first time, Windows asks to complete AShare's one-time display setup. AShare needs this to add a virtual monitor. Approve the prompt started by AShare; after setup, daily launches do not need administrator approval.
6. Move a window past the right edge of the PC screen to show it on your phone. Use the phone screen to click and interact with the extended desktop.

The video connection is between the PC and phone on your local network. Both devices need to stay on that network while connected. Wi-Fi Second Screen does not use Android Wireless debugging.

### If the QR code does not connect

- Check that both devices are on the same Wi-Fi network or hotspot. Some guest Wi-Fi networks prevent devices from finding each other; try a personal hotspot instead.
- Keep AShare open on both devices and scan the current QR code again.
- If Windows Firewall asks about AShare, allow it on your private network. Do not enable access on public networks unless you understand why it is needed.
- If the phone cannot scan, open **Other options → Find laptop with 6-digit code** in Android and enter the six-digit code shown on Windows.

## Use a USB cable

USB can work when Wi-Fi pairing is unavailable, but Android requires USB debugging for the AShare connection.

1. Connect the phone to the PC with a USB data cable and unlock the phone.
2. On Android, open **Other options → Connect with USB** and follow the on-screen guide to turn on USB debugging if needed. The exact Settings steps vary by phone brand.
3. When Android asks **Allow USB debugging?**, approve only if you initiated this connection to your own PC. You can revoke trusted computers later in Android's Developer options.
4. Keep AShare open on Android. In Windows AShare, select **Extend screen**, open **Use USB instead**, and click **Connect USB phone**.

USB debugging gives the connected PC additional control over the phone. Turn it off in Android Developer options when you no longer need USB features.

## Choose another feature

- **Control phone:** Use your laptop mouse and keyboard on Android. Start with USB if you already enabled USB debugging. For wireless control, open **Advanced connection: connect without USB** in Windows AShare and follow its pairing steps. Android's pairing address/code and connection address are different; use each when the app asks. Keep Wireless debugging on a trusted private network only, then turn it off before joining public Wi-Fi. On first use, AShare needs internet to download and verify the required `scrcpy` component.
- **Share phone audio (under More):** Select **More → Share phone audio**, connect your phone, then choose where audio should play. Use the on-screen playback and volume controls.
- **Send files & text:** Select **Send files & text** and connect by Wi-Fi or USB. You can also use Android's **Share → AShare** action for a file or photo. Files received on Windows go to `%USERPROFILE%\Downloads\AShare`. Files received on Android are saved under the `AShare` folder in Downloads, Pictures, or Movies, depending on file type.

## Clipboard sharing

Clipboard sync is available in supported connected modes. Text copied on one device may be sent to the other device so you can paste it there. Use Share or disconnect if you do not want clipboard contents transferred. AShare uses the direct USB or local Wi-Fi connection; it does not send clipboard text or files through an AShare cloud service.

## Windows setup and permissions

When AShare asks you to **Complete one-time setup**, it registers AShare's background service and installs the virtual display component Windows needs to create an extra monitor. Windows requests administrator approval for setup. Approve the prompt only when you started setup from AShare. If Windows blocks the driver or displays a warning you do not understand, cancel and contact the project maintainer instead of bypassing the warning.

To return to a normal single-screen desktop, disconnect the AShare session. AShare restores the regular display mode when the session ends.

## Build from source

Build instructions for developers are in the [README](../README.md#for-developers). Everyday users should use the downloads on the [release page](https://github.com/sanjan-github/AShare/releases/tag/v1.0).

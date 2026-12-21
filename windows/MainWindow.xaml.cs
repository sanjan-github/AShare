using System.ComponentModel;
using System.IO;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Principal;
using System.Windows;
using System.Windows.Controls;

namespace AShare.Windows;

public partial class MainWindow : Window
{
    private readonly VirtualDisplayDriverClient driver = new();
    private readonly VirtualDisplayDriverInstaller driverInstaller = new();
    private readonly AShareServiceClient serviceClient = new();
    private readonly UsbPhoneConnection phoneConnection = new();
    private readonly WifiPhoneHost wifiHost = new();
    private readonly ScrcpyInstaller scrcpyInstaller = new();
    private readonly ScrcpyController scrcpyController = new();
    private IReadOnlyList<AdbDevice> knownControlDevices = Array.Empty<AdbDevice>();
    private bool closeAfterCleanup;
    private bool serviceReady;

    public MainWindow()
    {
        InitializeComponent();
        Loaded += MainWindow_Loaded;

        phoneConnection.StatusChanged += status => Dispatcher.BeginInvoke(() =>
        {
            PhoneStatus.Text = status;
            MainStatus.Text = "Ready — scan the QR code or connect a USB cable.";
            ConnectPhoneButton.IsEnabled = true;
            DisconnectPhoneButton.IsEnabled = false;
        });

        wifiHost.ClientConnected += () => Dispatcher.BeginInvoke(async () =>
        {
            try
            {
                await TryStartWifiStreamingIfDisplayActiveAsync();
            }
            catch (Exception exception)
            {
                WifiStatus.Text = $"Could not start Wi-Fi streaming: {exception.Message}";
            }
        });

        wifiHost.StatusChanged += status => Dispatcher.BeginInvoke(() =>
        {
            WifiStatus.Text = status;
            if (status.Contains("disconnected", StringComparison.OrdinalIgnoreCase))
            {
                MainStatus.Text = "Ready — scan the QR code or connect a USB cable.";
            }
        });

        phoneConnection.AudioRouteChanged += mode => Dispatcher.BeginInvoke(() => SyncAudioRouteRadio(mode));
        wifiHost.AudioRouteChanged += mode => Dispatcher.BeginInvoke(() => SyncAudioRouteRadio(mode));
        scrcpyController.SessionEnded += error => Dispatcher.BeginInvoke(() =>
        {
            SetControlUiRunning(false);
            if (!string.IsNullOrWhiteSpace(error))
            {
                ControlStatus.Text = error;
                MainStatus.Text = error;
            }
            else
            {
                ControlStatus.Text = "Phone control stopped.";
                if (!phoneConnection.IsConnected && !wifiHost.IsConnected)
                {
                    MainStatus.Text = "Ready — scan the QR code or connect a USB cable.";
                }
            }
        });
        Closing += MainWindow_Closing;
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        await RefreshSystemReadinessAsync();
    }

    private async Task RefreshSystemReadinessAsync()
    {
        var driverInstalled = false;
        try
        {
            driverInstalled = await driverInstaller.IsInstalledAsync();
        }
        catch (Exception)
        {
            driverInstalled = false;
        }

        var serviceStatus = await serviceClient.TryQueryStatusAsync();
        serviceReady = serviceStatus is not null && serviceStatus != "NO_DRIVER";

        if (!driverInstalled || (!serviceReady && !IsAdministrator()))
        {
            SetupView.Visibility = Visibility.Visible;
            MainView.Visibility = Visibility.Collapsed;
            return;
        }

        SetupView.Visibility = Visibility.Collapsed;
        MainView.Visibility = Visibility.Visible;
        await StartWifiPairingAsync();
        await RefreshControlDevicesAsync();
    }

    private async void RunSetupButton_Click(object sender, RoutedEventArgs e)
    {
        RunSetupButton.IsEnabled = false;
        SetupProgress.Visibility = Visibility.Visible;
        SetupProgress.IsIndeterminate = true;

        try
        {
            if (!await driverInstaller.IsInstalledAsync())
            {
                await driverInstaller.InstallAsync(msg =>
                {
                    SetupStatus.Text = msg;
                    if (msg.Contains('%') &&
                        int.TryParse(msg.Split('%')[0].Split(' ').LastOrDefault(), out var pct))
                    {
                        SetupProgress.IsIndeterminate = false;
                        SetupProgress.Value = pct;
                    }
                    else
                    {
                        SetupProgress.IsIndeterminate = true;
                    }
                });
            }

            SetupProgress.IsIndeterminate = true;
            await serviceClient.InstallAndStartServiceAsync(msg => SetupStatus.Text = msg);
            await RefreshSystemReadinessAsync();
        }
        catch (Exception exception)
        {
            SetupStatus.Text = $"Setup did not finish: {exception.Message}";
        }
        finally
        {
            SetupProgress.Visibility = Visibility.Collapsed;
            RunSetupButton.IsEnabled = true;
        }
    }

    private async Task StartWifiPairingAsync()
    {
        try
        {
            var info = await wifiHost.StartHostingAsync();
            WifiQrImage.Source = QrCodeGenerator.Render(info.QrPayload);
            WifiCodeText.Text = info.PairingCode;
            WifiNetworkText.Text = $"On same Wi-Fi or hotspot • IPs: {string.Join(", ", info.CandidateIps)}";
            WifiPairingPanel.Visibility = Visibility.Visible;
            WifiStatus.Text = "Scan the QR code in AShare on your phone, or enter the 6-digit code.";
        }
        catch (Exception exception) when (exception is IOException or SocketException)
        {
            WifiPairingPanel.Visibility = Visibility.Collapsed;
            WifiStatus.Text = exception.Message;
        }
    }

    private async void RestartWifiButton_Click(object sender, RoutedEventArgs e)
    {
        await StartWifiPairingAsync();
    }

    private async void ConnectPhoneButton_Click(object sender, RoutedEventArgs e)
    {
        ConnectPhoneButton.IsEnabled = false;
        var connected = false;
        try
        {
            await phoneConnection.ConnectAsync(status => PhoneStatus.Text = status);
            connected = true;
            DisconnectPhoneButton.IsEnabled = true;
            await TryStartUsbStreamingIfDisplayActiveAsync();
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException or TimeoutException or
                                             OperationCanceledException or SocketException or Win32Exception)
        {
            PhoneStatus.Text = exception is SocketException
                ? "Could not reach AShare on the phone. Open AShare on your phone and keep it on screen."
                : exception.Message;
            DisconnectPhoneButton.IsEnabled = false;
        }
        finally
        {
            ConnectPhoneButton.IsEnabled = !connected;
        }
    }

    private async void DisconnectPhoneButton_Click(object sender, RoutedEventArgs e)
    {
        DisconnectPhoneButton.IsEnabled = false;
        await phoneConnection.DisconnectAsync();
        PhoneStatus.Text = "USB phone disconnected.";
        MainStatus.Text = "Ready — scan the QR code or connect a USB cable.";
        ConnectPhoneButton.IsEnabled = true;
    }

    private void SetControlUiRunning(bool running)
    {
        StartControlButton.IsEnabled = !running;
        StopControlButton.IsEnabled = running;
        ControlModeMirrorRadio.IsEnabled = !running;
        ControlModeInputOnlyRadio.IsEnabled = !running;
        ControlDeviceCombo.IsEnabled = !running;
        RefreshDevicesButton.IsEnabled = !running;
    }

    private async void RefreshDevicesButton_Click(object sender, RoutedEventArgs e)
    {
        await RefreshControlDevicesAsync();
    }

    private async Task RefreshControlDevicesAsync(string? preferSerial = null)
    {
        var previousSerial = preferSerial ?? (ControlDeviceCombo.SelectedItem as ComboBoxItem)?.Tag as string;
        try
        {
            var devices = await AdbClient.ListDevicesAsync();
            knownControlDevices = devices;
            ControlDeviceCombo.Items.Clear();

            ComboBoxItem? selectedItem = null;
            foreach (var device in devices)
            {
                var item = new ComboBoxItem
                {
                    Content = device.DisplayName,
                    Tag = device.Serial
                };
                ControlDeviceCombo.Items.Add(item);

                if (selectedItem is null &&
                    ((previousSerial is not null && device.Serial == previousSerial) ||
                     (previousSerial is null && device.State == "device")))
                {
                    selectedItem = item;
                }
            }

            if (selectedItem is null && ControlDeviceCombo.Items.Count > 0)
            {
                selectedItem = (ComboBoxItem)ControlDeviceCombo.Items[0];
            }

            ControlDeviceCombo.SelectedItem = selectedItem;

            if (!scrcpyController.IsRunning)
            {
                if (devices.Count == 0)
                {
                    ControlStatus.Text = "No phone found yet. Plug in USB or connect over Wireless debugging, then click Refresh.";
                }
                else if (devices.Any(d => d.State == "unauthorized"))
                {
                    ControlStatus.Text = "Unlock your phone and tap Allow on the \"Allow USB debugging?\" prompt.";
                }
                else if (devices.All(d => d.State == "offline"))
                {
                    ControlStatus.Text = "Phone connection is offline. Replug the USB cable or toggle Wireless debugging.";
                }
                else
                {
                    ControlStatus.Text = "Phone ready. Pick a mode and click Start control.";
                }
            }
        }
        catch (Exception exception) when (exception is IOException or TimeoutException or Win32Exception)
        {
            if (!scrcpyController.IsRunning)
            {
                ControlStatus.Text = exception.Message;
            }
        }
    }

    private async void StartControlButton_Click(object sender, RoutedEventArgs e)
    {
        if (ControlDeviceCombo.SelectedItem is not ComboBoxItem)
        {
            await RefreshControlDevicesAsync();
        }

        var selectedSerial = (ControlDeviceCombo.SelectedItem as ComboBoxItem)?.Tag as string;
        var selectedDevice = knownControlDevices.FirstOrDefault(d => d.Serial == selectedSerial);
        if (selectedDevice is null)
        {
            ControlStatus.Text = "No phone found. Connect a USB cable (set to File Transfer) or connect over Wireless debugging, and make sure USB debugging is turned on in Developer options.";
            return;
        }

        if (selectedDevice.State == "unauthorized")
        {
            ControlStatus.Text = "Unlock your phone and tap Allow on the \"Allow USB debugging?\" prompt.";
            return;
        }

        if (selectedDevice.State != "device")
        {
            ControlStatus.Text = $"Phone is currently {selectedDevice.State}. Replug the USB cable or toggle Wireless debugging and click Refresh.";
            return;
        }

        StartControlButton.IsEnabled = false;
        ControlModeMirrorRadio.IsEnabled = false;
        ControlModeInputOnlyRadio.IsEnabled = false;
        ControlDeviceCombo.IsEnabled = false;
        RefreshDevicesButton.IsEnabled = false;

        var mode = ControlModeInputOnlyRadio.IsChecked == true
            ? ScrcpyControlMode.MouseAndKeyboardOnly
            : ScrcpyControlMode.MirrorAndControl;

        try
        {
            var scrcpyExe = await scrcpyInstaller.EnsureInstalledAsync(msg =>
                Dispatcher.BeginInvoke(() => ControlStatus.Text = msg));

            ControlStatus.Text = "Starting phone control…";
            await scrcpyController.StartAsync(scrcpyExe, selectedDevice.Serial, mode);

            SetControlUiRunning(true);
            ControlStatus.Text = mode == ScrcpyControlMode.MouseAndKeyboardOnly
                ? "Controlling phone (Mouse & Keyboard only) — click inside the control window to type/move, press Alt to release your mouse."
                : "Mirroring & controlling phone — press Alt to release your mouse back to Windows.";
            MainStatus.Text = ControlStatus.Text;
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or PlatformNotSupportedException or
                                             UnauthorizedAccessException or HttpRequestException or TaskCanceledException or
                                             Win32Exception or InvalidOperationException or ArgumentException)
        {
            SetControlUiRunning(false);
            ControlStatus.Text = exception.Message;
        }
    }

    private async void StopControlButton_Click(object sender, RoutedEventArgs e)
    {
        StopControlButton.IsEnabled = false;
        await scrcpyController.StopAsync();
        SetControlUiRunning(false);
        ControlStatus.Text = "Phone control stopped.";
        if (!phoneConnection.IsConnected && !wifiHost.IsConnected)
        {
            MainStatus.Text = "Ready — scan the QR code or connect a USB cable.";
        }
    }

    private async void PairWirelessButton_Click(object sender, RoutedEventArgs e)
    {
        PairWirelessButton.IsEnabled = false;
        WirelessDebugStatus.Text = "Pairing wirelessly…";
        try
        {
            var message = await AdbClient.PairWirelessAsync(
                WirelessPairEndpointBox.Text.Trim(),
                WirelessPairCodeBox.Text.Trim());
            WirelessDebugStatus.Text = message;
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or TimeoutException or Win32Exception)
        {
            WirelessDebugStatus.Text = exception.Message;
        }
        finally
        {
            PairWirelessButton.IsEnabled = true;
        }
    }

    private async void ConnectWirelessButton_Click(object sender, RoutedEventArgs e)
    {
        ConnectWirelessButton.IsEnabled = false;
        WirelessDebugStatus.Text = "Connecting over Wireless debugging…";
        try
        {
            var endpoint = WirelessConnectEndpointBox.Text.Trim();
            await AdbClient.ConnectWirelessAsync(endpoint);
            WirelessDebugStatus.Text = $"Connected to {endpoint}. Ready for phone control.";
            await RefreshControlDevicesAsync(preferSerial: endpoint);
        }
        catch (Exception exception) when (exception is ArgumentException or IOException or TimeoutException or Win32Exception)
        {
            WirelessDebugStatus.Text = exception.Message;
        }
        finally
        {
            ConnectWirelessButton.IsEnabled = true;
        }
    }

    private void SettingsToggleButton_Click(object sender, RoutedEventArgs e)
    {
        SettingsPanel.Visibility = SettingsPanel.Visibility == Visibility.Visible
            ? Visibility.Collapsed
            : Visibility.Visible;
    }

    private async void TurnScreenOffButton_Click(object sender, RoutedEventArgs e)
    {
        TurnScreenOffButton.IsEnabled = false;
        try
        {
            if (phoneConnection.IsConnected) await phoneConnection.StopStreamingAsync();
            if (wifiHost.IsConnected) await wifiHost.StopStreamingAsync();
            VirtualDisplayLocator.TryRevertToInternalDisplay();
            SettingsStatus.Text = "Virtual screen turned off.";
        }
        catch (Exception exception)
        {
            SettingsStatus.Text = $"Could not turn virtual screen off: {exception.Message}";
        }
        finally
        {
            TurnScreenOffButton.IsEnabled = true;
        }
    }

    private async void RepairDriverButton_Click(object sender, RoutedEventArgs e)
    {
        RepairDriverButton.IsEnabled = false;
        SettingsStatus.Text = "Repairing virtual display driver…";
        try
        {
            if (serviceReady)
            {
                await serviceClient.RepairDriverAsync();
            }
            else
            {
                await driverInstaller.RestartDeviceIfNeededAsync(IsAdministrator());
            }
            SettingsStatus.Text = "Virtual display driver is ready.";
        }
        catch (Exception exception)
        {
            SettingsStatus.Text = $"Repair did not finish: {exception.Message}";
        }
        finally
        {
            RepairDriverButton.IsEnabled = true;
        }
    }

    private int GetSelectedFps() => Fps120Radio?.IsChecked == true ? 120 : 60;
    private byte GetSelectedAudioMode() => AudioLaptopRadio?.IsChecked == true ? (byte)1 : (byte)0;

    private void SyncAudioRouteRadio(byte mode)
    {
        if (mode == 1)
        {
            AudioLaptopRadio.IsChecked = true;
        }
        else
        {
            AudioPhoneRadio.IsChecked = true;
        }
    }

    private async void AudioRouteRadio_Checked(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded)
        {
            return;
        }

        var mode = GetSelectedAudioMode();
        await phoneConnection.SetAudioRouteModeAsync(mode);
        await wifiHost.SetAudioRouteModeAsync(mode);
    }

    private void FrameRateRadio_Checked(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded)
        {
            return;
        }

        var display = VirtualDisplayLocator.FindVirtualDisplay();
        if (display is not null)
        {
            var targetFps = GetSelectedFps();
            var updated = VirtualDisplayLocator.TrySetPreferredMode(display.Value, 1920, 1080, targetFps);
            if (phoneConnection.IsConnected)
            {
                PhoneStatus.Text = $"Streaming {updated.Width}×{updated.Height} @ {updated.RefreshRate} fps over USB.";
            }
            if (wifiHost.IsConnected)
            {
                WifiStatus.Text = $"Streaming {updated.Width}×{updated.Height} @ {updated.RefreshRate} fps over Wi-Fi.";
            }
        }
    }

    private async Task SetDisplayCountUnifiedAsync(int count)
    {
        if (serviceReady)
        {
            if (count == 1)
            {
                await serviceClient.EnsureScreenOnAsync();
            }
            else
            {
                await serviceClient.SetScreenOffAsync();
            }
            return;
        }

        await driver.SetDisplayCountAsync(count);
    }

    private async Task<(DisplayBounds? Display, string? Error)> EnsureVirtualDisplayActiveAsync()
    {
        var display = VirtualDisplayLocator.FindVirtualDisplay();
        if (display is not null)
        {
            return (display, null);
        }

        try
        {
            if (!VirtualDisplayLocator.HasVirtualDisplayAdapterOutput())
            {
                await SetDisplayCountUnifiedAsync(1);
                await Task.Delay(500);
            }

            VirtualDisplayLocator.TryExtendDesktop();
            for (var attempt = 0; attempt < 20; attempt++)
            {
                await Task.Delay(250);
                display = VirtualDisplayLocator.FindVirtualDisplay();
                if (display is not null)
                {
                    return (display, null);
                }

                if (attempt == 6)
                {
                    VirtualDisplayLocator.TryExtendDesktop();
                }
            }
            return (null, "Windows did not attach the virtual screen in time. Try Settings → Repair display driver.");
        }
        catch (UnauthorizedAccessException)
        {
            return (null, "Background service is not active yet. Reopen AShare to run the one-time setup.");
        }
        catch (Exception exception)
        {
            return (null, $"Could not turn on virtual screen: {exception.Message}");
        }
    }

    private async Task TryStartUsbStreamingIfDisplayActiveAsync()
    {
        var (display, error) = await EnsureVirtualDisplayActiveAsync();
        if (display is null)
        {
            PhoneStatus.Text = error ?? "Phone connected, but virtual screen is off.";
            return;
        }

        var targetFps = GetSelectedFps();
        var activeDisplay = VirtualDisplayLocator.TrySetPreferredMode(display.Value, 1920, 1080, targetFps);
        if (targetFps > 60 && activeDisplay.RefreshRate < targetFps)
        {
            activeDisplay = VirtualDisplayLocator.TrySetPreferredMode(activeDisplay, 1920, 1080, 60);
        }

        await phoneConnection.StartStreamingAsync(
            activeDisplay,
            GetSelectedAudioMode(),
            errorMessage => Dispatcher.BeginInvoke(() =>
            {
                PhoneStatus.Text = $"Streaming stopped: {errorMessage}";
                MainStatus.Text = $"Streaming stopped: {errorMessage}";
            }),
            updated => Dispatcher.BeginInvoke(() =>
                PhoneStatus.Text = $"Streaming {updated.Width}×{updated.Height} @ {updated.RefreshRate} fps over USB."));
        PhoneStatus.Text = $"Streaming {activeDisplay.Width}×{activeDisplay.Height} @ {activeDisplay.RefreshRate} fps over USB.";
        MainStatus.Text = "Connected over USB — drag any window across the right edge onto your phone.";
    }

    private async Task TryStartWifiStreamingIfDisplayActiveAsync()
    {
        var (display, error) = await EnsureVirtualDisplayActiveAsync();
        if (display is null)
        {
            WifiStatus.Text = error ?? "Phone connected over Wi-Fi, but virtual screen is off.";
            return;
        }

        var targetFps = GetSelectedFps();
        var activeDisplay = VirtualDisplayLocator.TrySetPreferredMode(display.Value, 1920, 1080, targetFps);
        if (targetFps > 60 && activeDisplay.RefreshRate < targetFps)
        {
            activeDisplay = VirtualDisplayLocator.TrySetPreferredMode(activeDisplay, 1920, 1080, 60);
        }

        await wifiHost.StartStreamingAsync(
            activeDisplay,
            GetSelectedAudioMode(),
            errorMessage => Dispatcher.BeginInvoke(() =>
            {
                WifiStatus.Text = $"Wi-Fi streaming stopped: {errorMessage}";
                MainStatus.Text = $"Wi-Fi streaming stopped: {errorMessage}";
            }),
            updated => Dispatcher.BeginInvoke(() =>
                WifiStatus.Text = $"Streaming {updated.Width}×{updated.Height} @ {updated.RefreshRate} fps over Wi-Fi."));
        WifiStatus.Text = $"Streaming {activeDisplay.Width}×{activeDisplay.Height} @ {activeDisplay.RefreshRate} fps over Wi-Fi.";
        MainStatus.Text = "Connected over Wi-Fi — drag any window across the right edge onto your phone.";
    }

    private async void MainWindow_Closing(object? sender, CancelEventArgs e)
    {
        if (closeAfterCleanup)
        {
            return;
        }

        e.Cancel = true;
        var wasStreaming = phoneConnection.IsConnected || wifiHost.IsConnected;
        await scrcpyController.StopAsync();
        await phoneConnection.DisconnectAsync();
        await wifiHost.StopHostingAsync();
        if (wasStreaming)
        {
            VirtualDisplayLocator.TryRevertToInternalDisplay();
        }
        closeAfterCleanup = true;
        _ = Dispatcher.BeginInvoke(Close);
    }

    private static bool IsAdministrator()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }
}

using System.IO;
using System.ComponentModel;
using System.Diagnostics;
using System.Security.Principal;
using System.Windows;

namespace AShare.Windows;

public partial class MainWindow : Window
{
    private readonly VirtualDisplayDriverClient driver = new();
    private readonly VirtualDisplayDriverInstaller driverInstaller = new();
    private readonly VirtualAudioDriverInstaller audioDriverInstaller = new();
    private readonly UsbPhoneConnection phoneConnection = new();
    private readonly WifiPhoneHost wifiHost = new();
    private bool closeAfterPhoneDisconnect;

    public MainWindow()
    {
        InitializeComponent();
        Loaded += MainWindow_Loaded;
        phoneConnection.StatusChanged += status => Dispatcher.BeginInvoke(() =>
        {
            PhoneStatus.Text = status;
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
        });
        phoneConnection.AudioRouteChanged += mode => Dispatcher.BeginInvoke(() => SyncAudioRouteRadio(mode));
        wifiHost.AudioRouteChanged += mode => Dispatcher.BeginInvoke(() => SyncAudioRouteRadio(mode));
        Closing += MainWindow_Closing;
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        await RefreshDriverStatusAsync();
        await RefreshAudioDriverStatusAsync();
    }

    private async void AddDisplayButton_Click(object sender, RoutedEventArgs e)
    {
        await SetDisplayCountAsync(1);
    }

    private async void RemoveDisplayButton_Click(object sender, RoutedEventArgs e)
    {
        await SetDisplayCountAsync(0);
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
            await TryStartStreamingIfDisplayActiveAsync();
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException or TimeoutException or
                                             OperationCanceledException or System.Net.Sockets.SocketException or
                                             System.ComponentModel.Win32Exception)
        {
            PhoneStatus.Text = exception is System.Net.Sockets.SocketException
                ? "Could not reach AShare on the phone. Open it and keep it on screen."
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
        PhoneStatus.Text = "Phone disconnected.";
    }

    private async void MainWindow_Closing(object? sender, CancelEventArgs e)
    {
        if (closeAfterPhoneDisconnect)
        {
            return;
        }

        e.Cancel = true;
        await phoneConnection.DisconnectAsync();
        await wifiHost.StopHostingAsync();
        try
        {
            await driver.SetDisplayCountAsync(0);
        }
        catch (Exception)
        {
            // Ignore driver errors during app exit.
        }
        closeAfterPhoneDisconnect = true;
        Close();
    }

    private void AdministratorButton_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var executablePath = Environment.ProcessPath
                ?? throw new InvalidOperationException("Windows could not find the AShare app path.");
            Process.Start(new ProcessStartInfo(executablePath)
            {
                UseShellExecute = true,
                Verb = "runas"
            });
            Close();
        }
        catch (Win32Exception exception) when (exception.NativeErrorCode == 1223)
        {
            DriverStatus.Text = "Administrator approval was cancelled. AShare is still open without screen controls.";
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException)
        {
            DriverStatus.Text = $"Could not restart AShare as administrator: {exception.Message}";
        }
    }

    private async void RetryDriverButton_Click(object sender, RoutedEventArgs e)
    {
        RetryDriverButton.IsEnabled = false;
        DriverStatus.Text = "Restarting virtual display driver and checking pipe…";
        try
        {
            await driverInstaller.RestartDeviceIfNeededAsync(IsAdministrator());
            await Task.Delay(500);
        }
        catch (Win32Exception)
        {
            // User cancelled elevation or pnputil failed; still re-check pipe.
        }
        finally
        {
            RetryDriverButton.IsEnabled = true;
        }

        await RefreshDriverStatusAsync();
    }

    private async void InstallDriverButton_Click(object sender, RoutedEventArgs e)
    {
        InstallDriverButton.IsEnabled = false;
        DriverProgress.Visibility = Visibility.Visible;

        try
        {
            await driverInstaller.InstallAsync(message => DriverStatus.Text = message);
            await RefreshDriverStatusAsync("Driver setup finished. Checking the driver…");
        }
        catch (Exception exception)
        {
            var message = $"Driver setup did not finish: {exception.Message}";
            await RefreshDriverStatusAsync(message);
        }
        finally
        {
            DriverProgress.Visibility = Visibility.Collapsed;
        }
    }

    private async Task SetDisplayCountAsync(int count)
    {
        AddDisplayButton.IsEnabled = false;
        RemoveDisplayButton.IsEnabled = false;
        DriverStatus.Text = count == 1 ? "Turning screen on…" : "Turning screen off…";
        string? resultMessage = null;

        try
        {
            if (count == 0 && phoneConnection.IsConnected)
            {
                await phoneConnection.StopStreamingAsync();
            }
            if (count == 0 && wifiHost.IsConnected)
            {
                await wifiHost.StopStreamingAsync();
            }

            await driver.SetDisplayCountAsync(count);
            resultMessage = count == 1
                ? "Virtual screen is on. Arrange it in Windows Display settings."
                : "Virtual screen is off.";

            if (count == 1 && phoneConnection.IsConnected)
            {
                await Task.Delay(500);
                await TryStartStreamingIfDisplayActiveAsync();
            }
            if (count == 1 && wifiHost.IsConnected)
            {
                await Task.Delay(500);
                await TryStartWifiStreamingIfDisplayActiveAsync();
            }
        }
        catch (UnauthorizedAccessException)
        {
            resultMessage = "Driver is installed. Restart AShare as administrator to enable screen controls.";
        }
        catch (Exception exception) when (exception is IOException or TimeoutException or OperationCanceledException)
        {
            resultMessage = $"Could not change the virtual screen: {exception.Message}";
        }
        finally
        {
            await RefreshDriverStatusAsync(resultMessage);
        }
    }

    private int GetSelectedFps() => Fps120Radio?.IsChecked == true ? 120 : 60;
    private byte GetSelectedAudioMode() => AudioPhoneOnlyRadio?.IsChecked == true ? (byte)2 : AudioLaptopRadio?.IsChecked == true ? (byte)1 : (byte)0;

    private void SyncAudioRouteRadio(byte mode)
    {
        switch (mode)
        {
            case 2:
                AudioPhoneOnlyRadio.IsChecked = true;
                break;
            case 1:
                AudioLaptopRadio.IsChecked = true;
                break;
            default:
                AudioPhoneRadio.IsChecked = true;
                break;
        }
    }

    private async void AudioRouteRadio_Checked(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded)
        {
            return;
        }

        var mode = GetSelectedAudioMode();
        if (mode == 2)
        {
            await RefreshAudioDriverStatusAsync();
        }
        await phoneConnection.SetAudioRouteModeAsync(mode);
        await wifiHost.SetAudioRouteModeAsync(mode);
    }

    private async Task RefreshAudioDriverStatusAsync()
    {
        try
        {
            var installed = await audioDriverInstaller.IsInstalledAsync();
            AudioDriverPanel.Visibility = installed ? Visibility.Collapsed : Visibility.Visible;
        }
        catch (Exception)
        {
            AudioDriverPanel.Visibility = Visibility.Visible;
        }
    }

    private async void InstallAudioDriverButton_Click(object sender, RoutedEventArgs e)
    {
        InstallAudioDriverButton.IsEnabled = false;
        AudioDriverProgress.Visibility = Visibility.Visible;
        AudioDriverProgress.IsIndeterminate = true;
        try
        {
            await audioDriverInstaller.InstallAsync(msg =>
            {
                AudioDriverStatus.Text = msg;
                if (msg.Contains('%') &&
                    int.TryParse(msg.Split('%')[0].Split(' ').LastOrDefault(), out var pct))
                {
                    AudioDriverProgress.IsIndeterminate = false;
                    AudioDriverProgress.Value = pct;
                }
                else
                {
                    AudioDriverProgress.IsIndeterminate = true;
                }
            });
            AudioDriverStatus.Text = "Audio driver installed. Select Virtual Audio Driver in Windows Sound output for silent laptop speakers.";
            await RefreshAudioDriverStatusAsync();
        }
        catch (Exception exception)
        {
            AudioDriverStatus.Text = $"Audio driver setup failed: {exception.Message}";
        }
        finally
        {
            AudioDriverProgress.Visibility = Visibility.Collapsed;
            InstallAudioDriverButton.IsEnabled = true;
        }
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
                PhoneStatus.Text = $"Streaming virtual screen ({updated.Width}×{updated.Height} @ {updated.RefreshRate} fps) over USB.";
            }
            if (wifiHost.IsConnected)
            {
                WifiStatus.Text = $"Streaming virtual screen ({updated.Width}×{updated.Height} @ {updated.RefreshRate} fps) over Wi-Fi.";
            }
        }
    }

    private async void StartWifiButton_Click(object sender, RoutedEventArgs e)
    {
        StartWifiButton.IsEnabled = false;
        try
        {
            var info = await wifiHost.StartHostingAsync();
            WifiQrImage.Source = QrCodeGenerator.Render(info.QrPayload);
            WifiCodeText.Text = info.PairingCode;
            WifiNetworkText.Text = $"Port {info.Port} • IPs: {string.Join(", ", info.CandidateIps)}\nIf Windows Firewall asks, allow AShare on Private networks.";
            WifiPairingPanel.Visibility = Visibility.Visible;
            WifiStatus.Text = "Ready for Wi-Fi pairing. Open AShare on your phone and enter the pairing code.";
            StopWifiButton.IsEnabled = true;
        }
        catch (Exception exception) when (exception is IOException or System.Net.Sockets.SocketException)
        {
            WifiStatus.Text = exception.Message;
            StartWifiButton.IsEnabled = true;
            StopWifiButton.IsEnabled = false;
        }
    }

    private async void StopWifiButton_Click(object sender, RoutedEventArgs e)
    {
        StopWifiButton.IsEnabled = false;
        await wifiHost.StopHostingAsync();
        WifiPairingPanel.Visibility = Visibility.Collapsed;
        WifiQrImage.Source = null;
        WifiCodeText.Text = "------";
        WifiStatus.Text = "Wi-Fi pairing stopped.";
        StartWifiButton.IsEnabled = true;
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
            error => Dispatcher.BeginInvoke(() => WifiStatus.Text = $"Wi-Fi streaming stopped: {error}"),
            updated => Dispatcher.BeginInvoke(() =>
                WifiStatus.Text = $"Streaming virtual screen ({updated.Width}×{updated.Height} @ {updated.RefreshRate} fps) over Wi-Fi."));
        WifiStatus.Text = $"Streaming virtual screen ({activeDisplay.Width}×{activeDisplay.Height} @ {activeDisplay.RefreshRate} fps) over Wi-Fi.";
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
            await driver.SetDisplayCountAsync(1);
            for (var attempt = 0; attempt < 20; attempt++)
            {
                await Task.Delay(250);
                display = VirtualDisplayLocator.FindVirtualDisplay();
                if (display is not null)
                {
                    await RefreshDriverStatusAsync("Virtual screen is on. Arrange it in Windows Display settings.");
                    return (display, null);
                }
            }
            return (null, "Windows did not attach the virtual screen in time. Click Turn screen on and try again.");
        }
        catch (UnauthorizedAccessException)
        {
            return (null, "AShare needs administrator permission to turn on the virtual screen. Click 'Restart AShare as administrator' above.");
        }
        catch (Exception exception)
        {
            return (null, $"Could not turn on virtual screen: {exception.Message}");
        }
    }

    private async Task TryStartStreamingIfDisplayActiveAsync()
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
            error => Dispatcher.BeginInvoke(() => PhoneStatus.Text = $"Streaming stopped: {error}"),
            updated => Dispatcher.BeginInvoke(() =>
                PhoneStatus.Text = $"Streaming virtual screen ({updated.Width}×{updated.Height} @ {updated.RefreshRate} fps) over USB."));
        PhoneStatus.Text = $"Streaming virtual screen ({activeDisplay.Width}×{activeDisplay.Height} @ {activeDisplay.RefreshRate} fps) over USB.";
    }

    private async Task RefreshDriverStatusAsync(string? statusMessage = null)
    {
        int installedDeviceCount;
        try
        {
            installedDeviceCount = await driverInstaller.GetInstalledDeviceCountAsync();
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException or Win32Exception)
        {
            DriverStatus.Text = $"Windows could not check driver status: {exception.Message}";
            InstallDriverButton.IsEnabled = false;
            InstallDriverButton.Visibility = Visibility.Collapsed;
            DriverHelp.Visibility = Visibility.Collapsed;
            AddDisplayButton.IsEnabled = false;
            RemoveDisplayButton.IsEnabled = false;
            AdministratorButton.Visibility = IsAdministrator() ? Visibility.Collapsed : Visibility.Visible;
            RetryDriverButton.Visibility = Visibility.Visible;
            return;
        }

        string? connectionError = null;
        try
        {
            await driver.EnsureAvailableAsync();
            DriverStatus.Text = statusMessage ?? "Driver is ready. Add one virtual screen when you need it.";
            InstallDriverButton.IsEnabled = false;
            InstallDriverButton.Visibility = Visibility.Collapsed;
            DriverHelp.Visibility = Visibility.Collapsed;
            AdministratorButton.Visibility = Visibility.Collapsed;
            RetryDriverButton.Visibility = Visibility.Collapsed;
            AddDisplayButton.IsEnabled = true;
            RemoveDisplayButton.IsEnabled = true;
            return;
        }
        catch (Exception exception) when (exception is IOException or TimeoutException or UnauthorizedAccessException or OperationCanceledException)
        {
            connectionError = exception.Message;
        }

        if (installedDeviceCount > 0)
        {
            var deviceNote = installedDeviceCount > 1
                ? $" Windows has {installedDeviceCount} virtual driver devices; duplicate devices may interfere with pipe control."
                : string.Empty;
            DriverStatus.Text = IsAdministrator()
                ? $"Driver is installed, but its control pipe is not responding: {connectionError}{deviceNote}"
                : "Driver is installed. Restart AShare as administrator to enable screen controls.";
            InstallDriverButton.Visibility = Visibility.Collapsed;
            DriverHelp.Visibility = Visibility.Collapsed;
            AddDisplayButton.IsEnabled = false;
            RemoveDisplayButton.IsEnabled = false;
            AdministratorButton.Visibility = IsAdministrator() ? Visibility.Collapsed : Visibility.Visible;
            RetryDriverButton.Visibility = Visibility.Visible;
            return;
        }

        DriverStatus.Text = statusMessage ?? (connectionError is null
            ? "Virtual display driver is not installed."
            : $"Virtual display driver is not installed or not responding: {connectionError}");
        InstallDriverButton.Visibility = Visibility.Visible;
        DriverHelp.Visibility = Visibility.Visible;
        InstallDriverButton.IsEnabled = true;
        AddDisplayButton.IsEnabled = false;
        RemoveDisplayButton.IsEnabled = false;
        AdministratorButton.Visibility = Visibility.Collapsed;
        RetryDriverButton.Visibility = Visibility.Collapsed;
    }

    private static bool IsAdministrator()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }
}

using System.ComponentModel;
using System.IO;
using System.Net.Http;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;

namespace AShare.Windows;

public partial class MainWindow : Window
{
    private const string ModeSecondScreen = "second_screen";
    private const string ModeControlPhone = "control_phone";
    private const string ThemeSystem = "system";
    private const string ThemeLight = "light";
    private const string ThemeDark = "dark";
    private const string ThemeAmoled = "amoled";

    private static readonly string SettingsDirectory =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AShare");
    private static readonly string SettingsFilePath = Path.Combine(SettingsDirectory, "settings.json");

    private sealed class AppSettings
    {
        public string Theme { get; set; } = ThemeSystem;
        public string DefaultMode { get; set; } = ModeSecondScreen;
        public bool RememberLastMode { get; set; } = true;
        public int PreferredFps { get; set; } = 60;
        public byte PreferredAudioRoute { get; set; } = 0;
        public bool OnboardingDismissed { get; set; }
        public string ControlPhoneMode { get; set; } = "mirror";
        public string ControlPhoneEdge { get; set; } = "right";
        public string ControlPhoneSpeed { get; set; } = "0.5";
    }

    private sealed record ThemePalette(
        string Canvas,
        string Surface,
        string SurfaceSecondary,
        string Border,
        string Accent,
        string AccentHover,
        string OnAccent,
        string TextPrimary,
        string TextMuted,
        string WarningBg,
        string WarningBorder,
        string WarningText,
        string Error,
        bool IsDark);

    private static readonly ThemePalette LightPalette = new(
        Canvas: "#F4F7F7",
        Surface: "#FFFFFF",
        SurfaceSecondary: "#EAF1F0",
        Border: "#D3E0DF",
        Accent: "#0D7A75",
        AccentHover: "#0A6460",
        OnAccent: "#FFFFFF",
        TextPrimary: "#0F2D2C",
        TextMuted: "#4A6261",
        WarningBg: "#FFF8E7",
        WarningBorder: "#E6C97A",
        WarningText: "#6E4B00",
        Error: "#B3261E",
        IsDark: false);

    private static readonly ThemePalette DarkPalette = new(
        Canvas: "#111616",
        Surface: "#1A2121",
        SurfaceSecondary: "#232C2C",
        Border: "#2E3A3A",
        Accent: "#3FD0C7",
        AccentHover: "#5EE0D8",
        OnAccent: "#052A28",
        TextPrimary: "#E9F0F0",
        TextMuted: "#9BB0AF",
        WarningBg: "#2A2210",
        WarningBorder: "#6E5823",
        WarningText: "#F2CE7A",
        Error: "#F2B8B5",
        IsDark: true);

    private static readonly ThemePalette AmoledPalette = new(
        Canvas: "#000000",
        Surface: "#0B0E0E",
        SurfaceSecondary: "#141919",
        Border: "#222929",
        Accent: "#3FD0C7",
        AccentHover: "#5EE0D8",
        OnAccent: "#052A28",
        TextPrimary: "#E9F0F0",
        TextMuted: "#9BB0AF",
        WarningBg: "#221C0D",
        WarningBorder: "#59471D",
        WarningText: "#F2CE7A",
        Error: "#F2B8B5",
        IsDark: true);

    private readonly VirtualDisplayDriverClient driver = new();
    private readonly VirtualDisplayDriverInstaller driverInstaller = new();
    private readonly AShareServiceClient serviceClient = new();
    private readonly UsbPhoneConnection phoneConnection = new();
    private readonly WifiPhoneHost wifiHost = new();
    private readonly ScrcpyInstaller scrcpyInstaller = new();
    private readonly ScrcpyController scrcpyController = new();
    private readonly SeamlessPhoneControlBridge seamlessBridge = new();
    private IReadOnlyList<AdbDevice> knownControlDevices = Array.Empty<AdbDevice>();
    private AppSettings settings = new();
    private string currentMode = ModeSecondScreen;
    private bool isApplyingSettingsUi;
    private bool closeAfterCleanup;
    private bool serviceReady;

    public MainWindow()
    {
        settings = LoadSettings();
        InitializeComponent();
        ApplyUiFromSettings();

        Loaded += MainWindow_Loaded;
        SystemEvents.UserPreferenceChanged += SystemEvents_UserPreferenceChanged;

        phoneConnection.StatusChanged += status => Dispatcher.BeginInvoke(async () =>
        {
            PhoneStatus.Text = status;
            MainStatus.Text = "Ready — scan the QR code or connect a USB cable.";
            ConnectPhoneButton.IsEnabled = true;
            DisconnectPhoneButton.IsEnabled = false;
            if (!phoneConnection.IsConnected && !wifiHost.IsConnected)
            {
                await TurnVirtualScreenOffSafelyAsync();
            }
            UpdateSessionBar();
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
            finally
            {
                UpdateSessionBar();
            }
        });

        wifiHost.StatusChanged += status => Dispatcher.BeginInvoke(async () =>
        {
            WifiStatus.Text = status;
            if (status.Contains("disconnected", StringComparison.OrdinalIgnoreCase))
            {
                MainStatus.Text = "Ready — scan the QR code or connect a USB cable.";
                if (!phoneConnection.IsConnected && !wifiHost.IsConnected)
                {
                    await TurnVirtualScreenOffSafelyAsync();
                }
            }
            UpdateSessionBar();
        });

        phoneConnection.AudioRouteChanged += mode => Dispatcher.BeginInvoke(() =>
        {
            SyncAudioRouteRadio(mode);
            UpdateSessionBar();
        });
        wifiHost.AudioRouteChanged += mode => Dispatcher.BeginInvoke(() =>
        {
            SyncAudioRouteRadio(mode);
            UpdateSessionBar();
        });
        scrcpyController.SessionEnded += error => Dispatcher.BeginInvoke(() => HandleControlSessionEnded(error));
        seamlessBridge.SessionEnded += error => Dispatcher.BeginInvoke(() => HandleControlSessionEnded(error));
        seamlessBridge.PhoneFocusChanged += controllingPhone => Dispatcher.BeginInvoke(() =>
        {
            if (!seamlessBridge.IsRunning)
            {
                return;
            }
            var edgeName = GetSelectedPhoneEdge() == PhoneScreenEdge.Right ? "right" : "left";
            var returnDirection = GetSelectedPhoneEdge() == PhoneScreenEdge.Right ? "left" : "right";
            ControlStatus.Text = controllingPhone
                ? $"Controlling phone — move mouse {returnDirection} off your phone edge to return to Windows."
                : $"Seamless control ready — move mouse past the {edgeName} edge of Windows to jump to your phone.";
        });
        Closing += MainWindow_Closing;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        ApplyTheme(settings.Theme);
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        ApplyTheme(settings.Theme);
        await RefreshSystemReadinessAsync();
    }

    private void SystemEvents_UserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (string.Equals(settings.Theme, ThemeSystem, StringComparison.OrdinalIgnoreCase))
        {
            _ = Dispatcher.BeginInvoke(() => ApplyTheme(ThemeSystem));
        }
    }

    private void ApplyUiFromSettings()
    {
        isApplyingSettingsUi = true;
        try
        {
            foreach (ComboBoxItem item in ThemeCombo.Items)
            {
                if (string.Equals(item.Tag as string, settings.Theme, StringComparison.OrdinalIgnoreCase))
                {
                    ThemeCombo.SelectedItem = item;
                    break;
                }
            }
            ThemeCombo.SelectedIndex = ThemeCombo.SelectedIndex < 0 ? 0 : ThemeCombo.SelectedIndex;

            if (settings.PreferredFps == 120)
            {
                Fps120Radio.IsChecked = true;
            }
            else
            {
                Fps60Radio.IsChecked = true;
            }

            SyncAudioRouteRadio(settings.PreferredAudioRoute);
            RememberChoiceCheckBox.IsChecked = settings.RememberLastMode;
            FirstLaunchGuideCard.Visibility = settings.OnboardingDismissed ? Visibility.Collapsed : Visibility.Visible;
            if (string.Equals(settings.ControlPhoneMode, "alt", StringComparison.OrdinalIgnoreCase))
            {
                ControlModeAltCaptureRadio.IsChecked = true;
            }
            else if (string.Equals(settings.ControlPhoneMode, "seamless", StringComparison.OrdinalIgnoreCase))
            {
                ControlModeInputOnlyRadio.IsChecked = true;
            }
            else
            {
                ControlModeMirrorRadio.IsChecked = true;
            }

            if (string.Equals(settings.ControlPhoneEdge, "left", StringComparison.OrdinalIgnoreCase))
            {
                ControlEdgeLeftRadio.IsChecked = true;
            }
            else
            {
                ControlEdgeRightRadio.IsChecked = true;
            }
            foreach (ComboBoxItem item in ControlSpeedCombo.Items)
            {
                if (string.Equals(item.Tag as string, settings.ControlPhoneSpeed, StringComparison.OrdinalIgnoreCase))
                {
                    ControlSpeedCombo.SelectedItem = item;
                    break;
                }
            }
            ControlSpeedCombo.SelectedIndex = ControlSpeedCombo.SelectedIndex < 0 ? 1 : ControlSpeedCombo.SelectedIndex;
            UpdateControlModeHint();

            var initialMode = settings.RememberLastMode && settings.DefaultMode == ModeControlPhone
                ? ModeControlPhone
                : ModeSecondScreen;
            SwitchMode(initialMode, savePreference: false);
            ApplyTheme(settings.Theme);
            UpdateSessionBar();
        }
        finally
        {
            isApplyingSettingsUi = false;
        }
    }

    private void SwitchMode(string mode, bool savePreference = true)
    {
        currentMode = mode == ModeControlPhone ? ModeControlPhone : ModeSecondScreen;
        var isControl = currentMode == ModeControlPhone;

        SecondScreenPanel.Visibility = isControl ? Visibility.Collapsed : Visibility.Visible;
        ControlPhonePanel.Visibility = isControl ? Visibility.Visible : Visibility.Collapsed;

        ModeSecondScreenButton.Style = (Style)FindResource(isControl ? "SecondarySurfaceButton" : "PrimaryAccentButton");
        ModeControlPhoneButton.Style = (Style)FindResource(isControl ? "PrimaryAccentButton" : "SecondarySurfaceButton");

        if (savePreference && settings.RememberLastMode && !isApplyingSettingsUi)
        {
            settings.DefaultMode = currentMode;
            SaveSettings();
        }

        UpdateSessionBar();
    }

    private bool IsAnyPhoneControlRunning => scrcpyController.IsRunning || seamlessBridge.IsRunning;

    private void UpdateSessionBar()
    {
        var screenConnected = phoneConnection.IsConnected || wifiHost.IsConnected;
        var controlRunning = IsAnyPhoneControlRunning;
        if (!screenConnected && !controlRunning)
        {
            SessionBar.Visibility = Visibility.Collapsed;
            return;
        }

        SessionBar.Visibility = Visibility.Visible;
        var parts = new List<string>();
        if (phoneConnection.IsConnected)
        {
            parts.Add("USB Second Screen active");
        }
        if (wifiHost.IsConnected)
        {
            parts.Add("Wi-Fi Second Screen active");
        }
        if (controlRunning)
        {
            parts.Add("Phone Control active");
        }
        SessionBarStatus.Text = string.Join("  •  ", parts);

        SessionSwitchModeButton.Content = currentMode == ModeSecondScreen
            ? "Go to Control Phone"
            : "Go to Second Screen";
        SessionSwitchAudioButton.Visibility = screenConnected ? Visibility.Visible : Visibility.Collapsed;
        SessionSwitchAudioButton.Content = GetSelectedAudioMode() == 1
            ? "Audio: Laptop only"
            : "Audio: Phone + Laptop";
        SessionDisconnectButton.Content = screenConnected && controlRunning
            ? "Disconnect all"
            : controlRunning ? "Stop control" : "Disconnect";
    }

    private void ApplyTheme(string themeMode)
    {
        var resolved = themeMode switch
        {
            ThemeLight => LightPalette,
            ThemeDark => DarkPalette,
            ThemeAmoled => AmoledPalette,
            _ => IsWindowsDarkTheme() ? DarkPalette : LightPalette
        };

        var resources = Application.Current.Resources;
        SetBrush(resources, "CanvasBrush", resolved.Canvas);
        SetBrush(resources, "SurfaceBrush", resolved.Surface);
        SetBrush(resources, "SurfaceSecondaryBrush", resolved.SurfaceSecondary);
        SetBrush(resources, "BorderBrush", resolved.Border);
        SetBrush(resources, "AccentBrush", resolved.Accent);
        SetBrush(resources, "AccentHoverBrush", resolved.AccentHover);
        SetBrush(resources, "OnAccentBrush", resolved.OnAccent);
        SetBrush(resources, "TextPrimaryBrush", resolved.TextPrimary);
        SetBrush(resources, "TextMutedBrush", resolved.TextMuted);
        SetBrush(resources, "WarningBgBrush", resolved.WarningBg);
        SetBrush(resources, "WarningBorderBrush", resolved.WarningBorder);
        SetBrush(resources, "WarningTextBrush", resolved.WarningText);
        SetBrush(resources, "ErrorBrush", resolved.Error);

        ApplyTitleBarTheme(resolved.IsDark);
    }

    private static void SetBrush(ResourceDictionary resources, string key, string hex)
    {
        var color = (Color)ColorConverter.ConvertFromString(hex);
        resources[key] = new SolidColorBrush(color);
    }

    private static bool IsWindowsDarkTheme()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            var value = key?.GetValue("AppsUseLightTheme");
            if (value is int intValue)
            {
                return intValue == 0;
            }
        }
        catch (Exception)
        {
            // Fall back to light theme when registry personalization key is unavailable.
        }
        return false;
    }

    private void ApplyTitleBarTheme(bool dark)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        const int DwmwaUseImmersiveDarkMode = 20;
        var enabled = dark ? 1 : 0;
        _ = DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref enabled, sizeof(int));
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    private static AppSettings LoadSettings()
    {
        try
        {
            if (File.Exists(SettingsFilePath))
            {
                var json = File.ReadAllText(SettingsFilePath);
                var parsed = JsonSerializer.Deserialize<AppSettings>(json);
                if (parsed is not null)
                {
                    return parsed;
                }
            }
        }
        catch (Exception)
        {
            // Ignore unreadable or malformed settings and use defaults.
        }
        return new AppSettings();
    }

    private void SaveSettings()
    {
        try
        {
            Directory.CreateDirectory(SettingsDirectory);
            var json = JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(SettingsFilePath, json);
        }
        catch (Exception)
        {
            // Ignore non-fatal local settings write failures.
        }
    }

    private void DismissGuideButton_Click(object sender, RoutedEventArgs e)
    {
        FirstLaunchGuideCard.Visibility = Visibility.Collapsed;
        settings.OnboardingDismissed = true;
        SaveSettings();
    }

    private void ModeSecondScreenButton_Click(object sender, RoutedEventArgs e)
    {
        SwitchMode(ModeSecondScreen);
    }

    private void ModeControlPhoneButton_Click(object sender, RoutedEventArgs e)
    {
        SwitchMode(ModeControlPhone);
    }

    private void ThemeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (isApplyingSettingsUi || ThemeCombo.SelectedItem is not ComboBoxItem item || item.Tag is not string mode)
        {
            return;
        }

        settings.Theme = mode;
        ApplyTheme(mode);
        SaveSettings();
    }

    private void RememberChoiceCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (isApplyingSettingsUi)
        {
            return;
        }

        settings.RememberLastMode = RememberChoiceCheckBox.IsChecked == true;
        if (settings.RememberLastMode)
        {
            settings.DefaultMode = currentMode;
        }
        SaveSettings();
    }

    private void SessionSwitchModeButton_Click(object sender, RoutedEventArgs e)
    {
        SwitchMode(currentMode == ModeSecondScreen ? ModeControlPhone : ModeSecondScreen);
    }

    private void SessionSwitchAudioButton_Click(object sender, RoutedEventArgs e)
    {
        if (GetSelectedAudioMode() == 0)
        {
            AudioLaptopRadio.IsChecked = true;
        }
        else
        {
            AudioPhoneRadio.IsChecked = true;
        }
    }

    private async void SessionDisconnectButton_Click(object sender, RoutedEventArgs e)
    {
        var screenWasConnected = phoneConnection.IsConnected || wifiHost.IsConnected;
        SessionDisconnectButton.IsEnabled = false;
        try
        {
            if (phoneConnection.IsConnected)
            {
                await phoneConnection.DisconnectAsync();
                PhoneStatus.Text = "USB phone disconnected.";
                ConnectPhoneButton.IsEnabled = true;
                DisconnectPhoneButton.IsEnabled = false;
            }
            if (wifiHost.IsConnected)
            {
                await wifiHost.StopStreamingAsync();
                WifiStatus.Text = "Wi-Fi session disconnected. Scan the QR code or enter the pairing code.";
            }
            if (screenWasConnected)
            {
                await TurnVirtualScreenOffSafelyAsync();
            }
            if (IsAnyPhoneControlRunning)
            {
                await scrcpyController.StopAsync();
                await seamlessBridge.StopAsync();
                SetControlUiRunning(false);
                ControlStatus.Text = "Phone control stopped.";
            }
            MainStatus.Text = "Ready — scan the QR code or connect a USB cable.";
        }
        finally
        {
            SessionDisconnectButton.IsEnabled = true;
            UpdateSessionBar();
        }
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
        if (!phoneConnection.IsConnected && !wifiHost.IsConnected &&
            VirtualDisplayLocator.FindVirtualDisplay() is not null)
        {
            await TurnVirtualScreenOffSafelyAsync();
        }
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
            UpdateSessionBar();
        }
    }

    private async void DisconnectPhoneButton_Click(object sender, RoutedEventArgs e)
    {
        DisconnectPhoneButton.IsEnabled = false;
        await phoneConnection.DisconnectAsync();
        if (!wifiHost.IsConnected)
        {
            await TurnVirtualScreenOffSafelyAsync();
        }
        PhoneStatus.Text = "USB phone disconnected.";
        MainStatus.Text = "Ready — scan the QR code or connect a USB cable.";
        ConnectPhoneButton.IsEnabled = true;
        UpdateSessionBar();
    }

    private PhoneScreenEdge GetSelectedPhoneEdge() =>
        ControlEdgeLeftRadio?.IsChecked == true ? PhoneScreenEdge.Left : PhoneScreenEdge.Right;

    private double GetSelectedPhoneSpeed()
    {
        if (ControlSpeedCombo?.SelectedItem is ComboBoxItem item &&
            item.Tag is string raw &&
            double.TryParse(raw, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var parsed))
        {
            return Math.Clamp(parsed, 0.2, 4.0);
        }
        return 0.5;
    }

    private void UpdateControlModeHint()
    {
        if (ControlEdgePanel is null || ControlAltHint is null)
        {
            return;
        }

        var isSeamless = ControlModeInputOnlyRadio?.IsChecked == true;
        var isAltCapture = ControlModeAltCaptureRadio?.IsChecked == true;
        ControlEdgePanel.Visibility = isSeamless ? Visibility.Visible : Visibility.Collapsed;
        if (isSeamless)
        {
            var edgeName = GetSelectedPhoneEdge() == PhoneScreenEdge.Right ? "right" : "left";
            var returnDirection = GetSelectedPhoneEdge() == PhoneScreenEdge.Right ? "left" : "right";
            ControlAltHint.Text =
                $"Move mouse past the {edgeName} edge of Windows to control your phone, and push {returnDirection} past your phone edge to return. Keys: Esc = Back • Win = Home • Win+Tab = Recent apps (Ctrl+Alt+Esc emergency exit).";
        }
        else if (isAltCapture)
        {
            ControlAltHint.Text =
                "Click inside the AShare control window to send mouse & keyboard smoothly to your phone. Keys: Alt = release mouse to Windows • Win = Home • Win+Tab = Recent apps • Alt+B = Back.";
        }
        else
        {
            ControlAltHint.Text =
                "Move your mouse freely in and out of the phone window without pressing Alt. Shortcuts: Shift+Right-click (or Alt+B) = Back • Win = Home • Win+Tab = Recent apps.";
        }
    }

    private void ControlModeRadio_Checked(object sender, RoutedEventArgs e)
    {
        UpdateControlModeHint();
        if (!IsLoaded || isApplyingSettingsUi)
        {
            return;
        }

        settings.ControlPhoneMode = ControlModeAltCaptureRadio?.IsChecked == true
            ? "alt"
            : ControlModeInputOnlyRadio?.IsChecked == true ? "seamless" : "mirror";
        SaveSettings();
    }

    private void ControlEdgeRadio_Checked(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || isApplyingSettingsUi)
        {
            return;
        }

        var edge = GetSelectedPhoneEdge();
        settings.ControlPhoneEdge = edge == PhoneScreenEdge.Left ? "left" : "right";
        SaveSettings();
        seamlessBridge.SetEdge(edge);
        UpdateControlModeHint();
    }

    private void ControlSpeedCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!IsLoaded || isApplyingSettingsUi || ControlSpeedCombo.SelectedItem is not ComboBoxItem item || item.Tag is not string raw)
        {
            return;
        }

        settings.ControlPhoneSpeed = raw;
        SaveSettings();
        seamlessBridge.SetSpeedMultiplier(GetSelectedPhoneSpeed());
    }

    private void HandleControlSessionEnded(string? error)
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
        UpdateSessionBar();
    }

    private void SetControlUiRunning(bool running)
    {
        StartControlButton.IsEnabled = !running;
        StopControlButton.IsEnabled = running;
        ControlModeMirrorRadio.IsEnabled = !running;
        ControlModeAltCaptureRadio.IsEnabled = !running;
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

            if (!IsAnyPhoneControlRunning)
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
            if (!IsAnyPhoneControlRunning)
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
        ControlModeAltCaptureRadio.IsEnabled = false;
        ControlModeInputOnlyRadio.IsEnabled = false;
        ControlDeviceCombo.IsEnabled = false;
        RefreshDevicesButton.IsEnabled = false;

        var isAltCapture = ControlModeAltCaptureRadio.IsChecked == true;
        var isSeamless = ControlModeInputOnlyRadio.IsChecked == true;

        try
        {
            var scrcpyExe = await scrcpyInstaller.EnsureInstalledAsync(msg =>
                Dispatcher.BeginInvoke(() => ControlStatus.Text = msg));

            ControlStatus.Text = "Starting phone control…";
            if (isSeamless)
            {
                var edge = GetSelectedPhoneEdge();
                await seamlessBridge.StartAsync(scrcpyExe, selectedDevice.Serial, edge, GetSelectedPhoneSpeed());
                var edgeName = edge == PhoneScreenEdge.Right ? "right" : "left";
                var returnDirection = edge == PhoneScreenEdge.Right ? "left" : "right";
                ControlStatus.Text =
                    $"Seamless control ready — move mouse past the {edgeName} edge of Windows to jump to your phone (push {returnDirection} to return; Esc = Back, Win = Home, Win+Tab = Recent).";
            }
            else if (isAltCapture)
            {
                await scrcpyController.StartAsync(scrcpyExe, selectedDevice.Serial, ScrcpyControlMode.MouseAndKeyboardOnly);
                ControlStatus.Text =
                    "Separated control ready — click inside the AShare control window to move/type on your phone; press Alt to release your mouse to Windows.";
            }
            else
            {
                await scrcpyController.StartAsync(scrcpyExe, selectedDevice.Serial, ScrcpyControlMode.MirrorAndControl);
                ControlStatus.Text =
                    "Mirroring & controlling phone — move mouse freely in and out of the phone window without pressing Alt.";
            }

            SetControlUiRunning(true);
            MainStatus.Text = ControlStatus.Text;
            UpdateSessionBar();
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or PlatformNotSupportedException or
                                             UnauthorizedAccessException or HttpRequestException or TaskCanceledException or
                                             Win32Exception or InvalidOperationException or ArgumentException)
        {
            SetControlUiRunning(false);
            ControlStatus.Text = exception.Message;
            UpdateSessionBar();
        }
    }

    private async void StopControlButton_Click(object sender, RoutedEventArgs e)
    {
        StopControlButton.IsEnabled = false;
        await scrcpyController.StopAsync();
        await seamlessBridge.StopAsync();
        SetControlUiRunning(false);
        ControlStatus.Text = "Phone control stopped.";
        if (!phoneConnection.IsConnected && !wifiHost.IsConnected)
        {
            MainStatus.Text = "Ready — scan the QR code or connect a USB cable.";
        }
        UpdateSessionBar();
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
            await TurnVirtualScreenOffSafelyAsync();
            SettingsStatus.Text = "Virtual screen turned off.";
        }
        catch (Exception exception)
        {
            SettingsStatus.Text = $"Could not turn virtual screen off: {exception.Message}";
        }
        finally
        {
            TurnScreenOffButton.IsEnabled = true;
            UpdateSessionBar();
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
        if (!IsLoaded || isApplyingSettingsUi)
        {
            return;
        }

        var mode = GetSelectedAudioMode();
        settings.PreferredAudioRoute = mode;
        SaveSettings();
        UpdateSessionBar();
        await phoneConnection.SetAudioRouteModeAsync(mode);
        await wifiHost.SetAudioRouteModeAsync(mode);
    }

    private void FrameRateRadio_Checked(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || isApplyingSettingsUi)
        {
            return;
        }

        var targetFps = GetSelectedFps();
        settings.PreferredFps = targetFps;
        SaveSettings();

        var display = VirtualDisplayLocator.FindVirtualDisplay();
        if (display is not null)
        {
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

    private async Task TurnVirtualScreenOffSafelyAsync()
    {
        try
        {
            if (!serviceReady)
            {
                var status = await serviceClient.TryQueryStatusAsync();
                serviceReady = status is not null && status != "NO_DRIVER";
            }

            if (serviceReady)
            {
                await serviceClient.SetScreenOffAsync();
            }
            else if (IsAdministrator())
            {
                await driver.SetDisplayCountAsync(0);
            }
        }
        catch (Exception)
        {
            // Fall back to Windows display topology revert below if driver pipe call fails.
        }

        if (VirtualDisplayLocator.FindVirtualDisplay() is not null)
        {
            VirtualDisplayLocator.TryRevertToInternalDisplay();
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
            errorMessage => Dispatcher.BeginInvoke(async () =>
            {
                PhoneStatus.Text = $"Streaming stopped: {errorMessage}";
                MainStatus.Text = $"Streaming stopped: {errorMessage}";
                if (!phoneConnection.IsConnected && !wifiHost.IsConnected)
                {
                    await TurnVirtualScreenOffSafelyAsync();
                }
                UpdateSessionBar();
            }),
            updated => Dispatcher.BeginInvoke(() =>
                PhoneStatus.Text = $"Streaming {updated.Width}×{updated.Height} @ {updated.RefreshRate} fps over USB."));
        PhoneStatus.Text = $"Streaming {activeDisplay.Width}×{activeDisplay.Height} @ {activeDisplay.RefreshRate} fps over USB.";
        MainStatus.Text = "Connected over USB — drag any window across the right edge onto your phone.";
        UpdateSessionBar();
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
            errorMessage => Dispatcher.BeginInvoke(async () =>
            {
                WifiStatus.Text = $"Wi-Fi streaming stopped: {errorMessage}";
                MainStatus.Text = $"Wi-Fi streaming stopped: {errorMessage}";
                if (!phoneConnection.IsConnected && !wifiHost.IsConnected)
                {
                    await TurnVirtualScreenOffSafelyAsync();
                }
                UpdateSessionBar();
            }),
            updated => Dispatcher.BeginInvoke(() =>
                WifiStatus.Text = $"Streaming {updated.Width}×{updated.Height} @ {updated.RefreshRate} fps over Wi-Fi."));
        WifiStatus.Text = $"Streaming {activeDisplay.Width}×{activeDisplay.Height} @ {activeDisplay.RefreshRate} fps over Wi-Fi.";
        MainStatus.Text = "Connected over Wi-Fi — drag any window across the right edge onto your phone.";
        UpdateSessionBar();
    }

    private async void MainWindow_Closing(object? sender, CancelEventArgs e)
    {
        if (closeAfterCleanup)
        {
            return;
        }

        e.Cancel = true;
        SystemEvents.UserPreferenceChanged -= SystemEvents_UserPreferenceChanged;
        await scrcpyController.StopAsync();
        await seamlessBridge.StopAsync();
        await phoneConnection.DisconnectAsync();
        await wifiHost.StopHostingAsync();
        await Task.WhenAny(TurnVirtualScreenOffSafelyAsync(), Task.Delay(2500));
        closeAfterCleanup = true;
        _ = Dispatcher.BeginInvoke(Close);
    }

    private static bool IsAdministrator()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }
}

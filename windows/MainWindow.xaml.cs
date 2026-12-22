using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;

namespace AShare.Windows;

public partial class MainWindow : Window
{
    private const string ModeSecondScreen = "second_screen";
    private const string ModeControlPhone = "control_phone";
    private const string ModeMusicShare = "music_share";
    private const string ModeShare = "share";
    private const string ModeMore = "more";
    private const string ClipboardInternalDropFormat = "AShare.InternalFileDrop";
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
        public string MusicAudioMode { get; set; } = "laptop";
        public bool MusicCaptureMediaKeys { get; set; } = true;
        public bool ClipboardAutoSync { get; set; } = true;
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
    private readonly MusicShareController musicController = new();
    private readonly SemaphoreSlim displaySwitchLock = new(1, 1);
    private readonly ClipboardSyncGuard clipboardGuard = new();
    private sealed record RecentTransferEntry(string FileName, string Direction, string TimeText);

    private readonly ObservableCollection<ReceivedShareItem> receivedShareFiles = [];
    private readonly ObservableCollection<RecentTransferEntry> recentTransfers = [];
    private readonly ReverseShareReceiver reverseShareReceiver = new();
    private readonly ExtendedScreenDropDock extendedDropDock = new();
    private IReadOnlyList<AdbDevice> knownControlDevices = Array.Empty<AdbDevice>();
    private string? activeControlSerial;
    private CancellationTokenSource? shareTransferCts;
    private Point? receivedFileDragStart;
    private string lastSyncedClipPreview = string.Empty;
    private HwndSource? windowHwndSource;
    private bool mediaHotkeysRegistered;
    private bool clipboardListenerRegistered;
    private AppSettings settings = new();
    private string currentMode = ModeSecondScreen;
    private bool isApplyingSettingsUi;
    private bool closeAfterCleanup;
    private bool serviceReady;
    private int wizardStep = 1;
    private bool connectionInProgress;
    private string? connectionFailedMessage;

    public MainWindow()
    {
        settings = LoadSettings();
        InitializeComponent();
        ShareReceivedItemsControl.ItemsSource = receivedShareFiles;
        RecentTransfersItemsControl.ItemsSource = recentTransfers;
        ApplyUiFromSettings();

        Loaded += MainWindow_Loaded;
        SystemEvents.UserPreferenceChanged += SystemEvents_UserPreferenceChanged;

        phoneConnection.StatusChanged += status => Dispatcher.BeginInvoke(async () =>
        {
            PhoneStatus.Text = status;
            ShareConnectionStatus.Text = status;
            MainStatus.Text = "Ready — scan the QR code or connect a USB cable.";
            ConnectPhoneButton.IsEnabled = true;
            DisconnectPhoneButton.IsEnabled = false;
            ShareConnectUsbButton.IsEnabled = true;
            ShareDisconnectButton.IsEnabled = wifiHost.IsConnected;
            if (!phoneConnection.IsConnected && !wifiHost.IsConnected &&
                VirtualDisplayLocator.HasActiveVirtualMonitor())
            {
                await TurnVirtualScreenOffSafelyAsync();
            }
            UpdateSessionBar();
        });

        wifiHost.ClientConnected += () => Dispatcher.BeginInvoke(async () =>
        {
            try
            {
                var shareOnly = currentMode == ModeShare;
                await wifiHost.SendSessionModeAsync(shareOnly
                    ? ShareProtocol.SessionModeShareOnly
                    : ShareProtocol.SessionModeSecondScreen);

                ShareDisconnectButton.IsEnabled = true;
                connectionInProgress = false;
                connectionFailedMessage = null;
                if (shareOnly)
                {
                    WifiStatus.Text = "Phone connected over Wi-Fi (Share mode — single screen kept).";
                    ShareConnectionStatus.Text = "Connected over Wi-Fi. Clipboard sync and file sharing are ready.";
                    MainStatus.Text = "Share active over Wi-Fi — drag & drop files or copy text anytime.";
                    await PushInitialClipboardIfEnabledAsync();
                }
                else
                {
                    ShareConnectionStatus.Text = "Connected over Wi-Fi (Second Screen + Share ready).";
                    if (FirstLaunchGuideCard.Visibility == Visibility.Visible && wizardStep == 3)
                    {
                        SetWizardStep(4);
                    }
                    await TryStartWifiStreamingIfDisplayActiveAsync();
                }
            }
            catch (Exception exception)
            {
                connectionInProgress = false;
                connectionFailedMessage = exception.Message;
                WifiStatus.Text = $"Could not start Wi-Fi session: {exception.Message}";
                ShareConnectionStatus.Text = WifiStatus.Text;
            }
            finally
            {
                UpdateSessionBar();
            }
        });

        wifiHost.StatusChanged += status => Dispatcher.BeginInvoke(async () =>
        {
            WifiStatus.Text = status;
            if (status.Contains("disconnected", StringComparison.OrdinalIgnoreCase) ||
                status.Contains("stopped", StringComparison.OrdinalIgnoreCase))
            {
                ShareConnectionStatus.Text = status;
                ShareDisconnectButton.IsEnabled = phoneConnection.IsConnected;
                MainStatus.Text = "Ready — scan the QR code or connect a USB cable.";
                if (!phoneConnection.IsConnected && !wifiHost.IsConnected &&
                    VirtualDisplayLocator.HasActiveVirtualMonitor())
                {
                    await TurnVirtualScreenOffSafelyAsync();
                }
            }
            UpdateSessionBar();
        });

        phoneConnection.ClipboardTextReceived += HandleRemoteClipboardReceived;
        wifiHost.ClipboardTextReceived += HandleRemoteClipboardReceived;
        phoneConnection.FileTransferProgress += HandleShareProgress;
        wifiHost.FileTransferProgress += HandleShareProgress;
        phoneConnection.FileReceived += HandleShareFileReceived;
        wifiHost.FileReceived += HandleShareFileReceived;
        phoneConnection.ShareError += HandleShareError;
        wifiHost.ShareError += HandleShareError;
        reverseShareReceiver.ClipboardTextReceived += HandleRemoteClipboardReceived;
        reverseShareReceiver.FileTransferProgress += HandleShareProgress;
        reverseShareReceiver.FileReceived += HandleShareFileReceived;
        reverseShareReceiver.ShareError += HandleShareError;
        seamlessBridge.ClipboardTextReceived += HandleRemoteClipboardReceived;
        seamlessBridge.FilesDroppedOnEdge += files => Dispatcher.BeginInvoke(() => _ = SendFilesToControlPhoneAsync(files));
        extendedDropDock.FilesDropped += files => Dispatcher.BeginInvoke(() => _ = SendFilesToActiveSessionAsync(files));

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
        musicController.SessionEnded += error => Dispatcher.BeginInvoke(() => HandleMusicSessionEnded(error));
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
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero)
        {
            windowHwndSource = HwndSource.FromHwnd(hwnd);
            windowHwndSource?.AddHook(WindowHotKeyHook);
            clipboardListenerRegistered = AddClipboardFormatListener(hwnd);
        }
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
            if (settings.OnboardingDismissed)
            {
                FirstLaunchGuideCard.Visibility = Visibility.Collapsed;
            }
            else
            {
                SetWizardStep(1);
                FirstLaunchGuideCard.Visibility = Visibility.Visible;
            }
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

            if (string.Equals(settings.MusicAudioMode, "both", StringComparison.OrdinalIgnoreCase))
            {
                MusicAudioBothRadio.IsChecked = true;
            }
            else
            {
                MusicAudioLaptopRadio.IsChecked = true;
            }
            MusicCaptureKeysCheckBox.IsChecked = settings.MusicCaptureMediaKeys;
            ClipboardAutoSyncCheckBox.IsChecked = settings.ClipboardAutoSync;
            UpdateClipboardSyncStateText();

            var initialMode = settings.RememberLastMode
                ? settings.DefaultMode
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
        currentMode = mode switch
        {
            ModeControlPhone => ModeControlPhone,
            ModeMusicShare => ModeMusicShare,
            ModeShare => ModeShare,
            ModeMore => ModeMore,
            _ => ModeSecondScreen
        };

        var isScreen = currentMode == ModeSecondScreen;
        var isControl = currentMode == ModeControlPhone;
        var isMusic = currentMode == ModeMusicShare;
        var isShare = currentMode == ModeShare;
        var isMore = currentMode == ModeMore;

        SecondScreenPanel.Visibility = isScreen ? Visibility.Visible : Visibility.Collapsed;
        ControlPhonePanel.Visibility = isControl ? Visibility.Visible : Visibility.Collapsed;
        MusicSharePanel.Visibility = isMusic ? Visibility.Visible : Visibility.Collapsed;
        SharePanel.Visibility = isShare ? Visibility.Visible : Visibility.Collapsed;
        MorePanel.Visibility = isMore ? Visibility.Visible : Visibility.Collapsed;

        ModeSecondScreenButton.Style = (Style)FindResource(isScreen ? "PrimaryAccentButton" : "SecondarySurfaceButton");
        ModeControlPhoneButton.Style = (Style)FindResource(isControl ? "PrimaryAccentButton" : "SecondarySurfaceButton");
        ModeShareButton.Style = (Style)FindResource(isShare ? "PrimaryAccentButton" : "SecondarySurfaceButton");
        ModeMoreButton.Style = (Style)FindResource(isMore || isMusic ? "PrimaryAccentButton" : "SecondarySurfaceButton");

        if (savePreference && settings.RememberLastMode && !isApplyingSettingsUi && !isMore)
        {
            settings.DefaultMode = currentMode;
            SaveSettings();
        }

        UpdateSessionBar();
    }

    private bool IsAnyPhoneControlRunning => scrcpyController.IsRunning || seamlessBridge.IsRunning;

    private void UpdateSessionBar()
    {
        var linkConnected = phoneConnection.IsConnected || wifiHost.IsConnected;
        var virtualScreenSession =
            (phoneConnection.IsConnected && !phoneConnection.IsShareOnly) ||
            (wifiHost.IsConnected && !wifiHost.IsShareOnly);
        var controlRunning = IsAnyPhoneControlRunning;
        var musicRunning = musicController.IsRunning;
        var anyActive = linkConnected || controlRunning || musicRunning;

        SessionBar.Visibility = Visibility.Visible;

        if (anyActive)
        {
            connectionInProgress = false;
            connectionFailedMessage = null;
            SessionStateIcon.Text = "●";
            SessionStateIcon.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
            SessionBar.SetResourceReference(Border.BorderBrushProperty, "AccentBrush");

            var parts = new List<string>();
            if (phoneConnection.IsConnected)
            {
                parts.Add(phoneConnection.IsShareOnly ? "Connected over USB • Send files & text" : "Connected over USB • Extend screen");
            }
            if (wifiHost.IsConnected)
            {
                parts.Add(wifiHost.IsShareOnly ? "Connected over Wi-Fi • Send files & text" : "Connected over Wi-Fi • Extend screen");
            }
            if (controlRunning)
            {
                parts.Add("Controlling phone");
            }
            if (musicRunning)
            {
                parts.Add("Sharing phone audio");
            }
            SessionBarStatus.Text = string.Join("  •  ", parts);
            SessionBarDetail.Visibility = Visibility.Collapsed;
            SessionPrimaryActionButton.Visibility = Visibility.Collapsed;
            SessionBarActions.Visibility = Visibility.Visible;
            SessionHelpButton.Visibility = Visibility.Collapsed;
            SessionSwitchAudioButton.Visibility = virtualScreenSession ? Visibility.Visible : Visibility.Collapsed;
            SessionSwitchAudioButton.Content = GetSelectedAudioMode() == 1
                ? "Audio: Laptop only"
                : "Audio: Phone + Laptop";
            var activeCount = (linkConnected ? 1 : 0) + (controlRunning ? 1 : 0) + (musicRunning ? 1 : 0);
            SessionDisconnectButton.Content = activeCount > 1
                ? "Disconnect all"
                : controlRunning ? "Stop control" : musicRunning ? "Stop audio" : "Disconnect";
            return;
        }

        SessionBarActions.Visibility = Visibility.Collapsed;
        SessionSwitchAudioButton.Visibility = Visibility.Collapsed;

        if (!string.IsNullOrEmpty(connectionFailedMessage))
        {
            SessionStateIcon.Text = "▲";
            SessionStateIcon.SetResourceReference(TextBlock.ForegroundProperty, "ErrorBrush");
            SessionBar.SetResourceReference(Border.BorderBrushProperty, "ErrorBrush");
            SessionBarStatus.Text = "We could not connect to your phone";
            SessionBarDetail.Text = "Common causes: devices not on the same Wi-Fi, Windows Firewall blocked AShare, or the pairing code expired.";
            SessionBarDetail.Visibility = Visibility.Visible;
            SessionPrimaryActionButton.Content = "Try again";
            SessionPrimaryActionButton.Visibility = Visibility.Visible;
            SessionBarActions.Visibility = Visibility.Visible;
            SessionHelpButton.Visibility = Visibility.Visible;
            SessionDisconnectButton.Visibility = Visibility.Collapsed;
            return;
        }

        SessionDisconnectButton.Visibility = Visibility.Visible;
        SessionHelpButton.Visibility = Visibility.Collapsed;

        if (connectionInProgress)
        {
            SessionStateIcon.Text = "◌";
            SessionStateIcon.SetResourceReference(TextBlock.ForegroundProperty, "AccentBrush");
            SessionBar.SetResourceReference(Border.BorderBrushProperty, "AccentBrush");
            SessionBarStatus.Text = "Connecting to your phone…";
            SessionBarDetail.Text = "Checking Wi-Fi and pairing code.";
            SessionBarDetail.Visibility = Visibility.Visible;
            SessionPrimaryActionButton.Content = "Cancel";
            SessionPrimaryActionButton.Visibility = Visibility.Visible;
            return;
        }

        SessionStateIcon.Text = "○";
        SessionStateIcon.SetResourceReference(TextBlock.ForegroundProperty, "TextMutedBrush");
        SessionBar.SetResourceReference(Border.BorderBrushProperty, "BorderBrush");
        SessionBarStatus.Text = "Phone not connected";
        SessionBarDetail.Visibility = Visibility.Collapsed;
        SessionPrimaryActionButton.Content = "Connect phone";
        SessionPrimaryActionButton.Visibility = Visibility.Visible;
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

    private void SetWizardStep(int step)
    {
        wizardStep = Math.Clamp(step, 1, 4);
        WizardStepLabel.Text = $"Step {wizardStep} of 4";
        WizardProgress.Value = wizardStep * 25;
        WizardStep1Panel.Visibility = wizardStep == 1 ? Visibility.Visible : Visibility.Collapsed;
        WizardStep2Panel.Visibility = wizardStep == 2 ? Visibility.Visible : Visibility.Collapsed;
        WizardStep3Panel.Visibility = wizardStep == 3 ? Visibility.Visible : Visibility.Collapsed;
        WizardStep4Panel.Visibility = wizardStep == 4 ? Visibility.Visible : Visibility.Collapsed;
        if (wizardStep == 3)
        {
            WizardHelpBox.Visibility = Visibility.Collapsed;
            WizardConnectStatus.Text = "Open AShare on your phone and scan this code (both devices on the same Wi-Fi).";
        }
    }

    private void WizardGoalSecondScreenButton_Click(object sender, RoutedEventArgs e)
    {
        SwitchMode(ModeSecondScreen, savePreference: false);
        SetWizardStep(2);
    }

    private void WizardGoalShareButton_Click(object sender, RoutedEventArgs e)
    {
        SwitchMode(ModeShare);
        FirstLaunchGuideCard.Visibility = Visibility.Collapsed;
        settings.OnboardingDismissed = true;
        SaveSettings();
    }

    private void WizardGoalControlButton_Click(object sender, RoutedEventArgs e)
    {
        SwitchMode(ModeControlPhone);
        FirstLaunchGuideCard.Visibility = Visibility.Collapsed;
        settings.OnboardingDismissed = true;
        SaveSettings();
    }

    private void WizardStep2NextButton_Click(object sender, RoutedEventArgs e)
    {
        SetWizardStep(3);
    }

    private void WizardBackButton_Click(object sender, RoutedEventArgs e)
    {
        SetWizardStep(wizardStep - 1);
    }

    private void WizardHelpButton_Click(object sender, RoutedEventArgs e)
    {
        WizardHelpBox.Visibility = WizardHelpBox.Visibility == Visibility.Visible
            ? Visibility.Collapsed
            : Visibility.Visible;
    }

    private void WizardSendFileButton_Click(object sender, RoutedEventArgs e)
    {
        FirstLaunchGuideCard.Visibility = Visibility.Collapsed;
        settings.OnboardingDismissed = true;
        SaveSettings();
        SwitchMode(ModeShare);
    }

    private void ShowWizardAgainButton_Click(object sender, RoutedEventArgs e)
    {
        SetWizardStep(1);
        FirstLaunchGuideCard.Visibility = Visibility.Visible;
        SwitchMode(ModeSecondScreen, savePreference: false);
    }

    private void ModeSecondScreenButton_Click(object sender, RoutedEventArgs e)
    {
        SwitchMode(ModeSecondScreen);
    }

    private void ModeControlPhoneButton_Click(object sender, RoutedEventArgs e)
    {
        SwitchMode(ModeControlPhone);
    }

    private void ModeMusicShareButton_Click(object sender, RoutedEventArgs e)
    {
        SwitchMode(ModeMusicShare);
    }

    private void ModeShareButton_Click(object sender, RoutedEventArgs e)
    {
        SwitchMode(ModeShare);
    }

    private void ModeMoreButton_Click(object sender, RoutedEventArgs e)
    {
        SwitchMode(ModeMore, savePreference: false);
    }

    private async void SessionPrimaryActionButton_Click(object sender, RoutedEventArgs e)
    {
        if (connectionInProgress)
        {
            connectionInProgress = false;
            UpdateSessionBar();
            return;
        }

        if (!string.IsNullOrEmpty(connectionFailedMessage))
        {
            connectionFailedMessage = null;
            await StartWifiPairingAsync();
            UpdateSessionBar();
            return;
        }

        SwitchMode(ModeSecondScreen, savePreference: false);
        if (WifiPairingPanel.Visibility != Visibility.Visible)
        {
            await StartWifiPairingAsync();
        }
    }

    private void SessionHelpButton_Click(object sender, RoutedEventArgs e)
    {
        SetWizardStep(3);
        WizardHelpBox.Visibility = Visibility.Visible;
        FirstLaunchGuideCard.Visibility = Visibility.Visible;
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
        var needDisplayCleanup =
            VirtualDisplayLocator.HasActiveVirtualMonitor() ||
            (phoneConnection.IsConnected && !phoneConnection.IsShareOnly) ||
            (wifiHost.IsConnected && !wifiHost.IsShareOnly);
        SessionDisconnectButton.IsEnabled = false;
        try
        {
            shareTransferCts?.Cancel();
            if (phoneConnection.IsConnected)
            {
                await phoneConnection.DisconnectAsync();
                PhoneStatus.Text = "USB phone disconnected.";
                ConnectPhoneButton.IsEnabled = true;
                DisconnectPhoneButton.IsEnabled = false;
                ShareConnectUsbButton.IsEnabled = true;
            }
            if (wifiHost.IsConnected)
            {
                await wifiHost.DisconnectClientAsync();
                WifiStatus.Text = "Wi-Fi session disconnected. Scan the QR code or enter the pairing code.";
            }
            ShareDisconnectButton.IsEnabled = false;
            ShareConnectionStatus.Text = "Disconnected. Connect over USB or scan the Wi-Fi QR code anytime.";
            if (needDisplayCleanup)
            {
                await TurnVirtualScreenOffSafelyAsync();
            }
            if (IsAnyPhoneControlRunning)
            {
                await scrcpyController.StopAsync();
                await seamlessBridge.StopAsync();
                await reverseShareReceiver.StopAsync();
                activeControlSerial = null;
                SetControlUiRunning(false);
                ControlStatus.Text = "Phone control stopped.";
            }
            if (musicController.IsRunning)
            {
                await musicController.StopAsync();
                SetMusicUiRunning(false);
                MusicStatus.Text = "Music Share stopped.";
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
        var serviceInstalled = serviceStatus is not null && serviceStatus != "NO_DRIVER";
        var serviceCurrent = serviceInstalled && await serviceClient.IsServiceCurrentAsync();
        serviceReady = serviceCurrent;

        if (!driverInstalled || (serviceInstalled && !serviceCurrent) || (!serviceReady && !IsAdministrator()))
        {
            if (driverInstalled && serviceInstalled && !serviceCurrent)
            {
                SetupStatus.Text =
                    "AShare needs a quick one-time background service update so the second screen disappears completely the moment your phone disconnects.";
                RunSetupButton.Content = "Update background service";
            }
            else
            {
                SetupStatus.Text =
                    "AShare will install the virtual display and background service once. Windows will ask for administrator approval during setup, and won't ask again when you open AShare.";
                RunSetupButton.Content = "Complete one-time setup";
            }

            SetupView.Visibility = Visibility.Visible;
            MainView.Visibility = Visibility.Collapsed;
            return;
        }

        SetupView.Visibility = Visibility.Collapsed;
        MainView.Visibility = Visibility.Visible;
        if (!phoneConnection.IsConnected && !wifiHost.IsConnected &&
            (serviceReady || VirtualDisplayLocator.HasActiveVirtualMonitor()))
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
            var qrBitmap = QrCodeGenerator.Render(info.QrPayload);
            WifiQrImage.Source = qrBitmap;
            ShareWifiQrImage.Source = qrBitmap;
            WizardQrImage.Source = qrBitmap;
            WifiCodeText.Text = info.PairingCode;
            ShareWifiCodeText.Text = info.PairingCode;
            WizardCodeText.Text = info.PairingCode;
            WifiNetworkText.Text = $"On same Wi-Fi or hotspot • IPs: {string.Join(", ", info.CandidateIps)}";
            WifiPairingPanel.Visibility = Visibility.Visible;
            ShareWifiPairingPanel.Visibility = Visibility.Visible;
            WifiStatus.Text = "Scan the QR code in AShare on your phone, or enter the 6-digit code.";
            connectionFailedMessage = null;
            UpdateSessionBar();
        }
        catch (Exception exception) when (exception is IOException or SocketException)
        {
            WifiPairingPanel.Visibility = Visibility.Collapsed;
            ShareWifiPairingPanel.Visibility = Visibility.Collapsed;
            WifiStatus.Text = exception.Message;
            connectionFailedMessage = exception.Message;
            UpdateSessionBar();
        }
    }

    private async void RestartWifiButton_Click(object sender, RoutedEventArgs e)
    {
        await StartWifiPairingAsync();
    }

    private async void ConnectPhoneButton_Click(object sender, RoutedEventArgs e)
    {
        await ConnectUsbSessionAsync(shareOnly: false);
    }

    private async void ShareConnectUsbButton_Click(object sender, RoutedEventArgs e)
    {
        await ConnectUsbSessionAsync(shareOnly: true);
    }

    private async Task ConnectUsbSessionAsync(bool shareOnly)
    {
        ConnectPhoneButton.IsEnabled = false;
        ShareConnectUsbButton.IsEnabled = false;
        connectionInProgress = true;
        connectionFailedMessage = null;
        UpdateSessionBar();
        var connected = false;
        try
        {
            await phoneConnection.ConnectAsync(status =>
            {
                PhoneStatus.Text = status;
                ShareConnectionStatus.Text = status;
            });
            connected = true;
            connectionInProgress = false;
            DisconnectPhoneButton.IsEnabled = true;
            ShareDisconnectButton.IsEnabled = true;

            await phoneConnection.SendSessionModeAsync(shareOnly
                ? ShareProtocol.SessionModeShareOnly
                : ShareProtocol.SessionModeSecondScreen);

            if (shareOnly)
            {
                PhoneStatus.Text = "USB phone connected in Share mode (single screen kept).";
                ShareConnectionStatus.Text = "Connected over USB. Clipboard sync and file sharing are ready.";
                MainStatus.Text = "Share active over USB — drag & drop files or copy text anytime.";
                await PushInitialClipboardIfEnabledAsync();
            }
            else
            {
                ShareConnectionStatus.Text = "Connected over USB (Second Screen + Share ready).";
                await TryStartUsbStreamingIfDisplayActiveAsync();
            }
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException or TimeoutException or
                                             OperationCanceledException or SocketException or Win32Exception)
        {
            if (connected)
            {
                connected = false;
                try { await phoneConnection.DisconnectAsync(); } catch { }
            }
            connectionInProgress = false;
            var msg = exception is SocketException
                ? "Could not reach AShare on the phone. Open AShare on your phone and keep it on screen."
                : exception.Message;
            connectionFailedMessage = msg;
            PhoneStatus.Text = msg;
            ShareConnectionStatus.Text = msg;
            DisconnectPhoneButton.IsEnabled = false;
            ShareDisconnectButton.IsEnabled = wifiHost.IsConnected;
        }
        finally
        {
            connectionInProgress = false;
            ConnectPhoneButton.IsEnabled = !connected;
            UpdateSessionBar();
            ShareConnectUsbButton.IsEnabled = !connected;
            UpdateSessionBar();
        }
    }

    private async void DisconnectPhoneButton_Click(object sender, RoutedEventArgs e)
    {
        DisconnectPhoneButton.IsEnabled = false;
        ShareDisconnectButton.IsEnabled = false;
        shareTransferCts?.Cancel();
        var needDisplayCleanup = !phoneConnection.IsShareOnly || VirtualDisplayLocator.HasActiveVirtualMonitor();
        await phoneConnection.DisconnectAsync();
        if (!wifiHost.IsConnected && needDisplayCleanup)
        {
            await TurnVirtualScreenOffSafelyAsync();
        }
        PhoneStatus.Text = "USB phone disconnected.";
        ShareConnectionStatus.Text = wifiHost.IsConnected
            ? "Connected over Wi-Fi. Clipboard sync and file sharing are ready."
            : "Disconnected. Connect over USB or scan the Wi-Fi QR code anytime.";
        MainStatus.Text = "Ready — scan the QR code or connect a USB cable.";
        ConnectPhoneButton.IsEnabled = true;
        ShareConnectUsbButton.IsEnabled = true;
        ShareDisconnectButton.IsEnabled = wifiHost.IsConnected;
        UpdateSessionBar();
    }

    private async void ShareDisconnectButton_Click(object sender, RoutedEventArgs e)
    {
        ShareDisconnectButton.IsEnabled = false;
        shareTransferCts?.Cancel();
        var needDisplayCleanup =
            VirtualDisplayLocator.HasActiveVirtualMonitor() ||
            (phoneConnection.IsConnected && !phoneConnection.IsShareOnly) ||
            (wifiHost.IsConnected && !wifiHost.IsShareOnly);

        if (phoneConnection.IsConnected)
        {
            await phoneConnection.DisconnectAsync();
            PhoneStatus.Text = "USB phone disconnected.";
            ConnectPhoneButton.IsEnabled = true;
            DisconnectPhoneButton.IsEnabled = false;
            ShareConnectUsbButton.IsEnabled = true;
        }
        if (wifiHost.IsConnected)
        {
            await wifiHost.DisconnectClientAsync();
            WifiStatus.Text = "Wi-Fi session disconnected. Scan the QR code or enter the pairing code.";
        }
        if (needDisplayCleanup)
        {
            await TurnVirtualScreenOffSafelyAsync();
        }
        ShareConnectionStatus.Text = "Disconnected. Connect over USB or scan the Wi-Fi QR code anytime.";
        MainStatus.Text = "Ready — scan the QR code or connect a USB cable.";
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
                $"Move your mouse past the {edgeName} edge of your PC screen to enter the phone. Move {returnDirection} to return. Copy & paste works both ways.";
        }
        else if (isAltCapture)
        {
            ControlAltHint.Text =
                "Move your mouse over the phone window to control your phone. Press Alt to release the mouse back to your PC.";
        }
        else
        {
            ControlAltHint.Text =
                "Move your mouse freely in and out of the phone window without pressing Alt. Shift + Right-click (or Alt + B) goes Back.";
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
        _ = reverseShareReceiver.StopAsync();
        activeControlSerial = null;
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
        var previousControlSerial = preferSerial ?? (ControlDeviceCombo.SelectedItem as ComboBoxItem)?.Tag as string;
        var previousMusicSerial = preferSerial ?? (MusicDeviceCombo.SelectedItem as ComboBoxItem)?.Tag as string;
        try
        {
            var devices = await AdbClient.ListDevicesAsync();
            knownControlDevices = devices;
            PopulateDeviceCombo(ControlDeviceCombo, devices, previousControlSerial);
            PopulateDeviceCombo(MusicDeviceCombo, devices, previousMusicSerial);

            if (!IsAnyPhoneControlRunning)
            {
                UpdateDeviceStatusText(ControlStatus, devices, "Phone ready. Pick a mode and click Start control.");
            }
            if (!musicController.IsRunning)
            {
                UpdateDeviceStatusText(MusicStatus, devices, "Phone ready. Pick an audio option and click Start music share.");
            }
        }
        catch (Exception exception) when (exception is IOException or TimeoutException or Win32Exception)
        {
            if (!IsAnyPhoneControlRunning)
            {
                ControlStatus.Text = exception.Message;
            }
            if (!musicController.IsRunning)
            {
                MusicStatus.Text = exception.Message;
            }
        }
    }

    private static void PopulateDeviceCombo(ComboBox combo, IReadOnlyList<AdbDevice> devices, string? preferSerial)
    {
        combo.Items.Clear();
        ComboBoxItem? selectedItem = null;
        foreach (var device in devices)
        {
            var item = new ComboBoxItem
            {
                Content = device.DisplayName,
                Tag = device.Serial
            };
            combo.Items.Add(item);

            if (selectedItem is null &&
                ((preferSerial is not null && device.Serial == preferSerial) ||
                 (preferSerial is null && device.State == "device")))
            {
                selectedItem = item;
            }
        }

        if (selectedItem is null && combo.Items.Count > 0)
        {
            selectedItem = (ComboBoxItem)combo.Items[0];
        }
        combo.SelectedItem = selectedItem;
    }

    private static void UpdateDeviceStatusText(TextBlock target, IReadOnlyList<AdbDevice> devices, string readyText)
    {
        if (devices.Count == 0)
        {
            target.Text = "No phone found yet. Connect by USB, or open Advanced connection to pair without a cable. Then click Refresh.";
        }
        else if (devices.Any(d => d.State == "unauthorized"))
        {
            target.Text = "Unlock your phone and tap Allow on the \"Allow USB debugging?\" prompt.";
        }
        else if (devices.All(d => d.State == "offline"))
        {
            target.Text = "Phone connection is offline. Replug the USB cable or toggle Wireless debugging.";
        }
        else
        {
            target.Text = readyText;
        }
    }

    private async Task<AdbDevice?> ResolveReadyDeviceAsync(ComboBox combo, TextBlock statusTarget)
    {
        if (combo.SelectedItem is not ComboBoxItem)
        {
            await RefreshControlDevicesAsync();
        }

        var selectedSerial = (combo.SelectedItem as ComboBoxItem)?.Tag as string;
        var selectedDevice = knownControlDevices.FirstOrDefault(d => d.Serial == selectedSerial);
        if (selectedDevice is null)
        {
            statusTarget.Text = "No phone found. Connect by USB, or open Advanced connection to pair without a cable. For USB, turn on USB debugging in your phone's Developer options.";
            return null;
        }

        if (selectedDevice.State == "unauthorized")
        {
            statusTarget.Text = "Unlock your phone and tap Allow on the \"Allow USB debugging?\" prompt.";
            return null;
        }

        if (selectedDevice.State != "device")
        {
            statusTarget.Text = $"Phone is currently {selectedDevice.State}. Replug the USB cable or toggle Wireless debugging and click Refresh.";
            return null;
        }

        return selectedDevice;
    }

    private void SetMusicUiRunning(bool running)
    {
        StartMusicButton.IsEnabled = !running;
        StopMusicButton.IsEnabled = running;
        MusicAudioLaptopRadio.IsEnabled = !running;
        MusicAudioBothRadio.IsEnabled = !running;
        MusicDeviceCombo.IsEnabled = !running;
        MusicRefreshDevicesButton.IsEnabled = !running;
        UpdateMediaHotkeyRegistration();
    }

    private void HandleMusicSessionEnded(string? error)
    {
        SetMusicUiRunning(false);
        if (!string.IsNullOrWhiteSpace(error))
        {
            MusicStatus.Text = error;
            MainStatus.Text = error;
        }
        else
        {
            MusicStatus.Text = "Music Share stopped.";
            if (!phoneConnection.IsConnected && !wifiHost.IsConnected && !IsAnyPhoneControlRunning)
            {
                MainStatus.Text = "Ready — scan the QR code or connect a USB cable.";
            }
        }
        UpdateSessionBar();
    }

    private void MusicAudioRadio_Checked(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || isApplyingSettingsUi)
        {
            return;
        }

        settings.MusicAudioMode = MusicAudioBothRadio.IsChecked == true ? "both" : "laptop";
        SaveSettings();
    }

    private void MusicCaptureKeysCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || isApplyingSettingsUi)
        {
            return;
        }

        settings.MusicCaptureMediaKeys = MusicCaptureKeysCheckBox.IsChecked == true;
        SaveSettings();
        UpdateMediaHotkeyRegistration();
    }

    private async void StartMusicButton_Click(object sender, RoutedEventArgs e)
    {
        var selectedDevice = await ResolveReadyDeviceAsync(MusicDeviceCombo, MusicStatus);
        if (selectedDevice is null)
        {
            return;
        }

        StartMusicButton.IsEnabled = false;
        MusicAudioLaptopRadio.IsEnabled = false;
        MusicAudioBothRadio.IsEnabled = false;
        MusicDeviceCombo.IsEnabled = false;
        MusicRefreshDevicesButton.IsEnabled = false;

        var source = MusicAudioBothRadio.IsChecked == true
            ? MusicShareAudioSource.PhoneAndLaptop
            : MusicShareAudioSource.LaptopOnly;

        try
        {
            var scrcpyExe = await scrcpyInstaller.EnsureInstalledAsync(msg =>
                Dispatcher.BeginInvoke(() => MusicStatus.Text = msg));

            MusicStatus.Text = "Starting Music Share…";
            await musicController.StartAsync(scrcpyExe, selectedDevice.Serial, source);

            SetMusicUiRunning(true);
            MusicStatus.Text = source == MusicShareAudioSource.PhoneAndLaptop
                ? "Streaming phone audio to both phone & laptop speakers."
                : "Streaming phone audio to laptop speakers.";
            MainStatus.Text = MusicStatus.Text;
            UpdateSessionBar();
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or PlatformNotSupportedException or
                                             UnauthorizedAccessException or HttpRequestException or TaskCanceledException or
                                             TimeoutException or Win32Exception or InvalidOperationException or ArgumentException)
        {
            SetMusicUiRunning(false);
            MusicStatus.Text = exception.Message;
            UpdateSessionBar();
        }
    }

    private async void StopMusicButton_Click(object sender, RoutedEventArgs e)
    {
        StopMusicButton.IsEnabled = false;
        await musicController.StopAsync();
        SetMusicUiRunning(false);
        MusicStatus.Text = "Music Share stopped.";
        if (!phoneConnection.IsConnected && !wifiHost.IsConnected && !IsAnyPhoneControlRunning)
        {
            MainStatus.Text = "Ready — scan the QR code or connect a USB cable.";
        }
        UpdateSessionBar();
    }

    private Task SendSelectedMusicKeyAsync(int keyCode)
    {
        return SendMusicKeyCoreAsync(keyCode);
    }

    private async Task SendMusicKeyCoreAsync(int keyCode)
    {
        var serial = musicController.ActiveSerial ?? (MusicDeviceCombo.SelectedItem as ComboBoxItem)?.Tag as string;
        if (string.IsNullOrWhiteSpace(serial))
        {
            var resolved = await ResolveReadyDeviceAsync(MusicDeviceCombo, MusicStatus);
            serial = resolved?.Serial;
        }
        if (string.IsNullOrWhiteSpace(serial))
        {
            return;
        }

        try
        {
            await MusicShareController.SendMediaKeyAsync(serial, keyCode);
        }
        catch (Exception exception) when (exception is IOException or TimeoutException or Win32Exception)
        {
            MusicStatus.Text = exception.Message;
        }
    }

    private async void MusicPrevButton_Click(object sender, RoutedEventArgs e) =>
        await SendSelectedMusicKeyAsync(MusicShareController.KeyCodeMediaPrevious);

    private async void MusicPlayPauseButton_Click(object sender, RoutedEventArgs e) =>
        await SendSelectedMusicKeyAsync(MusicShareController.KeyCodeMediaPlayPause);

    private async void MusicNextButton_Click(object sender, RoutedEventArgs e) =>
        await SendSelectedMusicKeyAsync(MusicShareController.KeyCodeMediaNext);

    private async void MusicVolDownButton_Click(object sender, RoutedEventArgs e) =>
        await SendSelectedMusicKeyAsync(MusicShareController.KeyCodeVolumeDown);

    private async void MusicVolUpButton_Click(object sender, RoutedEventArgs e) =>
        await SendSelectedMusicKeyAsync(MusicShareController.KeyCodeVolumeUp);

    private void UpdateMediaHotkeyRegistration()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        var shouldRegister = musicController.IsRunning && MusicCaptureKeysCheckBox?.IsChecked == true;
        if (shouldRegister == mediaHotkeysRegistered)
        {
            return;
        }

        const uint ModNorepeat = 0x4000;
        const uint VkMediaNextTrack = 0xB0;
        const uint VkMediaPrevTrack = 0xB1;
        const uint VkMediaPlayPause = 0xB3;

        if (shouldRegister)
        {
            _ = RegisterHotKey(hwnd, 9001, ModNorepeat, VkMediaPlayPause);
            _ = RegisterHotKey(hwnd, 9002, ModNorepeat, VkMediaNextTrack);
            _ = RegisterHotKey(hwnd, 9003, ModNorepeat, VkMediaPrevTrack);
            mediaHotkeysRegistered = true;
        }
        else
        {
            UnregisterMediaHotkeys();
        }
    }

    private void UnregisterMediaHotkeys()
    {
        if (!mediaHotkeysRegistered)
        {
            return;
        }
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero)
        {
            _ = UnregisterHotKey(hwnd, 9001);
            _ = UnregisterHotKey(hwnd, 9002);
            _ = UnregisterHotKey(hwnd, 9003);
        }
        mediaHotkeysRegistered = false;
    }

    private IntPtr WindowHotKeyHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int WmHotKey = 0x0312;
        const int WmClipboardUpdate = 0x031D;

        if (msg == WmClipboardUpdate)
        {
            _ = HandleWindowsClipboardUpdatedAsync();
            return IntPtr.Zero;
        }

        if (msg == WmHotKey && musicController.IsRunning)
        {
            var id = wParam.ToInt32();
            if (id == 9001)
            {
                _ = SendSelectedMusicKeyAsync(MusicShareController.KeyCodeMediaPlayPause);
                handled = true;
            }
            else if (id == 9002)
            {
                _ = SendSelectedMusicKeyAsync(MusicShareController.KeyCodeMediaNext);
                handled = true;
            }
            else if (id == 9003)
            {
                _ = SendSelectedMusicKeyAsync(MusicShareController.KeyCodeMediaPrevious);
                handled = true;
            }
        }
        return IntPtr.Zero;
    }

    [DllImport("user32.dll")]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll")]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AddClipboardFormatListener(IntPtr hwnd);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RemoveClipboardFormatListener(IntPtr hwnd);

    private void UnregisterClipboardListener()
    {
        if (!clipboardListenerRegistered)
        {
            return;
        }

        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero)
        {
            _ = RemoveClipboardFormatListener(hwnd);
        }
        clipboardListenerRegistered = false;
    }

    private async Task PushInitialClipboardIfEnabledAsync()
    {
        if (ClipboardAutoSyncCheckBox?.IsChecked != true)
        {
            return;
        }

        var text = await TryGetClipboardTextWithRetryAsync();
        if (!string.IsNullOrEmpty(text) && !clipboardGuard.ShouldSuppressLocalChange(text))
        {
            await SendClipboardTextToActiveSessionAsync(text, showErrors: false);
        }
    }

    private async Task HandleWindowsClipboardUpdatedAsync()
    {
        if (ClipboardAutoSyncCheckBox?.IsChecked != true ||
            (!phoneConnection.IsConnected && !wifiHost.IsConnected && !seamlessBridge.IsRunning))
        {
            return;
        }

        var text = await TryGetClipboardTextWithRetryAsync();
        if (string.IsNullOrEmpty(text) || clipboardGuard.ShouldSuppressLocalChange(text))
        {
            return;
        }

        await SendClipboardTextToActiveSessionAsync(text, showErrors: false);
    }

    private async Task SendClipboardTextToActiveSessionAsync(string text, bool showErrors)
    {
        if (!phoneConnection.IsConnected && !wifiHost.IsConnected && !seamlessBridge.IsRunning)
        {
            if (showErrors)
            {
                ShareConnectionStatus.Text = "Connect your phone first to sync clipboard text.";
            }
            return;
        }

        try
        {
            var sentAny = false;
            if (phoneConnection.IsConnected)
            {
                await phoneConnection.SendClipboardTextAsync(text);
                sentAny = true;
            }
            else if (wifiHost.IsConnected)
            {
                await wifiHost.SendClipboardTextAsync(text);
                sentAny = true;
            }

            if (seamlessBridge.IsRunning)
            {
                seamlessBridge.SendClipboardText(text);
                sentAny = true;
            }

            if (sentAny)
            {
                UpdateClipboardPreview(text, "Sent to phone");
            }
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException or SocketException or TimeoutException or Win32Exception)
        {
            if (showErrors)
            {
                ShareConnectionStatus.Text = exception.Message;
            }
        }
    }

    private void HandleRemoteClipboardReceived(string text)
    {
        _ = Dispatcher.BeginInvoke(async () =>
        {
            if (ClipboardAutoSyncCheckBox?.IsChecked == true)
            {
                clipboardGuard.RecordRemoteApplied(text);
                await TrySetClipboardTextWithRetryAsync(text);
            }
            UpdateClipboardPreview(text, "Received from phone");
        });
    }

    private void UpdateClipboardPreview(string text, string sourceLabel)
    {
        lastSyncedClipPreview = text;
        CopyLastClipButton.IsEnabled = !string.IsNullOrEmpty(text);
        var singleLine = text.Replace('\r', ' ').Replace('\n', ' ').Trim();
        if (singleLine.Length > 180)
        {
            singleLine = singleLine[..180] + "…";
        }
        ClipboardPreviewText.Text = string.IsNullOrEmpty(singleLine)
            ? $"({sourceLabel}: empty)"
            : $"{sourceLabel}: {singleLine}";
    }

    private static async Task<string?> TryGetClipboardTextWithRetryAsync()
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                return Clipboard.ContainsText() ? Clipboard.GetText() : null;
            }
            catch (COMException)
            {
                await Task.Delay(25);
            }
        }
        return null;
    }

    private static async Task TrySetClipboardTextWithRetryAsync(string text)
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                Clipboard.SetText(text);
                return;
            }
            catch (COMException)
            {
                await Task.Delay(25);
            }
        }
    }

    private void ClipboardAutoSyncCheckBox_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded || isApplyingSettingsUi)
        {
            return;
        }

        settings.ClipboardAutoSync = ClipboardAutoSyncCheckBox.IsChecked == true;
        UpdateClipboardSyncStateText();
        SaveSettings();
    }

    private async void SendClipboardButton_Click(object sender, RoutedEventArgs e)
    {
        var text = await TryGetClipboardTextWithRetryAsync();
        if (string.IsNullOrEmpty(text))
        {
            ShareConnectionStatus.Text = "Your Windows clipboard does not contain text right now.";
            return;
        }

        await SendClipboardTextToActiveSessionAsync(text, showErrors: true);
    }

    private async void CopyLastClipButton_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(lastSyncedClipPreview))
        {
            return;
        }

        clipboardGuard.RecordRemoteApplied(lastSyncedClipPreview);
        await TrySetClipboardTextWithRetryAsync(lastSyncedClipPreview);
    }

    private void UpdateClipboardSyncStateText()
    {
        if (ClipboardSyncStateText is null)
        {
            return;
        }
        ClipboardSyncStateText.Text = ClipboardAutoSyncCheckBox?.IsChecked == true
            ? "Clipboard sync: On — text copied on either device may be shared automatically."
            : "Clipboard sync: Off — copied text is only sent when you click Send laptop clipboard.";
    }

    private static string GetAndroidDestinationPath(string fileName)
    {
        var ext = Path.GetExtension(fileName).ToLowerInvariant();
        var folder = ext switch
        {
            ".jpg" or ".jpeg" or ".png" or ".gif" or ".webp" or ".bmp" or ".heic" or ".heif" => "Pictures/AShare",
            ".mp4" or ".mov" or ".mkv" or ".webm" or ".avi" or ".3gp" => "Movies/AShare",
            _ => "Downloads/AShare"
        };
        return $"{folder}/{fileName}";
    }

    private void RecordRecentTransfer(string fileName, string direction)
    {
        recentTransfers.Insert(0, new RecentTransferEntry(fileName, direction, DateTime.Now.ToString("HH:mm")));
        while (recentTransfers.Count > 12)
        {
            recentTransfers.RemoveAt(recentTransfers.Count - 1);
        }
        RecentTransfersEmptyText.Visibility = Visibility.Collapsed;
    }

    private void HandleShareProgress(ShareTransferProgress progress)
    {
        _ = Dispatcher.BeginInvoke(() =>
        {
            ShareTransferStatus.Visibility = Visibility.Visible;
            if (progress.IsComplete)
            {
                ShareTransferProgress.Visibility = Visibility.Collapsed;
                ShareTransferStatus.Text =
                    $"{progress.Direction} {progress.FileName} ({ShareProtocol.FormatBytes(progress.TotalBytes)}).";

                var isSent = progress.Direction.Contains("Sent", StringComparison.OrdinalIgnoreCase) ||
                             progress.Direction.Contains("Sending", StringComparison.OrdinalIgnoreCase);
                if (isSent)
                {
                    ShareConfirmationTitle.Text = "Sent to phone";
                    ShareConfirmationDetail.Text = GetAndroidDestinationPath(progress.FileName);
                    ShareConfirmationOpenButton.Visibility = Visibility.Collapsed;
                    ShareConfirmationBanner.Visibility = Visibility.Visible;
                    RecordRecentTransfer(progress.FileName, "Sent to phone");
                }
                return;
            }

            ShareTransferProgress.Visibility = Visibility.Visible;
            if (progress.TotalBytes > 0)
            {
                ShareTransferProgress.IsIndeterminate = false;
                ShareTransferProgress.Value = Math.Clamp(progress.BytesTransferred * 100.0 / progress.TotalBytes, 0, 100);
            }
            else
            {
                ShareTransferProgress.IsIndeterminate = true;
            }

            ShareTransferStatus.Text =
                $"{progress.Direction} {progress.FileName} ({ShareProtocol.FormatBytes(progress.BytesTransferred)} / {ShareProtocol.FormatBytes(progress.TotalBytes)})…";
        });
    }

    private void HandleShareFileReceived(ReceivedShareItem item)
    {
        _ = Dispatcher.BeginInvoke(() =>
        {
            receivedShareFiles.Insert(0, item);
            while (receivedShareFiles.Count > 25)
            {
                receivedShareFiles.RemoveAt(receivedShareFiles.Count - 1);
            }
            ShareReceivedEmptyText.Visibility = Visibility.Collapsed;
            ShareConnectionStatus.Text = $"Received {item.FileName} into Downloads\\AShare.";
            ShareConfirmationTitle.Text = "Received on PC";
            ShareConfirmationDetail.Text = $@"Downloads\AShare\{item.FileName}";
            ShareConfirmationOpenButton.Visibility = Visibility.Visible;
            ShareConfirmationBanner.Visibility = Visibility.Visible;
            RecordRecentTransfer(item.FileName, "Received on PC");
        });
    }

    private void HandleShareError(string message)
    {
        _ = Dispatcher.BeginInvoke(() =>
        {
            ShareTransferProgress.Visibility = Visibility.Collapsed;
            ShareTransferStatus.Visibility = Visibility.Visible;
            ShareTransferStatus.Text = message;
        });
    }

    private static bool CanAcceptFileDrop(DragEventArgs e)
    {
        if (e.Data.GetDataPresent(ClipboardInternalDropFormat) || !e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            return false;
        }

        return e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Any(File.Exists);
    }

    private void MainWindow_DragEnter(object sender, DragEventArgs e)
    {
        e.Effects = CanAcceptFileDrop(e) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void MainWindow_Drop(object sender, DragEventArgs e)
    {
        await HandleDroppedDataAsync(e);
    }

    private void ShareDropZone_DragEnter(object sender, DragEventArgs e)
    {
        if (CanAcceptFileDrop(e))
        {
            e.Effects = DragDropEffects.Copy;
            ShareDropZone.BorderBrush = (Brush)FindResource("AccentBrush");
        }
        else
        {
            e.Effects = DragDropEffects.None;
        }
        e.Handled = true;
    }

    private void ShareDropZone_DragLeave(object sender, DragEventArgs e)
    {
        ShareDropZone.BorderBrush = (Brush)FindResource("BorderBrush");
    }

    private async void ShareDropZone_Drop(object sender, DragEventArgs e)
    {
        ShareDropZone.BorderBrush = (Brush)FindResource("BorderBrush");
        await HandleDroppedDataAsync(e);
    }

    private async Task HandleDroppedDataAsync(DragEventArgs e)
    {
        if (e.Data.GetDataPresent(ClipboardInternalDropFormat))
        {
            return;
        }

        e.Handled = true;
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] droppedPaths)
        {
            return;
        }

        var files = droppedPaths.Where(File.Exists).ToList();
        if (files.Count == 0)
        {
            ShareConnectionStatus.Text = "Drop files or photos (folders cannot be dropped directly).";
            return;
        }

        await SendFilesToActiveSessionAsync(files);
    }

    private async void BrowseShareFilesButton_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Choose files or photos to send to your phone",
            Multiselect = true
        };
        if (dialog.ShowDialog(this) == true && dialog.FileNames.Length > 0)
        {
            await SendFilesToActiveSessionAsync(dialog.FileNames);
        }
    }

    private async Task SendFilesToControlPhoneAsync(IReadOnlyList<string> files)
    {
        if (phoneConnection.IsConnected || wifiHost.IsConnected)
        {
            await SendFilesToActiveSessionAsync(files);
            return;
        }

        var serial = activeControlSerial;
        if (string.IsNullOrWhiteSpace(serial))
        {
            return;
        }

        if (shareTransferCts is not null)
        {
            ControlStatus.Text = "Wait for the current file transfer to finish.";
            return;
        }

        var cts = new CancellationTokenSource();
        shareTransferCts = cts;
        try
        {
            ControlStatus.Text = $"Sending {files.Count} file(s) to Downloads/AShare on phone…";
            await ShareTransferCoordinator.AdbPushFilesAsync(serial, files, HandleShareProgress, cts.Token);
            ControlStatus.Text = $"Sent {files.Count} file(s) to Downloads/AShare on your phone.";
        }
        catch (Exception exception) when (exception is IOException or TimeoutException or Win32Exception or OperationCanceledException)
        {
            ControlStatus.Text = $"Could not send files: {exception.Message}";
        }
        finally
        {
            if (ReferenceEquals(shareTransferCts, cts))
            {
                shareTransferCts = null;
            }
            cts.Dispose();
        }
    }

    private async Task SendFilesToActiveSessionAsync(IReadOnlyList<string> files)
    {
        if (!phoneConnection.IsConnected && !wifiHost.IsConnected)
        {
            if (!string.IsNullOrWhiteSpace(activeControlSerial))
            {
                await SendFilesToControlPhoneAsync(files);
                return;
            }

            SwitchMode(ModeShare);
            ShareConnectionStatus.Text = "Connect your phone over USB or Wi-Fi QR first, then drop files again.";
            return;
        }

        if (shareTransferCts is not null)
        {
            ShareConnectionStatus.Text = "Wait for the current transfer to finish or click Cancel send.";
            return;
        }

        var cts = new CancellationTokenSource();
        shareTransferCts = cts;
        CancelShareTransferButton.Visibility = Visibility.Visible;
        BrowseShareFilesButton.IsEnabled = false;
        try
        {
            if (phoneConnection.IsConnected)
            {
                await phoneConnection.SendFilesAsync(files, cts.Token);
            }
            else if (wifiHost.IsConnected)
            {
                await wifiHost.SendFilesAsync(files, cts.Token);
            }
        }
        catch (OperationCanceledException)
        {
            ShareTransferStatus.Visibility = Visibility.Visible;
            ShareTransferStatus.Text = "File send cancelled.";
            ShareTransferProgress.Visibility = Visibility.Collapsed;
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException or SocketException or TimeoutException or Win32Exception)
        {
            ShareTransferStatus.Visibility = Visibility.Visible;
            ShareTransferStatus.Text = $"Could not send files: {exception.Message}";
            ShareTransferProgress.Visibility = Visibility.Collapsed;
        }
        finally
        {
            if (ReferenceEquals(shareTransferCts, cts))
            {
                shareTransferCts = null;
            }
            cts.Dispose();
            CancelShareTransferButton.Visibility = Visibility.Collapsed;
            BrowseShareFilesButton.IsEnabled = true;
        }
    }

    private void CancelShareTransferButton_Click(object sender, RoutedEventArgs e)
    {
        shareTransferCts?.Cancel();
    }

    private void ReceivedFileCard_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        receivedFileDragStart = e.GetPosition(this);
    }

    private void ReceivedFileCard_MouseMove(object sender, MouseEventArgs e)
    {
        if (e.LeftButton != MouseButtonState.Pressed || receivedFileDragStart is null)
        {
            return;
        }

        var current = e.GetPosition(this);
        if (Math.Abs(current.X - receivedFileDragStart.Value.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(current.Y - receivedFileDragStart.Value.Y) < SystemParameters.MinimumVerticalDragDistance)
        {
            return;
        }

        if (sender is FrameworkElement { DataContext: ReceivedShareItem item } && File.Exists(item.FullPath))
        {
            receivedFileDragStart = null;
            var data = new DataObject(DataFormats.FileDrop, new[] { item.FullPath });
            data.SetData(ClipboardInternalDropFormat, true);
            DragDrop.DoDragDrop((DependencyObject)sender, data, DragDropEffects.Copy);
        }
    }

    private void OpenShareFolderButton_Click(object sender, RoutedEventArgs e)
    {
        var dir = ShareTransferCoordinator.GetDownloadsDirectory();
        Directory.CreateDirectory(dir);
        TryShellOpen(dir);
    }

    private void OpenReceivedFileButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string path } && File.Exists(path))
        {
            TryShellOpen(path);
        }
    }

    private void TryShellOpen(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception exception) when (exception is Win32Exception or IOException)
        {
            ShareConnectionStatus.Text = $"Could not open file: {exception.Message}";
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
            ControlStatus.Text = "No phone found. Connect by USB, or open Advanced connection to pair without a cable. For USB, turn on USB debugging in your phone's Developer options.";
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
            activeControlSerial = selectedDevice.Serial;
            try
            {
                await reverseShareReceiver.StartAsync(selectedDevice.Serial);
            }
            catch (Exception)
            {
                // Reverse share is optional if another tool already holds port 39084.
            }

            if (isSeamless)
            {
                var edge = GetSelectedPhoneEdge();
                await seamlessBridge.StartAsync(scrcpyExe, selectedDevice.Serial, edge, GetSelectedPhoneSpeed());
                await PushInitialClipboardIfEnabledAsync();
                var edgeName = edge == PhoneScreenEdge.Right ? "right" : "left";
                var returnDirection = edge == PhoneScreenEdge.Right ? "left" : "right";
                ControlStatus.Text =
                    $"Seamless control & cross-paste ready — move mouse past the {edgeName} edge to control phone, or drag files to that edge to send (push {returnDirection} to return; Esc = Back, Win = Home, Win+Tab = Recent).";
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
                    "Mirroring & controlling phone — move mouse freely without pressing Alt; drag files onto the mirror window to send.";
            }

            SetControlUiRunning(true);
            MainStatus.Text = ControlStatus.Text;
            UpdateSessionBar();
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or PlatformNotSupportedException or
                                             UnauthorizedAccessException or HttpRequestException or TaskCanceledException or
                                             TimeoutException or Win32Exception or InvalidOperationException or ArgumentException)
        {
            await reverseShareReceiver.StopAsync();
            activeControlSerial = null;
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
        await reverseShareReceiver.StopAsync();
        activeControlSerial = null;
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
            if (!phoneConnection.IsConnected && !wifiHost.IsConnected)
            {
                await TurnVirtualScreenOffSafelyAsync();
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
        extendedDropDock.Hide();
        await displaySwitchLock.WaitAsync();
        try
        {
            if (phoneConnection.IsConnected || wifiHost.IsConnected)
            {
                return;
            }

            if (VirtualDisplayLocator.HasActiveVirtualMonitor())
            {
                VirtualDisplayLocator.TryRevertToInternalDisplay();
            }

            try
            {
                if (!serviceReady)
                {
                    var status = await serviceClient.TryQueryStatusAsync();
                    serviceReady = status is not null &&
                                   status != "NO_DRIVER" &&
                                   await serviceClient.IsServiceCurrentAsync();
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
                // Fall back to Windows display topology revert below if driver control fails.
            }

            if (VirtualDisplayLocator.HasActiveVirtualMonitor())
            {
                VirtualDisplayLocator.TryRevertToInternalDisplay();
            }
        }
        finally
        {
            displaySwitchLock.Release();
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
        await displaySwitchLock.WaitAsync();
        try
        {
            var display = VirtualDisplayLocator.FindVirtualDisplay();
            if (display is not null)
            {
                return (display, null);
            }

            try
            {
                await SetDisplayCountUnifiedAsync(1);
                await Task.Delay(500);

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
        finally
        {
            displaySwitchLock.Release();
        }
    }

    private async Task TryStartUsbStreamingIfDisplayActiveAsync()
    {
        var (display, error) = await EnsureVirtualDisplayActiveAsync();
        if (display is null)
        {
            if (!phoneConnection.IsConnected && !wifiHost.IsConnected)
            {
                await TurnVirtualScreenOffSafelyAsync();
            }
            PhoneStatus.Text = error ?? "Phone connected, but virtual screen is off.";
            return;
        }

        var targetFps = GetSelectedFps();
        var activeDisplay = VirtualDisplayLocator.TrySetPreferredMode(display.Value, 1920, 1080, targetFps);
        if (targetFps > 60 && activeDisplay.RefreshRate < targetFps)
        {
            activeDisplay = VirtualDisplayLocator.TrySetPreferredMode(activeDisplay, 1920, 1080, 60);
        }

        try
        {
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
        }
        catch
        {
            if (!phoneConnection.IsConnected && !wifiHost.IsConnected)
            {
                await TurnVirtualScreenOffSafelyAsync();
            }
            throw;
        }

        PhoneStatus.Text = $"Streaming {activeDisplay.Width}×{activeDisplay.Height} @ {activeDisplay.RefreshRate} fps over USB.";
        MainStatus.Text = "Connected over USB — drag any window across onto your phone, or drop files on the phone drop bar.";
        extendedDropDock.ShowOnDisplay(activeDisplay);
        UpdateSessionBar();
    }

    private async Task TryStartWifiStreamingIfDisplayActiveAsync()
    {
        var (display, error) = await EnsureVirtualDisplayActiveAsync();
        if (display is null)
        {
            if (!phoneConnection.IsConnected && !wifiHost.IsConnected)
            {
                await TurnVirtualScreenOffSafelyAsync();
            }
            WifiStatus.Text = error ?? "Phone connected over Wi-Fi, but virtual screen is off.";
            return;
        }

        var targetFps = GetSelectedFps();
        var activeDisplay = VirtualDisplayLocator.TrySetPreferredMode(display.Value, 1920, 1080, targetFps);
        if (targetFps > 60 && activeDisplay.RefreshRate < targetFps)
        {
            activeDisplay = VirtualDisplayLocator.TrySetPreferredMode(activeDisplay, 1920, 1080, 60);
        }

        try
        {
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
        }
        catch
        {
            if (!phoneConnection.IsConnected && !wifiHost.IsConnected)
            {
                await TurnVirtualScreenOffSafelyAsync();
            }
            throw;
        }

        WifiStatus.Text = $"Streaming {activeDisplay.Width}×{activeDisplay.Height} @ {activeDisplay.RefreshRate} fps over Wi-Fi.";
        MainStatus.Text = "Connected over Wi-Fi — drag any window across onto your phone, or drop files on the phone drop bar.";
        extendedDropDock.ShowOnDisplay(activeDisplay);
        UpdateSessionBar();
    }

    private async void MainWindow_Closing(object? sender, CancelEventArgs e)
    {
        if (closeAfterCleanup)
        {
            return;
        }

        e.Cancel = true;
        try
        {
            SystemEvents.UserPreferenceChanged -= SystemEvents_UserPreferenceChanged;
            shareTransferCts?.Cancel();
            extendedDropDock.Hide();
            UnregisterMediaHotkeys();
            UnregisterClipboardListener();
            windowHwndSource?.RemoveHook(WindowHotKeyHook);
            try { await scrcpyController.StopAsync(); } catch { }
            try { await seamlessBridge.StopAsync(); } catch { }
            try { await reverseShareReceiver.StopAsync(); } catch { }
            try { await musicController.StopAsync(); } catch { }
            try { await phoneConnection.DisconnectAsync(); } catch { }
            try { await wifiHost.StopHostingAsync(); } catch { }
            await Task.WhenAny(TurnVirtualScreenOffSafelyAsync(), Task.Delay(6000));
        }
        finally
        {
            closeAfterCleanup = true;
            _ = Dispatcher.BeginInvoke(Close);
        }
    }

    private static bool IsAdministrator()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }
}

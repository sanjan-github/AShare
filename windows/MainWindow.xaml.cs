using System.IO;
using System.ComponentModel;
using System.Diagnostics;
using System.Windows;

namespace AShare.Windows;

public partial class MainWindow : Window
{
    private readonly VirtualDisplayDriverClient driver = new();
    private readonly VirtualDisplayDriverInstaller driverInstaller = new();

    public MainWindow()
    {
        InitializeComponent();
        Loaded += MainWindow_Loaded;
    }

    private async void MainWindow_Loaded(object sender, RoutedEventArgs e)
    {
        await RefreshDriverStatusAsync();
    }

    private async void AddDisplayButton_Click(object sender, RoutedEventArgs e)
    {
        await SetDisplayCountAsync(1);
    }

    private async void RemoveDisplayButton_Click(object sender, RoutedEventArgs e)
    {
        await SetDisplayCountAsync(0);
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
            await driver.SetDisplayCountAsync(count);
            resultMessage = count == 1
                ? "Virtual screen is on. Arrange it in Windows Display settings."
                : "Virtual screen is off.";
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

    private async Task RefreshDriverStatusAsync(string? statusMessage = null)
    {
        bool installed;
        try
        {
            installed = await driverInstaller.IsInstalledAsync();
            if (await driver.IsAvailableAsync())
            {
                DriverStatus.Text = statusMessage ?? "Driver is ready. Add one virtual screen when you need it.";
                InstallDriverButton.IsEnabled = false;
                InstallDriverButton.Visibility = Visibility.Collapsed;
                AdministratorButton.Visibility = Visibility.Collapsed;
                AddDisplayButton.IsEnabled = true;
                RemoveDisplayButton.IsEnabled = true;
                return;
            }
        }
        catch (Exception exception) when (exception is IOException or TimeoutException or UnauthorizedAccessException or OperationCanceledException or InvalidOperationException)
        {
            installed = false;
        }

        if (installed)
        {
            DriverStatus.Text = statusMessage ?? "Driver is installed. Restart AShare as administrator to enable screen controls.";
            InstallDriverButton.Visibility = Visibility.Collapsed;
            AddDisplayButton.IsEnabled = false;
            RemoveDisplayButton.IsEnabled = false;
            AdministratorButton.Visibility = Visibility.Visible;
            return;
        }

        DriverStatus.Text = statusMessage ?? "Virtual display driver is not installed.";
        InstallDriverButton.Visibility = Visibility.Visible;
        InstallDriverButton.IsEnabled = true;
        AddDisplayButton.IsEnabled = false;
        RemoveDisplayButton.IsEnabled = false;
        AdministratorButton.Visibility = Visibility.Collapsed;
    }
}

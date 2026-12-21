using System.IO;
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

    private async void InstallDriverButton_Click(object sender, RoutedEventArgs e)
    {
        InstallDriverButton.IsEnabled = false;
        DriverStatus.Text = "Downloading and checking the signed driver…";

        try
        {
            await driverInstaller.InstallAsync();
            await RefreshDriverStatusAsync("Driver setup finished. Checking the driver…");
        }
        catch (Exception exception)
        {
            var message = $"Driver setup did not finish: {exception.Message}";
            await RefreshDriverStatusAsync(message);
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
        catch (Exception exception) when (exception is IOException or TimeoutException or UnauthorizedAccessException or OperationCanceledException)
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
        try
        {
            if (await driver.IsAvailableAsync())
            {
                DriverStatus.Text = statusMessage ?? "Driver is ready. Add one virtual screen when you need it.";
                InstallDriverButton.IsEnabled = false;
                AddDisplayButton.IsEnabled = true;
                RemoveDisplayButton.IsEnabled = true;
                return;
            }
        }
        catch (Exception exception) when (exception is IOException or TimeoutException or UnauthorizedAccessException or OperationCanceledException)
        {
        }

        DriverStatus.Text = statusMessage ?? "Virtual display driver is not installed or is not running.";
        InstallDriverButton.IsEnabled = true;
        AddDisplayButton.IsEnabled = false;
        RemoveDisplayButton.IsEnabled = false;
    }
}

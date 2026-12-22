using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

namespace AShare.Windows;

/// <summary>
/// Compact non-activating drop bar placed on the extended virtual screen during Second Screen sessions
/// so users can drag files straight onto the phone display like Samsung Screen Share.
/// </summary>
internal sealed class ExtendedScreenDropDock
{
    private const int GwlExStyle = -20;
    private const int WsExToolWindow = 0x00000080;
    private const int WsExNoActivate = 0x08000000;
    private const string InternalDropTag = "AShare.InternalFileDrop";

    private Window? window;
    private Border? border;
    private TextBlock? label;

    public event Action<IReadOnlyList<string>>? FilesDropped;

    public void ShowOnDisplay(DisplayBounds display)
    {
        Hide();

        label = new TextBlock
        {
            Text = "Drop files here → Phone",
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = Brushes.White,
            VerticalAlignment = VerticalAlignment.Center
        };
        border = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(215, 13, 122, 117)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(190, 255, 255, 255)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(18),
            Padding = new Thickness(16, 7, 16, 7),
            Child = label
        };

        window = new Window
        {
            SizeToContent = SizeToContent.WidthAndHeight,
            WindowStyle = WindowStyle.None,
            ResizeMode = ResizeMode.NoResize,
            AllowsTransparency = true,
            Background = Brushes.Transparent,
            ShowInTaskbar = false,
            Topmost = true,
            ShowActivated = false,
            AllowDrop = true,
            Content = border
        };
        window.SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd != IntPtr.Zero)
            {
                var style = GetWindowLong(hwnd, GwlExStyle);
                _ = SetWindowLong(hwnd, GwlExStyle, style | WsExToolWindow | WsExNoActivate);
            }
        };
        window.DragEnter += (_, args) =>
        {
            if (!args.Data.GetDataPresent(InternalDropTag) &&
                args.Data.GetDataPresent(DataFormats.FileDrop) &&
                args.Data.GetData(DataFormats.FileDrop) is string[] files &&
                files.Any(File.Exists))
            {
                args.Effects = DragDropEffects.Copy;
                if (border is not null)
                {
                    border.Background = new SolidColorBrush(Color.FromArgb(245, 13, 122, 117));
                    border.BorderThickness = new Thickness(2);
                }
                if (label is not null)
                {
                    label.Text = "Release to send → Phone";
                }
            }
            else
            {
                args.Effects = DragDropEffects.None;
            }
            args.Handled = true;
        };
        window.DragLeave += (_, _) => ResetVisualState();
        window.Drop += (_, args) =>
        {
            ResetVisualState();
            args.Handled = true;
            if (args.Data.GetDataPresent(InternalDropTag) ||
                args.Data.GetData(DataFormats.FileDrop) is not string[] files)
            {
                return;
            }

            var valid = files.Where(File.Exists).ToArray();
            if (valid.Length > 0)
            {
                FilesDropped?.Invoke(valid);
            }
        };

        // Place using default WPF DIP estimate first, then refine once PresentationSource gives exact DPI scale.
        window.Left = display.X + Math.Max(16, (display.Width - 210) / 2.0);
        window.Top = display.Y + 14;
        window.Show();

        var source = PresentationSource.FromVisual(window);
        if (source?.CompositionTarget is not null)
        {
            var m = source.CompositionTarget.TransformFromDevice;
            var leftDip = display.X * m.M11;
            var widthDip = display.Width * m.M11;
            var topDip = display.Y * m.M22;
            window.Left = leftDip + Math.Max(12, (widthDip - window.ActualWidth) / 2.0);
            window.Top = topDip + 12;
        }
    }

    public void Hide()
    {
        if (window is not null)
        {
            window.Close();
            window = null;
        }
        border = null;
        label = null;
    }

    private void ResetVisualState()
    {
        if (border is not null)
        {
            border.Background = new SolidColorBrush(Color.FromArgb(215, 13, 122, 117));
            border.BorderThickness = new Thickness(1);
        }
        if (label is not null)
        {
            label.Text = "Drop files here → Phone";
        }
    }

    [DllImport("user32.dll")]
    private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll")]
    private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);
}

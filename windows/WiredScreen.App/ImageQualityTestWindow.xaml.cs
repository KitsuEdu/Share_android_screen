using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WiredScreen.Core.Models;
using WiredScreen.Display;

namespace WiredScreen.App;

public partial class ImageQualityTestWindow : Window
{
    public DisplaySourceDescriptor? TargetMonitorHint { get; set; }

    public ImageQualityTestWindow()
    {
        InitializeComponent();
        PopulateScrollableVietnameseDocument();
        Loaded += (_, _) =>
        {
            RenderExactPhysicalPixelTestBitmap();
            UpdateMetricsHeader();
        };
        SizeChanged += (_, _) =>
        {
            RenderExactPhysicalPixelTestBitmap();
            UpdateMetricsHeader();
        };
        LocationChanged += (_, _) => UpdateMetricsHeader();
    }

    private void PopulateScrollableVietnameseDocument()
    {
        ScrollItemsHost.Children.Clear();
        for (int i = 1; i <= 28; i++)
        {
            var border = new Border
            {
                BorderBrush = new SolidColorBrush(Color.FromRgb(226, 232, 240)),
                BorderThickness = new Thickness(0, 0, 0, 1),
                Padding = new Thickness(4, 5, 4, 5)
            };
            var tb = new TextBlock
            {
                Text = $"#{i:00} · Dòng kiểm thử cuộn văn bản tiếng Việt độ nét cao (12px): Độ trễ thấp USB 60 FPS — Á Ă Â Đ Ê Ô Ơ Ư ({i * 37 % 100}%)",
                FontSize = 11.5,
                Foreground = new SolidColorBrush(i % 2 == 0 ? Color.FromRgb(15, 23, 42) : Color.FromRgb(51, 65, 85)),
                TextWrapping = TextWrapping.Wrap
            };
            border.Child = tb;
            ScrollItemsHost.Children.Add(border);
        }
    }

    private void RenderExactPhysicalPixelTestBitmap()
    {
        int bmpW = 360;
        int bmpH = 160;
        byte[] pixels = new byte[bmpW * bmpH * 4];

        // Fill white background
        Array.Fill(pixels, (byte)255);

        void SetPx(int x, int y, byte r, byte g, byte b)
        {
            if ((uint)x >= (uint)bmpW || (uint)y >= (uint)bmpH) return;
            int idx = ((y * bmpW) + x) * 4;
            pixels[idx + 0] = b;
            pixels[idx + 1] = g;
            pixels[idx + 2] = r;
            pixels[idx + 3] = 255;
        }

        // Zone 1 (x: 4..115): Exact 1px Horizontal Lines (spacing 2px, 3px, 4px)
        for (int y = 6; y < bmpH - 6; y += (y < 60 ? 2 : (y < 110 ? 3 : 4)))
        {
            for (int x = 6; x < 112; x++)
            {
                SetPx(x, y, 0, 0, 0);
            }
        }

        // Zone 2 (x: 122..235): Exact 1px Vertical Lines (spacing 2px, 3px, 4px)
        for (int x = 124; x < 234; x += (x < 165 ? 2 : (x < 200 ? 3 : 4)))
        {
            for (int y = 6; y < bmpH - 6; y++)
            {
                SetPx(x, y, 0, 0, 0);
            }
        }

        // Zone 3 Top (x: 244..352, y: 6..78): Exact 1x1 Pixel Checkerboard (Ultimate 1:1 Nyquist test!)
        for (int y = 6; y < 78; y++)
        {
            for (int x = 244; x < 352; x++)
            {
                bool black = ((x + y) & 1) == 0;
                byte c = black ? (byte)0 : (byte)255;
                SetPx(x, y, c, c, c);
            }
        }

        // Zone 3 Bottom (x: 244..352, y: 84..154): Exact 2x2 Pixel Checkerboard
        for (int y = 84; y < 154; y++)
        {
            for (int x = 244; x < 352; x++)
            {
                bool black = (((x / 2) + (y / 2)) & 1) == 0;
                byte c = black ? (byte)15 : (byte)245;
                SetPx(x, y, c, c, c);
            }
        }

        var wb = new WriteableBitmap(bmpW, bmpH, 96, 96, PixelFormats.Bgra32, null);
        wb.WritePixels(new Int32Rect(0, 0, bmpW, bmpH), pixels, bmpW * 4, 0);
        wb.Freeze();
        PixelPatternImage.Source = wb;
    }

    private void UpdateMetricsHeader()
    {
        DpiScale dpi = VisualTreeHelper.GetDpi(this);
        int physW = (int)Math.Round(ActualWidth * dpi.DpiScaleX);
        int physH = (int)Math.Round(ActualHeight * dpi.DpiScaleY);
        WindowMetricsText.Text =
            $"Kích thước vật lý cửa sổ: {physW} x {physH} px (Scale {Math.Round(dpi.DpiScaleX * 100)}%) — Kéo sang Dummy Plug để so sánh trực tiếp 1:1 / Bicubic trên Tablet";
    }

    private void OnMoveToSecondaryMonitorClick(object sender, RoutedEventArgs e)
    {
        try
        {
            var provider = new ExistingDisplayProvider();
            var sources = provider.GetSources().Where(s => s.IsAvailable).ToList();
            DisplaySourceDescriptor? target = null;
            if (TargetMonitorHint is not null && TargetMonitorHint.Kind == WiredScreen.Core.Models.DisplaySourceKind.PhysicalMonitor)
            {
                target = sources.FirstOrDefault(s => string.Equals(s.DeviceName, TargetMonitorHint.DeviceName, StringComparison.OrdinalIgnoreCase));
            }
            target ??= sources.FirstOrDefault(s => !s.IsPrimary) ?? sources.FirstOrDefault();
            if (target is null)
            {
                return;
            }

            WindowState = WindowState.Normal;
            IntPtr hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            if (hwnd != IntPtr.Zero)
            {
                int w = Math.Max(640, Math.Min(1360, target.Width - 24));
                int h = Math.Max(480, Math.Min(820, target.Height - 24));
                SetWindowPos(hwnd, IntPtr.Zero, target.DesktopLeft + 12, target.DesktopTop + 12, w, h, 0x0004 /* SWP_NOZORDER */);
            }
        }
        catch
        {
        }
    }

    private void OnToggleMaximizeClick(object sender, RoutedEventArgs e)
    {
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    }

    private void OnAutoScrollStepClick(object sender, RoutedEventArgs e)
    {
        double next = SampleScrollViewer.VerticalOffset + 140;
        if (next >= SampleScrollViewer.ScrollableHeight)
        {
            next = 0;
        }
        SampleScrollViewer.ScrollToVerticalOffset(next);
    }

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);
}

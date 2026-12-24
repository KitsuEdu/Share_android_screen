using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using Forms = System.Windows.Forms;

namespace WiredScreen.App;

public sealed record TrayMenuState(
    string StatusHeader,
    string DeviceLine,
    string StreamLine,
    bool IsConnected,
    bool IsStreaming,
    bool CanStartPresentation,
    bool AutoPresentOnUsbEnabled,
    bool LaunchAtStartupEnabled);

/// <summary>
/// Manages the Windows System Tray icon and dynamic state-driven context menu.
/// - Crisp programmatically drawn vector icon (High-DPI aware, Light/Dark friendly).
/// - Double-click restores main window.
/// - Dynamic menu reflects real connection/streaming state (never shows invalid actions).
/// - Rate-limited notifications (never spams).
/// - Clean disposal removes tray icon immediately with zero lingering ghost icons.
/// </summary>
public sealed class SystemTrayService : IDisposable
{
    private readonly Forms.NotifyIcon _notifyIcon;
    private readonly Forms.ContextMenuStrip _menu;
    private readonly Icon _trayIcon;
    private DateTimeOffset _lastNotificationUtc = DateTimeOffset.MinValue;
    private string _lastNotificationText = string.Empty;
    private bool _disposed;

    public event Action? OpenRequested;
    public event Action? SettingsRequested;
    public event Action? StartPresentationRequested;
    public event Action? StopPresentationRequested;
    public event Action? DisconnectRequested;
    public event Action? ToggleAutoPresentOnUsbRequested;
    public event Action? ToggleLaunchAtStartupRequested;
    public event Action? EnableVirtualDisplayRequested;
    public event Action? DisableVirtualDisplayRequested;
    public event Action? CleanupStaleVirtualRequested;
    public event Action? RecoverDisplaysRequested;
    public event Action? ExitAndCleanupRequested;
    public event Action? ExitRequested;

    public SystemTrayService()
    {
        _trayIcon = CreateCrispTrayIcon();
        _menu = new Forms.ContextMenuStrip();
        _notifyIcon = new Forms.NotifyIcon
        {
            Icon = _trayIcon,
            Text = "WiredScreen",
            ContextMenuStrip = _menu,
            Visible = true
        };
        _notifyIcon.DoubleClick += (_, _) => OpenRequested?.Invoke();
    }

    public void UpdateMenu(TrayMenuState state)
    {
        if (_disposed) return;

        string tip = state.IsStreaming
            ? $"WiredScreen — {state.DeviceLine}"
            : state.IsConnected ? "WiredScreen — Đã kết nối" : "WiredScreen — Chờ kết nối USB";
        _notifyIcon.Text = tip.Length > 63 ? tip[..63] : tip;

        _menu.Items.Clear();

        var header = new Forms.ToolStripMenuItem(state.StatusHeader) { Enabled = false };
        header.Font = new Font(header.Font, FontStyle.Bold);
        _menu.Items.Add(header);

        if (!string.IsNullOrWhiteSpace(state.DeviceLine))
            _menu.Items.Add(new Forms.ToolStripMenuItem(state.DeviceLine) { Enabled = false });
        if (!string.IsNullOrWhiteSpace(state.StreamLine))
            _menu.Items.Add(new Forms.ToolStripMenuItem(state.StreamLine) { Enabled = false });

        _menu.Items.Add(new Forms.ToolStripSeparator());
        _menu.Items.Add("Mở WiredScreen", null, (_, _) => OpenRequested?.Invoke());

        if (state.IsStreaming)
        {
            _menu.Items.Add("Dừng trình chiếu", null, (_, _) => StopPresentationRequested?.Invoke());
        }
        else if (state.CanStartPresentation)
        {
            _menu.Items.Add("Bắt đầu trình chiếu", null, (_, _) => StartPresentationRequested?.Invoke());
        }
        else
        {
            _menu.Items.Add(new Forms.ToolStripMenuItem("Chờ kết nối USB") { Enabled = false });
        }

        _menu.Items.Add(new Forms.ToolStripSeparator());

        _menu.Items.Add(new Forms.ToolStripMenuItem("Tự động trình chiếu khi cắm USB", null, (_, _) => ToggleAutoPresentOnUsbRequested?.Invoke())
        {
            Checked = state.AutoPresentOnUsbEnabled
        });
        _menu.Items.Add(new Forms.ToolStripMenuItem("Khởi động cùng Windows", null, (_, _) => ToggleLaunchAtStartupRequested?.Invoke())
        {
            Checked = false,
            Enabled = false
        });

        _menu.Items.Add(new Forms.ToolStripSeparator());
        var vdMenu = new Forms.ToolStripMenuItem("Màn hình ảo");
        vdMenu.DropDownItems.Add("Bật màn hình ảo", null, (_, _) => EnableVirtualDisplayRequested?.Invoke());
        vdMenu.DropDownItems.Add("Tắt màn hình ảo", null, (_, _) => DisableVirtualDisplayRequested?.Invoke());
        vdMenu.DropDownItems.Add("Dọn màn hình tồn đọng", null, (_, _) => CleanupStaleVirtualRequested?.Invoke());
        vdMenu.DropDownItems.Add("Khôi phục màn hình", null, (_, _) => RecoverDisplaysRequested?.Invoke());
        _menu.Items.Add(vdMenu);
        _menu.Items.Add("Khôi phục màn hình", null, (_, _) => RecoverDisplaysRequested?.Invoke());
        _menu.Items.Add(new Forms.ToolStripSeparator());
        if (state.IsConnected || state.IsStreaming)
        {
            _menu.Items.Add("Ngắt kết nối", null, (_, _) => DisconnectRequested?.Invoke());
        }
        _menu.Items.Add("Cài đặt", null, (_, _) => SettingsRequested?.Invoke());
        _menu.Items.Add("Thoát và dọn dẹp", null, (_, _) => ExitAndCleanupRequested?.Invoke());
        _menu.Items.Add("Thoát WiredScreen", null, (_, _) => ExitRequested?.Invoke());
    }

    public void RecreateAfterExplorerRestart()
    {
        if (_disposed) return;
        _notifyIcon.Visible = false;
        _notifyIcon.Icon = _trayIcon;
        _notifyIcon.Visible = true;
    }

    public void ShowNotification(string title, string message, bool isWarning = false)
    {
        if (_disposed || string.IsNullOrWhiteSpace(message)) return;
        var now = DateTimeOffset.UtcNow;
        if (string.Equals(message, _lastNotificationText, StringComparison.Ordinal) &&
            (now - _lastNotificationUtc).TotalSeconds < 10)
        {
            return; // Rate-limit duplicate notifications
        }
        _lastNotificationUtc = now;
        _lastNotificationText = message;
        _notifyIcon.ShowBalloonTip(3000, title, message, isWarning ? Forms.ToolTipIcon.Warning : Forms.ToolTipIcon.Info);
    }

    private static Icon CreateCrispTrayIcon()
    {
        try
        {
            var streamInfo = System.Windows.Application.GetResourceStream(
                new Uri("pack://application:,,,/Assets/wiredscreen.ico", UriKind.Absolute));
            if (streamInfo?.Stream is not null)
            {
                using var s = streamInfo.Stream;
                return new Icon(s, new Size(32, 32));
            }
        }
        catch
        {
            // Fallback to vector icon if resource is unavailable
        }

        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);

            using var bgBrush = new SolidBrush(Color.FromArgb(37, 99, 235));
            using var path = new GraphicsPath();
            path.AddArc(2, 2, 10, 10, 180, 90);
            path.AddArc(20, 2, 10, 10, 270, 90);
            path.AddArc(20, 20, 10, 10, 0, 90);
            path.AddArc(2, 20, 10, 10, 90, 90);
            path.CloseFigure();
            g.FillPath(bgBrush, path);

            using var pen = new Pen(Color.White, 2.2f) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round };
            // Stylized dual-screen link mark matching WiredScreen identity
            g.DrawRectangle(pen, 7, 9, 12, 9);
            g.DrawLine(pen, 10, 21, 16, 21);
            g.DrawRectangle(pen, 20, 12, 6, 11);
        }

        nint hIcon = bmp.GetHicon();
        try
        {
            using var tmp = Icon.FromHandle(hIcon);
            return (Icon)tmp.Clone();
        }
        finally
        {
            DestroyIcon(hIcon);
        }
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool DestroyIcon(nint hIcon);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _menu.Dispose();
        _trayIcon.Dispose();
    }
}

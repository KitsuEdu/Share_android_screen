using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace WiredScreen.App;

public partial class SyntheticTestWindow : Window
{
    private readonly Stopwatch _animWatch = Stopwatch.StartNew();
    private ulong _uiFrameCount;
    private int _interactiveButtonClicks;
    private int _touchEventCounter;
    private int _wheelDeltaAccum;

    public int InteractiveButtonClicks => Volatile.Read(ref _interactiveButtonClicks);
    public int TouchEventCounter => Volatile.Read(ref _touchEventCounter);
    public int WheelDeltaAccum => Volatile.Read(ref _wheelDeltaAccum);
    public string LastInputEventSummary { get; private set; } = "Chưa có tương tác";

    public nint Hwnd => new WindowInteropHelper(this).EnsureHandle();

    public SyntheticTestWindow()
    {
        InitializeComponent();
        IsManipulationEnabled = true;
        Loaded += OnLoaded;
        Closed += OnClosed;
        SizeChanged += OnSizeChanged;
        PreviewTouchDown += OnWindowTouchEvent;
        PreviewTouchMove += OnWindowTouchEvent;
        PreviewTouchUp += OnWindowTouchEvent;
        PreviewMouseWheel += OnWindowMouseWheel;
    }

    private void OnWindowTouchEvent(object? sender, TouchEventArgs e)
    {
        int count = Interlocked.Increment(ref _touchEventCounter);
        TouchPoint pt = e.GetTouchPoint(this);
        LastInputEventSummary = $"WM_TOUCH #{count}: Id={e.TouchDevice.Id} Action={pt.Action} Pos=({pt.Position.X:0},{pt.Position.Y:0})";
        TouchTargetFeedbackText.Text = LastInputEventSummary;
    }

    private void OnWindowMouseWheel(object sender, MouseWheelEventArgs e)
    {
        int total = Interlocked.Add(ref _wheelDeltaAccum, e.Delta);
        LastInputEventSummary = $"WHEEL Delta={e.Delta} (Tổng={total})";
        TouchTargetFeedbackText.Text = LastInputEventSummary;
    }

    private void OnInteractiveTouchButtonClick(object sender, RoutedEventArgs e)
    {
        int clicks = Interlocked.Increment(ref _interactiveButtonClicks);
        LastInputEventSummary = $"BUTTON CLICKED #{clicks}";
        TouchTargetFeedbackText.Text = $"Đã chạm / click nút thử nghiệm #{clicks} lần!";
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        CompositionTarget.Rendering += OnCompositionRendering;
        UpdateWindowSizeLabel();
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        CompositionTarget.Rendering -= OnCompositionRendering;
    }

    private void OnSizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateWindowSizeLabel();
    }

    private void UpdateWindowSizeLabel()
    {
        WindowSizeTextBlock.Text = $"Kích thước cửa sổ thực tế: {(int)ActualWidth} x {(int)ActualHeight} px";
    }

    private void OnCompositionRendering(object? sender, EventArgs e)
    {
        _uiFrameCount++;
        ClockTextBlock.Text = $"TIME : {DateTime.Now:HH:mm:ss.fff}";
        FrameCounterTextBlock.Text = $"FRAME: #{_uiFrameCount:D6}";

        double canvasW = Math.Max(300, MotionCanvas.ActualWidth);
        double t = _animWatch.Elapsed.TotalSeconds;

        double fastX = (_uiFrameCount * 12) % Math.Max(1, canvasW - 110);
        double waveX = ((Math.Sin(t * 2.5) * 0.5) + 0.5) * Math.Max(1, canvasW - 160);

        Canvas.SetLeft(FastRunnerBox, fastX);
        Canvas.SetLeft(SmoothWaveBox, waveX);
    }
}

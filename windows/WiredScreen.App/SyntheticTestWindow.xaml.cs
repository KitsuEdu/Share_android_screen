using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;

namespace WiredScreen.App;

public partial class SyntheticTestWindow : Window
{
    private readonly Stopwatch _animWatch = Stopwatch.StartNew();
    private ulong _uiFrameCount;

    public nint Hwnd => new WindowInteropHelper(this).EnsureHandle();

    public SyntheticTestWindow()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Closed += OnClosed;
        SizeChanged += OnSizeChanged;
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

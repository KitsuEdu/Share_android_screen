using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using WiredScreen.Core.Abstractions;
using WiredScreen.Core.Models;
using WiredScreen.Core.Protocol;
using WiredScreen.Core.Services;

namespace WiredScreen.Encoder.Streaming;

/// <summary>
/// Điều phối toàn bộ đường ống truyền hình ảnh thời gian thực (Task 05A Low-Latency Architecture):
/// 1. Tách riêng 3 luồng chuyên biệt không bao giờ chặn dây chuyền nhau:
///    - <c>Cursor Worker Loop (~165 Hz)</c>: Truyền tọa độ &amp; hình dạng con trỏ độc lập với gộp trạng thái mới nhất (Coalescing) qua kênh ưu tiên.
///    - <c>Capture Worker Loop</c>: Đón khung hình mới tức thì từ DXGI/Window/Pattern, đặt vào ô đơn nguyên tử <c>Latest-Frame-Wins</c> (sức chứa = 1, không bao giờ tích lũy hàng đợi raw frame!).
///    - <c>Encode Worker Loop</c>: Điều nhịp bằng đồng hồ đơn điệu + <c>CREATE_WAITABLE_TIMER_HIGH_RESOLUTION</c> của Windows 10/11
///      (độ chính xác ~0.5 ms mà KHÔNG gọi <c>timeBeginPeriod(1)</c> — giữ cho AMD AMF Hardware MFT luôn chạy ở ~7 ms thay vì ngủ 31 ms!).
/// 2. Hỗ trợ cả <see cref="FramePacingMode.Adaptive"/> (0 FPS khi desktop đứng yên, thức dậy tức thì &lt; 1 ms khi có chuyển động mới lên đúng 60 FPS)
///    và <see cref="FramePacingMode.Fixed"/> (duy trì đúng 60 FPS cố định phục vụ benchmark đối chiếu).
/// 3. Đo phân phối khoảng cách khung hình thực tế (Average, P50, P95, P99), thời gian Capture, GPU/CPU Scale+Convert, Encode và tốc độ cập nhật con trỏ.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class VideoStreamingCoordinator : IAsyncDisposable
{
    private const uint CREATE_WAITABLE_TIMER_HIGH_RESOLUTION = 0x00000002;
    private const uint TIMER_ALL_ACCESS = 0x001F0003;

    private readonly ITransport _transport;
    private readonly IPerformanceMonitor _perfMonitor;
    private readonly SemaphoreSlim _lifecycleLock = new(1, 1);

    private CancellationTokenSource? _streamCts;
    private Task? _pipelineMasterTask;
    private IScreenCapture? _activeCapture;
    private IVideoEncoder? _activeEncoder;

    private ulong _streamGeneration;
    private volatile bool _keyframeRequested;
    private volatile bool _resendStreamHeadersRequested;
    private int _awaitingAndroidFirstFrameAck;
    private long _streamStartTimestampTicks;
    private AutoResetEvent? _activeEncodeWakeEvent;

    public bool IsStreaming => _pipelineMasterTask is { IsCompleted: false };
    public ulong CurrentStreamGeneration => _streamGeneration;
    public VideoStreamConfiguration? ActiveConfiguration { get; private set; }
    public HostStreamStatistics? LatestStatistics { get; private set; }

    public event EventHandler<string>? LogEmitted;
    public event EventHandler<HostStreamStatistics>? StatisticsUpdated;
    public event EventHandler<bool>? StreamingStateChanged;
    public event EventHandler<string>? StreamingFaulted;

    public VideoStreamingCoordinator(ITransport transport, IPerformanceMonitor perfMonitor)
    {
        _transport = transport;
        _perfMonitor = perfMonitor;
        _transport.KeyframeRequestedByClient += OnClientRequestedKeyframe;
        _transport.StateChanged += OnTransportStateChanged;
        _transport.ClientStatsReceived += OnClientStatsReceived;
    }

    private void OnClientStatsReceived(object? sender, StreamStatsPayload stats)
    {
        if (stats.ReceivedFps > 0 || stats.DecodedFps > 0 || stats.RenderedFps > 0)
        {
            if (Interlocked.CompareExchange(ref _awaitingAndroidFirstFrameAck, 0, 1) == 1)
            {
                double elapsedMs = _streamStartTimestampTicks > 0
                    ? ((Stopwatch.GetTimestamp() - _streamStartTimestampTicks) * 1000.0) / Stopwatch.Frequency
                    : 0.0;
                CrashDiagnosticsService.RecordStage(
                    16,
                    "AndroidFirstFrameAcknowledged",
                    $"Gen={_streamGeneration}, FirstFrameAckMs={elapsedMs:0.0}, Decoder={stats.DecoderName}, RecvFps={stats.ReceivedFps:0.0}, DecFps={stats.DecodedFps:0.0}, RenderFps={stats.RenderedFps:0.0}");
                CrashDiagnosticsService.ClearStreamInitSentinel("Android client confirmed live decoded/rendered frames (Stage 16)");
                EmitLog($"[FirstFrame] Android đã giải mã & hiển thị khung hình đầu tiên sau {elapsedMs:0.0} ms (Render {stats.RenderedFps:0.0} FPS, {stats.DecoderName}).");
            }
        }
    }

    private void OnClientRequestedKeyframe(object? sender, EventArgs e)
    {
        _keyframeRequested = true;
        Interlocked.Exchange(ref _awaitingAndroidFirstFrameAck, 1);
        _activeEncodeWakeEvent?.Set();
    }

    private void OnTransportStateChanged(object? sender, ConnectionState state)
    {
        if (state == ConnectionState.Connected && IsStreaming)
        {
            _resendStreamHeadersRequested = true;
            _keyframeRequested = true;
            Interlocked.Exchange(ref _awaitingAndroidFirstFrameAck, 1);
            Interlocked.Exchange(ref _streamStartTimestampTicks, Stopwatch.GetTimestamp());
            _activeEncodeWakeEvent?.Set();
        }
    }

    public async Task StartStreamingAsync(
        DisplaySourceDescriptor source,
        Func<IScreenCapture> captureFactory,
        int targetWidth,
        int targetHeight,
        int fps,
        int bitrateBps,
        string? preferredEncoderId = "AUTO",
        CursorTransportMode cursorMode = CursorTransportMode.Auto,
        FramePacingMode pacingMode = FramePacingMode.Adaptive,
        VideoScalingAlgorithm scalingAlgorithm = VideoScalingAlgorithm.AutoAdaptive,
        VideoSharpnessLevel sharpnessLevel = VideoSharpnessLevel.Off,
        string resolutionFallbackReason = "",
        CancellationToken cancellationToken = default)
    {
        // Ngăn Windows 11 áp đặt EcoQoS / IgnoreTimerResolution (15.6ms coalesced timer) lên tiến trình Host khi cửa sổ WiredScreen bị thu nhỏ ra sau Chrome/Figma!
        // Đây không phải Realtime Priority và không can thiệp cài đặt hệ thống; chỉ là cờ QoS hợp lệ cho chính tiến trình hiện tại khi đang stream thời gian thực.
        DisableBackgroundTimerAndPowerThrottlingForCurrentProcess();

        await StopStreamingAsync("Switching stream configuration").ConfigureAwait(false);

        await _lifecycleLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!_transport.IsClientAuthenticated)
            {
                throw new InvalidOperationException("Cần kết nối và xác thực USB với máy tính bảng Android trước khi bắt đầu phát hình.");
            }

            CrashDiagnosticsService.BeginStreamInitSentinel(source.Kind.ToString(), targetWidth, targetHeight, fps);
            CrashDiagnosticsService.RecordStage(
                1,
                "StartStreamingRequested",
                $"Target={targetWidth}x{targetHeight}@{fps}fps, Bitrate={bitrateBps}, EncoderPref={preferredEncoderId ?? "AUTO"}, Cursor={cursorMode}, Pacing={pacingMode}, GpuZeroReadbackFlag={CrashDiagnosticsService.EnableExperimentalGpuZeroReadback}");
            CrashDiagnosticsService.RecordStage(
                2,
                "SourceDisplaySelected",
                $"Kind={source.Kind}, Id={source.Id}, Native={source.Width}x{source.Height}@{source.RefreshRateHz}Hz, Scale={source.DpiScalePercent}%");

            EmitLog($"Đang khởi tạo nguồn thu hình: {source.DisplayName}...");
             IScreenCapture capture = await Task.Run(captureFactory, cancellationToken).ConfigureAwait(false);
             capture.ConfigureCursorMode(cursorMode);
             CrashDiagnosticsService.RecordStage(
                 3,
                 "CaptureInitialized",
                 $"CaptureType={capture.GetType().Name}, SourceSize={capture.SourceWidth}x{capture.SourceHeight}, IndependentCursor={capture.SupportsIndependentCursor}, SharedD3DPtr=0x{capture.SharedD3D11DevicePtr:X}");

             ulong generation = ++_streamGeneration;
            StreamTerminationLogger.ResetForNewSession();
             Interlocked.Exchange(ref _streamStartTimestampTicks, Stopwatch.GetTimestamp());
             Interlocked.Exchange(ref _awaitingAndroidFirstFrameAck, 1);
             _keyframeRequested = true;
             _resendStreamHeadersRequested = false;
             _streamCts = new CancellationTokenSource();

             var encoderReadyTcs = new TaskCompletionSource<IVideoEncoder>(TaskCreationOptions.RunContinuationsAsynchronously);
             var headersSentGate = new ManualResetEventSlim(false);

             // QUAN TRỌNG (COM Apartment & Driver Affinity):
             // Khởi tạo và chạy toàn bộ vòng đời của MediaFoundationH264VideoEncoder trên CÙNG MỘT dedicated MTA thread cố định!
             // Việc nhảy thread giữa Task.Run / ThreadPool sau các lệnh await khiến COM proxy marshaling của Async Hardware MFT
             // (AMDh264Encoder / NVENC) chịu phạt 15.6 ms timer tick mỗi lần GetEvent/ProcessOutput (tụt từ 135 FPS xuống 32 FPS!).
             var dedicatedEncodeThread = new Thread(() =>
             {
                 IntPtr mmcssHandle = AvSetMmThreadCharacteristicsW("Games", out _);
                 IVideoEncoder? threadLocalEncoder = null;
                 try
                 {
                     nint sharedGpuDev = capture.SharedD3D11DevicePtr;
                     threadLocalEncoder = MediaFoundationH264VideoEncoder.Create(
                         targetWidth,
                         targetHeight,
                         fps,
                         bitrateBps,
                         preferredEncoderId,
                         sharedGpuDev);
                     if (threadLocalEncoder is MediaFoundationH264VideoEncoder mfInit)
                     {
                         mfInit.ScalingAlgorithm = scalingAlgorithm;
                         mfInit.SharpnessLevel = sharpnessLevel;
                     }

                     if (!threadLocalEncoder.IsGpuSurfacePipelineActive && capture.SharedD3D11DevicePtr != 0)
                     {
                         var fallbackProp = capture.GetType().GetMethod("SetForceCpuReadback");
                         fallbackProp?.Invoke(capture, [true]);
                     }

                     _activeEncoder = threadLocalEncoder;
                     encoderReadyTcs.TrySetResult(threadLocalEncoder);

                     headersSentGate.Wait(_streamCts.Token);

                     RunDedicatedEncodeThreadPipeline(
                         generation,
                         source,
                         capture,
                         threadLocalEncoder,
                         cursorMode,
                         pacingMode,
                         _streamCts.Token);
                 }
                 catch (Exception ex)
                 {
                     CrashDiagnosticsService.RecordException("DedicatedEncoderMTA", ex);
                     if (!encoderReadyTcs.Task.IsCompleted)
                     {
                         encoderReadyTcs.TrySetException(ex);
                     }
                     else if (!_streamCts.IsCancellationRequested)
                     {
                         EmitLog($"Lỗi thực tế trong đường ống phát hình: {ex.Message}");
                         StreamingFaulted?.Invoke(this, ex.Message);
                     }
                 }
                 finally
                 {
                     if (mmcssHandle != IntPtr.Zero)
                     {
                         try { AvRevertMmThreadCharacteristics(mmcssHandle); } catch { }
                     }
                     headersSentGate.Dispose();
                     if (threadLocalEncoder is not null)
                     {
                         try { threadLocalEncoder.Dispose(); } catch { }
                         if (ReferenceEquals(_activeEncoder, threadLocalEncoder))
                         {
                             _activeEncoder = null;
                         }
                     }
                 }
             })
             {
                 Name = "WiredScreen-DedicatedEncoderMTA",
                 IsBackground = true,
                 Priority = ThreadPriority.AboveNormal
             };
             dedicatedEncodeThread.SetApartmentState(ApartmentState.MTA);
             dedicatedEncodeThread.Start();

             IVideoEncoder encoder;
             try
             {
                 encoder = await encoderReadyTcs.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
             }
             catch
             {
                 _streamCts.Cancel();
                 dedicatedEncodeThread.Join(1000);
                 capture.Dispose();
                 throw;
             }

             _activeCapture = capture;

             string accelLabel = encoder.IsHardwareAccelerated
                 ? (encoder.IsGpuSurfacePipelineActive ? "Hardware + D3D11 GPU Zero-Readback" : "Hardware Encoder")
                 : "Software Fallback Encoder";
             string cursorLabel = (capture.SupportsIndependentCursor && cursorMode is CursorTransportMode.Auto or CursorTransportMode.Independent)
                 ? $"Independent ({cursorMode})"
                 : "Embedded in Video";

             string codecProps = (encoder as MediaFoundationH264VideoEncoder)?.CodecApiStatusSummary ?? string.Empty;
             string h264ProfLvl = (encoder as MediaFoundationH264VideoEncoder)?.NegotiatedProfileLevel ?? "H.264";
             EmitLog($"Encoder: {encoder.Name} [{accelLabel}, {h264ProfLvl}] | {encoder.TargetWidth}x{encoder.TargetHeight} (Coded {encoder.CodedWidth}x{encoder.CodedHeight}) @ {encoder.Fps} FPS, {encoder.BitrateBps / 1_000_000.0:0.#} Mbps | Scale: {scalingAlgorithm} | Sharpness: {sharpnessLevel} | Cursor: {cursorLabel} | Pacing: {pacingMode}.");
             if (!string.IsNullOrWhiteSpace(codecProps))
             {
                 EmitLog($"ICodecAPI [{encoder.Name}]: {codecProps}");
             }

             ActiveConfiguration = new VideoStreamConfiguration(
                 SessionId: _transport.CurrentSessionId,
                 SourceWidth: capture.SourceWidth,
                 SourceHeight: capture.SourceHeight,
                 StreamWidth: encoder.TargetWidth,
                 StreamHeight: encoder.TargetHeight,
                 CodedWidth: encoder.CodedWidth,
                 CodedHeight: encoder.CodedHeight,
                 Fps: encoder.Fps,
                 BitrateBps: encoder.BitrateBps,
                 CodecMime: "video/avc",
                 EncoderName: encoder.Name,
                 IsHardwareEncoder: encoder.IsHardwareAccelerated,
                 SourceKind: source.Kind,
                 SourceName: source.DisplayName,
                 ScalingAlgorithm: scalingAlgorithm,
                 SharpnessLevel: sharpnessLevel,
                 H264ProfileLevelSummary: h264ProfLvl,
                 ResolutionFallbackReason: resolutionFallbackReason);

             await SendStreamHeadersToClientAsync(generation, encoder, source, capture.SourceWidth, capture.SourceHeight, cancellationToken).ConfigureAwait(false);
             headersSentGate.Set();

             _pipelineMasterTask = Task.Run(() => dedicatedEncodeThread.Join());

             StreamingStateChanged?.Invoke(this, true);
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    public void UpdateLiveImageQualityOptions(VideoScalingAlgorithm scalingAlgorithm, VideoSharpnessLevel sharpnessLevel)
    {
        if (_activeEncoder is MediaFoundationH264VideoEncoder mf)
        {
            mf.ScalingAlgorithm = scalingAlgorithm;
            mf.SharpnessLevel = sharpnessLevel;
        }
        if (ActiveConfiguration is not null)
        {
            ActiveConfiguration = ActiveConfiguration with
            {
                ScalingAlgorithm = scalingAlgorithm,
                SharpnessLevel = sharpnessLevel
            };
        }
    }

    public async Task StopStreamingAsync(string reason = "Người dùng dừng phát hình")
    {
        await _lifecycleLock.WaitAsync().ConfigureAwait(false);
        try
        {
            bool wasUserInitiated = reason.Contains("Người dùng", StringComparison.OrdinalIgnoreCase);
            if (_streamCts is not null || ActiveConfiguration is not null)
            {
                StreamTerminationLogger.LogTermination(
                    sessionId: _streamGeneration.ToString(),
                    streamDuration: TimeSpan.Zero,
                    stopReason: reason,
                    triggerSource: wasUserInitiated ? "User" : "System",
                    caller: "VideoStreamingCoordinator.StopStreamingAsync",
                    wasUserInitiated: wasUserInitiated,
                    usbAuthenticated: _transport.IsClientAuthenticated,
                    displayId: ActiveConfiguration is null ? null : $"{ActiveConfiguration.StreamWidth}x{ActiveConfiguration.StreamHeight}@{ActiveConfiguration.Fps}");
            }

            if (_streamCts is not null)
            {
                await _streamCts.CancelAsync().ConfigureAwait(false);
            }

            if (_pipelineMasterTask is not null)
            {
                try
                {
                    await _pipelineMasterTask.ConfigureAwait(false);
                }
                catch
                {
                }

                _pipelineMasterTask = null;
            }

            _streamCts?.Dispose();
            _streamCts = null;

            _transport.ClearVideoQueue();

            if (_transport.IsClientAuthenticated && ActiveConfiguration is not null)
            {
                try
                {
                    // Ẩn overlay con trỏ trên Android khi dừng phát hình
                    _transport.EnqueueCursorState(new IndependentCursorState(uint.MaxValue, IsVisible: false, 0, 0, 0, 0));
                    var stopPayload = new StreamStopPayload(_transport.CurrentSessionId, _streamGeneration, reason);
                    await _transport.SendControlMessageAsync(WireMessageType.StreamStop, stopPayload).ConfigureAwait(false);
                }
                catch
                {
                }
            }

            if (_activeEncoder is not null)
            {
                _activeEncoder.Dispose();
                _activeEncoder = null;
            }

            if (_activeCapture is not null)
            {
                _activeCapture.Dispose();
                _activeCapture = null;
            }

            if (ActiveConfiguration is not null)
            {
                Interlocked.Exchange(ref _awaitingAndroidFirstFrameAck, 0);
                CrashDiagnosticsService.ClearStreamInitSentinel($"StopStreamingAsync ({reason})");
                EmitLog($"Đã dừng phát hình và giải phóng tài nguyên DirectX / Encoder ({reason}).");
                ActiveConfiguration = null;
                StreamingStateChanged?.Invoke(this, false);
            }
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    private async Task SendStreamHeadersToClientAsync(
        ulong generation,
        IVideoEncoder encoder,
        DisplaySourceDescriptor source,
        int sourceWidth,
        int sourceHeight,
        CancellationToken ct)
    {
        var cfg = new StreamConfigPayload(
            SessionId: _transport.CurrentSessionId,
            StreamGeneration: generation,
            CodecMime: "video/avc",
            Width: encoder.TargetWidth,
            Height: encoder.TargetHeight,
            CodedWidth: encoder.CodedWidth,
            CodedHeight: encoder.CodedHeight,
            Fps: encoder.Fps,
            BitrateBps: encoder.BitrateBps,
            EncoderName: encoder.Name,
            IsHardwareEncoder: encoder.IsHardwareAccelerated,
            SourceKind: source.Kind.ToString(),
            SourceName: source.DisplayName,
            SourceWidth: sourceWidth,
            SourceHeight: sourceHeight);

        await _transport.SendControlMessageAsync(WireMessageType.StreamConfig, cfg, ct).ConfigureAwait(false);
        await _transport.SendControlMessageAsync(WireMessageType.StreamStart, new StreamStartPayload(_transport.CurrentSessionId, generation), ct).ConfigureAwait(false);

        byte[]? initialCsd = encoder.GetCachedSpsPpsAnnexB();
        if (initialCsd is { Length: > 0 })
        {
            await _transport.SendCodecConfigAsync(generation, initialCsd, 0, ct).ConfigureAwait(false);
        }
    }

    private void RunDedicatedEncodeThreadPipeline(
        ulong generation,
        DisplaySourceDescriptor source,
        IScreenCapture capture,
        IVideoEncoder encoder,
        CursorTransportMode cursorMode,
        FramePacingMode pacingMode,
        CancellationToken ct)
    {
        int targetFps = Math.Max(1, encoder.Fps);
        bool useIndependentCursor = capture.SupportsIndependentCursor && cursorMode is CursorTransportMode.Auto or CursorTransportMode.Independent;
        string activeCursorModeName = useIndependentCursor ? $"Independent ({cursorMode})" : "Embedded";

        // Ô đơn nguyên tử Latest-Frame-Wins (tối đa đúng 1 khung hình raw chờ encode, không bao giờ tích lũy trễ!)
        CapturedBgraFrame? latestPendingFrame = null;
        CapturedBgraFrame? lastKnownFrame = null;
        using var frameReadyEvent = new AutoResetEvent(false);
        _activeEncodeWakeEvent = frameReadyEvent;

        long windowCapturedCount = 0;
        long windowCaptureUsSum = 0;
        long droppedStaleRawFrames = 0;
        long windowCursorUpdates = 0;

        Exception? fatalWorkerError = null;
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        CancellationToken workerCt = linkedCts.Token;

        // 1. LUỒNG CURSOR ĐỘC LẬP ĐỘ TRỄ CỰC THẤP (~165 Hz = 6 ms/nhịp bằng High-Res Waitable Timer, 0% busy-wait)
        Task cursorTask = useIndependentCursor
            ? Task.Run(() =>
            {
                IntPtr hTimer = CreateHighResWaitableTimer();
                try
                {
                    long intervalTicks = Stopwatch.Frequency / 165;
                    long nextTick = Stopwatch.GetTimestamp();

                    while (!workerCt.IsCancellationRequested)
                    {
                        WaitUntilMonotonicDeadline(hTimer, nextTick, workerCt);
                        long now = Stopwatch.GetTimestamp();
                        nextTick += intervalTicks;
                        if (now - nextTick > intervalTicks * 2)
                        {
                            nextTick = now + intervalTicks;
                        }

                        if (!_transport.IsClientAuthenticated)
                        {
                            continue;
                        }

                        if (capture.TryPollIndependentCursor(out IndependentCursorState? cState, out IndependentCursorShape? cShape))
                        {
                            if (cShape is not null)
                            {
                                _transport.EnqueueCursorShape(cShape);
                            }

                            if (cState is not null)
                            {
                                _transport.EnqueueCursorState(cState);
                                Interlocked.Increment(ref windowCursorUpdates);
                            }
                        }
                    }
                }
                catch (OperationCanceledException)
                {
                }
                catch (Exception ex)
                {
                    CrashDiagnosticsService.RecordException("CursorWorkerThread", ex);
                }
                finally
                {
                    if (hTimer != IntPtr.Zero) CloseHandle(hTimer);
                }
            }, CancellationToken.None)
            : Task.CompletedTask;

        // 2. LUỒNG CAPTURE ĐỘC LẬP (Không bị chặn bởi thời gian Encode hay USB!)
        // - Đối với DXGI Desktop Duplication: bản thân DWM phần cứng đã đồng bộ theo VSync màn hình (60 Hz);
        //   gọi AcquireNextFrame(16ms) sẽ đánh thức luồng NGAY LẬP TỨC (< 0.2 ms) khi desktop có frame mới và ngủ 0% CPU khi desktop tĩnh!
        // - Đối với nguồn tự sinh không có VSync (SyntheticTestPattern / Win32WindowCapture): điều nhịp đúng theo targetFps bằng High-Res Timer.
        bool isSelfPacedSource = source.Kind is DisplaySourceKind.SyntheticTestPattern or DisplaySourceKind.SyntheticTestWindow;
        Task captureTask = Task.Run(() =>
        {
            IntPtr hCapTimer = isSelfPacedSource ? CreateHighResWaitableTimer() : IntPtr.Zero;
            try
            {
                long capIntervalTicks = Stopwatch.Frequency / targetFps;
                long nextCapTick = Stopwatch.GetTimestamp();

                while (!workerCt.IsCancellationRequested)
                {
                    if (isSelfPacedSource)
                    {
                        WaitUntilMonotonicDeadline(hCapTimer, nextCapTick, workerCt);
                        long now = Stopwatch.GetTimestamp();
                        nextCapTick += capIntervalTicks;
                        if (now - nextCapTick > capIntervalTicks * 2)
                        {
                            nextCapTick = now + capIntervalTicks;
                        }
                    }

                    if (!_transport.IsClientAuthenticated)
                    {
                        WaitMillisecondsHighRes(hCapTimer, 20, workerCt);
                        continue;
                    }

                    int waitTimeoutMs = isSelfPacedSource ? 4 : 16;
                    if (capture.TryCaptureNextFrame(waitTimeoutMs, out CapturedBgraFrame? captured) && captured is not null)
                    {
                        if (Interlocked.Increment(ref windowCapturedCount) == 1 && Volatile.Read(ref lastKnownFrame) is null)
                        {
                            CrashDiagnosticsService.RecordStage(
                                11,
                                "FirstFrameAcquired",
                                $"Size={captured.Width}x{captured.Height}, RowPitch={captured.RowPitch}, CaptureMs={captured.CaptureDurationMs:0.00}, GpuTex=0x{captured.GpuTexturePtr:X}");
                        }

                        Interlocked.Add(ref windowCaptureUsSum, (long)(captured.CaptureDurationMs * 1000.0));
                        Volatile.Write(ref lastKnownFrame, captured);

                        CapturedBgraFrame? overwritten = Interlocked.Exchange(ref latestPendingFrame, captured);
                        if (overwritten is not null)
                        {
                            // Latest-Frame-Wins: hủy khung raw cũ chưa kịp encode để luôn mã hóa khung hình mới nhất vừa vẽ xong!
                            Interlocked.Increment(ref droppedStaleRawFrames);
                        }

                        frameReadyEvent.Set();
                    }
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                StreamTerminationLogger.RecordFirstFailure("CaptureWorkerThread", ex.Message, ex, ex.Data["DxgiHr"] as int?);
                CrashDiagnosticsService.RecordException("CaptureWorkerThread", ex);
                fatalWorkerError = ex;
                linkedCts.Cancel();
                frameReadyEvent.Set();
            }
            finally
            {
                if (hCapTimer != IntPtr.Zero) CloseHandle(hCapTimer);
            }
        }, CancellationToken.None);

        // 3. LUỒNG ENCODE & PACING (Thức dậy tức thì khi có frameReadyEvent, không bao giờ dùng Thread.Sleep(1) gây trễ 15.6 ms!)
        IntPtr hEncTimer = CreateHighResWaitableTimer();
        try
        {
            long minFrameIntervalTicks = Stopwatch.Frequency / targetFps;
            long nextEncodeAllowedTick = Stopwatch.GetTimestamp();
            long lastEncodedTick = 0;

            bool codecConfigSent = encoder.GetCachedSpsPpsAnnexB() is { Length: > 0 };
            byte[]? lastSentCsd = encoder.GetCachedSpsPpsAnnexB();

            ulong totalFramesSent = 0;
            ulong encodeFrameSeq = 0;
            long keyframesSent = 0;
            long droppedTransportBackpressure = 0;
            int lastFrameBytes = 0;
            int startupIdrRetryCount = 0;
            int pendingPostMotionRefinementFrames = 0;
            long startupPhaseStartTick = Stopwatch.GetTimestamp();

            var statsWatch = Stopwatch.StartNew();
            int windowEncodedCount = 0;
            int windowSentCount = 0;
            long windowSentBytes = 0;
            double windowEncodeMsSum = 0;
            double windowScaleConvertMsSum = 0;
            var windowOutputIntervalsMs = new List<double>(64);
            long prevOutputSentTick = 0;

            WaitHandle[] wakeHandles = [frameReadyEvent, workerCt.WaitHandle];

            while (!workerCt.IsCancellationRequested)
            {
                // Chờ khung hình mới từ Capture:
                // - Trong giai đoạn đảm bảo khung hình đầu tiên (_awaitingAndroidFirstFrameAck == 1, tối đa 5 giây / 10 lần thử):
                //   KHÔNG đi vào ngủ Adaptive Idle 250-450 ms để đảm bảo Android nhận ngay IDR đầu tiên trong < 1 giây dù desktop đứng yên!
                // - Chế độ Adaptive sau khi đã có khung hình đầu tiên: chờ tối đa 250 ms khi màn hình tĩnh (0% CPU, thức dậy < 0.1 ms khi có frame mới).
                // - Chế độ Fixed FPS: chờ đúng khoảng thời gian còn lại tới mốc 16.67 ms kế tiếp rồi lặp lại lastKnownFrame nếu desktop đứng yên.
                double startupElapsedSec = ((Stopwatch.GetTimestamp() - startupPhaseStartTick) * 1.0) / Stopwatch.Frequency;
                bool inReliableFirstFrameWindow =
                    Volatile.Read(ref _awaitingAndroidFirstFrameAck) == 1 &&
                    startupElapsedSec < 5.0 &&
                    startupIdrRetryCount < 10;

                int eventWaitMs = pacingMode == FramePacingMode.Fixed
                    ? Math.Max(1, (int)Math.Ceiling(((nextEncodeAllowedTick - Stopwatch.GetTimestamp()) * 1000.0) / Stopwatch.Frequency))
                    : (inReliableFirstFrameWindow ? 120 : (pendingPostMotionRefinementFrames > 0 ? 38 : 250));

                if (Volatile.Read(ref latestPendingFrame) is null && !_keyframeRequested && !_resendStreamHeadersRequested)
                {
                    if (pacingMode == FramePacingMode.Fixed)
                    {
                        WaitUntilMonotonicDeadlineOrSignal(hEncTimer, frameReadyEvent, nextEncodeAllowedTick, workerCt);
                    }
                    else
                    {
                        WaitHandle.WaitAny(wakeHandles, Math.Clamp(eventWaitMs, 1, 250));
                    }
                }

                if (workerCt.IsCancellationRequested)
                {
                    break;
                }

                // Điều nhịp tuyệt đối theo Monotonic Deadline để không gửi vượt quá targetFps (tránh nghẽn decoder tablet)
                long nowTick = Stopwatch.GetTimestamp();
                if (nowTick < nextEncodeAllowedTick)
                {
                    WaitUntilMonotonicDeadline(hEncTimer, nextEncodeAllowedTick, workerCt);
                    nowTick = Stopwatch.GetTimestamp();
                }

                if (!_transport.IsClientAuthenticated)
                {
                    WaitMillisecondsHighRes(hEncTimer, 20, workerCt);
                    continue;
                }

                if (_resendStreamHeadersRequested)
                {
                    _resendStreamHeadersRequested = false;
                    codecConfigSent = false;
                    startupIdrRetryCount = 0;
                    startupPhaseStartTick = Stopwatch.GetTimestamp();
                    SendStreamHeadersToClientAsync(generation, encoder, source, capture.SourceWidth, capture.SourceHeight, workerCt).GetAwaiter().GetResult();
                    if (encoder.GetCachedSpsPpsAnnexB() is { Length: > 0 } csdAfterReconnect)
                    {
                        _transport.SendCodecConfigAsync(generation, csdAfterReconnect, 0, workerCt).GetAwaiter().GetResult();
                        codecConfigSent = true;
                        lastSentCsd = csdAfterReconnect;
                    }
                }

                // Cổng Backpressure trước khi encode: nếu socket USB đã có >= 2 gói đang chờ ghi, nhường 1.5 ms cho socket xả bớt,
                // giữ nguyên latestPendingFrame (hoặc để Capture ghi đè bằng frame mới hơn) để không làm hỏng chuỗi P-frame!
                if (_transport.PendingVideoQueueDepth >= 2)
                {
                    droppedTransportBackpressure++;
                    WaitMillisecondsHighRes(hEncTimer, 1.5, workerCt);
                    PublishStatsIfDue();
                    continue;
                }

                CapturedBgraFrame? frameToEncode = Interlocked.Exchange(ref latestPendingFrame, null);
                bool forceIdr = _keyframeRequested;

                if (frameToEncode is not null)
                {
                    // Vừa có khung chuyển động desktop mới -> đặt lịch 2 khung P-frame làm nét hậu chuyển động (Post-Motion Quality Settling)
                    // ngay khi người dùng ngừng cuộn trang để xóa sạch khối QP thô mà KHÔNG cần phát lại IDR tốn băng thông!
                    pendingPostMotionRefinementFrames = 2;
                }
                else
                {
                    CapturedBgraFrame? fallbackLast = Volatile.Read(ref lastKnownFrame);
                    double sinceLastEncodeMs = lastEncodedTick == 0
                        ? 9999.0
                        : ((Stopwatch.GetTimestamp() - lastEncodedTick) * 1000.0) / Stopwatch.Frequency;

                    bool startupNeedsIdrRetry =
                        fallbackLast is not null &&
                        inReliableFirstFrameWindow &&
                        sinceLastEncodeMs >= 160.0;

                    if (startupNeedsIdrRetry)
                    {
                        forceIdr = true;
                        startupIdrRetryCount++;
                    }

                    bool emitPostMotionSettle =
                        fallbackLast is not null &&
                        !forceIdr &&
                        pacingMode == FramePacingMode.Adaptive &&
                        pendingPostMotionRefinementFrames > 0 &&
                        sinceLastEncodeMs >= 36.0;

                    if (emitPostMotionSettle)
                    {
                        pendingPostMotionRefinementFrames--;
                    }

                    bool shouldEmitIdleFrame = fallbackLast is not null && (
                        forceIdr ||
                        emitPostMotionSettle ||
                        pacingMode == FramePacingMode.Fixed ||
                        sinceLastEncodeMs >= 450.0);

                    if (!shouldEmitIdleFrame)
                    {
                        PublishStatsIfDue();
                        continue;
                    }

                    frameToEncode = new CapturedBgraFrame
                    {
                        Buffer = fallbackLast!.Buffer,
                        Width = fallbackLast.Width,
                        Height = fallbackLast.Height,
                        RowPitch = fallbackLast.RowPitch,
                        TimestampUs = fallbackLast.TimestampUs + (long)(sinceLastEncodeMs * 1000.0),
                        FrameIndex = fallbackLast.FrameIndex,
                        CaptureDurationMs = 0,
                        IsDuplicateIdleFrame = true,
                        GpuDevicePtr = fallbackLast.GpuDevicePtr,
                        GpuTexturePtr = fallbackLast.GpuTexturePtr,
                        HasDesktopPixelUpdate = false
                    };
                }

                // Cập nhật deadline nhịp tiếp theo dựa trên đồng hồ đơn điệu (không bao giờ cộng dồn thời gian xử lý!)
                long encodeStartTick = Stopwatch.GetTimestamp();
                if (encodeStartTick - nextEncodeAllowedTick > minFrameIntervalTicks * 2)
                {
                    // Vừa tỉnh dậy từ trạng thái Desktop Idle -> phát ngay lập tức và đặt mốc mới từ hiện tại!
                    nextEncodeAllowedTick = encodeStartTick + minFrameIntervalTicks;
                }
                else
                {
                    nextEncodeAllowedTick += minFrameIntervalTicks;
                }

                if (forceIdr)
                {
                    _keyframeRequested = false;
                }

                IReadOnlyList<EncodedH264AccessUnit> units = encoder.EncodeBgraFrame(frameToEncode, ++encodeFrameSeq, forceIdr);
                lastEncodedTick = Stopwatch.GetTimestamp();

                foreach (EncodedH264AccessUnit unit in units)
                {
                    windowEncodedCount++;
                    windowEncodeMsSum += unit.EncodeDurationMs;
                    windowScaleConvertMsSum += unit.ScaleConvertDurationMs;

                    byte[]? currentCsd = encoder.GetCachedSpsPpsAnnexB();
                    if (currentCsd is { Length: > 0 } && (!codecConfigSent || !ByteSpanEquals(lastSentCsd, currentCsd) || (unit.IsKeyframe && inReliableFirstFrameWindow)))
                    {
                        _transport.SendCodecConfigAsync(generation, currentCsd, unit.PresentationTimestampUs, workerCt).GetAwaiter().GetResult();
                        codecConfigSent = true;
                        lastSentCsd = currentCsd;
                    }

                    if (_transport.TryEnqueueVideoFrame(unit))
                    {
                        long sentTick = Stopwatch.GetTimestamp();
                        if (prevOutputSentTick != 0)
                        {
                            double intervalMs = ((sentTick - prevOutputSentTick) * 1000.0) / Stopwatch.Frequency;
                            if (intervalMs < 250.0) // Bỏ qua khoảng nghỉ tự nhiên của chế độ Adaptive Idle > 250ms khi tính jitter P95
                            {
                                windowOutputIntervalsMs.Add(intervalMs);
                            }
                        }

                        prevOutputSentTick = sentTick;
                        totalFramesSent++;
                        if (totalFramesSent == 1)
                        {
                            CrashDiagnosticsService.RecordStage(
                                15,
                                "FirstVideoPacketTransmitted",
                                $"Gen={generation}, Bytes={unit.Length}, Keyframe={unit.IsKeyframe}, PtsUs={unit.PresentationTimestampUs}");
                        }
                        else if (totalFramesSent == 30)
                        {
                            // Dự phòng xóa sentinel sau 30 frame liên tục nếu Android chưa kịp gửi bản tin thống kê định kỳ 1 giây
                            CrashDiagnosticsService.ClearStreamInitSentinel("30 video frames transmitted stably without fault");
                        }

                        if (unit.IsKeyframe)
                        {
                            keyframesSent++;
                        }

                        lastFrameBytes = unit.Length;
                        windowSentCount++;
                        windowSentBytes += unit.Length;
                    }
                    else
                    {
                        unit.ReturnBufferCallback?.Invoke();
                        droppedTransportBackpressure++;
                        encoder.RequestKeyframe();
                        _keyframeRequested = true;
                    }
                }

                PublishStatsIfDue();
            }

            void PublishStatsIfDue()
            {
                double elapsedSec = statsWatch.Elapsed.TotalSeconds;
                if (elapsedSec < 0.5)
                {
                    return;
                }

                long capCount = Interlocked.Exchange(ref windowCapturedCount, 0);
                long capUsSum = Interlocked.Exchange(ref windowCaptureUsSum, 0);
                long curCount = Interlocked.Exchange(ref windowCursorUpdates, 0);
                long staleRawDrops = Interlocked.Read(ref droppedStaleRawFrames);

                double capFps = capCount / elapsedSec;
                double encFps = windowEncodedCount / elapsedSec;
                double outFps = windowSentCount / elapsedSec;
                double avgCapMs = capCount > 0 ? (capUsSum / 1000.0) / capCount : 0.0;
                double avgEncMs = windowEncodedCount > 0 ? windowEncodeMsSum / windowEncodedCount : 0.0;
                double avgScaleMs = windowEncodedCount > 0 ? windowScaleConvertMsSum / windowEncodedCount : 0.0;
                double actualMbps = (windowSentBytes * 8.0) / (elapsedSec * 1_000_000.0);
                double cursorHz = curCount / elapsedSec;

                double p50 = 0, p95 = 0, p99 = 0;
                if (windowOutputIntervalsMs.Count >= 3)
                {
                    windowOutputIntervalsMs.Sort();
                    p50 = Percentile(windowOutputIntervalsMs, 0.50);
                    p95 = Percentile(windowOutputIntervalsMs, 0.95);
                    p99 = Percentile(windowOutputIntervalsMs, 0.99);
                }

                var snapshot = new HostStreamStatistics(
                    CaptureFps: Math.Round(capFps, 1),
                    EncoderFps: Math.Round(encFps, 1),
                    OutputFps: Math.Round(outFps, 1),
                    AverageCaptureMs: Math.Round(avgCapMs, 2),
                    AverageEncodeMs: Math.Round(avgEncMs, 2),
                    ActualBitrateMbps: Math.Round(actualMbps, 2),
                    LastFrameBytes: lastFrameBytes,
                    QueueDepth: _transport.PendingVideoQueueDepth,
                    DroppedPreEncodeFrames: staleRawDrops + droppedTransportBackpressure,
                    KeyframesSent: keyframesSent,
                    TotalFramesSent: (long)totalFramesSent,
                    TotalBytesSent: _transport.TotalBytesSent,
                    TotalBytesReceived: _transport.TotalBytesReceived,
                    ReconnectCount: _transport.ReconnectCount,
                    LastRttMs: _perfMonitor.LastPingRttMs,
                    CpuUsagePercent: _perfMonitor.CurrentProcessCpuPercent,
                    ProcessMemoryMb: _perfMonitor.CurrentProcessMemoryMb,
                    ActiveEncoderName: encoder.Name,
                    IsHardwareEncoder: encoder.IsHardwareAccelerated,
                    IsGpuPipelineActive: encoder.IsGpuSurfacePipelineActive,
                    AverageScaleConvertMs: Math.Round(avgScaleMs, 2),
                    FrameIntervalP50Ms: Math.Round(p50, 2),
                    FrameIntervalP95Ms: Math.Round(p95, 2),
                    FrameIntervalP99Ms: Math.Round(p99, 2),
                    CursorUpdatesPerSec: Math.Round(cursorHz, 1),
                    ActiveCursorMode: activeCursorModeName,
                    StaleRawOverwrites: staleRawDrops,
                    TransportBackpressureDrops: droppedTransportBackpressure,
                    EncoderDrops: 0);

                LatestStatistics = snapshot;
                StatisticsUpdated?.Invoke(this, snapshot);

                statsWatch.Restart();
                windowEncodedCount = 0;
                windowSentCount = 0;
                windowSentBytes = 0;
                windowEncodeMsSum = 0;
                windowScaleConvertMsSum = 0;
                windowOutputIntervalsMs.Clear();
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            CrashDiagnosticsService.RecordException("EncodeWorkerLoop", ex);
            fatalWorkerError = ex;
        }
        finally
        {
            _activeEncodeWakeEvent = null;
            if (hEncTimer != IntPtr.Zero) CloseHandle(hEncTimer);
            linkedCts.Cancel();
            frameReadyEvent.Set();
            try { Task.WaitAll([captureTask, cursorTask], 1000); } catch { }
        }

        if (fatalWorkerError is not null && !ct.IsCancellationRequested)
        {
            EmitLog($"Lỗi thực tế trong đường ống phát hình: {fatalWorkerError.Message}");
            StreamingFaulted?.Invoke(this, fatalWorkerError.Message);
        }
    }

    private static double Percentile(List<double> sorted, double p)
    {
        if (sorted.Count == 0) return 0;
        int idx = Math.Clamp((int)Math.Ceiling(sorted.Count * p) - 1, 0, sorted.Count - 1);
        return sorted[idx];
    }

    private static void DisableBackgroundTimerAndPowerThrottlingForCurrentProcess()
    {
        try
        {
            // PROCESS_POWER_THROTTLING_EXECUTION_SPEED (0x1) | PROCESS_POWER_THROTTLING_IGNORE_TIMER_RESOLUTION (0x4) = 0x5, StateMask = 0 (tắt throttling)
            var state = new PROCESS_POWER_THROTTLING_STATE
            {
                Version = 1,
                ControlMask = 0x5u,
                StateMask = 0x0u
            };
            SetProcessInformation(
                Process.GetCurrentProcess().Handle,
                4 /* ProcessPowerThrottling */,
                ref state,
                (uint)Marshal.SizeOf<PROCESS_POWER_THROTTLING_STATE>());
        }
        catch
        {
        }
    }

    private static IntPtr CreateHighResWaitableTimer()
    {
        IntPtr h = CreateWaitableTimerExW(IntPtr.Zero, null, CREATE_WAITABLE_TIMER_HIGH_RESOLUTION, TIMER_ALL_ACCESS);
        if (h == IntPtr.Zero)
        {
            h = CreateWaitableTimerExW(IntPtr.Zero, null, 0, TIMER_ALL_ACCESS);
        }

        return h;
    }

    private static void WaitUntilMonotonicDeadline(IntPtr hWaitableTimer, long targetStopwatchTick, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            long remainingTicks = targetStopwatchTick - Stopwatch.GetTimestamp();
            if (remainingTicks <= 0)
            {
                return;
            }

            double remainingMs = (remainingTicks * 1000.0) / Stopwatch.Frequency;
            if (remainingMs > 0.75 && hWaitableTimer != IntPtr.Zero)
            {
                // Ngủ thật bằng High-Resolution Waitable Timer (0% đốt CPU!) và chỉ SpinWait tinh 0.30 ms cuối
                long dueHns = -(long)((remainingMs - 0.30) * 10_000.0);
                if (dueHns < -1000 && SetWaitableTimer(hWaitableTimer, ref dueHns, 0, IntPtr.Zero, IntPtr.Zero, false))
                {
                    WaitForSingleObject(hWaitableTimer, (uint)Math.Ceiling(remainingMs + 2.0));
                    continue;
                }
            }

            Thread.SpinWait(32);
        }
    }

    private static void WaitUntilMonotonicDeadlineOrSignal(
        IntPtr hWaitableTimer,
        AutoResetEvent signal,
        long targetStopwatchTick,
        CancellationToken ct)
    {
        long remainingTicks = targetStopwatchTick - Stopwatch.GetTimestamp();
        if (remainingTicks <= 0)
        {
            return;
        }

        double remainingMs = (remainingTicks * 1000.0) / Stopwatch.Frequency;
        if (remainingMs <= 0.5 || hWaitableTimer == IntPtr.Zero)
        {
            return;
        }

        long dueHns = -(long)(remainingMs * 10_000.0);
        if (SetWaitableTimer(hWaitableTimer, ref dueHns, 0, IntPtr.Zero, IntPtr.Zero, false))
        {
            IntPtr[] handles = [signal.SafeWaitHandle.DangerousGetHandle(), hWaitableTimer, ct.WaitHandle.SafeWaitHandle.DangerousGetHandle()];
            WaitForMultipleObjects((uint)handles.Length, handles, false, (uint)Math.Ceiling(remainingMs + 5.0));
        }
    }

    private static void WaitMillisecondsHighRes(IntPtr hWaitableTimer, double delayMs, CancellationToken ct)
    {
        if (delayMs <= 0 || ct.IsCancellationRequested)
        {
            return;
        }

        long targetTick = Stopwatch.GetTimestamp() + (long)((delayMs / 1000.0) * Stopwatch.Frequency);
        WaitUntilMonotonicDeadline(hWaitableTimer, targetTick, ct);
    }

    private static bool ByteSpanEquals(byte[]? a, byte[]? b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a is null || b is null || a.Length != b.Length) return false;
        return a.AsSpan().SequenceEqual(b.AsSpan());
    }

    private void EmitLog(string message) => LogEmitted?.Invoke(this, message);

    public async ValueTask DisposeAsync()
    {
        _transport.KeyframeRequestedByClient -= OnClientRequestedKeyframe;
        _transport.StateChanged -= OnTransportStateChanged;
        _transport.ClientStatsReceived -= OnClientStatsReceived;
        await StopStreamingAsync("Application disposing").ConfigureAwait(false);
        _lifecycleLock.Dispose();
    }

    #region Kernel32 High-Resolution Waitable Timer, Process QoS & MMCSS Interop

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_POWER_THROTTLING_STATE
    {
        public uint Version;
        public uint ControlMask;
        public uint StateMask;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetProcessInformation(
        IntPtr hProcess,
        int processInformationClass,
        ref PROCESS_POWER_THROTTLING_STATE processInformation,
        uint processInformationSize);

    [DllImport("avrt.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr AvSetMmThreadCharacteristicsW(string taskName, out uint taskIndex);

    [DllImport("avrt.dll")]
    private static extern bool AvRevertMmThreadCharacteristics(IntPtr avrtHandle);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWaitableTimerExW(IntPtr lpTimerAttributes, string? lpTimerName, uint dwFlags, uint dwDesiredAccess);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetWaitableTimer(IntPtr hTimer, ref long pDueTime, int lPeriod, IntPtr pfnCompletionRoutine, IntPtr lpArgToCompletionRoutine, bool fResume);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(IntPtr hHandle, uint dwMilliseconds);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForMultipleObjects(uint nCount, [In] IntPtr[] lpHandles, bool bWaitAll, uint dwMilliseconds);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    #endregion
}

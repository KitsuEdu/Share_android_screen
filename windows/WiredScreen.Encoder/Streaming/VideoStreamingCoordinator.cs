using System.Diagnostics;
using System.Runtime.Versioning;
using WiredScreen.Core.Abstractions;
using WiredScreen.Core.Models;
using WiredScreen.Core.Protocol;

namespace WiredScreen.Encoder.Streaming;

/// <summary>
/// Điều phối toàn bộ đường ống truyền hình ảnh thời gian thực:
/// Screen Capture -> Backpressure Pre-Encode Gate -> H.264 Hardware/Software Encoder -> Bounded USB Loopback Transport.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class VideoStreamingCoordinator : IAsyncDisposable
{
    private readonly ITransport _transport;
    private readonly IPerformanceMonitor _perfMonitor;
    private readonly SemaphoreSlim _lifecycleLock = new(1, 1);

    private CancellationTokenSource? _streamCts;
    private Task? _streamLoopTask;
    private IScreenCapture? _activeCapture;
    private IVideoEncoder? _activeEncoder;

    private ulong _streamGeneration;
    private volatile bool _keyframeRequested;
    private volatile bool _resendStreamHeadersRequested;

    public bool IsStreaming => _streamLoopTask is { IsCompleted: false };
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
    }

    private void OnClientRequestedKeyframe(object? sender, EventArgs e)
    {
        _keyframeRequested = true;
    }

    private void OnTransportStateChanged(object? sender, ConnectionState state)
    {
        if (state == ConnectionState.Connected && IsStreaming)
        {
            // Thiết bị vừa tự động Reconnect khi luồng phát vẫn đang mở -> đồng bộ lại cấu hình & IDR ngay
            _resendStreamHeadersRequested = true;
            _keyframeRequested = true;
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
        CancellationToken cancellationToken = default)
    {
        await StopStreamingAsync("Switching stream configuration").ConfigureAwait(false);

        await _lifecycleLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!_transport.IsClientAuthenticated)
            {
                throw new InvalidOperationException("Cần kết nối và xác thực USB với máy tính bảng Android trước khi bắt đầu phát hình.");
            }

            EmitLog($"Đang khởi tạo nguồn thu hình: {source.DisplayName}...");
            IScreenCapture capture = await Task.Run(captureFactory, cancellationToken).ConfigureAwait(false);

            IVideoEncoder encoder;
            try
            {
                encoder = await Task.Run(
                    () => MediaFoundationH264VideoEncoder.Create(targetWidth, targetHeight, fps, bitrateBps, preferredEncoderId),
                    cancellationToken).ConfigureAwait(false);
            }
            catch
            {
                capture.Dispose();
                throw;
            }

            _activeCapture = capture;
            _activeEncoder = encoder;
            ulong generation = ++_streamGeneration;

            string accelLabel = encoder.IsHardwareAccelerated ? "Hardware Encoder" : "Software Fallback Encoder";
            EmitLog($"Đã khởi tạo bộ mã hóa thực tế: {encoder.Name} [{accelLabel}] | Đầu ra {encoder.TargetWidth}x{encoder.TargetHeight} (Bề mặt mã hóa {encoder.CodedWidth}x{encoder.CodedHeight}) @ {encoder.Fps} FPS, {encoder.BitrateBps / 1_000_000.0:0.#} Mbps.");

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
                SourceName: source.DisplayName);

            await SendStreamHeadersToClientAsync(generation, encoder, source, cancellationToken).ConfigureAwait(false);

            _keyframeRequested = true;
            _resendStreamHeadersRequested = false;
            _streamCts = new CancellationTokenSource();

            _streamLoopTask = Task.Run(() => RunStreamingPipelineLoopAsync(generation, source, capture, encoder, _streamCts.Token));
            StreamingStateChanged?.Invoke(this, true);
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    public async Task StopStreamingAsync(string reason = "Người dùng dừng phát hình")
    {
        await _lifecycleLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_streamCts is not null)
            {
                await _streamCts.CancelAsync().ConfigureAwait(false);
            }

            if (_streamLoopTask is not null)
            {
                try
                {
                    await _streamLoopTask.ConfigureAwait(false);
                }
                catch
                {
                }

                _streamLoopTask = null;
            }

            _streamCts?.Dispose();
            _streamCts = null;

            _transport.ClearVideoQueue();

            if (_transport.IsClientAuthenticated && ActiveConfiguration is not null)
            {
                try
                {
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
            SourceName: source.DisplayName);

        await _transport.SendControlMessageAsync(WireMessageType.StreamConfig, cfg, ct).ConfigureAwait(false);
        await _transport.SendControlMessageAsync(WireMessageType.StreamStart, new StreamStartPayload(_transport.CurrentSessionId, generation), ct).ConfigureAwait(false);

        byte[]? initialCsd = encoder.GetCachedSpsPpsAnnexB();
        if (initialCsd is { Length: > 0 })
        {
            await _transport.SendCodecConfigAsync(generation, initialCsd, 0, ct).ConfigureAwait(false);
        }
    }

    private async Task RunStreamingPipelineLoopAsync(
        ulong generation,
        DisplaySourceDescriptor source,
        IScreenCapture capture,
        IVideoEncoder encoder,
        CancellationToken ct)
    {
        int targetFps = Math.Max(1, encoder.Fps);
        long frameIntervalTicks = Stopwatch.Frequency / targetFps;
        long nextFrameTick = Stopwatch.GetTimestamp();

        bool codecConfigSent = encoder.GetCachedSpsPpsAnnexB() is { Length: > 0 };
        byte[]? lastSentCsd = encoder.GetCachedSpsPpsAnnexB();

        CapturedBgraFrame? lastCapturedFrame = null;
        long lastEncodedTimestampTicks = 0;

        ulong totalFramesSent = 0;
        long keyframesSent = 0;
        long droppedPreEncode = 0;
        int lastFrameBytes = 0;

        // Cửa sổ thống kê trượt mỗi ~500 ms
        var statsWatch = Stopwatch.StartNew();
        int windowCapturedCount = 0;
        int windowEncodedCount = 0;
        int windowSentCount = 0;
        long windowSentBytes = 0;
        double windowCaptureMsSum = 0;
        double windowEncodeMsSum = 0;

        ulong encodeFrameSeq = 0;

        try
        {
            while (!ct.IsCancellationRequested)
            {
                long nowTick = Stopwatch.GetTimestamp();
                if (nowTick < nextFrameTick)
                {
                    double waitMs = ((nextFrameTick - nowTick) * 1000.0) / Stopwatch.Frequency;
                    // Windows mặc định có độ phân giải timer hệ thống ~15.625 ms:
                    // chỉ gọi Task.Delay khi thời gian chờ lớn hơn 17 ms (ví dụ chế độ 15/30 FPS);
                    // ở khoảng ngắn < 17 ms (chế độ 60 FPS), dùng Thread.Sleep(1)/Yield kết hợp SpinWait ở 1.5 ms cuối để đạt đúng 60 FPS mà vẫn tốn rất ít CPU.
                    if (waitMs > 17.5)
                    {
                        await Task.Delay((int)(waitMs - 15.0), ct).ConfigureAwait(false);
                    }
                    else if (waitMs > 2.0)
                    {
                        Thread.Sleep(1);
                    }
                    else
                    {
                        Thread.SpinWait(64);
                    }

                    continue;
                }

                nextFrameTick += frameIntervalTicks;
                if (nowTick - nextFrameTick > frameIntervalTicks * 3)
                {
                    // Tránh chạy bù dồn dập (burst catch-up) gây nghẽn USB sau khi hệ điều hành tạm trễ nhịp
                    nextFrameTick = nowTick + frameIntervalTicks;
                }

                if (!_transport.IsClientAuthenticated)
                {
                    await Task.Delay(50, ct).ConfigureAwait(false);
                    continue;
                }

                if (_resendStreamHeadersRequested)
                {
                    _resendStreamHeadersRequested = false;
                    codecConfigSent = false;
                    await SendStreamHeadersToClientAsync(generation, encoder, source, ct).ConfigureAwait(false);
                    if (encoder.GetCachedSpsPpsAnnexB() is { Length: > 0 } csdAfterReconnect)
                    {
                        await _transport.SendCodecConfigAsync(generation, csdAfterReconnect, 0, ct).ConfigureAwait(false);
                        codecConfigSent = true;
                        lastSentCsd = csdAfterReconnect;
                    }
                }

                // BACKPRESSURE TRƯỚC ENCODE:
                // Nếu hàng đợi truyền USB đã có >= 2 gói đang chờ gửi, chủ động bỏ qua lượt thu/mã hóa mới
                // để không làm vỡ chuỗi tham chiếu P-frame của H.264 và không tích lũy độ trễ.
                if (_transport.PendingVideoQueueDepth >= 2)
                {
                    droppedPreEncode++;
                    PublishStatsIfDue();
                    continue;
                }

                int captureTimeoutMs = Math.Clamp(1000 / targetFps, 8, 35);
                bool hasNewFrame = capture.TryCaptureNextFrame(captureTimeoutMs, out CapturedBgraFrame? captured);

                bool forceIdr = _keyframeRequested;
                if (hasNewFrame && captured is not null)
                {
                    lastCapturedFrame = captured;
                    windowCapturedCount++;
                    windowCaptureMsSum += captured.CaptureDurationMs;
                }
                else
                {
                    // Màn hình hoàn toàn tĩnh (DXGI_ERROR_WAIT_TIMEOUT):
                    // Không mã hóa lặp lại vô ích ở 60 FPS; chỉ gửi 1 khung giữ nhịp mỗi ~450 ms hoặc khi Client vừa xin IDR
                    double sinceLastEncodeMs = ((Stopwatch.GetTimestamp() - lastEncodedTimestampTicks) * 1000.0) / Stopwatch.Frequency;
                    if (lastCapturedFrame is not null && (forceIdr || sinceLastEncodeMs >= 450.0))
                    {
                        captured = new CapturedBgraFrame
                        {
                            Buffer = lastCapturedFrame.Buffer,
                            Width = lastCapturedFrame.Width,
                            Height = lastCapturedFrame.Height,
                            RowPitch = lastCapturedFrame.RowPitch,
                            TimestampUs = lastCapturedFrame.TimestampUs + (long)(sinceLastEncodeMs * 1000.0),
                            FrameIndex = lastCapturedFrame.FrameIndex,
                            CaptureDurationMs = 0,
                            IsDuplicateIdleFrame = true
                        };
                    }
                    else
                    {
                        PublishStatsIfDue();
                        continue;
                    }
                }

                if (forceIdr)
                {
                    _keyframeRequested = false;
                }

                IReadOnlyList<EncodedH264AccessUnit> units = encoder.EncodeBgraFrame(captured!, ++encodeFrameSeq, forceIdr);
                lastEncodedTimestampTicks = Stopwatch.GetTimestamp();

                foreach (EncodedH264AccessUnit unit in units)
                {
                    windowEncodedCount++;
                    windowEncodeMsSum += unit.EncodeDurationMs;

                    byte[]? currentCsd = encoder.GetCachedSpsPpsAnnexB();
                    if (currentCsd is { Length: > 0 } && (!codecConfigSent || !ByteSpanEquals(lastSentCsd, currentCsd)))
                    {
                        await _transport.SendCodecConfigAsync(generation, currentCsd, unit.PresentationTimestampUs, ct).ConfigureAwait(false);
                        codecConfigSent = true;
                        lastSentCsd = currentCsd;
                    }

                    if (_transport.TryEnqueueVideoFrame(unit))
                    {
                        totalFramesSent++;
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
                        // Nếu một gói đã encode không vào được hàng đợi, bắt buộc yêu cầu IDR ở frame kế tiếp để giữ toàn vẹn giải mã
                        droppedPreEncode++;
                        encoder.RequestKeyframe();
                        _keyframeRequested = true;
                    }
                }

                PublishStatsIfDue();
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            EmitLog($"Lỗi thực tế trong vòng lặp phát hình: {ex.Message}");
            StreamingFaulted?.Invoke(this, ex.Message);
        }

        void PublishStatsIfDue()
        {
            double elapsedSec = statsWatch.Elapsed.TotalSeconds;
            if (elapsedSec < 0.5)
            {
                return;
            }

            double capFps = windowCapturedCount / elapsedSec;
            double encFps = windowEncodedCount / elapsedSec;
            double outFps = windowSentCount / elapsedSec;
            double avgCapMs = windowCapturedCount > 0 ? windowCaptureMsSum / windowCapturedCount : 0.0;
            double avgEncMs = windowEncodedCount > 0 ? windowEncodeMsSum / windowEncodedCount : 0.0;
            double actualMbps = (windowSentBytes * 8.0) / (elapsedSec * 1_000_000.0);

            var snapshot = new HostStreamStatistics(
                CaptureFps: Math.Round(capFps, 1),
                EncoderFps: Math.Round(encFps, 1),
                OutputFps: Math.Round(outFps, 1),
                AverageCaptureMs: Math.Round(avgCapMs, 2),
                AverageEncodeMs: Math.Round(avgEncMs, 2),
                ActualBitrateMbps: Math.Round(actualMbps, 2),
                LastFrameBytes: lastFrameBytes,
                QueueDepth: _transport.PendingVideoQueueDepth,
                DroppedPreEncodeFrames: droppedPreEncode,
                KeyframesSent: keyframesSent,
                TotalFramesSent: (long)totalFramesSent,
                TotalBytesSent: _transport.TotalBytesSent,
                TotalBytesReceived: _transport.TotalBytesReceived,
                ReconnectCount: _transport.ReconnectCount,
                LastRttMs: _perfMonitor.LastPingRttMs,
                CpuUsagePercent: _perfMonitor.CurrentProcessCpuPercent,
                ProcessMemoryMb: _perfMonitor.CurrentProcessMemoryMb,
                ActiveEncoderName: encoder.Name,
                IsHardwareEncoder: encoder.IsHardwareAccelerated);

            LatestStatistics = snapshot;
            StatisticsUpdated?.Invoke(this, snapshot);

            statsWatch.Restart();
            windowCapturedCount = 0;
            windowEncodedCount = 0;
            windowSentCount = 0;
            windowSentBytes = 0;
            windowCaptureMsSum = 0;
            windowEncodeMsSum = 0;
        }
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
        await StopStreamingAsync("Application disposing").ConfigureAwait(false);
        _lifecycleLock.Dispose();
    }
}

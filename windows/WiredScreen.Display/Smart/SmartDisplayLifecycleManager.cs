using System.Diagnostics;

namespace WiredScreen.Display.Smart;

/// <summary>
/// State Machine an toàn điều phối vòng đời DisplayPort Dummy Plug (Task 08 — v0.8.0):
/// - Mặc định chỉ đọc và Dry Run (<c>SDC_VALIDATE</c>).
/// - Bảo vệ tuyệt đối màn hình chính và các màn hình vật lý khác.
/// - Tự động lưu pre-session snapshot + crash recovery marker trước khi Apply.
/// - Tự động xác minh sau Apply và rollback nếu có sai lệch.
/// - Quản lý grace period 15 giây khi mất kết nối USB (hủy ngay nếu reconnect kịp thời).
/// </summary>
public sealed class SmartDisplayLifecycleManager : IDisposable
{
    private readonly IDisplayConfigurationBackend _backend;
    private readonly DisplayIdentityService _identityService;
    private readonly SmartSnapshotAndRecoveryService _snapshotService;
    private readonly SemaphoreSlim _opLock = new(1, 1);

    private CancellationTokenSource? _gracePeriodCts;
    private SmartDisplaySnapshot? _activePreSessionSnapshot;
    private string? _activeTargetMonitorPath;
    private bool _wiredScreenChangedDisplayInSession;
    private long _lastSelfDisplayChangeTick;

    public DisplayLifecycleState State { get; private set; } = DisplayLifecycleState.Idle;
    public bool DidModifyTopologyInCurrentSession => _wiredScreenChangedDisplayInSession;

    public event EventHandler<DisplayLifecycleState>? StateChanged;
    public event EventHandler<string>? LogEmitted;

    public SmartDisplayLifecycleManager(
        IDisplayConfigurationBackend backend,
        DisplayIdentityService identityService,
        SmartSnapshotAndRecoveryService snapshotService)
    {
        _backend = backend;
        _identityService = identityService;
        _snapshotService = snapshotService;
    }

    public bool IsLikelySelfTriggeredDisplayChange(TimeSpan? window = null)
    {
        long last = Interlocked.Read(ref _lastSelfDisplayChangeTick);
        if (last == 0) return false;
        double elapsedSec = (Stopwatch.GetTimestamp() - last) / (double)Stopwatch.Frequency;
        return elapsedSec <= (window ?? TimeSpan.FromSeconds(2.5)).TotalSeconds;
    }

    public DisplayIdentityMatchResult ResolveBoundDisplay(out IReadOnlyList<ManagedDisplayInfo> allDisplays)
    {
        allDisplays = _backend.QueryAllDisplays();
        DisplayIdentityBinding? binding = _identityService.LoadBinding();
        return DisplayIdentityService.MatchBoundDisplay(binding, allDisplays);
    }

    /// <summary>
    /// Lập kế hoạch kích hoạt / tắt Dummy Plug ở chế độ chỉ đọc + gọi <c>SDC_VALIDATE</c> (Dry Run).
    /// KHÔNG thay đổi cấu hình Windows thực tế.
    /// </summary>
    public DisplayActivationPlan BuildActivationPlan(
        bool enableTarget,
        TabletProfile? profile = null,
        DisplayPositionPreset? positionOverride = null)
    {
        var warnings = new List<string>();
        var errors = new List<string>();
        var diffs = new List<DisplayDiffEntry>();

        DisplayIdentityMatchResult match = ResolveBoundDisplay(out IReadOnlyList<ManagedDisplayInfo> allDisplays);
        if (!match.IsSafeForAutomation || match.MatchedDisplay is null)
        {
            errors.Add(match.Reason);
            return new DisplayActivationPlan(false, false, 0, match.Reason, diffs, null, warnings, errors);
        }

        ManagedDisplayInfo target = match.MatchedDisplay;
        if (target.IsPrimary)
        {
            string msg = $"CHẶN AN TOÀN: '{target.FriendlyName}' đang là Primary Monitor.";
            errors.Add(msg);
            return new DisplayActivationPlan(false, false, 5, msg, diffs, null, warnings, errors);
        }

        int desiredW = profile?.Display.PreferredWindowsWidth is > 0
            ? profile.Display.PreferredWindowsWidth
            : (target.Width > 0 ? target.Width : Math.Max(1280, target.NativeWidth));
        int desiredH = profile?.Display.PreferredWindowsHeight is > 0
            ? profile.Display.PreferredWindowsHeight
            : (target.Height > 0 ? target.Height : Math.Max(800, target.NativeHeight));
        double desiredHz = profile?.Display.PreferredRefreshRateHz is > 0
            ? profile.Display.PreferredRefreshRateHz
            : (target.RefreshRateHz > 0 ? target.RefreshRateHz : 60.0);

        IReadOnlyList<DisplayModeInfo> supported = _backend.QuerySupportedModes(target);
        DisplayModeFallbackResult modeChoice = DeviceProfileStore.SelectBestSupportedMode(desiredW, desiredH, desiredHz, supported);
        if (!modeChoice.IsExactMatch && enableTarget)
        {
            warnings.Add(modeChoice.Message);
        }

        ManagedDisplayInfo? refDisplay = allDisplays.FirstOrDefault(d => d.IsPrimary && d.ConnectionState == DisplayConnectionState.Active)
            ?? allDisplays.FirstOrDefault(d => d.ConnectionState == DisplayConnectionState.Active && d.MonitorDevicePath != target.MonitorDevicePath);

        int targetX = target.PositionX;
        int targetY = target.PositionY;
        if (enableTarget && refDisplay is not null)
        {
            var otherActive = allDisplays
                .Where(d => d.ConnectionState == DisplayConnectionState.Active &&
                            !string.Equals(d.MonitorDevicePath, target.MonitorDevicePath, StringComparison.OrdinalIgnoreCase))
                .ToList();

            DisplayPositionPreset preset = positionOverride ?? profile?.Display.PreferredPosition ?? DisplayPositionPreset.RememberCurrent;
            (targetX, targetY) = DisplayPositionCalculator.ComputeTargetPosition(
                preset,
                modeChoice.SelectedMode.Width,
                modeChoice.SelectedMode.Height,
                refDisplay,
                otherActive,
                rememberedX: target.ConnectionState == DisplayConnectionState.Active ? target.PositionX : _identityService.LoadBinding()?.LastKnownPositionX,
                rememberedY: target.ConnectionState == DisplayConnectionState.Active ? target.PositionY : _identityService.LoadBinding()?.LastKnownPositionY);
        }

        foreach (ManagedDisplayInfo d in allDisplays.Where(x => x.ConnectionState == DisplayConnectionState.Active ||
                                                                string.Equals(x.MonitorDevicePath, target.MonitorDevicePath, StringComparison.OrdinalIgnoreCase)))
        {
            bool isTarget = string.Equals(d.MonitorDevicePath, target.MonitorDevicePath, StringComparison.OrdinalIgnoreCase);
            if (!isTarget)
            {
                string unchanged = $"{d.Width}x{d.Height} @ {d.RefreshRateHz:0.#}Hz ({d.PositionX},{d.PositionY})";
                diffs.Add(new DisplayDiffEntry(
                    d.IsPrimary ? $"Màn hình chính ({d.ShortGdiName})" : $"Màn hình phụ ({d.ShortGdiName})",
                    d.ShortGdiName,
                    d.IsPrimary,
                    false,
                    unchanged,
                    "Không thay đổi",
                    false));
            }
            else
            {
                string before = d.ConnectionState == DisplayConnectionState.Active
                    ? $"Active {d.Width}x{d.Height} @ {d.RefreshRateHz:0.#}Hz ({d.PositionX},{d.PositionY})"
                    : "Inactive";
                string after = enableTarget
                    ? $"Active {modeChoice.SelectedMode.Width}x{modeChoice.SelectedMode.Height} @ {modeChoice.SelectedMode.RefreshRateHz:0.#}Hz ({targetX},{targetY})"
                    : "Inactive (Tắt riêng Dummy Plug)";
                bool willChange = !string.Equals(before, after, StringComparison.OrdinalIgnoreCase);
                diffs.Add(new DisplayDiffEntry(
                    $"WiredScreen Dummy ({d.FriendlyName})",
                    d.ShortGdiName,
                    false,
                    true,
                    before,
                    willChange ? after : "Không thay đổi",
                    willChange));
            }
        }

        var request = new DisplayTopologyChangeRequest(
            TargetDisplay: target,
            EnableTarget: enableTarget,
            TargetWidth: modeChoice.SelectedMode.Width,
            TargetHeight: modeChoice.SelectedMode.Height,
            TargetRefreshRateHz: modeChoice.SelectedMode.RefreshRateHz,
            TargetPositionX: targetX,
            TargetPositionY: targetY,
            CurrentDisplays: allDisplays);

        (bool valPassed, int valErr, string valMsg) = _backend.ValidateTopologyChange(request);
        if (!valPassed)
        {
            errors.Add(valMsg);
        }

        return new DisplayActivationPlan(
            CanProceed: valPassed && errors.Count == 0,
            ValidationPassed: valPassed,
            ValidationWin32Error: valErr,
            Summary: valPassed
                ? $"Validation: Passed ({valMsg})"
                : $"Validation: Failed ({valMsg})",
            Diffs: diffs,
            Request: request,
            Warnings: warnings,
            Errors: errors);
    }

    public async Task<DisplayTopologyOpResult> ActivateForStreamingAsync(
        TabletProfile profile,
        CancellationToken ct = default)
    {
        await _opLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            CancelPendingGracePeriodLocked();
            if (!profile.Lifecycle.AutoManageDisplay)
            {
                return new DisplayTopologyOpResult(true, 0, "AUTO_MANAGE_OFF", "Chế độ tự động quản lý màn hình đang tắt — giữ nguyên topology hiện tại.");
            }

            SetState(DisplayLifecycleState.PreFlightChecking);
            DisplayActivationPlan plan = BuildActivationPlan(enableTarget: true, profile);
            if (!plan.CanProceed || plan.Request is null)
            {
                SetState(DisplayLifecycleState.Faulted);
                return new DisplayTopologyOpResult(false, plan.ValidationWin32Error, "VALIDATION_FAILED", plan.Summary);
            }

            bool targetNeedsChange = plan.Diffs.Any(d => d.IsManagedTarget && d.WillChange);
            if (!targetNeedsChange)
            {
                _activeTargetMonitorPath = plan.Request.TargetDisplay.MonitorDevicePath;
                SetState(DisplayLifecycleState.Streaming);
                return new DisplayTopologyOpResult(true, 0, "ALREADY_ACTIVE", "Dummy Plug đã ở đúng trạng thái mong muốn.");
            }

            SetState(DisplayLifecycleState.Snapshotting);
            SmartDisplaySnapshot preSnap = _backend.CaptureSnapshot(DisplaySnapshotKind.PreSession, _snapshotService.MachineFingerprint);
            if (!_snapshotService.TrySaveSnapshotAtomic(preSnap, out string snapPath, out string snapMsg))
            {
                SetState(DisplayLifecycleState.Faulted);
                return new DisplayTopologyOpResult(false, -1, "SNAPSHOT_FAILED", snapMsg);
            }

            string targetFp = plan.Request.TargetDisplay.ComputeFingerprintSha256();
            _snapshotService.WriteCrashRecoveryMarker(snapPath, targetFp, "Streaming activation");
            _activePreSessionSnapshot = preSnap;
            _activeTargetMonitorPath = plan.Request.TargetDisplay.MonitorDevicePath;

            SetState(DisplayLifecycleState.Activating);
            Interlocked.Exchange(ref _lastSelfDisplayChangeTick, Stopwatch.GetTimestamp());
            (bool applyOk, int applyErr, string applyMsg) = _backend.ApplyTopologyChange(plan.Request);
            if (!applyOk)
            {
                _snapshotService.ClearCrashRecoveryMarker();
                _activePreSessionSnapshot = null;
                SetState(DisplayLifecycleState.Faulted);
                return new DisplayTopologyOpResult(false, applyErr, "APPLY_FAILED", applyMsg);
            }

            _wiredScreenChangedDisplayInSession = true;
            SetState(DisplayLifecycleState.StabilizingTopology);

            // Xác minh sau Apply: màn hình vật lý không bị thay đổi và Dummy Plug đã active
            IReadOnlyList<ManagedDisplayInfo> afterDisplays = _backend.QueryAllDisplays();
            var externalDiffs = SmartSnapshotAndRecoveryService.DetectExternalPhysicalChanges(preSnap, afterDisplays, targetFp);
            bool targetNowActive = afterDisplays.Any(d =>
                string.Equals(d.MonitorDevicePath, _activeTargetMonitorPath, StringComparison.OrdinalIgnoreCase) &&
                d.ConnectionState == DisplayConnectionState.Active);

            if (externalDiffs.Count > 0 || !targetNowActive)
            {
                string why = externalDiffs.Count > 0
                    ? $"Phát hiện thay đổi ngoài ý muốn trên màn hình vật lý: {string.Join("; ", externalDiffs)}"
                    : "Dummy Plug chưa chuyển sang trạng thái Active sau Apply.";
                return RollbackLocked(why);
            }

            SetState(DisplayLifecycleState.Streaming);
            return new DisplayTopologyOpResult(true, 0, "ACTIVATED", $"Đã kích hoạt Dummy Plug '{plan.Request.TargetDisplay.FriendlyName}' thành công và xác minh 0 ảnh hưởng màn hình vật lý.");
        }
        finally
        {
            _opLock.Release();
        }
    }

    public async Task<DisplayTopologyOpResult> NotifyStreamingStartupFailedAsync(CancellationToken ct = default)
    {
        await _opLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!_wiredScreenChangedDisplayInSession || _activePreSessionSnapshot is null)
            {
                SetState(DisplayLifecycleState.Idle);
                return new DisplayTopologyOpResult(true, 0, "NO_ROLLBACK_NEEDED", "Không có thay đổi topology nào cần rollback.");
            }

            return RollbackLocked("Streaming khởi tạo thất bại sau khi bật Dummy Plug.");
        }
        finally
        {
            _opLock.Release();
        }
    }

    public async Task<DisplayTopologyOpResult> HandleStopStreamingAsync(DisplayLifecyclePolicy policy, CancellationToken ct = default)
    {
        await _opLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            CancelPendingGracePeriodLocked();

            if (!policy.AutoManageDisplay)
            {
                SetState(DisplayLifecycleState.Idle);
                return new DisplayTopologyOpResult(true, 0, "AUTO_MANAGE_OFF", "Giữ nguyên topology hiện tại (tự động quản lý đang tắt).");
            }

            return ApplyStopPolicyLocked(policy);
        }
        finally
        {
            _opLock.Release();
        }
    }

    public void HandleUsbDisconnected(DisplayLifecyclePolicy policy)
    {
        if (!policy.AutoManageDisplay || policy.StopPolicy == DisplayStopPolicy.KeepAlwaysActive)
        {
            return;
        }

        int graceSec = Math.Clamp(policy.DisconnectGracePeriodSeconds, 3, 120);
        CancelPendingGracePeriodLocked();

        var cts = new CancellationTokenSource();
        _gracePeriodCts = cts;
        SetState(DisplayLifecycleState.WaitingUsbGracePeriod);
        LogEmitted?.Invoke(this, $"[Display Lifecycle] Mất kết nối USB — giữ nguyên Dummy Plug trong {graceSec} giây chờ reconnect...");

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(graceSec), cts.Token).ConfigureAwait(false);
                if (!cts.IsCancellationRequested)
                {
                    await HandleStopStreamingAsync(policy, CancellationToken.None).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
                // Đã reconnect kịp thời trong grace period -> hủy thao tác tắt màn hình!
            }
        });
    }

    public void HandleUsbReconnected()
    {
        if (_gracePeriodCts is not null)
        {
            CancelPendingGracePeriodLocked();
            if (State == DisplayLifecycleState.WaitingUsbGracePeriod)
            {
                SetState(DisplayLifecycleState.Streaming);
                LogEmitted?.Invoke(this, "[Display Lifecycle] USB đã kết nối lại kịp thời — hủy thao tác ngắt Dummy Plug.");
            }
        }
    }

    public async Task<DisplayTopologyOpResult> HandleAppExitAsync(DisplayLifecyclePolicy policy)
    {
        await _opLock.WaitAsync().ConfigureAwait(false);
        try
        {
            CancelPendingGracePeriodLocked();
            if (!_wiredScreenChangedDisplayInSession)
            {
                _snapshotService.ClearCrashRecoveryMarker();
                SetState(DisplayLifecycleState.Idle);
                return new DisplayTopologyOpResult(true, 0, "CLEAN_EXIT_NO_CHANGE", "Thoát sạch — không có thay đổi topology cần hoàn tác.");
            }

            return ApplyStopPolicyLocked(policy);
        }
        finally
        {
            _opLock.Release();
        }
    }

    private DisplayTopologyOpResult ApplyStopPolicyLocked(DisplayLifecyclePolicy policy)
    {
        switch (policy.StopPolicy)
        {
            case DisplayStopPolicy.KeepAlwaysActive:
                _snapshotService.ClearCrashRecoveryMarker();
                _wiredScreenChangedDisplayInSession = false;
                SetState(DisplayLifecycleState.Idle);
                return new DisplayTopologyOpResult(true, 0, "KEPT_ACTIVE", "Giữ Dummy Plug luôn hoạt động theo chính sách người dùng.");

            case DisplayStopPolicy.DisableDummyPlug:
            {
                if (!policy.DisablePolicyConfirmedByUser)
                {
                    SetState(DisplayLifecycleState.Idle);
                    return new DisplayTopologyOpResult(false, 5, "DISABLE_NOT_CONFIRMED", "Chính sách tắt Dummy Plug chưa được người dùng xác nhận tường minh.");
                }

                DisplayActivationPlan offPlan = BuildActivationPlan(enableTarget: false);
                if (!offPlan.CanProceed || offPlan.Request is null)
                {
                    SetState(DisplayLifecycleState.Faulted);
                    return new DisplayTopologyOpResult(false, offPlan.ValidationWin32Error, "DISABLE_VALIDATION_FAILED", offPlan.Summary);
                }

                SetState(DisplayLifecycleState.Restoring);
                Interlocked.Exchange(ref _lastSelfDisplayChangeTick, Stopwatch.GetTimestamp());
                (bool ok, int err, string msg) = _backend.ApplyTopologyChange(offPlan.Request);
                if (ok)
                {
                    _snapshotService.ClearCrashRecoveryMarker();
                    _wiredScreenChangedDisplayInSession = false;
                    SetState(DisplayLifecycleState.Idle);
                    return new DisplayTopologyOpResult(true, 0, "DISABLED_DUMMY", "Đã ngắt riêng Dummy Plug thành công.");
                }

                SetState(DisplayLifecycleState.Faulted);
                return new DisplayTopologyOpResult(false, err, "DISABLE_FAILED", msg);
            }

            case DisplayStopPolicy.RestorePreSession:
            default:
            {
                if (_activePreSessionSnapshot is null || !_wiredScreenChangedDisplayInSession)
                {
                    _snapshotService.ClearCrashRecoveryMarker();
                    SetState(DisplayLifecycleState.Idle);
                    return new DisplayTopologyOpResult(true, 0, "NOTHING_TO_RESTORE", "Không cần khôi phục (topology chưa bị thay đổi trong phiên).");
                }

                var current = _backend.QueryAllDisplays();
                string? targetFp = _identityService.LoadBinding()?.DisplayFingerprintSha256;
                var extChanges = SmartSnapshotAndRecoveryService.DetectExternalPhysicalChanges(_activePreSessionSnapshot, current, targetFp);
                if (extChanges.Count > 0)
                {
                    SetState(DisplayLifecycleState.Idle);
                    return new DisplayTopologyOpResult(
                        false,
                        0,
                        "EXTERNAL_CHANGE_DETECTED",
                        $"Phát hiện thay đổi màn hình vật lý từ bên ngoài — không tự ghi đè: {string.Join("; ", extChanges)}");
                }

                SetState(DisplayLifecycleState.Restoring);
                Interlocked.Exchange(ref _lastSelfDisplayChangeTick, Stopwatch.GetTimestamp());
                (bool ok, int err, string msg) = _backend.RestoreFromSnapshot(_activePreSessionSnapshot, _activeTargetMonitorPath);
                if (ok)
                {
                    _snapshotService.ClearCrashRecoveryMarker();
                    _wiredScreenChangedDisplayInSession = false;
                    _activePreSessionSnapshot = null;
                    SetState(DisplayLifecycleState.Idle);
                    return new DisplayTopologyOpResult(true, 0, "RESTORED_PRE_SESSION", "Đã khôi phục cấu hình trước phiên streaming.");
                }

                SetState(DisplayLifecycleState.Faulted);
                return new DisplayTopologyOpResult(false, err, "RESTORE_FAILED", msg);
            }
        }
    }

    private DisplayTopologyOpResult RollbackLocked(string reason)
    {
        SetState(DisplayLifecycleState.RollbackInProgress);
        if (_activePreSessionSnapshot is null)
        {
            SetState(DisplayLifecycleState.Faulted);
            return new DisplayTopologyOpResult(false, -1, "ROLLBACK_NO_SNAPSHOT", reason, RollbackAttempted: true, RollbackSucceeded: false);
        }

        Interlocked.Exchange(ref _lastSelfDisplayChangeTick, Stopwatch.GetTimestamp());
        (bool rbOk, int rbErr, string rbMsg) = _backend.RestoreFromSnapshot(_activePreSessionSnapshot, _activeTargetMonitorPath);
        if (rbOk)
        {
            _snapshotService.ClearCrashRecoveryMarker();
            _wiredScreenChangedDisplayInSession = false;
            _activePreSessionSnapshot = null;
            SetState(DisplayLifecycleState.Idle);
            return new DisplayTopologyOpResult(false, rbErr, "ROLLED_BACK", $"{reason} | Đã rollback an toàn về cấu hình trước đó.", RollbackAttempted: true, RollbackSucceeded: true);
        }

        SetState(DisplayLifecycleState.Faulted);
        return new DisplayTopologyOpResult(false, rbErr, "ROLLBACK_FAILED", $"{reason} | Rollback thất bại: {rbMsg}", RollbackAttempted: true, RollbackSucceeded: false);
    }

    private void CancelPendingGracePeriodLocked()
    {
        if (_gracePeriodCts is not null)
        {
            try { _gracePeriodCts.Cancel(); } catch { }
            _gracePeriodCts.Dispose();
            _gracePeriodCts = null;
        }
    }

    private void SetState(DisplayLifecycleState newState)
    {
        if (State != newState)
        {
            State = newState;
            StateChanged?.Invoke(this, newState);
        }
    }

    public void Dispose()
    {
        CancelPendingGracePeriodLocked();
        _opLock.Dispose();
    }
}

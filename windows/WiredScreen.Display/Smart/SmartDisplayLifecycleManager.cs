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
    private long _graceGeneration;
    private int _graceRemainingSeconds;
    private SmartDisplaySnapshot? _activePreSessionSnapshot;
    private string? _activeTargetMonitorPath;
    private bool _wiredScreenChangedDisplayInSession;
    private long _lastSelfDisplayChangeTick;

    public DisplayLifecycleState State { get; private set; } = DisplayLifecycleState.Idle;
    public bool DidModifyTopologyInCurrentSession => _wiredScreenChangedDisplayInSession;
    public int GraceRemainingSeconds => Volatile.Read(ref _graceRemainingSeconds);
    public long CurrentGraceGeneration => Interlocked.Read(ref _graceGeneration);

    public event EventHandler<DisplayLifecycleState>? StateChanged;
    public event EventHandler<string>? LogEmitted;
    public event EventHandler<(long Generation, int RemainingSeconds)>? GraceCountdownUpdated;
    public event EventHandler<long>? GracePeriodExpired;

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

        (bool strictPassed, int strictErr, string strictMsg) = _backend.ValidateTopologyChangeStrict(request);
        bool valPassed = strictPassed;
        int valErr = strictErr;
        string valMsg = strictMsg;
        bool usedAllowChangesFallback = false;

        if (!strictPassed)
        {
            var relaxed = _backend.ValidateTopologyChange(request);
            if (relaxed.Passed)
            {
                valPassed = true;
                valErr = 0;
                usedAllowChangesFallback = true;
                valMsg = $"Strict FAIL (Win32={strictErr}); chỉ PASSED khi cho phép Windows điều chỉnh mode (SDC_ALLOW_CHANGES).";
                warnings.Add(valMsg);
            }
            else
            {
                valErr = relaxed.ErrorCode;
                valMsg = $"Cả Strict (Win32={strictErr}) và AllowChanges (Win32={relaxed.ErrorCode}) đều FAIL: {relaxed.Message}";
                errors.Add(valMsg);
            }
        }

        return new DisplayActivationPlan(
            CanProceed: valPassed && errors.Count == 0,
            ValidationPassed: valPassed,
            ValidationWin32Error: valErr,
            Summary: valPassed
                ? (usedAllowChangesFallback ? $"Validation: Passed (ALLOW_CHANGES FALLBACK) — {valMsg}" : $"Validation: Passed (STRICT) — {valMsg}")
                : $"Validation: Failed — {valMsg}",
            Diffs: diffs,
            Request: request,
            Warnings: warnings,
            Errors: errors,
            StrictValidationPassed: strictPassed,
            StrictValidationWin32Error: strictErr,
            UsedAllowChangesFallback: usedAllowChangesFallback,
            ValidationEvidenceKind: strictPassed ? "Native SDC_VALIDATE (STRICT)" : (usedAllowChangesFallback ? "Native SDC_VALIDATE (ALLOW_CHANGES)" : "Native SDC_VALIDATE (FAILED)"));
    }

    /// <summary>
    /// Thực hiện Dry Run đầy đủ cả 3 kịch bản vòng đời (A: Start, B: Stop, C: Restart từ Inactive -> Active)
    /// hoàn toàn bằng <c>SDC_VALIDATE</c> (TUYỆT ĐỐI KHÔNG gọi <c>SDC_APPLY</c> và KHÔNG sửa cấu hình Windows).
    /// </summary>
    public DisplayLifecycleFullDryRunReport BuildFullLifecycleDryRunReport(
        TabletProfile? profile = null,
        DisplayPositionPreset? positionOverride = null,
        DisplayStopPolicy? stopPolicyOverride = null,
        int selectedUiBitrateBps = 0)
    {
        DisplayIdentityMatchResult match = ResolveBoundDisplay(out IReadOnlyList<ManagedDisplayInfo> allDisplays);
        DisplayStopPolicy effectiveStopPolicy = stopPolicyOverride ?? profile?.Lifecycle.StopPolicy ?? DisplayStopPolicy.RestorePreSession;
        string boundLabel = match.MatchedDisplay is { } m
            ? $"{m.FriendlyName} ({m.ShortGdiName} | {m.ConnectorTypeName} | {m.EffectiveResolutionText} | Pos ({m.PositionX},{m.PositionY}))"
            : (match.Reason);

        // Kịch bản A: Bắt đầu phát (Start Streaming)
        DisplayActivationPlan planA = BuildActivationPlan(enableTarget: true, profile, positionOverride);
        var scenarioA = new DisplayLifecycleDryRunScenario(
            ScenarioCode: "A",
            Title: "Kịch bản A — Bắt đầu phát (Start Streaming)",
            EvidenceKind: planA.ValidationEvidenceKind,
            NativeValidationPassed: planA.ValidationPassed,
            StrictValidationPassed: planA.StrictValidationPassed,
            StrictWin32Error: planA.StrictValidationWin32Error,
            AllowChangesValidationPassed: planA.ValidationPassed,
            AllowChangesWin32Error: planA.ValidationWin32Error,
            UsedAllowChangesFallback: planA.UsedAllowChangesFallback,
            Summary: planA.Summary,
            Diffs: planA.Diffs,
            Notes: planA.Warnings.Concat(planA.Errors).ToList());

        // Kịch bản B: Dừng phát (Stop Streaming)
        bool disableOnStop = effectiveStopPolicy == DisplayStopPolicy.DisableDummyPlug
            || (effectiveStopPolicy == DisplayStopPolicy.RestorePreSession && match.MatchedDisplay?.ConnectionState == DisplayConnectionState.InactiveConnected);
        DisplayActivationPlan planB = BuildActivationPlan(enableTarget: !disableOnStop, profile, positionOverride);
        var notesB = new List<string> { $"Chính sách dừng hiện tại: {effectiveStopPolicy}." };
        if (effectiveStopPolicy == DisplayStopPolicy.RestorePreSession && match.MatchedDisplay?.ConnectionState == DisplayConnectionState.Active)
        {
            notesB.Add("Dummy Plug đang Active trước phiên nên RestorePreSession sẽ giữ Active sau khi dừng.");
        }
        notesB.AddRange(planB.Warnings);
        notesB.AddRange(planB.Errors);

        var scenarioB = new DisplayLifecycleDryRunScenario(
            ScenarioCode: "B",
            Title: $"Kịch bản B — Dừng phát ({effectiveStopPolicy})",
            EvidenceKind: planB.ValidationEvidenceKind,
            NativeValidationPassed: planB.ValidationPassed,
            StrictValidationPassed: planB.StrictValidationPassed,
            StrictWin32Error: planB.StrictValidationWin32Error,
            AllowChangesValidationPassed: planB.ValidationPassed,
            AllowChangesWin32Error: planB.ValidationWin32Error,
            UsedAllowChangesFallback: planB.UsedAllowChangesFallback,
            Summary: planB.Summary,
            Diffs: planB.Diffs,
            Notes: notesB);

        // Kịch bản C: Mô phỏng Bắt đầu phát trở lại từ trạng thái Inactive -> Active (khôi phục đúng mode/vị trí/rotation)
        DisplayLifecycleDryRunScenario scenarioC;
        if (match.IsSafeForAutomation && match.MatchedDisplay is { } targetC && planA.Request is { } reqC)
        {
            var simDiffs = new List<DisplayDiffEntry>();
            foreach (ManagedDisplayInfo d in allDisplays.Where(x => x.ConnectionState == DisplayConnectionState.Active ||
                                                                    string.Equals(x.MonitorDevicePath, targetC.MonitorDevicePath, StringComparison.OrdinalIgnoreCase)))
            {
                bool isTgt = string.Equals(d.MonitorDevicePath, targetC.MonitorDevicePath, StringComparison.OrdinalIgnoreCase);
                if (!isTgt)
                {
                    simDiffs.Add(new DisplayDiffEntry(
                        d.IsPrimary ? $"Màn hình chính ({d.ShortGdiName})" : $"Màn hình phụ ({d.ShortGdiName})",
                        d.ShortGdiName,
                        d.IsPrimary,
                        false,
                        "Active",
                        "Active (Không thay đổi)",
                        false));
                }
                else
                {
                    simDiffs.Add(new DisplayDiffEntry(
                        $"WiredScreen Dummy ({d.FriendlyName})",
                        d.ShortGdiName,
                        false,
                        true,
                        "Inactive (Mô phỏng sau khi dừng phát)",
                        $"Active {reqC.TargetWidth}x{reqC.TargetHeight} @ {reqC.TargetRefreshRateHz:0.#}Hz ({reqC.TargetPositionX},{reqC.TargetPositionY}, Rot={d.Rotation})",
                        true));
                }
            }

            var (cStrictOk, cStrictErr, cAllowOk, cAllowErr, cMsg) = _backend.ValidateRestartFromInactiveSimulation(reqC);
            bool cUsedFallback = !cStrictOk && cAllowOk;
            var cNotes = new List<string>
            {
                "Evidence: Mô phỏng trạng thái Inactive trong bộ nhớ kết hợp gọi native SetDisplayConfig(SDC_VALIDATE) thực tế (KHÔNG gọi SDC_APPLY).",
                $"Khôi phục đúng: {reqC.TargetWidth}x{reqC.TargetHeight} @ {reqC.TargetRefreshRateHz:0.#}Hz, Position=({reqC.TargetPositionX},{reqC.TargetPositionY}), Rotation={targetC.Rotation}."
            };
            if (cUsedFallback)
            {
                cNotes.Add($"LƯU Ý: Strict FAIL (Win32={cStrictErr}), chỉ PASSED khi cho phép SDC_ALLOW_CHANGES.");
            }

            scenarioC = new DisplayLifecycleDryRunScenario(
                ScenarioCode: "C",
                Title: "Kịch bản C — Bắt đầu phát trở lại (Mô phỏng Inactive -> Active)",
                EvidenceKind: cStrictOk ? "Simulation + Native SDC_VALIDATE (STRICT)" : (cAllowOk ? "Simulation + Native SDC_VALIDATE (ALLOW_CHANGES)" : "Simulation + Native SDC_VALIDATE (FAILED)"),
                NativeValidationPassed: cStrictOk || cAllowOk,
                StrictValidationPassed: cStrictOk,
                StrictWin32Error: cStrictErr,
                AllowChangesValidationPassed: cAllowOk,
                AllowChangesWin32Error: cAllowErr,
                UsedAllowChangesFallback: cUsedFallback,
                Summary: cMsg,
                Diffs: simDiffs,
                Notes: cNotes);
        }
        else
        {
            scenarioC = new DisplayLifecycleDryRunScenario(
                ScenarioCode: "C",
                Title: "Kịch bản C — Bắt đầu phát trở lại (Mô phỏng Inactive -> Active)",
                EvidenceKind: "Blocked",
                NativeValidationPassed: false,
                StrictValidationPassed: false,
                StrictWin32Error: 0,
                AllowChangesValidationPassed: false,
                AllowChangesWin32Error: 0,
                UsedAllowChangesFallback: false,
                Summary: "Không thể mô phỏng vì chưa liên kết chắc chắn Dummy Plug.",
                Diffs: Array.Empty<DisplayDiffEntry>(),
                Notes: [match.Reason]);
        }

        // Kiểm tra Recovery Snapshot & khả năng nhận diện khi Inactive
        SmartDisplaySnapshot? snap = _snapshotService.LoadSnapshot(DisplaySnapshotKind.PreSession)
            ?? _snapshotService.LoadSnapshot(DisplaySnapshotKind.NormalWorkspace);
        bool snapValid = snap is not null && _snapshotService.ValidateSnapshot(snap, out _);
        string snapStatus = snap is null
            ? "Chưa có snapshot (hệ thống sẽ tự chụp PreSession atomic ngay trước khi Apply thực tế)."
            : (snapValid ? $"Hợp lệ ({snap.Kind}, {snap.Displays.Count(d => d.IsActive)} active, Primary={snap.PrimaryGdiDeviceName})." : "Snapshot hiện tại không hợp lệ — cần lưu mới trước khi Apply.");

        bool inactiveResolvable = false;
        if (match.MatchedDisplay is { } mDisp)
        {
            var binding = _identityService.LoadBinding();
            var simulatedList = allDisplays.Select(d =>
                string.Equals(d.MonitorDevicePath, mDisp.MonitorDevicePath, StringComparison.OrdinalIgnoreCase)
                    ? d with { ConnectionState = DisplayConnectionState.InactiveConnected, GdiDeviceName = string.Empty, Width = 0, Height = 0 }
                    : d).ToList();
            var simMatch = DisplayIdentityService.MatchBoundDisplay(binding, simulatedList);
            inactiveResolvable = simMatch.IsSafeForAutomation;
        }

        string profileSyncNote;
        if (profile is null)
        {
            profileSyncNote = "Chưa có Tablet Profile đang kết nối.";
        }
        else if (selectedUiBitrateBps > 0 && selectedUiBitrateBps != profile.Streaming.BitrateBps)
        {
            profileSyncNote =
                $"Khác biệt đồng bộ mặc định (KHÔNG phải lỗi ghi đè): UI đang chọn {selectedUiBitrateBps / 1_000_000.0:0.#} Mbps (từ StreamProfile.TabS9FeRecommended Task 07), " +
                $"trong khi TabletProfile đề xuất {profile.Streaming.BitrateBps / 1_000_000.0:0.#} Mbps (mẫu Task 08). Ứng dụng giữ nguyên lựa chọn hiện tại của bạn.";
        }
        else
        {
            profileSyncNote = $"Đồng bộ: {profile.Streaming.BitrateBps / 1_000_000.0:0.#} Mbps.";
        }

        return new DisplayLifecycleFullDryRunReport(
            GeneratedAtUtc: DateTimeOffset.UtcNow,
            BoundDisplayLabel: boundLabel,
            StopPolicy: effectiveStopPolicy,
            RecoverySnapshotValid: snapValid,
            RecoverySnapshotStatus: snapStatus,
            InactiveIdentityResolvable: inactiveResolvable,
            RollbackPlanSummary: "Trước Apply sẽ chụp PreSession snapshot atomic + ghi CrashRecoveryMarker (PID+StartTime). Nếu Apply lỗi, sai lệch màn hình vật lý, hoặc khởi tạo streaming thất bại -> tự động rollback riêng Dummy Plug; DXGI capture được tra lại theo DeviceIdentity sau khi topology ổn định (không phụ thuộc cứng số DISPLAYx).",
            ProfileSyncNote: profileSyncNote,
            ScenarioAStart: scenarioA,
            ScenarioBStop: scenarioB,
            ScenarioCRestart: scenarioC,
            PendingHardwareVerificationItems:
            [
                "Chuyển thực tế UGREEN từ Active -> Inactive (SDC_APPLY) và xác nhận 2 màn vật lý không nháy lệch vị trí.",
                "Chuyển thực tế UGREEN từ Inactive -> Active (SDC_APPLY) và xác nhận khôi phục đúng 1920x1200@60Hz tại (0,1080).",
                "Kiểm tra DXGI capture & Direct Touch khi Windows cấp lại số DISPLAY khác sau reconnect."
            ]);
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
            if (plan.UsedAllowChangesFallback)
            {
                SetState(DisplayLifecycleState.Faulted);
                return new DisplayTopologyOpResult(
                    false,
                    plan.StrictValidationWin32Error,
                    "STRICT_VALIDATION_REQUIRED",
                    $"Strict validation thất bại (Win32={plan.StrictValidationWin32Error}); ứng dụng KHÔNG tự động nới lỏng cấu hình với SDC_ALLOW_CHANGES khi Apply. Hãy kiểm tra 'Xem trước thay đổi' và chọn lại độ phân giải / tần số quét.");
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

            // Chờ event-driven/retry hữu hạn để Windows hoàn tất cập nhật topology trước khi tra DXGI
            ManagedDisplayInfo? verifiedActive = null;
            IReadOnlyList<ManagedDisplayInfo> afterDisplays = Array.Empty<ManagedDisplayInfo>();
            for (int attempt = 0; attempt < 15; attempt++)
            {
                afterDisplays = _backend.QueryAllDisplays();
                verifiedActive = afterDisplays.FirstOrDefault(d =>
                    string.Equals(d.MonitorDevicePath, _activeTargetMonitorPath, StringComparison.OrdinalIgnoreCase) &&
                    d.ConnectionState == DisplayConnectionState.Active &&
                    !string.IsNullOrWhiteSpace(d.GdiDeviceName) &&
                    d.Width > 0 && d.Height > 0);
                if (verifiedActive is not null)
                {
                    break;
                }
                await Task.Delay(120, ct).ConfigureAwait(false);
            }

            var externalDiffs = SmartSnapshotAndRecoveryService.DetectExternalPhysicalChanges(preSnap, afterDisplays, targetFp);
            bool targetNowActive = verifiedActive is not null;

            if (externalDiffs.Count > 0 || !targetNowActive)
            {
                string why = externalDiffs.Count > 0
                    ? $"Phát hiện thay đổi ngoài ý muốn trên màn hình vật lý: {string.Join("; ", externalDiffs)}"
                    : "Dummy Plug chưa chuyển sang trạng thái Active sau Apply.";
                DisplayLifecycleFileLogger.Write("DISPLAY", $"ActivationVerify=Failed Reason={why}");
                return RollbackLocked(why);
            }

            DisplayLifecycleFileLogger.Write("DISPLAY", $"Activation=Success Gdi={verifiedActive!.ShortGdiName} Mode={verifiedActive.Width}x{verifiedActive.Height}@{verifiedActive.RefreshRateHz:0.#}Hz Pos=({verifiedActive.PositionX},{verifiedActive.PositionY})");
            SetState(DisplayLifecycleState.Streaming);
            return new DisplayTopologyOpResult(true, 0, "ACTIVATED", $"Đã kích hoạt Dummy Plug '{plan.Request.TargetDisplay.FriendlyName}' thành công ({verifiedActive.ShortGdiName}) và xác minh 0 ảnh hưởng màn hình vật lý.");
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

    public void HandleUsbDisconnected(DisplayLifecyclePolicy policy, bool isStreamingActive = true)
    {
        if (!isStreamingActive && (!policy.AutoManageDisplay || policy.StopPolicy == DisplayStopPolicy.KeepAlwaysActive))
        {
            return;
        }

        // Chống tạo nhiều timer song song nếu đang trong grace period
        if (_gracePeriodCts is not null && State == DisplayLifecycleState.WaitingUsbGracePeriod)
        {
            return;
        }

        int graceSec = Math.Clamp(policy.DisconnectGracePeriodSeconds, 1, 120);
        CancelPendingGracePeriodLocked();

        long gen = Interlocked.Increment(ref _graceGeneration);
        var cts = new CancellationTokenSource();
        _gracePeriodCts = cts;
        Volatile.Write(ref _graceRemainingSeconds, graceSec);
        SetState(DisplayLifecycleState.WaitingUsbGracePeriod);
        GraceCountdownUpdated?.Invoke(this, (gen, graceSec));
        LogEmitted?.Invoke(this, $"[Display Lifecycle] Mất kết nối USB — chờ kết nối lại trong {graceSec} giây (gen={gen})...");

        _ = Task.Run(async () =>
        {
            try
            {
                using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
                int remaining = graceSec;
                while (remaining > 0 && await timer.WaitForNextTickAsync(cts.Token).ConfigureAwait(false))
                {
                    if (Interlocked.Read(ref _graceGeneration) != gen || cts.IsCancellationRequested)
                    {
                        return;
                    }

                    remaining--;
                    Volatile.Write(ref _graceRemainingSeconds, remaining);
                    GraceCountdownUpdated?.Invoke(this, (gen, remaining));
                }

                if (Interlocked.Read(ref _graceGeneration) == gen && !cts.IsCancellationRequested)
                {
                    DisplayLifecycleFileLogger.Write("LIFECYCLE", $"GracePeriodExpired=True Generation={gen} GraceSec={graceSec}");
                    GracePeriodExpired?.Invoke(this, gen);
                }
            }
            catch (OperationCanceledException)
            {
                // Đã reconnect kịp thời hoặc người dùng hủy chờ -> không tắt màn hình / không expire!
            }
        });
    }

    public void CancelGracePeriod()
    {
        CancelPendingGracePeriodLocked();
        Volatile.Write(ref _graceRemainingSeconds, 0);
    }

    public void HandleUsbReconnected()
    {
        if (_gracePeriodCts is not null)
        {
            CancelPendingGracePeriodLocked();
            Volatile.Write(ref _graceRemainingSeconds, 0);
            if (State == DisplayLifecycleState.WaitingUsbGracePeriod)
            {
                SetState(DisplayLifecycleState.Streaming);
                LogEmitted?.Invoke(this, "[Display Lifecycle] USB đã kết nối lại kịp thời — hủy thao tác ngắt Dummy Plug.");
            }
        }
    }

    public async Task<DisplayTopologyOpResult> HandleAppExitAsync(DisplayLifecyclePolicy policy, CancellationToken ct = default)
    {
        await _opLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            CancelPendingGracePeriodLocked();
            DisplayLifecycleFileLogger.Write("DISPLAY", $"AppExit AutoManagement={policy.AutoManageDisplay} StopPolicy={policy.StopPolicy} DisableConfirmed={policy.DisablePolicyConfirmedByUser} ModifiedInSession={_wiredScreenChangedDisplayInSession}");

            // Task 08B (BUG A): Nếu người dùng đã bật Auto Management VÀ đã xác nhận DisableDummyPlug,
            // LUÔN phải ngắt riêng Dummy Plug khi đóng app — kể cả nếu Dummy Plug đã bật sẵn trước khi mở app!
            bool mustDisableExplicitly = policy.AutoManageDisplay &&
                                         policy.StopPolicy == DisplayStopPolicy.DisableDummyPlug &&
                                         policy.DisablePolicyConfirmedByUser;

            if (!mustDisableExplicitly && !_wiredScreenChangedDisplayInSession)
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
                DisplayLifecycleFileLogger.Write("DISPLAY", "Policy=KeepAlwaysActive ClearedMarker=True");
                return new DisplayTopologyOpResult(true, 0, "KEPT_ACTIVE", "Giữ Dummy Plug luôn hoạt động theo chính sách người dùng.");

            case DisplayStopPolicy.DisableDummyPlug:
            {
                if (!policy.DisablePolicyConfirmedByUser)
                {
                    SetState(DisplayLifecycleState.Idle);
                    DisplayLifecycleFileLogger.Write("DISPLAY", "Policy=DisableDummyPlug Skipped=NotConfirmedByUser");
                    return new DisplayTopologyOpResult(false, 5, "DISABLE_NOT_CONFIRMED", "Chính sách tắt Dummy Plug chưa được người dùng xác nhận tường minh.");
                }

                var boundCheck = ResolveBoundDisplay(out IReadOnlyList<ManagedDisplayInfo> beforeDisplays);
                if (!boundCheck.IsSafeForAutomation || boundCheck.MatchedDisplay is null)
                {
                    SetState(DisplayLifecycleState.Idle);
                    DisplayLifecycleFileLogger.Write("DISPLAY", $"Policy=DisableDummyPlug Skipped={boundCheck.Confidence} Reason={boundCheck.Reason}");
                    return new DisplayTopologyOpResult(false, 1168, "DISABLE_TARGET_UNRESOLVED", boundCheck.Reason);
                }

                if (boundCheck.MatchedDisplay.ConnectionState == DisplayConnectionState.InactiveConnected)
                {
                    _snapshotService.ClearCrashRecoveryMarker();
                    _wiredScreenChangedDisplayInSession = false;
                    SetState(DisplayLifecycleState.Idle);
                    DisplayLifecycleFileLogger.Write("DISPLAY", "Policy=DisableDummyPlug AlreadyInactive=True VerifiedInactive=True");
                    return new DisplayTopologyOpResult(true, 0, "ALREADY_INACTIVE", "Dummy Plug đã ở trạng thái Inactive.");
                }

                var physicalBefore = beforeDisplays
                    .Where(d => d.ConnectionState == DisplayConnectionState.Active &&
                                !string.Equals(d.MonitorDevicePath, boundCheck.MatchedDisplay.MonitorDevicePath, StringComparison.OrdinalIgnoreCase))
                    .Select(d => d.MonitorDevicePath)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);

                DisplayActivationPlan offPlan = BuildActivationPlan(enableTarget: false);
                DisplayLifecycleFileLogger.Write("DISPLAY", $"Policy=DisableDummyPlug Validation={(offPlan.ValidationPassed ? "Passed" : "Failed")} Strict={offPlan.StrictValidationPassed} Win32={offPlan.ValidationWin32Error}");
                if (!offPlan.CanProceed || offPlan.Request is null)
                {
                    SetState(DisplayLifecycleState.Faulted);
                    return new DisplayTopologyOpResult(false, offPlan.ValidationWin32Error, "DISABLE_VALIDATION_FAILED", offPlan.Summary);
                }

                SetState(DisplayLifecycleState.Restoring);
                Interlocked.Exchange(ref _lastSelfDisplayChangeTick, Stopwatch.GetTimestamp());
                (bool ok, int err, string msg) = _backend.ApplyTopologyChange(offPlan.Request);
                DisplayLifecycleFileLogger.Write("DISPLAY", $"Policy=DisableDummyPlug Apply={(ok ? "Success" : "Failed")} Win32={err} Msg={msg}");
                if (ok)
                {
                    // Xác minh sau Apply: UGREEN phải thực sự Inactive VÀ các màn hình vật lý vẫn Active!
                    string targetPath = boundCheck.MatchedDisplay.MonitorDevicePath;
                    IReadOnlyList<ManagedDisplayInfo> afterDisplays = _backend.QueryAllDisplays();
                    bool stillActive = afterDisplays.Any(d =>
                        string.Equals(d.MonitorDevicePath, targetPath, StringComparison.OrdinalIgnoreCase) &&
                        d.ConnectionState == DisplayConnectionState.Active);
                    bool physicalAllActive = physicalBefore.All(p =>
                        afterDisplays.Any(d => string.Equals(d.MonitorDevicePath, p, StringComparison.OrdinalIgnoreCase) &&
                                               d.ConnectionState == DisplayConnectionState.Active));

                    DisplayLifecycleFileLogger.Write("DISPLAY", $"VerifiedInactive={!stillActive} PhysicalAllActive={physicalAllActive}");
                    if (!stillActive && physicalAllActive)
                    {
                        _snapshotService.ClearCrashRecoveryMarker();
                        _wiredScreenChangedDisplayInSession = false;
                        _activePreSessionSnapshot = null;
                        SetState(DisplayLifecycleState.Idle);
                        return new DisplayTopologyOpResult(true, 0, "DISABLED_DUMMY", "Đã ngắt riêng Dummy Plug thành công và xác minh 2 màn hình vật lý vẫn hoạt động.");
                    }

                    SetState(DisplayLifecycleState.Faulted);
                    return new DisplayTopologyOpResult(false, -1, "DISABLE_VERIFY_FAILED",
                        stillActive
                            ? "Đã gọi SetDisplayConfig nhưng Dummy Plug vẫn báo Active."
                            : "Phát hiện màn hình vật lý không còn Active sau khi tắt Dummy Plug — giữ recovery marker!");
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
        Interlocked.Increment(ref _graceGeneration);
        Volatile.Write(ref _graceRemainingSeconds, 0);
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

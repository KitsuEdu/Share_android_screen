using WiredScreen.Core.Services;

namespace WiredScreen.Tests;

public sealed class Task10_1AutoStartCoordinatorTests
{
    private static AutoStartInputs BaseInputs(
        bool autoStart = true,
        bool oneClick = false,
        bool trusted = true,
        bool manualStop = false,
        bool manualDisconnect = false,
        bool connected = true,
        bool displayReady = true,
        bool displayDone = true,
        bool streaming = false,
        bool busy = false,
        bool shuttingDown = false,
        bool grace = false,
        bool inFlight = false,
        string? displayReason = null) => new(
            AutoStartSettingEnabled: autoStart,
            OneClickRequested: oneClick,
            IsDeviceTrusted: trusted,
            IsManualStopSuppressed: manualStop,
            IsManualDisconnectSuppressed: manualDisconnect,
            IsTransportConnectedAndAuthenticated: connected,
            IsDisplaySourceReady: displayReady,
            IsDisplayDiscoveryCompleted: displayDone,
            IsStreamingActive: streaming,
            IsBusy: busy,
            IsShuttingDown: shuttingDown,
            IsInGracePeriod: grace,
            IsStartInFlight: inFlight,
            DisplayUnavailableReason: displayReason);

    [Fact]
    public void T01_T02_TrustedAuthenticatedDisplayReady_StartsOnceOnly()
    {
        var coord = new AutoStartCoordinator();
        var now = DateTimeOffset.UtcNow;

        AutoStartDecision d1 = coord.Evaluate(BaseInputs(), now);
        AutoStartDecision d2 = coord.Evaluate(BaseInputs(), now.AddMilliseconds(50));

        Assert.Equal(AutoStartActionKind.StartNow, d1.Kind);
        Assert.Equal(AutoStartActionKind.WaitPending, d2.Kind);

        coord.MarkStartCompleted(succeeded: true);
        AutoStartDecision d3 = coord.Evaluate(BaseInputs(streaming: true), now.AddMilliseconds(200));
        Assert.Equal(AutoStartActionKind.None, d3.Kind);

        // Even if stream stops later in the same session, unattended auto-start must not duplicate.
        AutoStartDecision d4 = coord.Evaluate(BaseInputs(streaming: false), now.AddSeconds(1));
        Assert.Equal(AutoStartActionKind.None, d4.Kind);
    }

    [Fact]
    public void T03_T14_DisplayDoneBeforeHandshake_WaitsForTabletThenStarts()
    {
        var coord = new AutoStartCoordinator();
        var now = DateTimeOffset.UtcNow;
        coord.RequestPending(oneClick: false, now);

        AutoStartDecision d1 = coord.Evaluate(BaseInputs(connected: false, displayDone: true), now);
        Assert.Equal(AutoStartActionKind.WaitPending, d1.Kind);
        Assert.Equal("Đang chờ máy tính bảng…", d1.StageStatus);

        AutoStartDecision d2 = coord.Evaluate(BaseInputs(connected: true, displayDone: true), now.AddSeconds(2));
        Assert.Equal(AutoStartActionKind.StartNow, d2.Kind);
    }

    [Fact]
    public void T13_HandshakeBeforeDisplayDiscovery_WaitsForDisplayThenStarts()
    {
        var coord = new AutoStartCoordinator();
        var now = DateTimeOffset.UtcNow;

        AutoStartDecision d1 = coord.Evaluate(BaseInputs(connected: true, displayDone: false, displayReady: false), now);
        Assert.Equal(AutoStartActionKind.WaitPending, d1.Kind);
        Assert.Equal("Đang chuẩn bị màn hình…", d1.StageStatus);

        AutoStartDecision d2 = coord.Evaluate(BaseInputs(connected: true, displayDone: true, displayReady: true), now.AddMilliseconds(400));
        Assert.Equal(AutoStartActionKind.StartNow, d2.Kind);
    }

    [Fact]
    public void T04_T05_DisplayDiscoveryDoneButUnavailable_FailsWithClearReason()
    {
        var coord = new AutoStartCoordinator();
        var now = DateTimeOffset.UtcNow;

        AutoStartDecision d = coord.Evaluate(
            BaseInputs(displayDone: true, displayReady: false, displayReason: "Không tìm thấy Dummy Plug UGREEN."),
            now);

        Assert.Equal(AutoStartActionKind.Failed, d.Kind);
        Assert.Contains("UGREEN", d.Reason);
    }

    [Fact]
    public void ConnectAsyncIsBusyRace_HoldsPendingAndStartsImmediatelyWhenBusyClears()
    {
        var coord = new AutoStartCoordinator();
        var now = DateTimeOffset.UtcNow;

        // Handshake finishes while ConnectAsync still holds IsBusy = true.
        AutoStartDecision d1 = coord.Evaluate(BaseInputs(connected: true, busy: true), now);
        Assert.Equal(AutoStartActionKind.WaitPending, d1.Kind);
        Assert.True(coord.IsPending);

        // ConnectAsync finally block sets IsBusy = false and re-evaluates.
        AutoStartDecision d2 = coord.Evaluate(BaseInputs(connected: true, busy: false), now.AddMilliseconds(50));
        Assert.Equal(AutoStartActionKind.StartNow, d2.Kind);
    }

    [Fact]
    public void T06_OneClickConnectAndStream_StartsAfterAuthEvenIfUntrustedDevice()
    {
        var coord = new AutoStartCoordinator();
        var now = DateTimeOffset.UtcNow;
        coord.RequestPending(oneClick: true, now);

        AutoStartDecision d1 = coord.Evaluate(BaseInputs(autoStart: true, oneClick: true, trusted: false, connected: false), now);
        Assert.Equal(AutoStartActionKind.WaitPending, d1.Kind);

        AutoStartDecision d2 = coord.Evaluate(BaseInputs(autoStart: true, oneClick: true, trusted: false, connected: true), now.AddSeconds(1));
        Assert.Equal(AutoStartActionKind.StartNow, d2.Kind);
    }

    [Fact]
    public void T07_AutoStartOff_ManualConnectStaysTwoStep()
    {
        var coord = new AutoStartCoordinator();
        var now = DateTimeOffset.UtcNow;

        AutoStartDecision d = coord.Evaluate(BaseInputs(autoStart: false, oneClick: false, connected: true), now);
        Assert.Equal(AutoStartActionKind.None, d.Kind);
    }

    [Fact]
    public void T08_T09_GracePeriodReconnect_WaitsDuringGraceThenResumesCleanly()
    {
        var coord = new AutoStartCoordinator();
        var now = DateTimeOffset.UtcNow;

        coord.BeginNewSession();
        coord.RequestPending(oneClick: false, now);

        AutoStartDecision dGrace = coord.Evaluate(BaseInputs(grace: true, connected: false), now);
        Assert.Equal(AutoStartActionKind.WaitPending, dGrace.Kind);

        AutoStartDecision dBack = coord.Evaluate(BaseInputs(grace: false, connected: true), now.AddSeconds(5));
        Assert.Equal(AutoStartActionKind.StartNow, dBack.Kind);

        // After grace expiry (T09), disconnect resets session so next plug-in starts fresh.
        long genBefore = coord.CurrentSessionGeneration;
        coord.CancelForDisconnectOrShutdown();
        Assert.True(coord.CurrentSessionGeneration > genBefore);
        AutoStartDecision dFresh = coord.Evaluate(BaseInputs(connected: true), now.AddSeconds(25));
        Assert.Equal(AutoStartActionKind.StartNow, dFresh.Kind);
    }

    [Fact]
    public void T10_ManualStop_SuppressesAutoRestartInSameSession()
    {
        var coord = new AutoStartCoordinator();
        var now = DateTimeOffset.UtcNow;

        AutoStartDecision dStart = coord.Evaluate(BaseInputs(), now);
        Assert.Equal(AutoStartActionKind.StartNow, dStart.Kind);
        coord.MarkStartCompleted(succeeded: true);
        coord.ResetAfterStreamStopped();

        AutoStartDecision dAfterStop = coord.Evaluate(BaseInputs(manualStop: true, streaming: false), now.AddSeconds(2));
        Assert.Equal(AutoStartActionKind.Blocked, dAfterStop.Kind);
    }

    [Fact]
    public void T11_ManualDisconnect_SuppressesAutoStart()
    {
        var coord = new AutoStartCoordinator();
        var now = DateTimeOffset.UtcNow;

        AutoStartDecision d = coord.Evaluate(BaseInputs(manualDisconnect: true), now);
        Assert.Equal(AutoStartActionKind.Blocked, d.Kind);
    }

    [Fact]
    public void T12_DisconnectWhilePending_CancelsAndBumpsGeneration()
    {
        var coord = new AutoStartCoordinator();
        var now = DateTimeOffset.UtcNow;
        long gen1 = coord.CurrentSessionGeneration;

        coord.RequestPending(oneClick: true, now);
        Assert.True(coord.IsPending);

        coord.CancelForDisconnectOrShutdown();
        Assert.False(coord.IsPending);
        Assert.False(coord.IsOneClickRequested);
        Assert.True(coord.CurrentSessionGeneration > gen1);
    }

    [Fact]
    public void T15_ConcurrentEvaluations_NeverLaunchTwice()
    {
        var coord = new AutoStartCoordinator();
        var now = DateTimeOffset.UtcNow;

        var decisions = Enumerable.Range(0, 16)
            .AsParallel()
            .Select(_ => coord.Evaluate(BaseInputs(), now))
            .ToList();

        Assert.Single(decisions, d => d.Kind == AutoStartActionKind.StartNow);
    }

    [Fact]
    public void T18_UntrustedDevice_UnattendedAutoStartBlocked()
    {
        var coord = new AutoStartCoordinator();
        var now = DateTimeOffset.UtcNow;

        AutoStartDecision d = coord.Evaluate(BaseInputs(autoStart: true, oneClick: false, trusted: false, connected: true), now);
        Assert.Equal(AutoStartActionKind.Blocked, d.Kind);
        Assert.Contains("tin cậy", d.Reason);
    }

    [Fact]
    public void PendingTimeout_FailsOnceWithoutInfiniteRetry()
    {
        var coord = new AutoStartCoordinator(TimeSpan.FromSeconds(5));
        var t0 = DateTimeOffset.UtcNow;
        coord.RequestPending(oneClick: false, t0);

        Assert.Equal(AutoStartActionKind.WaitPending, coord.Evaluate(BaseInputs(connected: false), t0.AddSeconds(2)).Kind);
        AutoStartDecision expired = coord.Evaluate(BaseInputs(connected: false), t0.AddSeconds(6));
        Assert.Equal(AutoStartActionKind.Failed, expired.Kind);
        Assert.False(coord.IsPending);
    }

    [Fact]
    public void Task10_2_ManualUnifiedCommand_WorksEvenWhenAutoPresentOff_AndAllowsRestartAfterStop()
    {
        var coord = new AutoStartCoordinator();
        var t0 = DateTimeOffset.UtcNow;

        // T01: AutoPresent OFF, user clicks "Bắt đầu trình chiếu" once before USB handshake finishes.
        coord.BeginNewSession();
        coord.RequestPending(oneClick: true, t0);
        Assert.Equal(AutoStartActionKind.WaitPending, coord.Evaluate(BaseInputs(autoStart: false, oneClick: true, trusted: false, connected: false), t0).Kind);
        Assert.Equal(AutoStartActionKind.StartNow, coord.Evaluate(BaseInputs(autoStart: false, oneClick: true, trusted: false, connected: true), t0.AddMilliseconds(300)).Kind);
        coord.MarkStartCompleted(succeeded: true);

        // T07: User clicks "Dừng trình chiếu" -> must not auto-restart.
        coord.ResetAfterStreamStopped();
        Assert.Equal(AutoStartActionKind.None, coord.Evaluate(BaseInputs(autoStart: false, oneClick: false, manualStop: true, connected: true), t0.AddSeconds(2)).Kind);

        // T08: User clicks "Bắt đầu trình chiếu" once again -> immediately starts without reconnecting USB.
        coord.BeginNewSession();
        coord.RequestPending(oneClick: true, t0.AddSeconds(3));
        Assert.Equal(AutoStartActionKind.StartNow, coord.Evaluate(BaseInputs(autoStart: false, oneClick: true, manualStop: false, connected: true), t0.AddSeconds(3)).Kind);
    }
}

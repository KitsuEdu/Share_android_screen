using WiredScreen.Core.Services;
using Xunit;

namespace WiredScreen.Tests;

public sealed class StreamTerminationLoggerTests
{
    [Fact]
    public void LogTermination_PreservesFirstFailureBeforeCleanup()
    {
        string tempLog = Path.Combine(Path.GetTempPath(), $"ws-term-{Guid.NewGuid():N}.log");
        try
        {
            StreamTerminationLogger.ResetForNewSession();
            var rootEx = new InvalidOperationException("DuplicateOutput failed (0x80070005)");
            StreamTerminationLogger.RecordFirstFailure("CaptureWorkerThread", rootEx.Message, rootEx, unchecked((int)0x80070005));
            StreamTerminationLogger.RecordFirstFailure("Cleanup", "Should not overwrite first failure");

            StreamTerminationLogger.LogTermination(
                sessionId: "42",
                streamDuration: TimeSpan.FromSeconds(132.7),
                stopReason: "Dừng do lỗi thu/phát hình",
                triggerSource: "System",
                caller: "VideoStreamingCoordinator.StopStreamingAsync",
                wasUserInitiated: false,
                usbAuthenticated: true,
                displayId: "1920x1200@60",
                lastSentFrame: 1234,
                overrideLogPath: tempLog);

            string text = File.ReadAllText(tempLog);
            Assert.Contains("FirstFailure='DuplicateOutput failed (0x80070005)'", text);
            Assert.Contains("HR=0x80070005", text);
            Assert.Contains("Source=CaptureWorkerThread", text);
            Assert.DoesNotContain("Should not overwrite", text);
        }
        finally
        {
            if (File.Exists(tempLog))
            {
                File.Delete(tempLog);
            }
        }
    }
}

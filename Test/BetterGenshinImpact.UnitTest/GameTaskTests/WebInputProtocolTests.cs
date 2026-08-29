using BetterGenshinImpact.Core.Config;
using BetterGenshinImpact.GameTask.WebCloudGenshin;
using BetterGenshinImpact.GameTask.AutoPathing;
using System.Text.Json;
using System.Text;

namespace BetterGenshinImpact.UnitTest.GameTaskTests;

public class WebInputProtocolTests
{
    [Fact]
    public void LegacyAck_IsAcceptedAsCompleted()
    {
        using var document = JsonDocument.Parse("""{"ackSequence":17}""");

        Assert.True(WebInputAcknowledgementParser.TryParse(document.RootElement, out var acknowledgement));
        Assert.NotNull(acknowledgement);
        Assert.Equal(17, acknowledgement.Sequence);
        Assert.Equal(WebInputStatus.Completed, acknowledgement.Status);
    }

    [Fact]
    public void RichAck_PreservesCancellationAndFinalPosition()
    {
        using var document = JsonDocument.Parse("""
            {"ackSequence":23,"status":"cancelled","inputType":"mouse_drag","viewportRevision":8,"finalX":321.5,"finalY":654.25,"error":"viewport_changed"}
            """);

        Assert.True(WebInputAcknowledgementParser.TryParse(document.RootElement, out var acknowledgement));
        Assert.NotNull(acknowledgement);
        Assert.Equal(WebInputStatus.Cancelled, acknowledgement.Status);
        Assert.Equal("mouse_drag", acknowledgement.InputType);
        Assert.Equal(8, acknowledgement.ViewportRevision);
        Assert.Equal(321.5, acknowledgement.FinalX);
        Assert.Equal(654.25, acknowledgement.FinalY);
        Assert.Equal("viewport_changed", acknowledgement.Error);
    }

    [Fact]
    public void RelativeAck_PreservesVerifiedForegroundDiagnostics()
    {
        using var document = JsonDocument.Parse("""
            {
              "ackSequence":31,
              "status":"completed",
              "inputType":"mouse_move_relative",
              "deliveryMode":"trusted_cdp_foreground_shim",
              "targetFrameId":"frame-7",
              "targetSource":"pointer_lock",
              "documentFocused":true,
              "visibilityState":"visible",
              "pointerLocked":true,
              "requestedDeltaX":-642,
              "requestedDeltaY":17,
              "observedDeltaX":-642,
              "observedDeltaY":17,
              "anchorX":968,
              "anchorY":544
            }
            """);

        Assert.True(WebInputAcknowledgementParser.TryParse(document.RootElement, out var acknowledgement));
        Assert.NotNull(acknowledgement);
        Assert.Equal("trusted_cdp_foreground_shim", acknowledgement.DeliveryMode);
        Assert.Equal("frame-7", acknowledgement.TargetFrameId);
        Assert.Equal("pointer_lock", acknowledgement.TargetSource);
        Assert.True(acknowledgement.DocumentFocused);
        Assert.Equal("visible", acknowledgement.VisibilityState);
        Assert.True(acknowledgement.PointerLocked);
        Assert.Equal(-642, acknowledgement.RequestedDeltaX);
        Assert.Equal(17, acknowledgement.ObservedDeltaY);
        Assert.Equal(968, acknowledgement.AnchorX);
    }

    [Fact]
    public void ForegroundRelativeCapability_RequiresNewExtensionCapability()
    {
        Assert.False(WebInputCapabilities.SupportsForegroundRelativeInput(["relative_mouse", "input_ack_v2"]));
        Assert.True(WebInputCapabilities.SupportsForegroundRelativeInput([
            "relative_mouse",
            WebInputCapabilities.ForegroundRelativeInputV1,
        ]));
    }

    [Fact]
    public void CameraProgressGuard_StopsAfterFiveFreshFramesWithoutImprovement()
    {
        var guard = new CameraRotationProgressGuard();

        Assert.False(guard.Observe(60));
        Assert.False(guard.Observe(59.8));
        Assert.False(guard.Observe(59.7));
        Assert.False(guard.Observe(59.6));
        Assert.False(guard.Observe(59.5));
        Assert.True(guard.Observe(59.4));

        var recovering = new CameraRotationProgressGuard();
        Assert.False(recovering.Observe(60));
        Assert.False(recovering.Observe(59.8));
        Assert.False(recovering.Observe(50));
        Assert.False(recovering.Observe(49.8));
    }

    [Fact]
    public async Task Registry_CompletesOnlyMatchingSessionAndSequence()
    {
        var registry = new PendingWebInputRegistry();
        var expectedKey = new PendingWebInputKey(2, "session-a", 9);
        var completion = registry.Register(expectedKey);
        var acknowledgement = new WebInputAcknowledgement(9, WebInputStatus.Completed, "mouse_drag", 3, 10, 20, null);

        Assert.False(registry.TryComplete(new PendingWebInputKey(2, "session-b", 9), acknowledgement));
        Assert.True(registry.TryComplete(expectedKey, acknowledgement));
        Assert.Same(acknowledgement, await completion.Task);
        Assert.True(registry.Remove(expectedKey));
    }

    [Fact]
    public async Task Registry_FailsPendingInputWhenSessionDisconnects()
    {
        var registry = new PendingWebInputRegistry();
        var completion = registry.Register(new PendingWebInputKey(5, "session-a", 12));

        registry.FailSession(5, "session-a", "disconnected");

        var exception = await Assert.ThrowsAsync<WebInputException>(() => completion.Task);
        Assert.Equal(12, exception.Sequence);
    }

    [Fact]
    public void DetailedInputTrace_IsDisabledByDefault()
    {
        Assert.False(new BrowserBridgeConfig().EnableInputTrace);
    }

    [Fact]
    public void VirtualCursor_SharesAbsoluteRelativeAndResetState()
    {
        var cursor = new WebVirtualCursor();

        cursor.Set(300, 400);
        cursor.MoveBy(50, -75, 1920, 1080);
        Assert.Equal((350d, 325d), cursor.Position);

        cursor.MoveBy(5000, -5000, 1920, 1080);
        Assert.Equal((1920d, 0d), cursor.Position);

        cursor.Reset(2560, 1440);
        Assert.Equal((1280d, 720d), cursor.Position);
    }

    [Fact]
    public void WebConsoleResources_ContainPreviewAndSessionLogExport()
    {
        Assert.Contains("id=\"preview\"", WebConsolePage.Html);
        var script = Encoding.UTF8.GetString(WebConsolePage.ReadBytes("console.js"));
        Assert.Contains("/console/frame", script);
        Assert.Contains("BetterGI-WebConsole-", script);
        Assert.Contains("\\ufeff", script);
        Assert.Contains("new Set()", script);
    }

}

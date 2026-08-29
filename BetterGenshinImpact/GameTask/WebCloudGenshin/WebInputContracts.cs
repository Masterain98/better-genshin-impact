using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;

namespace BetterGenshinImpact.GameTask.WebCloudGenshin;

internal static class WebInputCapabilities
{
    public const string ForegroundRelativeInputV1 = "foreground_relative_input_v1";

    public static bool SupportsForegroundRelativeInput(IEnumerable<string> capabilities) =>
        capabilities.Any(value => string.Equals(value, ForegroundRelativeInputV1, StringComparison.Ordinal));
}

public readonly record struct WebInputPoint(double X, double Y);

public enum WebInputStatus
{
    Completed,
    Cancelled,
    Failed,
}

public sealed record WebInputAcknowledgement(
    int Sequence,
    WebInputStatus Status,
    string InputType,
    int? ViewportRevision,
    double? FinalX,
    double? FinalY,
    string? Error,
    string? DeliveryMode = null,
    string? TargetFrameId = null,
    string? TargetSource = null,
    bool? DocumentFocused = null,
    string? VisibilityState = null,
    bool? PointerLocked = null,
    double? RequestedDeltaX = null,
    double? RequestedDeltaY = null,
    double? ObservedDeltaX = null,
    double? ObservedDeltaY = null,
    double? AnchorX = null,
    double? AnchorY = null);

/// <summary>
/// 网页桥接输入无法确认完成。此类输入可能已经部分执行，因此调用方不得自动重试。
/// </summary>
public sealed class WebInputException : Exception
{
    public WebInputStatus Status { get; }

    public int? Sequence { get; }

    public WebInputException(string message, WebInputStatus status = WebInputStatus.Failed, int? sequence = null, Exception? innerException = null)
        : base(message, innerException)
    {
        Status = status;
        Sequence = sequence;
    }
}

internal static class WebInputTrace
{
    public static bool IsEnabled
    {
        get
        {
            try
            {
                return TaskContext.Instance().Config.BrowserBridgeConfig.EnableInputTrace;
            }
            catch
            {
                return false;
            }
        }
    }
}

internal readonly record struct PendingWebInputKey(int Generation, string SessionId, int Sequence);

internal sealed class PendingWebInputRegistry
{
    private readonly ConcurrentDictionary<PendingWebInputKey, TaskCompletionSource<WebInputAcknowledgement>> _pending = new();

    public TaskCompletionSource<WebInputAcknowledgement> Register(PendingWebInputKey key)
    {
        var completion = new TaskCompletionSource<WebInputAcknowledgement>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_pending.TryAdd(key, completion))
        {
            throw new InvalidOperationException($"Duplicate pending web input sequence: {key.Sequence}");
        }

        return completion;
    }

    public bool TryComplete(PendingWebInputKey key, WebInputAcknowledgement acknowledgement) =>
        _pending.TryGetValue(key, out var completion) && completion.TrySetResult(acknowledgement);

    public bool Remove(PendingWebInputKey key) => _pending.TryRemove(key, out _);

    public void FailSession(int generation, string sessionId, string message)
    {
        foreach (var (key, completion) in _pending)
        {
            if (key.Generation == generation && string.Equals(key.SessionId, sessionId, StringComparison.Ordinal))
            {
                completion.TrySetException(new WebInputException(message, sequence: key.Sequence));
            }
        }
    }

    public void FailAll(string message)
    {
        foreach (var (key, completion) in _pending)
        {
            completion.TrySetException(new WebInputException(message, sequence: key.Sequence));
        }
    }
}

internal static class WebInputAcknowledgementParser
{
    public static bool TryParse(JsonElement root, out WebInputAcknowledgement? acknowledgement)
    {
        acknowledgement = null;
        if (!root.TryGetProperty("ackSequence", out var sequenceElement) || !sequenceElement.TryGetInt32(out var sequence))
        {
            return false;
        }

        var status = WebInputStatus.Completed;
        if (root.TryGetProperty("status", out var statusElement) && statusElement.ValueKind == JsonValueKind.String)
        {
            status = statusElement.GetString()?.ToLowerInvariant() switch
            {
                "cancelled" => WebInputStatus.Cancelled,
                "failed" => WebInputStatus.Failed,
                _ => WebInputStatus.Completed,
            };
        }

        acknowledgement = new WebInputAcknowledgement(
            sequence,
            status,
            GetString(root, "inputType") ?? string.Empty,
            root.TryGetProperty("viewportRevision", out var viewportRevision) && viewportRevision.TryGetInt32(out var revision)
                ? revision
                : null,
            GetDouble(root, "finalX"),
            GetDouble(root, "finalY"),
            GetString(root, "error"),
            GetString(root, "deliveryMode"),
            GetString(root, "targetFrameId"),
            GetString(root, "targetSource"),
            GetBoolean(root, "documentFocused"),
            GetString(root, "visibilityState"),
            GetBoolean(root, "pointerLocked"),
            GetDouble(root, "requestedDeltaX"),
            GetDouble(root, "requestedDeltaY"),
            GetDouble(root, "observedDeltaX"),
            GetDouble(root, "observedDeltaY"),
            GetDouble(root, "anchorX"),
            GetDouble(root, "anchorY"));
        return true;
    }

    private static string? GetString(JsonElement root, string propertyName) =>
        root.TryGetProperty(propertyName, out var element) && element.ValueKind == JsonValueKind.String
            ? element.GetString()
            : null;

    private static double? GetDouble(JsonElement root, string propertyName) =>
        root.TryGetProperty(propertyName, out var element) && element.ValueKind == JsonValueKind.Number && element.TryGetDouble(out var value)
            ? value
            : null;

    private static bool? GetBoolean(JsonElement root, string propertyName) =>
        root.TryGetProperty(propertyName, out var element) && element.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? element.GetBoolean()
            : null;

}

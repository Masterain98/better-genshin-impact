using System;
using System.Collections.Concurrent;
using System.Text.Json;
using System.Threading.Tasks;

namespace BetterGenshinImpact.GameTask.WebCloudGenshin;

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
    string? Error);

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
            GetString(root, "error"));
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

}

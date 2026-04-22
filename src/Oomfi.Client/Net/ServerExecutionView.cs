namespace Oomfi.Client.Net;

/// <summary>
/// Snapshot of server execution state for the Runner/queue panel.
/// Port of <c>net/server_execution_view.py:ServerExecutionView</c>.
/// </summary>
public sealed record ServerExecutionView(
    bool Connected,
    bool Reconnecting,
    bool Executing,
    int QueueRemaining,
    int ActiveCount,
    string? PromptId,
    string? NodeId,
    double Progress,
    int ProgressValue,
    int ProgressMax,
    int CachedCount,
    int ExecutedCount,
    ExecutionError? Error,
    RunMode RunMode,
    int BatchCount);

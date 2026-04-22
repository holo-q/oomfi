namespace Oomfi.Gui.Windows;

/// <summary>Execution queue display with task management and server visibility.</summary>
public sealed class QueueWindow : BaseWindow
{
    private static readonly Vec4 ColExecuting = new(0.2f, 0.8f, 0.2f, 1.0f);
    private static readonly Vec4 ColError = new(1.0f, 0.3f, 0.3f, 1.0f);

    // TODO[integration]: AppNet, ServerExecutionView (W14), QueueStatus (W12),
    //                    WorkflowOutputHistory (W14).
    private object? _server;
    private readonly object _outputHistory;
    private readonly Func<string?, string> _workflowLabel;
    private object? _pendingQueue;
    private bool _pollInFlight;
    private double _lastPollAt;

    /// <summary>Optional callback when the user chooses to reveal a queued prompt's output.</summary>
    public Action<string>? OnRevealPrompt { get; set; }

    public QueueWindow(object app, object outputHistory, Func<string?, string> workflowLabel)
        : base(app, "Queue")
    {
        _outputHistory = outputHistory;
        _workflowLabel = workflowLabel;
    }

    public void BindServer(object server)
    {
        _server = server;
        _pendingQueue = null;
        _pollInFlight = false;
        _lastPollAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;
    }

    public override void GuiInside()
    {
        var server = _server;
        if (server is null)
        {
            ImGui.TextDisabled("Not connected");
            return;
        }
        // TODO[integration]: port status/execution/error/queue/stats/controls sections
    }
}

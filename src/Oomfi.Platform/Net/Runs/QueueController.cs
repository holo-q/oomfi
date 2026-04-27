using Oomfi.Platform.Net.Client;
using Oomfi.Platform.Net.Http.State;

namespace Oomfi.Platform.Net.Runs;

public sealed class QueueController
{
    private static readonly TraceLogger _log = TraceLogger.Get("comfy.queue_controller");

    /// <summary>
    /// Upper bound matching ComfyUI's Comfy.QueueButton.BatchCountLimit default.
    /// Kept as a module constant so UI + server agree on the clamp without
    /// tracking the number through function parameters.
    /// </summary>
    public const int BATCH_COUNT_LIMIT = 1024;

    public INotifier? notifier;

    private RunMode _runMode    = RunMode.Manual;
    private int     _batchCount = 1;

    private readonly ComfyClient _client;
    private readonly WsListener  _listener;

    public QueueStatus Status { get; private set; } = new();

    public QueueController(ComfyClient client, WsListener listener)
    {
        _client   = client;
        _listener = listener;
    }

    // Runner-side queue policy. It lives with the queue actor because these
    // values decide how the next prompt is queued; renderers only project it.
    public RunMode RunMode
    {
        get => _runMode;
        set
        {
            if (_runMode == value) return;
            _log.TraceEvent("runner.mode.change", value.ToString());
            _runMode = value;
        }
    }

    public int BatchCount
    {
        get => _batchCount;
        set
        {
            int clamped = Math.Max(1, Math.Min(BATCH_COUNT_LIMIT, value));
            if (clamped == _batchCount) return;
            _log.TraceEvent("runner.batch.change", $"count={clamped}");
            _batchCount = clamped;
        }
    }

    /// <summary>
    /// Running + pending queue items. Matches ComfyUI frontend's
    /// <c>activeJobsCount</c> shape: a count the Runner shows when non-zero
    /// and pulses to telegraph live work.
    /// </summary>
    public int GetActiveCount() => Status.Running.Count + Status.Pending.Count;

    public void SetStatus(QueueStatus? queueStatus)
        => Status = queueStatus ?? new QueueStatus();

}

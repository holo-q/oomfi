namespace Oomfi.Platform.Net.Runs;

/// <summary>
/// How the Runner decides when to queue the next prompt.
///
/// <c>Manual</c> is the classic "click Run" flow. <c>OnChange</c> auto-queues
/// whenever the workflow is mutated (debounced). <c>InstantIdle</c>/
/// <c>InstantRunning</c> keep the queue full by auto-requeuing right after
/// each completion, with the running state so the button can render "Stop"
/// while the loop is active. Matches ComfyUI's QueueSettingsStore modes.
/// Port of <c>net/run_mode.py:RunMode</c>.
/// </summary>
public enum RunMode
{
    Manual,
    OnChange,
    InstantIdle,
    InstantRunning
}

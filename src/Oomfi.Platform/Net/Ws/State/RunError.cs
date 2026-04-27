namespace Oomfi.Platform.Net.Ws.State;

/// <summary>
/// Prompt failed with an exception on a specific node.
///
/// Used by WSListener to store structured error state and by the GUI layer
/// (console window / server view) to display error details.
/// Port of <c>client/execution_error.py:ExecutionError</c>.
/// </summary>
public sealed class RunError
{
    public string       PromptId         { get; set; } = "";
    public string       NodeId           { get; set; } = "";
    public string       NodeType         { get; set; } = "";
    public string       ExceptionType    { get; set; } = "";
    public string       ExceptionMessage { get; set; } = "";
    public List<string> Traceback        { get; set; } = new();
}

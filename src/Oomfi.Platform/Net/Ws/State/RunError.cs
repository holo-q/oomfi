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
    public string       promptId         = "";
    public string       nodeId           = "";
    public string       nodeType         = "";
    public string       exceptionType    = "";
    public string       exceptionMessage = "";
    public List<string> traceback        = new();
}

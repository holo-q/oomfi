// Server-facing actors: AppNet (live connection + ComfyClient), ModelCatalog
// (server-hosted model list), OmfiExecutionChromeProvider (execution status
// chrome rail). All three bind in OnSetup once the net instance exists.
namespace Oomfi;

public partial class OomfiApp {
    private AppNet                      _net;
    private ModelCatalog                _modelCatalog;
    private OmfiExecutionChromeProvider _executionChrome;

    public AppNet Net =>
        _net ?? throw new InvalidOperationException("OomfiApp.Net accessed before OnSetup.");
}

namespace Oomfi.Gui.Windows;

/// <summary>
/// Server-backed model library with direct assign-into-node actions.
/// Browsable list of server models with selected-node assignment affordances.
/// </summary>
public sealed class ModelBrowserWindow : BaseWindow
{
    // TODO[integration]: ModelCatalog (W14), WorkflowGraph (W13), ModelAssignmentTarget (W12)
    private readonly object _catalog;
    private readonly Func<object?> _activeWorkflow;
    private readonly Func<string?> _selectedNodeId;

    public Dictionary<string, List<string>> Models { get; private set; } = new();
    public string FilterText { get; set; } = "";

    private string _selectedFolder;
    private string? _selectedModel;
    private bool _loading;
    private Dictionary<string, List<string>>? _pendingModels;
    private double _lastRefreshAt;

    public ModelBrowserWindow(
        object app,
        object catalog,
        Func<object?> activeWorkflow,
        Func<string?> selectedNodeId)
        : base(app, "Model Browser")
    {
        _catalog = catalog;
        _activeWorkflow = activeWorkflow;
        _selectedNodeId = selectedNodeId;
        _selectedFolder = ""; // TODO[integration]: catalog.get_sections()[0].name
        RequestRefresh();
    }

    public override void GuiInside()
    {
        DrainFetch();
        // TODO[integration]: if catalog.is_connected && Models empty && !loading → RequestRefresh.
        GuiToolbar();
        ImGui.Separator();

        if (Models.Count == 0 && !_loading)
        {
            ImGui.TextDisabled("Connect to a ComfyUI server to browse models");
            return;
        }

        var avail = ImGui.GetContentRegionAvail();
        var leftW = MathF.Min(180.0f, MathF.Max(140.0f, avail.X * 0.28f));

        ImGui.BeginChild("##model_folders", new Vec2(leftW, 0), ImGuiChildFlags.Borders);
        GuiFolders();
        ImGui.EndChild();

        ImGui.SameLine();
        ImGui.BeginChild("##model_browser_main", new Vec2(0, 0));
        GuiModels();
        ImGui.Separator();
        GuiTargets();
        ImGui.EndChild();
    }

    private void GuiToolbar()
    {
        if (ImGui.Button("Refresh") && !_loading) RequestRefresh();
        ImGui.SameLine();
        var filt = FilterText;
        if (ImGui.InputTextWithHint("##model_filter", "Filter models", ref filt, 256))
            FilterText = filt;
        if (_loading)
        {
            ImGui.SameLine();
            ImGui.TextDisabled("Loading model folders...");
        }
    }

    private void GuiFolders()
    {
        // TODO[integration]: iterate catalog sections, show label/count, select.
    }

    private void GuiModels()
    {
        var models = MatchingModels(_selectedFolder);
        if (models.Count == 0)
        {
            ImGui.TextDisabled("No models in this category");
            return;
        }
        foreach (var name in models)
        {
            var selected = name == _selectedModel;
            if (ImGui.Selectable(name, selected)) _selectedModel = name;
        }
    }

    private void GuiTargets()
    {
        // TODO[integration]: ModelAssignmentTarget iteration + Assign buttons.
        ImGui.TextDisabled("Select a node with model-like inputs to assign directly");
    }

    private List<string> MatchingModels(string folderName)
    {
        if (!Models.TryGetValue(folderName, out var items)) return [];
        var needle = FilterText.Trim().ToLowerInvariant();
        if (needle.Length == 0) return items;
        return items.Where(it => it.ToLowerInvariant().Contains(needle)).ToList();
    }

    public void RequestRefresh()
    {
        // TODO[integration]: catalog.request_catalog(AcceptModelCatalog)
        _loading = true;
        _lastRefreshAt = Environment.TickCount64 / 1000.0;
    }

    public void Refresh() => RequestRefresh();

    public void RequestRefreshIfStale(double staleAfterSeconds = 3.0)
    {
        if (_loading) return;
        if (Environment.TickCount64 / 1000.0 - _lastRefreshAt < staleAfterSeconds) return;
        RequestRefresh();
    }

    private void AcceptModelCatalog(Dictionary<string, List<string>> models) => _pendingModels = models;

    private void DrainFetch()
    {
        if (_pendingModels is null) return;
        Models = _pendingModels;
        _pendingModels = null;
        _loading = false;
        if (!Models.ContainsKey(_selectedFolder))
            _selectedFolder = Models.Keys.FirstOrDefault() ?? _selectedFolder;
        if (_selectedModel is not null && (!Models.TryGetValue(_selectedFolder, out var list) || !list.Contains(_selectedModel)))
            _selectedModel = null;
    }
}

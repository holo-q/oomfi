namespace Oomfi;

/// <summary>
/// Server-backed model library with direct assign-into-node actions.
/// Browsable list of server models with selected-node assignment affordances.
/// </summary>
public sealed class ModelBrowserWindow : BaseWindow<OomfiApp>
{
    private readonly ModelCatalog         _catalog;
    private readonly Func<WorkflowGraph?> _activeWorkflow;
    private readonly Func<string?>        _selectedNodeId;

    public Dictionary<string, List<string>> Models     { get; private set; } = new();
    public string                           FilterText { get; set; }         = "";

    private string                            _selectedFolder;
    private string?                           _selectedModel;
    private bool                              _loading;
    private Dictionary<string, List<string>>? _pendingModels;
    private double                            _lastRefreshAt;

    public override string  Title => "Model Browser";
    public override string? Icon  => null;

    public ModelBrowserWindow(
        OomfiApp app,
        ModelCatalog catalog,
        Func<WorkflowGraph?> activeWorkflow,
        Func<string?> selectedNodeId)
        : base(app)
    {
        _catalog        = catalog;
        _activeWorkflow = activeWorkflow;
        _selectedNodeId = selectedNodeId;
        ImmutableArray<ModelCatalogSection> sections = _catalog.GetSections();
        _selectedFolder = sections.Length > 0 ? sections[0].Name : "";
        RequestRefresh();
    }

    public override void GUI_Inside()
    {
        DrainFetch();
        if (_catalog.IsConnected && Models.Count == 0 && !_loading)
            RequestRefresh();
        GuiToolbar();
        ImGui.Separator();

        if (Models.Count == 0 && !_loading)
        {
            ImGui.TextDisabled("Connect to a ComfyUI server to browse models");
            return;
        }

        Vector2 avail = ImGui.GetContentRegionAvail();
        float     leftW = MathF.Min(180.0f, MathF.Max(140.0f, avail.X * 0.28f));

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
        string? filt = FilterText;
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
        foreach (ModelCatalogSection section in _catalog.GetSections())
        {
            string folderName = section.Name;
            string label      = section.Label;
            int count      = Models.TryGetValue(folderName, out List<string>? items) ? items.Count : 0;
            bool selected   = folderName == _selectedFolder;
            if (ImGui.Selectable($"{label} ({count})", selected))
                _selectedFolder = folderName;
        }
    }

    private void GuiModels()
    {
        List<string> models = MatchingModels(_selectedFolder);
        if (models.Count == 0)
        {
            ImGui.TextDisabled("No models in this category");
            return;
        }
        foreach (string name in models)
        {
            bool selected                                         = name == _selectedModel;
            if (ImGui.Selectable(name, selected)) _selectedModel = name;
        }
    }

    private void GuiTargets()
    {
        List<ModelAssignmentTarget> targets = AssignableTargets();
        if (targets.Count == 0)
        {
            ImGui.TextDisabled("Select a node with model-like inputs to assign directly");
            return;
        }

        ImGui.TextDisabled("Assign to selected node");
        string? model = _selectedModel;
        if (string.IsNullOrEmpty(model))
            ImGui.TextDisabled("Pick a model above");

        foreach (ModelAssignmentTarget target in targets)
        {
            ImGui.Separator();
            ImGui.Text($"{target.NodeLabel}  {target.PinName}");
            ImGui.TextDisabled(string.IsNullOrEmpty(target.CurrentValue) ? "(empty)" : target.CurrentValue);
            if (!string.IsNullOrEmpty(target.FolderHint))
            {
                ImGui.SameLine();
                ImGui.TextDisabled($"[{target.FolderHint}]");
            }

            bool canAssign = !string.IsNullOrEmpty(model);
            if (!canAssign) ImGui.BeginDisabled();
            if (ImGui.Button($"Assign##{target.NodeId}:{target.PinName}") && model is not null)
                AssignModel(target, model);
            if (!canAssign) ImGui.EndDisabled();
        }
    }

    private List<string> MatchingModels(string folderName)
    {
        if (!Models.TryGetValue(folderName, out List<string>? items)) return new List<string>();
        string needle = FilterText.Trim().ToLowerInvariant();
        if (needle.Length == 0) return items;
        List<string> filtered = new();
        foreach (string item in items)
        {
            if (item.ToLowerInvariant().Contains(needle))
                filtered.Add(item);
        }
        return filtered;
    }

    private List<ModelAssignmentTarget> AssignableTargets()
    {
        WorkflowGraph? workflow = _activeWorkflow();
        string?        nodeId   = _selectedNodeId();
        if (workflow is null || nodeId is null) return new List<ModelAssignmentTarget>();
        return _catalog.QueryTargets(
            workflow,
            nodeId,
            ComfyParamSurfaceHelpers.IsEditable);
    }

    private void AssignModel(ModelAssignmentTarget target, string modelName)
    {
        WorkflowGraph? workflow = _activeWorkflow();
        if (workflow is null) return;
        _catalog.Assign(
            workflow,
            target.NodeId,
            target.PinName,
            modelName);
    }

    public void RequestRefresh()
    {
        if (_loading || !_catalog.IsConnected) return;
        _loading       = true;
        _lastRefreshAt = Environment.TickCount64 / 1000.0;
        _catalog.RequestCatalog(AcceptModelCatalog);
    }

    public void Refresh() => RequestRefresh();

    public void RequestRefreshIfStale(double staleAfterSeconds = 3.0)
    {
        if (_loading || !_catalog.IsConnected) return;
        if (Environment.TickCount64 / 1000.0 - _lastRefreshAt < staleAfterSeconds) return;
        RequestRefresh();
    }

    private void AcceptModelCatalog(IReadOnlyDictionary<string, List<string>> models) =>
        _pendingModels = new Dictionary<string, List<string>>(models);

    private void DrainFetch()
    {
        if (_pendingModels is null) return;
        Models         = _pendingModels;
        _pendingModels = null;
        _loading       = false;
        if (!Models.ContainsKey(_selectedFolder))
        {
            ImmutableArray<ModelCatalogSection> sections = _catalog.GetSections();
            _selectedFolder = FirstModelKey() ?? (sections.Length > 0 ? sections[0].Name : _selectedFolder);
        }
        if (_selectedModel is not null && (!Models.TryGetValue(_selectedFolder, out List<string>? list) || !list.Contains(_selectedModel)))
            _selectedModel = null;
    }

    private string? FirstModelKey()
    {
        foreach (string key in Models.Keys)
            return key;
        return null;
    }
}

using Oomfi.Platform.Graph;
using Oomfi.Platform.Net;
using Oomfi.Platform.Net.Catalog;
using Oomfi.Platform.Render;

using Vibekit.Nodes.Identity;
using Vibekit.Nodes.Schema;
using Vibekit.Platform;

namespace Oomfi.Windows;

/// <summary>
/// Server-backed model library with direct assign-into-node actions.
/// Browsable list of server models with selected-node assignment affordances.
/// </summary>
public sealed class ModelBrowserWindow : BaseWindow
{
    public override string  Title => "Model Browser";
    public override string? Icon  => null;

    private readonly ComfyNet                           _net;
    private readonly Dictionary<string, List<string>> _models = new();
    private readonly Func<WorkflowGraph?>             _getActiveWorkflow;
    private readonly Func<INodeProvider?>             _getNodeProvider;
    private readonly Func<NodeKey?>                   _getSelectedNode;

    public string filterText = "";

    private string                            _selectedFolder;
    private string?                           _selectedModel;
    private bool                              _loading;
    private Dictionary<string, List<string>>? _pendingModels;
    private double                            _lastRefreshAt;

    private ModelCatalog ModelCatalog => _net.modelCatalog;

    public ModelBrowserWindow(
        AppKit app,
        ComfyNet net,
        Func<WorkflowGraph?> getActiveWorkflow,
        Func<INodeProvider?> getNodeProvider,
        Func<NodeKey?> getSelectedNode)
        : base(app)
    {
        _net               = net;
        _getActiveWorkflow = getActiveWorkflow;
        _getNodeProvider   = getNodeProvider;
        _getSelectedNode   = getSelectedNode;

        ImmutableArray<ModelCatalog.Section> sections = ModelCatalog.GetSections();
        _selectedFolder = sections.Length > 0 ? sections[0].Name : "";
        RequestRefresh();
    }

    public override void GUI_Inside()
    {
        DrainFetch();
        if (_net.client.IsConnected && _models.Count == 0 && !_loading)
            RequestRefresh();
        GUI_Toolbar();
        ig.Separator();

        if (_models.Count == 0 && !_loading)
        {
            ig.TextDisabled("Connect to a ComfyUI server to browse models");
            return;
        }

        Vec2  avail = ig.GetContentRegionAvail();
        float leftW = MathF.Min(180.0f, MathF.Max(140.0f, avail.X * 0.28f));

        ig.BeginChild("##model_folders", new Vec2(leftW, 0), ImGuiChildFlags.Borders);
        GUI_Folders();
        ig.EndChild();

        ig.SameLine();
        ig.BeginChild("##model_browser_main", new Vec2(0, 0));
        GUI_Models();
        ig.Separator();
        GUI_Targets();
        ig.EndChild();
    }

    private void GUI_Toolbar()
    {
        if (ig.Button("Refresh") && !_loading) RequestRefresh();
        ig.SameLine();
        ig.InputTextWithHint("##model_filter", "Filter models", ref filterText, 256);
        if (_loading)
        {
            ig.SameLine();
            ig.TextDisabled("Loading model folders...");
        }
    }

    private void GUI_Folders()
    {
        foreach (ModelCatalog.Section section in ModelCatalog.GetSections())
        {
            string folderName = section.Name;
            string label      = section.Label;
            int    count      = _models.TryGetValue(folderName, out List<string>? items) ? items.Count : 0;
            bool   selected   = folderName == _selectedFolder;
            if (ig.Selectable($"{label} ({count})", selected))
                _selectedFolder = folderName;
        }
    }

    private void GUI_Models()
    {
        List<string> models = FindMatchingModels(_selectedFolder);
        if (models.Count == 0)
        {
            ig.TextDisabled("No models in this category");
            return;
        }
        foreach (string name in models)
        {
            bool selected                                     = name == _selectedModel;
            if (ig.Selectable(name, selected)) _selectedModel = name;
        }
    }

    private void GUI_Targets()
    {
        List<ModelAssignmentTarget> targets = GetAssignableTargets();
        if (targets.Count == 0)
        {
            ig.TextDisabled("Select a node with model-like inputs to assign directly");
            return;
        }

        ig.TextDisabled("Assign to selected node");
        string? model = _selectedModel;
        if (string.IsNullOrEmpty(model))
            ig.TextDisabled("Pick a model above");

        foreach (ModelAssignmentTarget target in targets)
        {
            ig.Separator();
            ig.Text($"{target.NodeLabel}  {target.PinName}");
            ig.TextDisabled(string.IsNullOrEmpty(target.CurrentValue) ? "(empty)" : target.CurrentValue);
            if (!string.IsNullOrEmpty(target.FolderHint))
            {
                ig.SameLine();
                ig.TextDisabled($"[{target.FolderHint}]");
            }

            bool canAssign = !string.IsNullOrEmpty(model);
            if (!canAssign) ig.BeginDisabled();
            if (ig.Button($"Assign##{target.Node}:{target.PinName}") && model is not null)
                AssignModel(target, model);
            if (!canAssign) ig.EndDisabled();
        }
    }

    private List<string> FindMatchingModels(string folderName)
    {
        if (!_models.TryGetValue(folderName, out List<string>? items)) return new List<string>();
        string needle = filterText.Trim().ToLowerInvariant();
        if (needle.Length == 0) return items;
        List<string> filtered = new();
        foreach (string item in items)
        {
            if (item.ToLowerInvariant().Contains(needle))
                filtered.Add(item);
        }
        return filtered;
    }

    private List<ModelAssignmentTarget> GetAssignableTargets()
    {
        WorkflowGraph? workflow = _getActiveWorkflow();
        NodeKey?       node     = _getSelectedNode();
        if (workflow is null || node is null) return new List<ModelAssignmentTarget>();
        return ModelCatalog.QueryTargets(
            workflow,
            _getNodeProvider() ?? _net.nodeCatalog,
            node.Value,
            ComfyParamSurfaceHelpers.IsEditable);
    }

    private void AssignModel(ModelAssignmentTarget target, string modelName)
    {
        WorkflowGraph? workflow = _getActiveWorkflow();
        if (workflow is null) return;
        ModelCatalog.Assign(
            workflow,
            target.Node,
            target.PinName,
            modelName);
    }

    public void RequestRefresh()
    {
        if (_loading || !_net.client.IsConnected) return;
        _loading       = true;
        _lastRefreshAt = Environment.TickCount64 / 1000.0;
        ModelCatalog.RequestCatalog(AcceptModelCatalog);
    }

    public void Refresh() => RequestRefresh();

    public void RequestRefreshIfStale(double staleAfterSeconds = 3.0)
    {
        if (_loading || !_net.client.IsConnected) return;
        if (Environment.TickCount64 / 1000.0 - _lastRefreshAt < staleAfterSeconds) return;
        RequestRefresh();
    }

    private void AcceptModelCatalog(IReadOnlyDictionary<string, List<string>> models)
    {
        _pendingModels = new Dictionary<string, List<string>>(models);
    }

    private void DrainFetch()
    {
        if (_pendingModels is null) return;
        _models.Clear();
        foreach (var kvp in _pendingModels)
            _models.Add(kvp.Key, kvp.Value);

        _pendingModels = null;
        _loading       = false;
        if (!_models.ContainsKey(_selectedFolder))
        {
            ImmutableArray<ModelCatalog.Section> sections = ModelCatalog.GetSections();
            _selectedFolder = FirstModelKey() ?? (sections.Length > 0 ? sections[0].Name : _selectedFolder);
        }
        if (_selectedModel is not null && (!_models.TryGetValue(_selectedFolder, out List<string>? list) || !list.Contains(_selectedModel)))
            _selectedModel = null;
    }

    private string? FirstModelKey()
    {
        foreach (string key in _models.Keys)
            return key;
        return null;
    }
}

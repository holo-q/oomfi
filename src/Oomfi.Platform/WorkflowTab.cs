using Oomfi.Platform.Graph;
using Oomfi.Platform.Ids;
using Oomfi.Platform.Net.Catalog;
using Oomfi.Platform.Net.Media;
using Oomfi.Platform.Net.Runs;

using Vibekit.Nodes.Identity;
using Vibekit.Nodes.Schema;
using Vibekit.Platform.Workspace;

namespace Oomfi.Platform;

public class WorkflowTab : WorkspaceTab, IDisposable, INodeProvider
{
    private static readonly TraceLogger _log = TraceLogger.Get(nameof(WorkflowTab));

    public readonly WorkflowGraph graph;


    public INotifier?                     notifier;
    public Action<WorkflowGraph, string>? saveWorkflow;
    public NodeCatalog?                   nodeCatalog;

    // Workflow-local artifact/run timeline. Cross-tab routing lives on
    // OomfiWorkspace; renderer texture lifetime and transient live previews are
    // held by ImageArtifactStore so history stays metadata-only.
    public readonly List<ImageArtifact>             artifacts = [];
    public readonly Dictionary<PromptId, PromptRun> runs      = new();

    public ArtifactId? selectedArtifact;
    public int         artifactVersion;

    private string? _pendingSavePath;
    private int     _nextArtifactOrdinal;

    private readonly Action<Action<string>>?     _saveFileDialog;
    private readonly Dictionary<string, NodeDef> _fallbackTypes = new(StringComparer.Ordinal);

    public WorkflowTab(WorkflowGraph graph)
    {
        this.graph = graph;
        this.graph.SetNodeProvider(this);
    }

    /// <summary>
    /// Missing-node schemas are workflow-tab state, not graph topology. WorkflowIO
    /// synthesizes them at the serde boundary; this owner keeps them available for
    /// editor rendering and for save-time named-pin to output-index conversion.
    /// </summary>
    public IReadOnlyDictionary<string, NodeDef> FallbackTypes => _fallbackTypes;

    public void ReplaceFallbackTypes(IReadOnlyDictionary<string, NodeDef> fallbackTypes)
    {
        _fallbackTypes.Clear();
        foreach ((string typeId, NodeDef def) in fallbackTypes)
            _fallbackTypes[typeId] = def;
    }

    public NodeDef? GetNodeDef(NodeTypeKey type)
    {
        string typeId = type;
        return nodeCatalog?.GetNodeDef(type) ?? _fallbackTypes.GetValueOrDefault(typeId);
    }

    public IReadOnlyList<NodeDef> GetNodeDefs()
    {
        List<NodeDef>   defs = nodeCatalog?.GetNodeDefs().ToList() ?? [];
        HashSet<string> seen = defs.Select(t => t.TypeId).ToHashSet(StringComparer.Ordinal);
        foreach ((string typeId, NodeDef def) in _fallbackTypes)
        {
            if (seen.Add(typeId))
                defs.Add(def);
        }
        return defs;
    }

    public HashSet<string> GetMissingNodeTypes(NodeCatalog catalog) =>
        WorkflowIO.GetMissingNodeTypes(graph, catalog);

    public PromptRun AddPrompt(PromptId prompt, int? queueNumber = null)
    {
        if (prompt.IsEmpty)
            throw new ArgumentException("Cannot add an empty prompt.", nameof(prompt));
        if (runs.TryGetValue(prompt, out PromptRun? existing))
        {
            _log.TraceWarn("workflow.prompt.add.duplicate", $"workflow={ID} prompt={prompt}");
            return existing;
        }

        PromptRun run = new()
        {
            prompt      = prompt,
            workflow    = WorkflowId.From(ID),
            ordinal     = _nextArtifactOrdinal++,
            queueNumber = queueNumber
        };
        runs[prompt] = run;
        _log.TraceEvent("workflow.prompt.added", $"workflow={ID} prompt={prompt}");
        return run;
    }

    public PromptRun? GetRun(PromptId? prompt) =>
        prompt is not { } promptId ? null : runs.GetValueOrDefault(promptId);

    public ImageArtifact AddArtifact(
        int width,
        int height,
        ImageRef image,
        PromptId? prompt = null,
        NodeId? artifactNode = null)
    {
        ImageArtifact entry = new()
        {
            workflow   = WorkflowId.From(ID),
            prompt     = prompt,
            node       = artifactNode,
            ordinal    = _nextArtifactOrdinal++,
            width      = width,
            height     = height,
            filename   = image.Filename,
            subfolder  = image.Subfolder,
            type       = image.Type
        };
        artifacts.Add(entry);
        selectedArtifact = entry.artifact;
        artifactVersion++;

        if (prompt is { } promptId && !promptId.IsEmpty)
        {
            PromptRun run = GetRun(promptId) ?? AddPrompt(promptId);
            run.artifacts.Add(entry.artifact);
            run.lastArtifactAt = entry.createdAt;
        }

        _log.TraceEvent("workflow.artifact.added", $"workflow={ID} artifact={entry.artifact}");
        return entry;
    }

    public void RecordLivePreview(PromptId? prompt, double createdAt)
    {
        artifactVersion++;
        if (prompt is { } promptId && GetRun(promptId) is { } run)
            run.lastPreviewAt = createdAt;

        _log.TraceEvent("workflow.preview.recorded", $"workflow={ID} prompt={prompt}");
    }

    public PromptId? GetLatestRunningPrompt()
    {
        PromptRun? latest = null;
        foreach (PromptRun run in runs.Values)
        {
            if (run.finishedAt is not null) continue;
            if (latest is null || (run.startedAt ?? run.queuedAt) > (latest.startedAt ?? latest.queuedAt))
                latest = run;
        }
        return latest?.prompt;
    }

    public PromptId? GetLatestPreviewPrompt()
    {
        PromptRun? latest = null;
        foreach (PromptRun run in runs.Values)
        {
            if (run.lastPreviewAt is null) continue;
            if (latest is null || run.lastPreviewAt.Value > latest.lastPreviewAt!.Value)
                latest = run;
        }
        return latest?.prompt;
    }

    public IReadOnlyList<ImageArtifact> Artifacts => artifacts;

    public ImageArtifact? DisplayArtifact => SelectedArtifact ?? (artifacts.Count > 0 ? artifacts[^1] : null);

    public ImageArtifact? SelectedArtifact
    {
        get
        {
            if (selectedArtifact is null) return null;
            for (int i = artifacts.Count - 1; i >= 0; i--)
                if (artifacts[i].artifact == selectedArtifact)
                    return artifacts[i];
            return null;
        }
    }

    public bool SelectArtifact(ArtifactId artifact)
    {
        for (int i = 0; i < artifacts.Count; i++)
        {
            if (artifacts[i].artifact != artifact) continue;
            selectedArtifact = artifact;
            _log.TraceEvent("workflow.artifact.selected", $"workflow={ID} artifact={artifact}");
            return true;
        }
        return false;
    }

    public ImageArtifact? GetArtifact(ArtifactId artifact)
    {
        for (int i = artifacts.Count - 1; i >= 0; i--)
            if (artifacts[i].artifact == artifact)
                return artifacts[i];
        return null;
    }

    public ImageArtifact? GetLatestArtifactForNode(NodeId node)
    {
        for (int i = artifacts.Count - 1; i >= 0; i--)
            if (artifacts[i].node == node)
                return artifacts[i];
        return null;
    }

    internal List<ImageArtifact> RemoveArtifactsForPrompt(PromptId prompt)
    {
        List<ImageArtifact> removed = artifacts.Where(entry => entry.prompt == prompt).ToList();
        if (removed.Count == 0)
        {
            runs.Remove(prompt);
            return removed;
        }

        HashSet<ArtifactId> doomed = removed.Select(entry => entry.artifact).ToHashSet();
        artifacts.RemoveAll(entry => doomed.Contains(entry.artifact));
        if (selectedArtifact is { } selected && doomed.Contains(selected))
            selectedArtifact = artifacts.Count > 0 ? artifacts[^1].artifact : null;
        runs.Remove(prompt);
        artifactVersion++;
        _log.TraceEvent("workflow.prompt.artifacts.removed", $"workflow={ID} prompt={prompt} count={removed.Count}");
        return removed;
    }

    public Dictionary<string, object?> ToFormatAPI(NodeCatalog catalog) =>
        WorkflowIO.WorkflowToApiFormat(graph, catalog, FallbackTypes);

    /// <summary>Save to current path, or fall through to save_as if no path set.</summary>
    public void Save()
    {
        string? path = savePath;
        if (string.IsNullOrEmpty(path))
        {
            _log.TraceEvent("workflow.save.routed", "save_as");
            SaveAs();
            return;
        }
        _log.TraceEvent("workflow.save.routed", $"save path={path}");
        WriteTo(path);
    }

    public void SaveAs()
    {
        void AcceptSavePath(string path)
        {
            _pendingSavePath = path;
            _log.TraceEvent("workflow.dialog.selected", $"save_as path={path}");
        }

        _log.TraceEvent("workflow.dialog.requested", "save_as");
        if (_saveFileDialog is null)
        {
            _log.TraceWarn("workflow.dialog.not_connected", "save_as");
            notifier?.Push("Save dialog is not connected", 3.0);
            return;
        }
        try
        {
            _saveFileDialog(AcceptSavePath);
        } catch (Exception exc)
        {
            _log.TraceErr("workflow.dialog.save_as.failed", exc.GetType().Name);
            notifier?.Push($"Save dialog failed: {exc.Message}", 5.0);
        }
    }

    // ════════════════════════════════════════════════════════════════════
    // Per-frame drain — consumes async dialog results on the GUI thread
    // ════════════════════════════════════════════════════════════════════

    /// <summary>Drain pending file dialog results each frame.</summary>
    public void Drain()
    {
        if (_pendingSavePath is not null)
        {
            string? path = _pendingSavePath;
            _pendingSavePath = null;
            _log.TraceEvent("workflow.dialog.accepted", $"save_as path={path}");
            WriteTo(path);
        }
    }

    /// <summary>Reset pending dialog state on exit.</summary>
    public void ClearState()
    {
        _pendingSavePath = null;
    }

    public void Dispose()
    {
        artifacts.Clear();
        runs.Clear();
        selectedArtifact = null;
        artifactVersion++;
    }

    // ════════════════════════════════════════════════════════════════════
    // Private — dialog callbacks + save implementation
    // ════════════════════════════════════════════════════════════════════

    private void WriteTo(string path)
    {
        try
        {
            if (saveWorkflow is null)
            {
                _log.TraceWarn("workflow.save.not_connected", path);
                notifier?.Push("Save is not connected", 3.0);
                return;
            }
            saveWorkflow(graph, path);
            savePath = path;
            _log.TraceEvent("workflow.save.completed", path);
            notifier?.Push($"Saved: {path}", 3.0);
        } catch (Exception exc)
        {
            _log.TraceErr("workflow.save.failed", exc.GetType().Name);
            notifier?.Push($"Save failed: {exc.Message}", 5.0);
        }
    }
}

using Vibekit.Core.Chrome;
using Vibekit.Tracing;

// Port of oomfi/app_net.py — standalone collaborator that owns the live
// ComfyUI server lane. OomfiApp holds one AppNet via its `_net` field.
namespace Oomfi;

/// <summary>
/// Own the live ComfyUI server lane as one actor.
///
/// Low-level transport still lives in <c>Oomfi.Client</c>, but the app
/// should have one authoritative owner for connection lifecycle, queue
/// control, listener wiring, model/image fetches, and server snapshots.
/// That keeps server code together instead of smearing it across
/// runtime/media/window modules.
/// </summary>
public sealed class AppNet
{
    static readonly TraceLogger _trace = TraceLogger.Get("oomfi.app_net");

    readonly NodeRegistry _registry;
    readonly AppWorkspace _workspace;
    readonly AppWindowSet _windowset;
    readonly TextureStore _textures;
    readonly NodeImageStore _nodeImages;
    readonly WorkflowOutputHistory _outputHistory;
    readonly Notifier? _notifier;
    bool _bound;
    SystemStats? _systemStats;

    public ComfyClient Client { get; }
    public WSListener Listener { get; }

    /// <summary>
    /// Queue control actor — owns run mode, batch count, queue status, and
    /// all queue-mutating operations. Injected with a workflow provider
    /// closure so it never reaches into workspace directly.
    /// </summary>
    public QueueController Queue { get; }

    public AppNet(
        string address,
        NodeRegistry registry,
        AppWorkspace workspace,
        AppWindowSet windowset,
        TextureStore textures,
        NodeImageStore nodeImages,
        WorkflowOutputHistory outputHistory,
        Notifier? notifier)
    {
        _registry = registry;
        _workspace = workspace;
        _windowset = windowset;
        _textures = textures;
        _nodeImages = nodeImages;
        _outputHistory = outputHistory;
        _notifier = notifier;
        Client = new ComfyClient(address);
        Listener = new WSListener();

        // QueueController's workflowProvider delegate expects a
        // (WorkflowGraph, string?) tuple with NAMED tuple fields matching the
        // declared Func. CS0407 was raised because the nested method's return
        // type inferred to the unnamed-tuple shape; naming them (Graph, ActiveId)
        // matches the delegate signature exactly.
        (WorkflowGraph Graph, string? ActiveId)? WorkflowProvider()
        {
            var wf = _workspace.Workflow;
            if (wf is null) return null;
            return (wf, _workspace.ActiveId);
        }

        Queue = new QueueController(
            client: Client,
            listener: Listener,
            notifier: notifier,
            workflowProvider: WorkflowProvider,
            outputHistory: outputHistory,
            workspaceLabel: workspace.GetLabel,
            onRefresh: RefreshPanels);
    }

    public string Address => Client.Address;
    public bool IsConnected => Client.IsConnected;
    public QueueStatus QueueStatus => Queue.QueueStatus;
    public SystemStats? SystemStats => _systemStats;

    public RunMode RunMode
    {
        get => Queue.RunMode;
        set => Queue.RunMode = value;
    }

    public int BatchCount
    {
        get => Queue.BatchCount;
        set => Queue.BatchCount = value;
    }

    public int GetActiveCount() => Queue.GetActiveCount();
    public bool WorkspaceHasWorkflow() => Queue.WorkspaceHasWorkflow();
    public ServerExecutionView ExecutionView() => Queue.ExecutionView();

    /// <summary>
    /// Bind the listener once and wire all server event routes.
    ///
    /// WSListener delivers a single <see cref="ListenerEventArgs"/> kwargs-bag
    /// per event — the private handlers below destructure it. This mirrors the
    /// Python port where the callbacks take <c>**kwargs</c>; we kept the
    /// original per-event argument names (prompt_id, node_id, …) by reading
    /// them off the args struct.
    /// </summary>
    public void Bind()
    {
        if (_bound) return;
        Listener.Bind(Client);
        Listener.On(ListenerEvent.NodeStart, OnNodeStart);
        Listener.On(ListenerEvent.ExecutionComplete, OnExecutionComplete);
        Listener.On(ListenerEvent.ExecutionError, OnExecutionError);
        Listener.On(ListenerEvent.ExecutionInterrupted, OnExecutionInterrupted);
        Listener.On(ListenerEvent.Connected, OnServerConnected);
        Listener.On(ListenerEvent.Reconnected, OnServerReconnected);
        Listener.On(ListenerEvent.Disconnected, OnServerDisconnected);
        Listener.On(ListenerEvent.Reconnecting, OnServerReconnecting);
        Listener.On(ListenerEvent.Preview, OnPreview);
        Listener.On(ListenerEvent.NodeComplete, OnNodeComplete);
        _bound = true;
    }

    public void BindConsole(ConsoleWindow console)
    {
        // TODO[integration]: ConsoleWindow's per-event handlers still use the
        // legacy (promptId, nodeId, …) positional signatures. δ4 owns the
        // Windows/* fan-out; once ConsoleWindow gets rewired to take
        // ListenerEventArgs, these Action<ListenerEventArgs> casts drop.
        Listener.On(ListenerEvent.ExecutionStart, console.OnExecutionStart);
        Listener.On(ListenerEvent.NodeStart, console.OnNodeStart);
        Listener.On(ListenerEvent.NodeComplete, console.OnNodeComplete);
        Listener.On(ListenerEvent.NodeCached, console.OnNodeCached);
        Listener.On(ListenerEvent.NodeProgress, console.OnNodeProgress);
        Listener.On(ListenerEvent.ExecutionComplete, console.OnExecutionComplete);
        Listener.On(ListenerEvent.ExecutionError, console.OnExecutionError);
        Listener.On(ListenerEvent.ExecutionInterrupted, console.OnExecutionInterrupted);
    }

    /// <summary>Start the client and let lifecycle events hydrate the app shell.</summary>
    public void Connect()
    {
        _trace.TraceEvent("server.connect.requested", $"address={Client.Address}");
        _ = Task.Run(async () =>
        {
            try
            {
                await Client.ConnectAsync();
                _trace.TraceEvent("server.connect.completed", $"address={Client.Address}");
                _workspace.Bootstrap();
            }
            catch (Exception e)
            {
                _trace.TraceEvent("server.connect.failed",
                    $"address={Client.Address} error={e.GetType().Name}");
                _notifier?.Push($"Connection failed: {e.Message}", 5.0);
                _workspace.Bootstrap();
            }
        });
    }

    public void Disconnect()
    {
        _trace.TraceEvent("server.disconnect.requested", $"address={Client.Address}");
        _ = Task.Run(async () =>
        {
            await Client.DisconnectAsync();
            _trace.TraceEvent("server.disconnect.completed", $"address={Client.Address}");
        });
    }

    /// <summary>Hydrate registry + server-facing windows after backend is live.</summary>
    public async Task Hydrate(bool reconnected)
    {
        _trace.TraceEvent("server.hydrate.requested",
            $"address={Client.Address} reconnected={reconnected}");
        using var span = _trace.TraceSpan("server.hydrate",
            $"address={Client.Address} reconnected={reconnected}");

        var objInfo = await Client.GetObjectInfoAsync();
        if (objInfo is not null && objInfo.Count > 0)
        {
            _registry.LoadFromObjectInfo(objInfo);
            _trace.TraceEvent("registry.loaded",
                $"node_types={_registry.Defs.Count} reconnected={reconnected}");
        }

        var activeId = _workspace.ActiveId;
        if (activeId is not null) _workspace.Activate(activeId);
        _workspace.RefreshManagedNames(reason: "registry_loaded");

        _workspace.Bootstrap();
        RefreshPanels();
        _windowset.RefreshModelBrowser();
    }

    public void SetSnapshot(QueueStatus? queueStatus, SystemStats? systemStats)
    {
        Queue.SetSnapshot(queueStatus);
        _systemStats = systemStats;
    }

    public void ClearState()
    {
        SetSnapshot(null, null);
        ClearExecutionVisuals(null);
        _textures.ClearState();
        _nodeImages.ClearState();
    }

    void OnServerConnected(ListenerEventArgs args)
    {
        // Task.Run's return-type inference picks the lambda's last expression;
        // INotifier.Push returns string, so we discard it explicitly to keep
        // the lambda Func<Task> (not Func<Task<string?>>) which in turn keeps
        // the resulting Task non-generic — matches the AsyncThread.Run pattern
        // used elsewhere in this file.
        _ = Task.Run(async () =>
        {
            await Hydrate(reconnected: false);
            _ = _notifier?.Push("Connected to ComfyUI", 3.0);
        });
    }

    void OnServerReconnected(ListenerEventArgs args)
    {
        _ = Task.Run(async () =>
        {
            await Hydrate(reconnected: true);
            _ = _notifier?.Push("Reconnected to ComfyUI", 3.0);
        });
    }

    void OnServerDisconnected(ListenerEventArgs args)
    {
        ClearState();
        _notifier?.Push("Disconnected from ComfyUI", 4.0);
    }

    void OnServerReconnecting(ListenerEventArgs args)
    {
        ClearState();
        _notifier?.Push("Reconnecting to ComfyUI…", 3.0);
    }

    void OnNodeStart(ListenerEventArgs e)
    {
        var nodeId = e.NodeId ?? "";
        _windowset.SetExecutingNodes([nodeId]);
        _outputHistory.MarkPromptStarted(e.PromptId, nodeId);
    }

    public void ClearExecutionVisuals(string? promptId)
    {
        _windowset.SetExecutingNodes(new HashSet<string>());
        _outputHistory.ClearLivePreviewForPrompt(promptId);
    }

    void OnExecutionComplete(ListenerEventArgs e)
    {
        var promptId = e.PromptId ?? "";
        ClearExecutionVisuals(promptId);
        _outputHistory.MarkPromptFinished(promptId, status: "success");
    }

    void OnExecutionError(ListenerEventArgs e)
    {
        var promptId = e.PromptId ?? "";
        ClearExecutionVisuals(promptId);
        _outputHistory.MarkPromptFinished(promptId,
            status: "error",
            errorMessage: e.Error?.ExceptionMessage);
    }

    void OnExecutionInterrupted(ListenerEventArgs e)
    {
        var promptId = e.PromptId ?? "";
        ClearExecutionVisuals(promptId);
        _outputHistory.MarkPromptFinished(promptId, status: "interrupted");
    }

    void OnPreview(ListenerEventArgs e)
    {
        if (e.Data is not null)
            _textures.StageLivePreview(Listener.CurrentPromptId, e.Data);
    }

    void OnNodeComplete(ListenerEventArgs e)
    {
        var promptId = e.PromptId ?? "";
        var nodeId = e.NodeId ?? "";
        if (e.Images is null) return;
        foreach (var imgRef in e.Images)
            _ = Task.Run(() => FetchResultImageAsync(promptId, nodeId, imgRef));
    }

    async Task FetchResultImageAsync(string promptId, string nodeId, ImageRef imgRef)
    {
        var data = await Client.GetImageAsync(
            imgRef.Filename,
            subfolder: imgRef.Subfolder,
            folderType: imgRef.Type);
        if (data is not null && data.Length > 0)
        {
            _textures.StageResultImage(
                promptId: promptId,
                nodeId: nodeId,
                filename: imgRef.Filename,
                data: data);
        }
    }

    static (string, string) SplitServerImagePath(string imagePath)
    {
        imagePath = (imagePath ?? "").Trim().Replace('\\', '/');
        if (!imagePath.Contains('/')) return ("", imagePath);
        var idx = imagePath.LastIndexOf('/');
        return (imagePath[..idx], imagePath[(idx + 1)..]);
    }

    public void RequestNodeImagePreview(string imagePath, string folderType = "input")
    {
        imagePath = (imagePath ?? "").Trim();
        if (imagePath.Length == 0 || !IsConnected)
        {
            _trace.TraceEvent("workflow.media.preview.aborted",
                $"path={imagePath} folder={folderType} connected={IsConnected}");
            return;
        }
        var (subfolder, filename) = SplitServerImagePath(imagePath);
        if (filename.Length == 0)
        {
            _trace.TraceEvent("workflow.media.preview.aborted",
                $"path={imagePath} folder={folderType} reason=no_filename");
            return;
        }
        _trace.TraceEvent("workflow.media.preview.requested",
            $"path={imagePath} folder={folderType}");

        _ = Task.Run(async () =>
        {
            var data = await Client.GetImageAsync(filename, subfolder: subfolder, folderType: folderType);
            if (data is not null && data.Length > 0)
            {
                _trace.TraceEvent("workflow.media.preview.loaded",
                    $"path={imagePath} folder={folderType} bytes={data.Length}");
                _nodeImages.StagePreview(imagePath, folderType, data);
            }
            else
            {
                _trace.TraceEvent("workflow.media.preview.missing",
                    $"path={imagePath} folder={folderType}");
                _nodeImages.NotePreviewMissing(imagePath, folderType);
            }
        });
    }

    public void UploadNodeImageAssignment(
        string workflowId,
        string nodeId,
        string pinName,
        string sourcePath)
    {
        if (!IsConnected)
        {
            _notifier?.Push("Connect to ComfyUI before assigning images", 4.0);
            return;
        }
        _trace.TraceEvent("workflow.media.assign_requested",
            $"workflow={workflowId} node={nodeId} pin={pinName} path={sourcePath}");

        _ = Task.Run(async () =>
        {
            byte[] data;
            try { data = await File.ReadAllBytesAsync(sourcePath); }
            catch (IOException e)
            {
                _trace.TraceEvent("workflow.media.read_failed",
                    $"path={sourcePath} error={e.GetType().Name}");
                _notifier?.Push($"Image read failed: {Path.GetFileName(sourcePath)}", 4.0);
                return;
            }
            var uploadName = Path.GetFileName(sourcePath);
            var response = await Client.UploadImageAsync(uploadName, data);
            if (response is null)
            {
                _trace.TraceEvent("workflow.media.upload_failed",
                    $"workflow={workflowId} node={nodeId} pin={pinName} path={sourcePath}");
                _notifier?.Push($"Image upload failed: {uploadName}", 4.0);
                return;
            }
            var imagePath = response.TryGetValue("name", out var n) ? n?.ToString() ?? uploadName : uploadName;
            var subfolder = response.TryGetValue("subfolder", out var s) ? s?.ToString() ?? "" : "";
            var folderType = response.TryGetValue("type", out var t) ? t?.ToString() ?? "input" : "input";
            if (subfolder.Length > 0) imagePath = $"{subfolder}/{imagePath}";
            _trace.TraceEvent("workflow.media.uploaded",
                $"workflow={workflowId} node={nodeId} pin={pinName} path={imagePath} folder={folderType}");
            _nodeImages.StageAssignment(workflowId, nodeId, pinName, imagePath, data, folderType);
        });
    }

    public void RequestQueueSnapshot(Action<QueueStatus> onLoaded) =>
        Queue.RequestQueueSnapshot(onLoaded);

    public void QueuePrompt(int? count = null, bool front = false) =>
        Queue.QueuePrompt(count: count, front: front);

    public void Interrupt() => Queue.Interrupt();
    public void ClearQueue() => Queue.ClearQueue();
    public void DeleteQueueItems(IReadOnlyList<string> promptIds) =>
        Queue.DeleteQueueItems(promptIds);

    public void ClearHistory()
    {
        _trace.TraceEvent("server.history.clear.requested", "");
        _ = Task.Run(async () =>
        {
            await Client.ClearHistoryAsync();
            RefreshPanels();
            _trace.TraceEvent("server.history.clear.completed", "");
            _notifier?.Push("Server history cleared", 2.0);
        });
    }

    public void DeleteHistoryEntry(string promptId)
    {
        if (string.IsNullOrEmpty(promptId)) return;
        _trace.TraceEvent("server.history.remove.requested", $"prompt={promptId}");
        _ = Task.Run(async () =>
        {
            await Client.DeleteHistoryItemsAsync([promptId]);
            _outputHistory.RemoveEntriesForPrompt(promptId);
            _trace.TraceEvent("server.history.remove.completed", $"prompt={promptId}");
            _notifier?.Push("Removed server history entry", 2.0);
            RefreshPanels();
        });
    }

    public void FreeMemory()
    {
        _trace.TraceEvent("server.memory.free.requested", "");
        _ = Task.Run(async () =>
        {
            await Client.FreeMemoryAsync();
            RefreshPanels();
            _trace.TraceEvent("server.memory.free.completed", "");
            _notifier?.Push("Requested model unload / memory free", 3.0);
        });
    }

    public void RefreshPanels()
    {
        _trace.TraceEvent("server.refresh.requested", $"connected={IsConnected}");
        if (!IsConnected)
        {
            SetSnapshot(null, null);
            _trace.TraceEvent("server.refresh.completed",
                "connected=false queue_remaining=0 has_stats=false");
            return;
        }

        _ = Task.Run(async () =>
        {
            var queueRaw = await Client.GetQueueAsync();
            var statsRaw = await Client.GetSystemStatsAsync();
            if (!Client.IsConnected)
            {
                SetSnapshot(null, null);
                _trace.TraceEvent("server.refresh.completed",
                    "connected=false queue_remaining=0 has_stats=false");
                return;
            }
            // CS0144 previously: `new()` inferred IReadOnlyDictionary which
            // can't be instantiated. Use a concrete Dictionary for the empty
            // fallback; FromRaw only reads the interface surface.
            var queueStatus = QueueStatus.FromRaw(queueRaw ?? new Dictionary<string, object?>());
            var systemStats = statsRaw is not null ? SystemStats.FromRaw(statsRaw) : null;
            SetSnapshot(queueStatus, systemStats);
            _windowset.RefreshModelBrowserIfStale();
            _trace.TraceEvent("server.refresh.completed",
                $"connected=true queue_remaining={queueStatus.Running.Count + queueStatus.Pending.Count} " +
                $"has_stats={systemStats is not null}");
        });
    }
}

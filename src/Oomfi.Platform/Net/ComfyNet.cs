// Port of oomfi/app_net.py — standalone collaborator that owns the live
// ComfyUI server lane. OomfiApp holds one AppNet via its `_net` field.

using Oomfi.Platform;

using AsyncThread = Vibekit.Core.Util.AsyncThread;

namespace Oomfi;

/// <summary>
/// ComfyUI management context
/// </summary>
public sealed class ComfyNet
{
    private static readonly TraceLogger log = TraceLogger.Get("oomfi.app_net");

    // -- modules --
    public readonly OomfiWorkspace  workspace;
    public readonly TextureStore    textures;
    public readonly ComfyClient     client;
    public readonly WsListener      listener;
    public readonly ModelCatalog    modelCatalog;
    public readonly NodeCatalog     nodeCatalog;
    public readonly QueueController queue;

    // private readonly NodeImageStore  _nodeImages;

    // -- revolving door --
    public Notifier? notifier;

    // -- output --
    public SystemStats? systemStats;

    private bool _isBound;

    public ComfyNet(string address, OomfiWorkspace workspace, TextureStore textures)
    {
        this.workspace = workspace;
        this.textures  = textures;

        // NodeImageStore lives on the render delegate — the app still
        // constructs because the store's deps (workspace, registry, gallery
        // drag resolver) are app-scoped, but ownership moves to the
        // renderer via BindImages below. _dnd and _net still receive the
        // same instance for their own image-side integration.
        // _nodeImages = new(
        //     workspace,
        //     windowset.GetSelectedEditorNodeId,
        //     windowset.ResolveGalleryDragPath,
        //     null);

        client       = new ComfyClient(address);
        listener     = new WsListener();
        modelCatalog = new ModelCatalog(client);
        nodeCatalog  = new NodeCatalog();

        queue = new QueueController(client, listener);
    }

    // -- shortcuts --
    public string Address        => client.Address;
    public bool   IsConnected    => client.IsConnected;
    public QueueStatus QueueStatus => queue.Status;
    public bool   Connected      => listener.serverConnected;
    public bool   Reconnecting   => listener.serverReconnecting;
    public bool   Executing      => listener.isExecuting;
    public int    QueueRemaining => listener.queueRemaining;
    public int    ActiveCount    => queue.GetActiveCount();
    public string? PromptId      => listener.currentPromptId;
    public string? NodeId        => listener.currentNode;
    public double Progress       => listener.progress;
    public int    ProgressValue  => listener.progressValue;
    public int    ProgressMax    => listener.progressMax;
    public int    CachedCount    => listener.cachedNodes.Count;
    public int    ExecutedCount  => listener.executedNodes.Count;
    public RunError? LastError   => listener.lastError;

    public RunMode RunMode
    {
        get => queue.RunMode;
        set => queue.RunMode = value;
    }

    public int BatchCount
    {
        get => queue.BatchCount;
        set => queue.BatchCount = value;
    }

    public bool WorkspaceHasWorkflow() => workspace.Active is WorkflowTab;

    public bool ExecutionProgressVisible() => Executing || ActiveCount > 0;

    public void Clear()
    {
        SetStatus(null, null);
        textures.ClearState();
        // ClearExecutionVisuals(null);
        // _nodeImages.Reset();
    }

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
        if (_isBound) return;
        listener.Bind(client);
        listener.On(ListenerEvent.NodeStart, OnNodeStart);
        listener.On(ListenerEvent.ExecutionComplete, OnExecutionComplete);
        listener.On(ListenerEvent.ExecutionError, OnExecutionError);
        listener.On(ListenerEvent.ExecutionInterrupted, OnExecutionInterrupted);
        listener.On(ListenerEvent.Connected, OnServerConnected);
        listener.On(ListenerEvent.Reconnected, OnServerReconnected);
        listener.On(ListenerEvent.Disconnected, OnServerDisconnected);
        listener.On(ListenerEvent.Reconnecting, OnServerReconnecting);
        listener.On(ListenerEvent.Preview, OnPreview);
        listener.On(ListenerEvent.NodeComplete, OnNodeComplete);
        _isBound = true;
    }

    // TODO this becomes external plumbing over events; console window is far out of ComfyNet concerns
    // public void BindConsole(ConsoleWindow console)
    // {
    //     // TODO[integration]: ConsoleWindow's per-event handlers (δ4 scope) still
    //     // use the legacy (promptId, nodeId, …) positional signatures. WSListener
    //     // dispatches Action<ListenerEventArgs> now. Wiring is commented out
    //     // until δ4 rewires ConsoleWindow; the listener continues to track
    //     // state through other subscribers (AppNet.Bind above). Restore as:
    //     //   Listener.On(ListenerEvent.ExecutionStart, console.OnExecutionStart);
    //     //   ... etc
    //     _ = console;
    // }

    public void AddPrompt(string prompt, string workflow, int? queueNumber = null) =>
        AddPrompt(global::Oomfi.PromptId.From(prompt), global::Oomfi.WorkflowId.From(workflow), queueNumber);

    public void AddPrompt(PromptId prompt, WorkflowId workflow, int? queueNumber = null)
    {
        if (workspace[workflow] is not { } tab)
        {
            log.TraceWarn("history.prompt.add.missing_workflow", $"prompt={prompt} workflow={workflow}");
            return;
        }
        workspace.AddPrompt(prompt, tab, queueNumber);
        log.TraceEvent("history.prompt.added", $"prompt={prompt} workflow={workflow}");
    }

    public PromptRun? GetRun(string? prompt) => GetRun(global::Oomfi.PromptId.FromNullable(prompt));

    public PromptRun? GetRun(PromptId? prompt) => workspace.GetRun(prompt);

    public List<PromptRun> GetRuns(string? workflow = null, ISet<string>? statuses = null) =>
        workspace.GetRuns(workflow, statuses);

    public List<PromptRun> GetRuns(WorkflowId? workflow, ISet<string>? statuses = null) =>
        workspace.GetRuns(workflow, statuses);


    /// <summary>Start the client and let lifecycle events hydrate the app shell.</summary>
    public void Connect()
    {
        log.TraceEvent("server.connect.requested", $"address={client.Address}");
        _ = Task.Run(async () =>
        {
            try
            {
                await client.ConnectAsync();
                log.TraceEvent("server.connect.completed", $"address={client.Address}");
                // workspace.Bootstrap(); // TODO external plumbing with Connected and ConnectionFailed events on ComfyNet called here and in the catch
            } catch (Exception e)
            {
                log.TraceEvent("server.connect.failed",
                    $"address={client.Address} error={e.GetType().Name}");
                notifier?.Push($"Connection failed: {e.Message}", 5.0);
                // workspace.Bootstrap(); // TODO same as above
            }
        });
    }

    public void Disconnect()
    {
        log.TraceEvent("server.disconnect.requested", $"address={client.Address}");
        _ = Task.Run(async () =>
        {
            await client.DisconnectAsync();
            log.TraceEvent("server.disconnect.completed", $"address={client.Address}");
        });
    }

    /// <summary>Hydrate registry + server-facing windows after backend is live.</summary>
    public async Task Hydrate(bool reconnected)
    {
        log.TraceEvent("server.hydrate.requested", $"address={client.Address} reconnected={reconnected}");

        using (log.TraceSpan("server.hydrate", $"address={client.Address} reconnected={reconnected}"))
        {
            ComfyObjectInfoResponse res = await client.GetObjectInfoAsync();
            if (res.Count > 0)
            {
                nodeCatalog.LoadFromObjectInfo(res);
                log.TraceEvent("registry.loaded",
                    $"node_types={nodeCatalog.Defs.Count} reconnected={reconnected}");
            }

            ITab? active = workspace.Active;
            // TODO external plumbing on a Hydrated event
            // workspace.RefreshManagedNames("registry_loaded");
            // workspace.Bootstrap();
            // RefreshPanels();
            // _windowset.RefreshModelBrowser();
        }
    }

    public void SetStatus(QueueStatus? queueStatus, SystemStats? systemStats)
    {
        queue.SetStatus(queueStatus);
        this.systemStats = systemStats;
    }


    private void OnServerConnected(ListenerEventArgs args)
    {
        // Task.Run's return-type inference picks the lambda's last expression;
        // INotifier.Push returns string, so we discard it explicitly to keep
        // the lambda Func<Task> (not Func<Task<string?>>) which in turn keeps
        // the resulting Task non-generic — matches the AsyncThread.Run pattern
        // used elsewhere in this file.
        _ = Task.Run(async () =>
        {
            await Hydrate(false);
            _ = notifier?.Push("Connected to ComfyUI", 3.0);
        });
    }

    private void OnServerReconnected(ListenerEventArgs args)
    {
        _ = Task.Run(async () =>
        {
            await Hydrate(true);
            _ = notifier?.Push("Reconnected to ComfyUI", 3.0);
        });
    }

    private void OnServerDisconnected(ListenerEventArgs args)
    {
        Clear();
        notifier?.Push("Disconnected from ComfyUI", 4.0);
    }

    private void OnServerReconnecting(ListenerEventArgs args)
    {
        Clear();
        notifier?.Push("Reconnecting to ComfyUI…", 3.0);
    }

    private void OnNodeStart(ListenerEventArgs e)
    {
        string nodeId = e.nodeId ?? "";
        // _windowset.SetExecutingNodes([nodeId]);
        GetRun(e.promptId)?.OnStart(nodeId);
    }

    // public void ClearExecutionVisuals(string? promptId)
    // {
    //     // _windowset.SetExecutingNodes(new HashSet<string>());
    //     // outputs.ClearLivePreviewForPrompt(promptId);
    // }

    private void OnExecutionComplete(ListenerEventArgs e)
    {
        // ClearExecutionVisuals(promptId);
        GetRun(e.promptId)?.OnFinished("success");
    }

    private void OnExecutionError(ListenerEventArgs e)
    {
        // ClearExecutionVisuals(promptId);
        GetRun(e.promptId)?.OnFinished("error",
            e.error?.ExceptionMessage);
    }

    private void OnExecutionInterrupted(ListenerEventArgs e)
    {
        // ClearExecutionVisuals(promptId);
        GetRun(e.promptId)?.OnFinished("interrupted");
    }

    private void OnPreview(ListenerEventArgs e)
    {
        // if (e.data is not null)
        //     textures.StageLivePreview(listener.currentPromptId, e.data);
    }

    private void OnNodeComplete(ListenerEventArgs e)
    {
        async Task FetchResultImageAsync(string promptId, string nodeId, ImageRef imgRef)
        {
            byte[]? data = await client.GetImageAsync(
                imgRef.Filename,
                imgRef.Subfolder,
                imgRef.Type);
            if (data is not null && data.Length > 0)
            {
                textures.StageResultImage(promptId, nodeId, imgRef.Filename, data);
            }
        }

        string promptId = e.promptId ?? "";
        string nodeId   = e.nodeId ?? "";
        if (e.images is null) return;
        foreach (ImageRef imgRef in e.images)
            _ = Task.Run(() => FetchResultImageAsync(promptId, nodeId, imgRef));
    }


    private static (string, string) SplitServerImagePath(string imagePath)
    {
        imagePath = (imagePath ?? "").Trim().Replace('\\', '/');
        if (!imagePath.Contains('/')) return ("", imagePath);
        int idx = imagePath.LastIndexOf('/');
        return (imagePath[..idx], imagePath[(idx + 1)..]);
    }

    public Task<string?> RequestNodeImagePreview(
        string imagePath,
        string folderType = "input",
        CancellationToken ct = default)
    {
        // imagePath = (imagePath ?? "").Trim();
        // if (imagePath.Length == 0 || !IsConnected)
        // {
        //     log.TraceEvent("workflow.media.preview.aborted",
        //         $"path={imagePath} folder={folderType} connected={IsConnected}");
        //     return Task.FromResult<string?>(null);
        // }
        // (string subfolder, string filename) = SplitServerImagePath(imagePath);
        // if (filename.Length == 0)
        // {
        //     log.TraceEvent("workflow.media.preview.aborted",
        //         $"path={imagePath} folder={folderType} reason=no_filename");
        //     return Task.FromResult<string?>(null);
        // }
        // log.TraceEvent("workflow.media.preview.requested",
        //     $"path={imagePath} folder={folderType}");
        //
        // _ = Task.Run(async () =>
        // {
        //     byte[]? data = await client.GetImageAsync(filename, subfolder, folderType, ct);
        //     if (data is not null && data.Length > 0)
        //     {
        //         log.TraceEvent("workflow.media.preview.loaded",
        //             $"path={imagePath} folder={folderType} bytes={data.Length}");
        //         outputImages.StagePreview(imagePath, folderType, data);
        //     } else
        //     {
        //         log.TraceEvent("workflow.media.preview.missing",
        //             $"path={imagePath} folder={folderType}");
        //         outputImages.NotePreviewMissing(imagePath, folderType);
        //     }
        // });
        // return Task.FromResult<string?>(imagePath);
        throw new NotImplementedException(); // TODO
    }

    public Task<bool> UploadNodeImageAssignment(
        string workflow,
        string nodeId,
        string pinName,
        string sourcePath,
        CancellationToken ct = default) =>
        UploadNodeImageAssignment(global::Oomfi.WorkflowId.From(workflow), global::Oomfi.NodeId.From(nodeId), pinName, sourcePath, ct);

    public Task<bool> UploadNodeImageAssignment(
        WorkflowId workflow,
        NodeId node,
        string pinName,
        string sourcePath,
        CancellationToken ct = default)
    {
        if (!IsConnected)
        {
            notifier?.Push("Connect to ComfyUI before assigning images", 4.0);
            return Task.FromResult(false);
        }
        log.TraceEvent("workflow.media.assign_requested",
            $"workflow={workflow} node={node} pin={pinName} path={sourcePath}");

        _ = Task.Run(async () =>
        {
            byte[] data;
            try { data = await File.ReadAllBytesAsync(sourcePath, ct); } catch (IOException e)
            {
                log.TraceEvent("workflow.media.read_failed",
                    $"path={sourcePath} error={e.GetType().Name}");
                notifier?.Push($"Image read failed: {Path.GetFileName(sourcePath)}", 4.0);
                return;
            }
            string                    uploadName = Path.GetFileName(sourcePath);
            ComfyUploadImageResponse? response   = await client.UploadImageAsync(uploadName, data, ct: ct);
            if (response is null)
            {
                log.TraceEvent("workflow.media.upload_failed",
                    $"workflow={workflow} node={node} pin={pinName} path={sourcePath}");
                notifier?.Push($"Image upload failed: {uploadName}", 4.0);
                return;
            }
            string imagePath                    = response.Name.Length > 0 ? response.Name : uploadName;
            string subfolder                    = response.Subfolder;
            string folderType                   = response.Type.Length > 0 ? response.Type : "input";
            if (subfolder.Length > 0) imagePath = $"{subfolder}/{imagePath}";
            log.TraceEvent("workflow.media.uploaded",
                $"workflow={workflow} node={node} pin={pinName} path={imagePath} folder={folderType}");
            // TODO image assignment staging belongs to NodeImageStore, which is
            // currently owned by the renderer. Keep the typed target here:
            // _nodeImages.StageAssignment(workflow, node, pinName, imagePath, data, folderType);
        });
        return Task.FromResult(true);
    }

    public void ClearHistory()
    {
        log.TraceEvent("server.history.clear.requested", "");
        _ = Task.Run(async () =>
        {
            await client.ClearHistoryAsync();
            // RefreshPanels();
            log.TraceEvent("server.history.clear.completed", "");
            notifier?.Push("Server history cleared", 2.0);
        });
    }

    public void DeleteHistoryEntry(string prompt) => DeleteHistoryEntry(global::Oomfi.PromptId.From(prompt));

    public void DeleteHistoryEntry(PromptId prompt)
    {
        if (prompt.IsEmpty) return;
        log.TraceEvent("server.history.remove.requested", $"prompt={prompt}");
        _ = Task.Run(async () =>
        {
            await client.DeleteHistoryItemsAsync([prompt.ToString()]);
            textures.Release(workspace.RemoveEntriesForPrompt(prompt));
            log.TraceEvent("server.history.remove.completed", $"prompt={prompt}");
            notifier?.Push("Removed server history entry", 2.0);
            // RefreshPanels();
        });
    }

    public void FreeMemory()
    {
        log.TraceEvent("server.memory.free.requested", "");
        _ = Task.Run(async () =>
        {
            await client.FreeMemoryAsync();
            // RefreshPanels();
            log.TraceEvent("server.memory.free.completed", "");
            notifier?.Push("Requested model unload / memory free", 3.0);
        });
    }

    // QUEUE
    // ----------------------------------------

    public void RequestQueueSnapshot(Action<QueueStatus> onLoaded)
    {
        if (!client.IsConnected)
        {
            log.TraceEvent("server.queue.snapshot.aborted", "reason=disconnected");
            onLoaded(new QueueStatus());
            return;
        }
        log.TraceEvent("server.queue.snapshot.requested", client.Address);

        AsyncThread.Run(async () =>
        {
            QueueStatus raw = await client.GetQueueAsync();
            if (!client.IsConnected)
            {
                log.TraceEvent("server.queue.snapshot.aborted", $"reason=disconnected address={client.Address}");
                onLoaded(new QueueStatus());
                return;
            }
            QueueStatus status = raw;
            log.TraceEvent("server.queue.snapshot.loaded", $"running={status.Running.Count} pending={status.Pending.Count}");
            onLoaded(status);
        });
    }

    /// <summary>
    /// Queue the active workflow <paramref name="count"/> times (default: batch count).
    /// <paramref name="count"/> overrides the current batch count (used by
    /// internal callers like auto-trigger modes that want a single-shot queue
    /// regardless of the batch setting). <paramref name="front"/>=true posts
    /// each copy at the head of the queue, mirroring ComfyUI's Shift+Run behavior.
    /// </summary>
    public void QueuePrompt(WorkflowTab tab, int count, bool front = false)
    {
        string     queueId  = Guid.NewGuid().ToString("N")[..12];
        WorkflowId workflow = global::Oomfi.WorkflowId.From(tab.ID);

        List<string> missing = tab.GetMissingNodeTypes(nodeCatalog).OrderBy(s => s).ToList();
        if (missing.Count > 0)
        {
            string sample = string.Join(", ", missing.Take(3));
            log.TraceEvent("workflow.queue.rejected",
                $"req={queueId} reason=missing_node_types missing_count={missing.Count} sample={sample}");
            string more = missing.Count <= 3 ? "" : $" +{missing.Count - 3} more";
            this.notifier?.Push($"Cannot queue workflow: missing node types ({sample}{more})", 6.0);
            return;
        }

        Dictionary<string, object?> prompt = tab.ToFormatAPI(nodeCatalog);
        if (prompt.Count == 0)
        {
            log.TraceEvent("workflow.queue.rejected",
                $"req={queueId} reason=empty_workflow workflow={workflow}");
            this.notifier?.Push("Empty workflow", 3.0);
            return;
        }

        int batch = Math.Max(1, count);
        log.TraceEvent("workflow.queue.requested",
            $"req={queueId} workflow={workflow} node_count={prompt.Count} batch={batch} front={front}");

        // ComfyClient client    = this.client;
        // INotifier?  notifier  = this.notifier;
        // Action      onRefresh = this._onRefresh;

        AsyncThread.Run(async () =>
        {
            using IDisposable span     = log.TraceSpan($"workflow.queue req={queueId}");
            int               accepted = 0;
            for (int i = 0; i < batch; i++)
            {
                ComfyQueueResponse? result = await client.QueuePromptAsync(prompt, front: front);
                if (result is { Accepted: true })
                {
                    PromptId queuedPrompt = global::Oomfi.PromptId.From(result.PromptID);
                    accepted++;
                    workspace.AddPrompt(queuedPrompt, tab, result.Number);
                    log.TraceEvent("workflow.queue.accepted", $"req={queueId} prompt={queuedPrompt}");
                } else if (result is { NodeErrorCount: > 0 })
                {
                    log.TraceErr("workflow.queue.validation_error", $"req={queueId} errors={result.NodeErrorCount}");
                    notifier?.Push($"Validation errors: {result.NodeErrorCount} nodes", 5.0);
                    break;
                } else
                {
                    log.TraceErr("workflow.queue.failed", $"req={queueId}");
                    notifier?.Push("Failed to queue prompt", 5.0);
                    break;
                }
            }
            // RefreshPanels();
            log.TraceEvent("workflow.queue.completed", $"req={queueId} batch={batch} accepted={accepted}");
            if (accepted > 1) notifier?.Push($"Queued {accepted} prompts", 2.0);
        });
    }

    public void QueuePrompt(int? count = null, bool front = false)
    {
        if (workspace.Active is not WorkflowTab tab)
        {
            log.TraceEvent("workflow.queue.rejected", "reason=no_active_workflow");
            notifier?.Push("No workflow loaded", 3.0);
            return;
        }

        QueuePrompt(tab, count ?? BatchCount, front);
    }

    public void Interrupt() => InterruptQueue();

    public void InterruptQueue()
    {
        log.TraceEvent("queue.interrupt.requested", $"executing={listener.isExecuting} remaining={listener.queueRemaining}");
        AsyncThread.Run(async () =>
        {
            await client.InterruptAsync();
            // RefreshPanels();
            log.TraceEvent("queue.interrupt.completed");
            notifier?.Push("Interrupted", 2.0);
        });
    }

    public void ClearQueue()
    {
        log.TraceEvent("queue.clear.requested", $"remaining={listener.queueRemaining}");
        AsyncThread.Run(async () =>
        {
            await client.ClearQueueAsync();
            // RefreshPanels();
            log.TraceEvent("queue.clear.completed");
            notifier?.Push("Queue cleared", 2.0);
        });
    }

    public void DeleteQueueItems(IReadOnlyList<string> promptIds)
    {
        if (promptIds.Count == 0) return;
        log.TraceEvent("queue.items.remove.requested", $"count={promptIds.Count}");
        AsyncThread.Run(async () =>
        {
            await client.DeleteQueueItemsAsync(promptIds);
            // RefreshPanels();
            log.TraceEvent("queue.items.remove.completed", $"count={promptIds.Count}");
            notifier?.Push($"Removed {promptIds.Count} queued item(s)", 2.0);
        });
    }

    // public void RefreshPanels()
    // {
    //     log.TraceEvent("server.refresh.requested", $"connected={IsConnected}");
    //     if (!IsConnected)
    //     {
    //         SetStatus(null, null);
    //         log.TraceEvent("server.refresh.completed",
    //             "connected=false queue_remaining=0 has_stats=false");
    //         return;
    //     }
    //
    //     _ = Task.Run(async () =>
    //     {
    //         QueueStatus  queueStatus = await client.GetQueueAsync();
    //         SystemStats? systemStats = await client.GetSystemStatsAsync();
    //         if (!client.IsConnected)
    //         {
    //             SetStatus(null, null);
    //             log.TraceEvent("server.refresh.completed",
    //                 "connected=false queue_remaining=0 has_stats=false");
    //             return;
    //         }
    //         SetStatus(queueStatus, systemStats);
    //         // _windowset.RefreshModelBrowserIfStale();
    //         log.TraceEvent("server.refresh.completed",
    //             $"connected=true queue_remaining={queueStatus.Running.Count + queueStatus.Pending.Count} " +
    //             $"has_stats={systemStats is not null}");
    //     });
    // }
}

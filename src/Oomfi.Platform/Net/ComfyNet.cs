// Port of oomfi/app_net.py — standalone collaborator that owns the live
// ComfyUI server lane. OomfiApp holds one AppNet via its `_net` field.

using Oomfi.Platform.Ids;
using Oomfi.Platform.Net.Catalog;
using Oomfi.Platform.Net.Client;
using Oomfi.Platform.Net.Http.Results;
using Oomfi.Platform.Net.Http.State;
using Oomfi.Platform.Net.Media;
using Oomfi.Platform.Net.Runs;
using Oomfi.Platform.Net.Ws.State;

using Vibekit.Platform.Workspace;

namespace Oomfi.Platform.Net;

/// <summary>
/// ComfyUI management context
/// </summary>
public sealed class ComfyNet
{
    private static readonly TraceLogger log = TraceLogger.Get("oomfi.app_net");

    // -- modules --
    public readonly OomfiWorkspace  workspace;
    public readonly ComfyClient     client;
    public readonly WsListener      listener;
    public readonly ModelCatalog    modelCatalog;
    public readonly NodeCatalog     nodeCatalog;
    public readonly QueueController queue;

    // -- revolving door --
    public Notifier? notifier;

    // -- output --
    public SystemStats? systemStats;

    private bool _isListening;

    public delegate void LivePreviewReceivedHandler(PromptId? prompt, byte[] data);
    public delegate void LivePreviewEndedHandler(PromptId prompt);
    public delegate void OutputImageLoadedHandler(PromptId prompt, NodeId node, ImageRef image, byte[] data);
    public delegate void HistoryPromptRemovedHandler(PromptId prompt);

    public event LivePreviewReceivedHandler? LivePreviewReceived;
    public event LivePreviewEndedHandler?    LivePreviewEnded;
    public event OutputImageLoadedHandler?  OutputImageLoaded;
    public event HistoryPromptRemovedHandler? HistoryPromptRemoved;

    public ComfyNet(string address, OomfiWorkspace workspace)
    {
        this.workspace = workspace;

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
    public PromptId? PromptId    => listener.currentPromptId;
    public NodeId?   NodeId      => listener.currentNode;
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
    }

    /// <summary>Start the listener once and wire all server event routes.</summary>
    public void StartListening()
    {
        if (_isListening) return;
        listener.AttachClient(client);
        listener.NodeStarted += OnNodeStart;
        listener.ExecutionCompleted += OnExecutionComplete;
        listener.ExecutionFailed += OnExecutionError;
        listener.ExecutionInterrupted += OnExecutionInterrupted;
        listener.Connected += OnServerConnected;
        listener.Reconnected += OnServerReconnected;
        listener.Disconnected += OnServerDisconnected;
        listener.Reconnecting += OnServerReconnecting;
        listener.PreviewReceived += OnPreview;
        listener.NodeCompleted += OnNodeComplete;
        _isListening = true;
    }

    // TODO this becomes external plumbing over events; console window is far out of ComfyNet concerns.
    // public void AddConsole(ConsoleWindow console)
    // {
    //     // TODO[integration]: wire ConsoleWindow's positional handlers directly
    //     // to WsListener's typed events once console ownership is settled.
    //     _ = console;
    // }

    public void AddPrompt(string prompt, string workflow, int? queueNumber = null) =>
        AddPrompt(global::Oomfi.Platform.Ids.PromptId.From(prompt), global::Oomfi.Platform.Ids.WorkflowId.From(workflow), queueNumber);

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

    public PromptRun? GetRun(string? prompt) => GetRun(global::Oomfi.Platform.Ids.PromptId.FromNullable(prompt));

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


    private void OnServerConnected(string? source)
    {
        _ = source;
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

    private void OnServerReconnected(string? source)
    {
        _ = source;
        _ = Task.Run(async () =>
        {
            await Hydrate(true);
            _ = notifier?.Push("Reconnected to ComfyUI", 3.0);
        });
    }

    private void OnServerDisconnected(string? reason)
    {
        _ = reason;
        Clear();
        notifier?.Push("Disconnected from ComfyUI", 4.0);
    }

    private void OnServerReconnecting(string? reason)
    {
        _ = reason;
        Clear();
        notifier?.Push("Reconnecting to ComfyUI…", 3.0);
    }

    private void OnNodeStart(PromptId promptId, NodeId nodeId)
    {
        // _windowset.SetExecutingNodes([nodeId]);
        GetRun(promptId)?.OnStart(nodeId);
    }

    private void EndLivePreview(PromptId promptId) =>
        LivePreviewEnded?.Invoke(promptId);

    private void OnExecutionComplete(PromptId promptId)
    {
        EndLivePreview(promptId);
        GetRun(promptId)?.OnFinished("success");
    }

    private void OnExecutionError(PromptId promptId, RunError error)
    {
        EndLivePreview(promptId);
        GetRun(promptId)?.OnFinished("error", error.ExceptionMessage);
    }

    private void OnExecutionInterrupted(PromptId promptId)
    {
        EndLivePreview(promptId);
        GetRun(promptId)?.OnFinished("interrupted");
    }

    private void OnPreview(byte[] data)
    {
        if (data.Length == 0) return;
        PromptId? prompt = listener.currentPromptId;
        NodeId?   node   = listener.currentNode;
        log.TraceEvent("workflow.preview.received",
            $"prompt={prompt} node={node} bytes={data.Length}");
        LivePreviewReceived?.Invoke(prompt, data);
    }

    private void OnNodeComplete(PromptId promptId, NodeId nodeId, IReadOnlyList<ImageRef> images)
    {
        async Task FetchResultImageAsync(PromptId prompt, NodeId node, ImageRef imgRef)
        {
            byte[]? data = await client.GetImageAsync(
                imgRef.Filename,
                imgRef.Subfolder,
                imgRef.Type);
            if (data is not null && data.Length > 0)
            {
                log.TraceEvent("workflow.output_image.loaded",
                    $"prompt={prompt} node={node} filename={imgRef.Filename} subfolder={imgRef.Subfolder} type={imgRef.Type} bytes={data.Length}");
                OutputImageLoaded?.Invoke(prompt, node, imgRef, data);
            }
        }

        if (images.Count == 0) return;
        foreach (ImageRef imgRef in images)
            _ = Task.Run(() => FetchResultImageAsync(promptId, nodeId, imgRef));
    }


    private static (string, string) SplitServerImagePath(string imagePath)
    {
        imagePath = (imagePath ?? "").Trim().Replace('\\', '/');
        if (!imagePath.Contains('/')) return ("", imagePath);
        int idx = imagePath.LastIndexOf('/');
        return (imagePath[..idx], imagePath[(idx + 1)..]);
    }

    public async Task<byte[]?> FetchNodeImagePreview(
        string imagePath,
        string folderType = "input",
        CancellationToken ct = default)
    {
        imagePath = (imagePath ?? "").Trim();
        if (imagePath.Length == 0 || !IsConnected)
        {
            log.TraceEvent("workflow.media.preview.aborted",
                $"path={imagePath} folder={folderType} connected={IsConnected}");
            return null;
        }
        (string subfolder, string filename) = SplitServerImagePath(imagePath);
        if (filename.Length == 0)
        {
            log.TraceEvent("workflow.media.preview.aborted",
                $"path={imagePath} folder={folderType} reason=no_filename");
            return null;
        }
        log.TraceEvent("workflow.media.preview.requested",
            $"path={imagePath} folder={folderType}");

        byte[]? data = await client.GetImageAsync(filename, subfolder, folderType, ct);
        if (data is not null && data.Length > 0)
        {
            log.TraceEvent("workflow.media.preview.loaded",
                $"path={imagePath} folder={folderType} bytes={data.Length}");
            return data;
        }

        log.TraceEvent("workflow.media.preview.missing",
            $"path={imagePath} folder={folderType}");
        return null;
    }

    public async Task<(string ImagePath, string FolderType, byte[] ImageBytes)?> UploadNodeImage(
        string sourcePath,
        CancellationToken ct = default)
    {
        if (!IsConnected)
        {
            notifier?.Push("Connect to ComfyUI before assigning images", 4.0);
            return null;
        }
        log.TraceEvent("workflow.media.upload_requested", $"path={sourcePath}");

        byte[] data;
        try { data = await File.ReadAllBytesAsync(sourcePath, ct); } catch (IOException e)
        {
            log.TraceEvent("workflow.media.read_failed",
                $"path={sourcePath} error={e.GetType().Name}");
            notifier?.Push($"Image read failed: {Path.GetFileName(sourcePath)}", 4.0);
            return null;
        }
        string                    uploadName = Path.GetFileName(sourcePath);
        ComfyUploadImageResponse? response   = await client.UploadImageAsync(uploadName, data, ct: ct);
        if (response is null)
        {
            log.TraceEvent("workflow.media.upload_failed", $"path={sourcePath}");
            notifier?.Push($"Image upload failed: {uploadName}", 4.0);
            return null;
        }
        string imagePath                    = response.Name.Length > 0 ? response.Name : uploadName;
        string subfolder                    = response.Subfolder;
        string folderType                   = response.Type.Length > 0 ? response.Type : "input";
        if (subfolder.Length > 0) imagePath = $"{subfolder}/{imagePath}";
        log.TraceEvent("workflow.media.uploaded",
            $"path={imagePath} folder={folderType}");
        return (imagePath, folderType, data);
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

    public void DeleteHistoryEntry(string prompt) => DeleteHistoryEntry(global::Oomfi.Platform.Ids.PromptId.From(prompt));

    public void DeleteHistoryEntry(PromptId prompt)
    {
        if (prompt.IsEmpty) return;
        log.TraceEvent("server.history.remove.requested", $"prompt={prompt}");
        _ = Task.Run(async () =>
        {
            await client.DeleteHistoryItemsAsync([prompt.ToString()]);
            HistoryPromptRemoved?.Invoke(prompt);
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

        Vibekit.Core.Util.AsyncThread.Run(async () =>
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
        WorkflowId workflow = global::Oomfi.Platform.Ids.WorkflowId.From(tab.ID);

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

        Vibekit.Core.Util.AsyncThread.Run(async () =>
        {
            using IDisposable span     = log.TraceSpan($"workflow.queue req={queueId}");
            int               accepted = 0;
            for (int i = 0; i < batch; i++)
            {
                ComfyQueueResponse? result = await client.QueuePromptAsync(prompt, front: front);
                if (result is { Accepted: true })
                {
                    PromptId queuedPrompt = global::Oomfi.Platform.Ids.PromptId.From(result.PromptID);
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
        Vibekit.Core.Util.AsyncThread.Run(async () =>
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
        Vibekit.Core.Util.AsyncThread.Run(async () =>
        {
            await client.ClearQueueAsync();
            // RefreshPanels();
            log.TraceEvent("queue.clear.completed");
            notifier?.Push("Queue cleared", 2.0);
        });
    }

    public void DeleteQueueItems(IReadOnlyList<string> promptIds) =>
        DeleteQueueItems(promptIds.Select(global::Oomfi.Platform.Ids.PromptId.From).ToList());

    public void DeleteQueueItems(IReadOnlyList<PromptId> promptIds)
    {
        if (promptIds.Count == 0) return;
        log.TraceEvent("queue.items.remove.requested", $"count={promptIds.Count}");
        Vibekit.Core.Util.AsyncThread.Run(async () =>
        {
            await client.DeleteQueueItemsAsync(promptIds.Select(id => id.ToString()).ToList());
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

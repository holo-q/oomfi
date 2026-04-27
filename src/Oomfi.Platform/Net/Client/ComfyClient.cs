using System.Buffers.Binary;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;

using Oomfi.Platform.Net.Http.Results;
using Oomfi.Platform.Net.Http.State;
using Oomfi.Platform.Net.Ws.Messages;

namespace Oomfi.Platform.Net.Client;

/// <summary>
/// Async HTTP+WS client for the ComfyUI server API.
///
/// Port of Python <c>client/comfy_client.py:ComfyClient</c>. Replaces the
/// earlier one-line stub. The Python original used aiohttp for both HTTP and
/// WebSocket; here we use <see cref="HttpClient"/> (System.Net.Http) and
/// <see cref="ClientWebSocket"/> (System.Net.WebSockets). The background
/// asyncio task becomes a long-running <see cref="Task"/> driven by a
/// <see cref="CancellationTokenSource"/>.
///
/// Architecture:
/// <list type="bullet">
///   <item>Single <see cref="HttpClient"/> for all HTTP calls (created in <see cref="ConnectAsync"/>).</item>
///   <item>Background Task runs <c>WsLoopAsync</c> with auto-reconnect + backoff.</item>
///   <item>Event dispatch: <see cref="On"/>(event_type, cb) for JSON frames,
///         <see cref="OnPreview"/>(cb) for binary JPEG preview frames.</item>
///   <item><see cref="ClientId"/> (GUID) ties the WS subscription to this client instance.</item>
/// </list>
///
/// Endpoints covered: /prompt, /object_info, /queue, /history, /view,
/// /upload/image, /interrupt, /system_stats, /models/{name}, /embeddings, /free.
///
/// WebSocket binary frame protocol:
/// <list type="bullet">
///   <item>[0:4]  uint32 BE type -- 1=PREVIEW_IMAGE, 4=PREVIEW_IMAGE_WITH_METADATA</item>
///   <item>[4:8]  uint32 BE fmt  -- 1=JPEG, 2=PNG</item>
///   <item>[8:]   raw image data</item>
/// </list>
/// </summary>
public sealed class ComfyClient : IAsyncDisposable
{
    private static readonly TraceLogger _log = TraceLogger.Get("oomfi.comfy.client");

    // Binary frame type indicators (big-endian uint32 prefix).
    private const uint BIN_PREVIEW_IMAGE    = 1;
    private const uint BIN_PREVIEW_WITH_META = 4;

    public string Address  { get; }
    public string ClientId { get; } = Guid.NewGuid().ToString();

    private HttpClient?              _http;
    private ClientWebSocket?         _ws;
    private Task?                    _wsTask;
    private Task?                    _statusTask;
    private CancellationTokenSource? _cts;
    private bool                     _wsShouldRun;
    private bool                     _wsConnected;
    private bool                     _serverAvailable;
    private bool                     _everServerAvailable;
    private ServerConnectionState    _state = ServerConnectionState.Disconnected;

    // Event dispatch tables. event_type -> list of callbacks(message).
    private readonly Dictionary<string, List<Action<ComfyWsMessage>>> _eventCbs    = new();
    private readonly List<Action<ComfyWsMessage>>                     _eventCbsAll = new();
    // Binary preview callbacks.
    private readonly List<Action<byte[]>> _previewCbs = new();

    public ComfyClient(string address = "127.0.0.1:8188")
    {
        Address = address;
    }

    // ════════════════════════════════════════════════════════════════════════
    // Properties
    // ════════════════════════════════════════════════════════════════════════

    public string BaseUrl => $"http://{Address}";
    public string WsUrl   => $"ws://{Address}/ws?clientId={ClientId}";

    /// <summary>
    /// True when the server is currently reachable.
    ///
    /// Intentionally stricter than "HttpClient exists". Windows, menus, and
    /// refresh loops care about live backend availability, not merely whether
    /// the client still has an open TCP-capable shell.
    /// </summary>
    public bool IsConnected => _serverAvailable;

    /// <summary>True when the HTTP session shell exists and can issue requests.</summary>
    public bool HasSession => _http is not null;

    public ServerConnectionState ConnectionState => _state;

    // ════════════════════════════════════════════════════════════════════════
    // Lifecycle
    // ════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// Open HTTP session and start the WebSocket listener task.
    /// Safe to call multiple times -- subsequent calls are no-ops if already connected.
    /// </summary>
    public Task ConnectAsync(CancellationToken ct = default)
    {
        if (HasSession) return Task.CompletedTask;

        using (_log.TraceSpan("comfy.connect"))
        {
            _http        = new HttpClient();
            _cts         = new CancellationTokenSource();
            _wsShouldRun = true;
            SetState(ServerConnectionState.Connecting);
            _wsTask     = Task.Run(() => WsLoopAsync(_cts.Token));
            _statusTask = Task.Run(() => StatusLoopAsync(_cts.Token));
            _log.TraceTransition("comfy.http", "disconnected", "connected");
        }
        return Task.CompletedTask;
    }

    /// <summary>Close WebSocket and HTTP session. Idempotent.</summary>
    public async Task DisconnectAsync()
    {
        using (_log.TraceSpan("comfy.disconnect"))
        {
            _wsShouldRun = false;
            _cts?.Cancel();

            if (_ws is { State: WebSocketState.Open })
            {
                try { await _ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None); }
                catch
                { /* swallow */
                }
            }
            _ws?.Dispose();
            _ws = null;

            if (_wsTask is not null)
            {
                try { await _wsTask; }
                catch
                { /* task cancelled / socket aborted */
                }
                _wsTask = null;
            }
            if (_statusTask is not null)
            {
                try { await _statusTask; }
                catch
                { /* cancelled */
                }
                _statusTask = null;
            }

            _http?.Dispose();
            _http = null;
            _cts?.Dispose();
            _cts = null;

            _wsConnected = false;
            MarkServerUnavailable(false, "manual_disconnect");
            SetState(ServerConnectionState.Disconnected);
            _log.TraceTransition("comfy.http", "connected", "disconnected");
        }
    }

    public async ValueTask DisposeAsync() => await DisconnectAsync();

    // ════════════════════════════════════════════════════════════════════════
    // Event registration
    // ════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// Register a callback for a specific WS event type.
    /// Pass <paramref name="eventType"/>=null to receive ALL events (wildcard).
    /// </summary>
    public void On(string? eventType, Action<ComfyWsMessage> callback)
    {
        if (eventType is null) _eventCbsAll.Add(callback);
        else
        {
            if (!_eventCbs.TryGetValue(eventType, out List<Action<ComfyWsMessage>>? list))
                _eventCbs[eventType] = list = new List<Action<ComfyWsMessage>>();
            list.Add(callback);
        }
    }

    /// <summary>Register a callback for binary preview frames (raw JPEG bytes).</summary>
    public void OnPreview(Action<byte[]> callback) => _previewCbs.Add(callback);

    /// <summary>Unregister an event callback. No-op if not found.</summary>
    public void Off(string? eventType, Action<ComfyWsMessage> callback)
    {
        if (eventType is null) _eventCbsAll.Remove(callback);
        else if (_eventCbs.TryGetValue(eventType, out List<Action<ComfyWsMessage>>? list)) list.Remove(callback);
    }

    /// <summary>Unregister a preview callback. No-op if not found.</summary>
    public void OffPreview(Action<byte[]> callback) => _previewCbs.Remove(callback);

    // ════════════════════════════════════════════════════════════════════════
    // HTTP API -- Prompt & Queue
    // ════════════════════════════════════════════════════════════════════════

    /// <summary>
    /// Submit a workflow for execution.
    /// <paramref name="front"/>=true posts with "front": true so the server
    /// slots this prompt at the head of the queue (number = -1). Mirrors
    /// ComfyUI's Shift+click queue-at-front behavior.
    /// </summary>
    public async Task<ComfyQueueResponse?> QueuePromptAsync(
        IReadOnlyDictionary<string, object?> prompt,
        IReadOnlyDictionary<string, object?>? extraData = null,
        bool front = false,
        CancellationToken ct = default)
    {
        Dictionary<string, object?> body = new()
        {
            ["prompt"]    = prompt,
            ["client_id"] = ClientId
        };
        if (extraData is not null) body["extra_data"] = extraData;
        if (front) body["front"]                      = true;
        JsonNode? node                                = await PostJsonNodeAsync("/prompt", body, ct);
        return node is null ? null : ComfyQueueResponse.FromJson(node);
    }

    /// <summary>Get current queue state (running + pending items).</summary>
    public async Task<QueueStatus> GetQueueAsync(CancellationToken ct = default)
        => QueueStatus.FromJson(await GetJsonNodeAsync("/queue", ct: ct));

    /// <summary>
    /// Fetch the lightweight server status payload used for liveness.
    ///
    /// ComfyUI's own frontend polls /prompt as a heartbeat when websocket
    /// delivery is unavailable or stale. The response is cheap and already
    /// contains queue/execution status, so it is the right probe for fast
    /// backend up/down detection without inventing a parallel health endpoint.
    /// The poll is periodic by design, so per-tick HTTP spans are the wrong
    /// telegraphy: server availability transitions and queue/status deltas are
    /// the real signal. Keep the heartbeat probe quiet unless it actually
    /// fails or changes backend lifecycle state.
    /// </summary>
    public async Task<ComfyPromptStatusResponse?> GetPromptStatusAsync(CancellationToken ct = default)
    {
        JsonNode? node = await GetJsonNodeAsync("/prompt", trace: false, ct: ct);
        return node is null ? null : ComfyPromptStatusResponse.FromJson(node);
    }

    /// <summary>Clear the entire execution queue.</summary>
    public Task ClearQueueAsync(CancellationToken ct = default)
        => PostJsonNodeAsync("/queue", new Dictionary<string, object?> { ["clear"] = true }, ct);

    /// <summary>Remove specific prompts from the queue by ID.</summary>
    public Task DeleteQueueItemsAsync(IReadOnlyList<string> promptIds, CancellationToken ct = default)
        => PostJsonNodeAsync("/queue", new Dictionary<string, object?> { ["delete"] = promptIds }, ct);

    /// <summary>Interrupt the currently running generation.</summary>
    public Task InterruptAsync(CancellationToken ct = default)
        => PostJsonNodeAsync("/interrupt", new Dictionary<string, object?>(), ct);

    // ════════════════════════════════════════════════════════════════════════
    // HTTP API -- Object Info (node definitions)
    // ════════════════════════════════════════════════════════════════════════

    public async Task<ComfyObjectInfoResponse> GetObjectInfoAsync(
        string? nodeType = null,
        CancellationToken ct = default)
    {
        string path = nodeType is null ? "/object_info" : $"/object_info/{nodeType}";
        return ComfyObjectInfoResponse.FromJson(await GetJsonNodeAsync(path, ct: ct));
    }

    // ════════════════════════════════════════════════════════════════════════
    // HTTP API -- History
    // ════════════════════════════════════════════════════════════════════════

    public async Task<ComfyHistoryResponse> GetHistoryAsync(
        int? maxItems = null,
        string? promptId = null,
        CancellationToken ct = default)
    {
        if (!string.IsNullOrEmpty(promptId))
            return ComfyHistoryResponse.FromJson(await GetJsonNodeAsync($"/history/{promptId}", ct: ct));
        Dictionary<string, string> p             = new();
        if (maxItems is not null) p["max_items"] = maxItems.Value.ToString();
        return ComfyHistoryResponse.FromJson(await GetJsonNodeAsync("/history", p, ct: ct));
    }

    public Task ClearHistoryAsync(CancellationToken ct = default)
        => PostJsonNodeAsync("/history", new Dictionary<string, object?> { ["clear"] = true }, ct);

    public Task DeleteHistoryItemsAsync(IReadOnlyList<string> promptIds, CancellationToken ct = default)
        => PostJsonNodeAsync("/history", new Dictionary<string, object?> { ["delete"] = promptIds }, ct);

    // ════════════════════════════════════════════════════════════════════════
    // HTTP API -- Images
    // ════════════════════════════════════════════════════════════════════════

    public Task<byte[]?> GetImageAsync(
        string filename,
        string subfolder = "",
        string folderType = "output",
        CancellationToken ct = default)
    {
        Dictionary<string, string> p = new()
        {
            ["filename"]  = filename,
            ["subfolder"] = subfolder,
            ["type"]      = folderType
        };
        return GetBytesAsync("/view", p, ct);
    }

    /// <summary>
    /// Upload an image to ComfyUI's input folder. Returns the server response
    /// with {name, subfolder, type} or null on failure.
    /// </summary>
    public async Task<ComfyUploadImageResponse?> UploadImageAsync(
        string filename,
        byte[] imageData,
        string subfolder = "",
        bool overwrite = false,
        CancellationToken ct = default)
    {
        if (!HasSession) return null;

        using MultipartFormDataContent form       = new();
        ByteArrayContent               imgContent = new(imageData);
        imgContent.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
        form.Add(imgContent, "image", filename);
        if (!string.IsNullOrEmpty(subfolder))
            form.Add(new StringContent(subfolder), "subfolder");
        form.Add(new StringContent("input"), "type");
        if (overwrite) form.Add(new StringContent("true"), "overwrite");

        try
        {
            using HttpResponseMessage resp = await _http!.PostAsync($"{BaseUrl}/upload/image", form, ct);
            if ((int)resp.StatusCode == 200)
                return ComfyUploadImageResponse.FromJson(
                    await JsonNode.ParseAsync(await resp.Content.ReadAsStreamAsync(ct), cancellationToken: ct));
            _log.TraceErr("comfy.http.upload_image", $"status={(int)resp.StatusCode}");
            return null;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            _log.TraceErr("comfy.http.upload_image", e.Message);
            return null;
        }
    }

    // ════════════════════════════════════════════════════════════════════════
    // HTTP API -- System
    // ════════════════════════════════════════════════════════════════════════

    public async Task<SystemStats?> GetSystemStatsAsync(CancellationToken ct = default)
    {
        JsonNode? node = await GetJsonNodeAsync("/system_stats", ct: ct);
        return node is null ? null : SystemStats.FromJson(node);
    }

    public async Task<List<string>> GetModelsAsync(string folderName, CancellationToken ct = default)
    {
        JsonNode? result = await GetJsonNodeAsync($"/models/{folderName}", missingOk: true, ct: ct);
        return result is JsonArray list
            ? list.Select(x => x?.GetValueKind() == JsonValueKind.String ? x.GetValue<string>() : null)
                .OfType<string>()
                .ToList()
            : new List<string>();
    }

    public async Task<List<string>> GetEmbeddingsAsync(CancellationToken ct = default)
    {
        JsonNode? result = await GetJsonNodeAsync("/embeddings", ct: ct);
        return result is JsonArray list
            ? list.Select(x => x?.GetValueKind() == JsonValueKind.String ? x.GetValue<string>() : null)
                .OfType<string>()
                .ToList()
            : new List<string>();
    }

    /// <summary>
    /// Request the server to free VRAM / unload models.
    /// </summary>
    public Task FreeMemoryAsync(bool unloadModels = true, bool freeMemory = true, CancellationToken ct = default)
        => PostJsonNodeAsync("/free", new Dictionary<string, object?>
        {
            ["unload_models"] = unloadModels,
            ["free_memory"]   = freeMemory
        }, ct);

    // ════════════════════════════════════════════════════════════════════════
    // WebSocket loop
    // ════════════════════════════════════════════════════════════════════════

    private async Task WsLoopAsync(CancellationToken ct)
    {
        TimeSpan backoff    = TimeSpan.FromMilliseconds(300);
        TimeSpan maxBackoff = TimeSpan.FromSeconds(5);

        while (_wsShouldRun && !ct.IsCancellationRequested)
        {
            bool opened = false;
            try
            {
                if (!HasSession)
                {
                    await Task.Delay(backoff, ct);
                    continue;
                }

                _ws = new ClientWebSocket();
                await _ws.ConnectAsync(new Uri(WsUrl), ct);

                _wsConnected = true;
                opened       = true;
                backoff      = TimeSpan.FromSeconds(1); // reset on successful connection
                MarkServerAvailable("ws");
                _log.TraceTransition("comfy.ws", "connecting", "connected");

                await foreach (WsFrame frame in ReadWsFramesAsync(_ws, ct))
                {
                    if (!_wsShouldRun) break;
                    if (frame.IsText) HandleTextFrame(frame.Text);
                    else HandleBinaryFrame(frame.Binary);
                }
            }
            catch (OperationCanceledException) { return; }
            catch (Exception e) when (e is WebSocketException or HttpRequestException or IOException)
            {
                if (_wsShouldRun)
                {
                    _log.TraceWarn("comfy.ws.retry", $"backoff={backoff.TotalSeconds:F0}s error={e.GetType().Name}");
                }
            }
            finally
            {
                bool wasConnected = _wsConnected;
                _wsConnected = false;
                if (_ws is not null)
                    _log.TraceTransition("comfy.ws", "connected", "disconnected");
                _ws?.Dispose();
                _ws = null;
                if (wasConnected || opened)
                    MarkServerUnavailable(_wsShouldRun, "ws_closed");
            }

            if (_wsShouldRun && !ct.IsCancellationRequested)
            {
                await Task.Delay(backoff, ct);
                backoff = TimeSpan.FromMilliseconds(Math.Min(backoff.TotalMilliseconds * 2, maxBackoff.TotalMilliseconds));
            }
        }
    }

    /// <summary>
    /// Heartbeat server availability and fill the no-websocket gap.
    ///
    /// The websocket gives the fastest drop signal when it exists, but ComfyUI
    /// itself also keeps a lightweight status poll around so the UI can react
    /// quickly even when the socket has not opened yet or temporarily dropped.
    /// This loop mirrors that strategy for oomfi: keep server liveness honest,
    /// and synthesize <c>status</c> updates while the realtime transport is down.
    /// </summary>
    private async Task StatusLoopAsync(CancellationToken ct)
    {
        while (_wsShouldRun && !ct.IsCancellationRequested)
        {
            try
            {
                if (!HasSession)
                {
                    await Task.Delay(TimeSpan.FromSeconds(1), ct);
                    continue;
                }
                ComfyPromptStatusResponse? status = await GetPromptStatusAsync(ct);
                if (status is not null)
                {
                    MarkServerAvailable("heartbeat");
                    if (!_wsConnected)
                        Dispatch(new StatusMessage("status", status));
                }
                else if (!_wsConnected)
                {
                    MarkServerUnavailable(_wsShouldRun, "heartbeat_failed");
                }
            }
            catch (OperationCanceledException) { return; }
            catch (Exception)
            {
                _log.TraceErr("comfy.status.heartbeat_failed");
            }
            await Task.Delay(TimeSpan.FromSeconds(1), ct);
        }
    }

    /// <summary>
    /// Read text/binary frames from the socket as an <see cref="IAsyncEnumerable{T}"/>.
    /// Mirrors the Python <c>async for msg in ws:</c> idiom so the caller can
    /// interleave event-driven handling with teardown checks.
    /// </summary>
    private static async IAsyncEnumerable<WsFrame> ReadWsFramesAsync(
        ClientWebSocket ws,
        [System.Runtime.CompilerServices.EnumeratorCancellation]
        CancellationToken ct)
    {
        byte[] buf = new byte[16 * 1024];
        while (ws.State == WebSocketState.Open && !ct.IsCancellationRequested)
        {
            using MemoryStream     ms = new();
            WebSocketReceiveResult res;
            do
            {
                res = await ws.ReceiveAsync(new ArraySegment<byte>(buf), ct);
                if (res.MessageType == WebSocketMessageType.Close) yield break;
                ms.Write(buf, 0, res.Count);
            } while (!res.EndOfMessage);

            byte[] bytes = ms.ToArray();
            yield return res.MessageType == WebSocketMessageType.Text
                ? WsFrame.OfText(Encoding.UTF8.GetString(bytes))
                : WsFrame.OfBinary(bytes);
        }
    }

    private readonly record struct WsFrame(bool IsText, string Text, byte[] Binary)
    {
        public static WsFrame OfText(string s) => new(true, s, Array.Empty<byte>());
        public static WsFrame OfBinary(byte[] b) => new(false, "", b);
    }

    private void HandleTextFrame(string raw)
    {
        try
        {
            JsonObject? root = JsonNode.Parse(raw) as JsonObject;
            Dispatch(root is null
                ? new UnknownWsMessage("unknown", new JsonObject())
                : ComfyWsMessage.FromFrame(root));
        }
        catch (JsonException e)
        {
            _log.TraceWarn("comfy.ws.bad_json", e.Message);
        }
    }

    /// <summary>
    /// Decode a binary frame (preview image) and dispatch.
    ///
    /// Binary protocol (big-endian):
    /// <list type="bullet">
    ///   <item>[0:4]  uint32 type  -- 1=PREVIEW_IMAGE, 4=PREVIEW_WITH_META</item>
    ///   <item>[4:8]  uint32 fmt   -- 1=JPEG, 2=PNG (not needed for dispatch)</item>
    ///   <item>[8:]   raw image bytes</item>
    /// </list>
    /// </summary>
    private void HandleBinaryFrame(byte[] raw)
    {
        if (raw.Length < 8) return;
        uint btype = BinaryPrimitives.ReadUInt32BigEndian(raw.AsSpan(0, 4));
        // raw[4..8] is the image format; skip past to reach the actual image bytes.
        byte[] payload = raw.AsSpan(8).ToArray();

        if (btype == BIN_PREVIEW_IMAGE || btype == BIN_PREVIEW_WITH_META)
        {
            foreach (Action<byte[]> cb in _previewCbs)
            {
                try { cb(payload); }
                catch (Exception) { _log.TraceErr("comfy.ws.preview_cb_failed"); }
            }
        }
    }

    /// <summary>
    /// Fan out a parsed event to all matching registered callbacks.
    /// Invokes type-specific callbacks first, then wildcard listeners.
    /// Exceptions in individual callbacks are logged but don't break the chain.
    /// </summary>
    private void Dispatch(ComfyWsMessage message)
    {
        if (_eventCbs.TryGetValue(message.Type, out List<Action<ComfyWsMessage>>? list))
        {
            foreach (Action<ComfyWsMessage> cb in list)
            {
                try { cb(message); }
                catch (Exception) { _log.TraceErr("comfy.ws.cb_failed", message.Type); }
            }
        }
        foreach (Action<ComfyWsMessage> cb in _eventCbsAll)
        {
            try { cb(message); }
            catch (Exception) { _log.TraceErr("comfy.ws.wildcard_cb_failed", message.Type); }
        }
    }

    // ════════════════════════════════════════════════════════════════════════
    // HTTP helpers
    // ════════════════════════════════════════════════════════════════════════

    private async Task<JsonNode?> GetJsonNodeAsync(
        string path,
        IReadOnlyDictionary<string, string>? queryParams = null,
        bool trace = true,
        bool missingOk = false,
        CancellationToken ct = default)
    {
        if (!HasSession) return null;

        IDisposable? span = trace ? _log.TraceSpan($"comfy.http.get {path}") : null;
        try
        {
            string                       url  = BuildUrl(path, queryParams);
            using HttpResponseMessage resp = await _http!.GetAsync(url, ct);
            if ((int)resp.StatusCode == 200)
            {
                return await JsonNode.ParseAsync(await resp.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            }
            if (missingOk && (int)resp.StatusCode == 404) return null;
            _log.TraceErr($"comfy.http.get {path}", $"status={(int)resp.StatusCode}");
            return null;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            _log.TraceErr($"comfy.http.get {path}", e.Message);
            return null;
        }
        finally { span?.Dispose(); }
    }

    private async Task<byte[]?> GetBytesAsync(
        string path,
        IReadOnlyDictionary<string, string>? queryParams = null,
        CancellationToken ct = default)
    {
        if (!HasSession) return null;

        using IDisposable span = _log.TraceSpan($"comfy.http.get_bytes {path}");
        try
        {
            string                       url  = BuildUrl(path, queryParams);
            using HttpResponseMessage resp = await _http!.GetAsync(url, ct);
            if ((int)resp.StatusCode == 200) return await resp.Content.ReadAsByteArrayAsync(ct);
            _log.TraceErr($"comfy.http.get_bytes {path}", $"status={(int)resp.StatusCode}");
            return null;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            _log.TraceErr($"comfy.http.get_bytes {path}", e.Message);
            return null;
        }
    }

    private async Task<JsonNode?> PostJsonNodeAsync(string path, IReadOnlyDictionary<string, object?> body, CancellationToken ct = default)
    {
        if (!HasSession) return null;

        using IDisposable span = _log.TraceSpan($"comfy.http.post {path}");
        try
        {
            StringContent             content = new(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
            using HttpResponseMessage resp    = await _http!.PostAsync($"{BaseUrl}{path}", content, ct);
            if ((int)resp.StatusCode == 200)
            {
                string text = await resp.Content.ReadAsStringAsync(ct);
                if (string.IsNullOrWhiteSpace(text)) return null;
                return JsonNode.Parse(text);
            }
            _log.TraceErr($"comfy.http.post {path}", $"status={(int)resp.StatusCode}");
            return null;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            _log.TraceErr($"comfy.http.post {path}", e.Message);
            return null;
        }
    }

    private string BuildUrl(string path, IReadOnlyDictionary<string, string>? queryParams)
    {
        if (queryParams is null || queryParams.Count == 0) return $"{BaseUrl}{path}";
        string qs = string.Join("&", queryParams.Select(kv =>
            $"{Uri.EscapeDataString(kv.Key)}={Uri.EscapeDataString(kv.Value)}"));
        return $"{BaseUrl}{path}?{qs}";
    }

    // ════════════════════════════════════════════════════════════════════════
    // Server-availability state machine
    // ════════════════════════════════════════════════════════════════════════

    private void SetState(ServerConnectionState state)
    {
        if (_state == state) return;
        ServerConnectionState prev = _state;
        _state = state;
        _log.TraceTransition("comfy.server", prev.AsTag(), state.AsTag());
    }

    private void MarkServerAvailable(string source)
    {
        if (_serverAvailable)
        {
            if (_state != ServerConnectionState.Connected) SetState(ServerConnectionState.Connected);
            return;
        }
        _serverAvailable = true;
        bool wasEverAvailable = _everServerAvailable;
        _everServerAvailable = true;
        SetState(ServerConnectionState.Connected);
        string eventType = wasEverAvailable ? "server.reconnected" : "server.connected";
        _log.TraceEvent(eventType, $"source={source}");
        Dispatch(new UnknownWsMessage(eventType, new JsonObject
        {
            ["address"]     = Address,
            ["source"]      = source,
            ["reconnected"] = wasEverAvailable
        }));
    }

    private void MarkServerUnavailable(bool retrying, string reason)
    {
        ServerConnectionState targetState = retrying ? ServerConnectionState.Reconnecting : ServerConnectionState.Disconnected;
        if (!_serverAvailable && _state == targetState) return;

        bool wasAvailable = _serverAvailable;
        _serverAvailable = false;
        SetState(targetState);
        if (wasAvailable)
        {
            _log.TraceWarn("server.disconnected", $"reason={reason} retrying={retrying}");
            Dispatch(new UnknownWsMessage("server.disconnected", new JsonObject
            {
                ["address"]  = Address,
                ["reason"]   = reason,
                ["retrying"] = retrying
            }));
        }
        if (retrying)
        {
            Dispatch(new UnknownWsMessage("server.reconnecting", new JsonObject
            {
                ["address"] = Address,
                ["reason"]  = reason
            }));
        }
    }

    public override string ToString() => $"<ComfyClient {Address} [{_state.AsTag()}]>";
}

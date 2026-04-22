using System.Buffers.Binary;
using System.Net.Http;
using System.Net.Http.Json;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;

namespace Oomfi.Platform;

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
    private static readonly TraceLogger _trace = TraceLogger.Get("comfy.client");

    // Binary frame type indicators (big-endian uint32 prefix).
    private const uint BinPreviewImage    = 1;
    private const uint BinPreviewWithMeta = 4;

    public string Address { get; }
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

    // Event dispatch tables.
    // event_type -> list of callbacks(event_type, data).
    private readonly Dictionary<string, List<Action<string, IReadOnlyDictionary<string, object?>>>> _eventCbs = new();
    // Wildcard listeners that receive ALL events.
    private readonly List<Action<string, IReadOnlyDictionary<string, object?>>> _eventCbsAll = new();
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
    public string WsUrl => $"ws://{Address}/ws?clientId={ClientId}";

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

        using (_trace.TraceSpan("comfy.connect"))
        {
            _http = new HttpClient();
            _cts = new CancellationTokenSource();
            _wsShouldRun = true;
            SetState(ServerConnectionState.Connecting);
            _wsTask = Task.Run(() => WsLoopAsync(_cts.Token));
            _statusTask = Task.Run(() => StatusLoopAsync(_cts.Token));
            _trace.TraceTransition("comfy.http", "disconnected", "connected");
        }
        return Task.CompletedTask;
    }

    /// <summary>Close WebSocket and HTTP session. Idempotent.</summary>
    public async Task DisconnectAsync()
    {
        using (_trace.TraceSpan("comfy.disconnect"))
        {
            _wsShouldRun = false;
            _cts?.Cancel();

            if (_ws is { State: WebSocketState.Open })
            {
                try { await _ws.CloseAsync(WebSocketCloseStatus.NormalClosure, "bye", CancellationToken.None); }
                catch { /* swallow */ }
            }
            _ws?.Dispose();
            _ws = null;

            if (_wsTask is not null)
            {
                try { await _wsTask; } catch { /* task cancelled / socket aborted */ }
                _wsTask = null;
            }
            if (_statusTask is not null)
            {
                try { await _statusTask; } catch { /* cancelled */ }
                _statusTask = null;
            }

            _http?.Dispose();
            _http = null;
            _cts?.Dispose();
            _cts = null;

            _wsConnected = false;
            MarkServerUnavailable(retrying: false, reason: "manual_disconnect");
            SetState(ServerConnectionState.Disconnected);
            _trace.TraceTransition("comfy.http", "connected", "disconnected");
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
    public void On(string? eventType, Action<string, IReadOnlyDictionary<string, object?>> callback)
    {
        if (eventType is null) _eventCbsAll.Add(callback);
        else
        {
            if (!_eventCbs.TryGetValue(eventType, out var list))
                _eventCbs[eventType] = list = new();
            list.Add(callback);
        }
    }

    /// <summary>Register a callback for binary preview frames (raw JPEG bytes).</summary>
    public void OnPreview(Action<byte[]> callback) => _previewCbs.Add(callback);

    /// <summary>Unregister an event callback. No-op if not found.</summary>
    public void Off(string? eventType, Action<string, IReadOnlyDictionary<string, object?>> callback)
    {
        if (eventType is null) _eventCbsAll.Remove(callback);
        else if (_eventCbs.TryGetValue(eventType, out var list)) list.Remove(callback);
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
    public async Task<IReadOnlyDictionary<string, object?>?> QueuePromptAsync(
        IReadOnlyDictionary<string, object?> prompt,
        IReadOnlyDictionary<string, object?>? extraData = null,
        bool front = false,
        CancellationToken ct = default)
    {
        var body = new Dictionary<string, object?>
        {
            ["prompt"] = prompt,
            ["client_id"] = ClientId,
        };
        if (extraData is not null) body["extra_data"] = extraData;
        if (front) body["front"] = true;
        return await PostJsonAsync("/prompt", body, ct) as IReadOnlyDictionary<string, object?>;
    }

    /// <summary>Get current queue state (running + pending items).</summary>
    public async Task<IReadOnlyDictionary<string, object?>> GetQueueAsync(CancellationToken ct = default)
        => await GetJsonAsync("/queue", ct: ct) as IReadOnlyDictionary<string, object?>
           ?? new Dictionary<string, object?>();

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
    public async Task<IReadOnlyDictionary<string, object?>?> GetPromptStatusAsync(CancellationToken ct = default)
        => await GetJsonAsync("/prompt", trace: false, ct: ct) as IReadOnlyDictionary<string, object?>;

    /// <summary>Clear the entire execution queue.</summary>
    public Task ClearQueueAsync(CancellationToken ct = default)
        => PostJsonAsync("/queue", new Dictionary<string, object?> { ["clear"] = true }, ct);

    /// <summary>Remove specific prompts from the queue by ID.</summary>
    public Task DeleteQueueItemsAsync(IReadOnlyList<string> promptIds, CancellationToken ct = default)
        => PostJsonAsync("/queue", new Dictionary<string, object?> { ["delete"] = promptIds }, ct);

    /// <summary>Interrupt the currently running generation.</summary>
    public Task InterruptAsync(CancellationToken ct = default)
        => PostJsonAsync("/interrupt", new Dictionary<string, object?>(), ct);

    // ════════════════════════════════════════════════════════════════════════
    // HTTP API -- Object Info (node definitions)
    // ════════════════════════════════════════════════════════════════════════

    public async Task<IReadOnlyDictionary<string, object?>> GetObjectInfoAsync(
        string? nodeType = null, CancellationToken ct = default)
    {
        var path = nodeType is null ? "/object_info" : $"/object_info/{nodeType}";
        return await GetJsonAsync(path, ct: ct) as IReadOnlyDictionary<string, object?>
               ?? new Dictionary<string, object?>();
    }

    // ════════════════════════════════════════════════════════════════════════
    // HTTP API -- History
    // ════════════════════════════════════════════════════════════════════════

    public async Task<IReadOnlyDictionary<string, object?>> GetHistoryAsync(
        int? maxItems = null, string? promptId = null, CancellationToken ct = default)
    {
        if (!string.IsNullOrEmpty(promptId))
            return await GetJsonAsync($"/history/{promptId}", ct: ct) as IReadOnlyDictionary<string, object?>
                   ?? new Dictionary<string, object?>();
        var p = new Dictionary<string, string>();
        if (maxItems is not null) p["max_items"] = maxItems.Value.ToString();
        return await GetJsonAsync("/history", p, ct: ct) as IReadOnlyDictionary<string, object?>
               ?? new Dictionary<string, object?>();
    }

    public Task ClearHistoryAsync(CancellationToken ct = default)
        => PostJsonAsync("/history", new Dictionary<string, object?> { ["clear"] = true }, ct);

    public Task DeleteHistoryItemsAsync(IReadOnlyList<string> promptIds, CancellationToken ct = default)
        => PostJsonAsync("/history", new Dictionary<string, object?> { ["delete"] = promptIds }, ct);

    // ════════════════════════════════════════════════════════════════════════
    // HTTP API -- Images
    // ════════════════════════════════════════════════════════════════════════

    public Task<byte[]?> GetImageAsync(
        string filename, string subfolder = "", string folderType = "output",
        CancellationToken ct = default)
    {
        var p = new Dictionary<string, string>
        {
            ["filename"] = filename,
            ["subfolder"] = subfolder,
            ["type"] = folderType,
        };
        return GetBytesAsync("/view", p, ct);
    }

    /// <summary>
    /// Upload an image to ComfyUI's input folder. Returns the server response
    /// with {name, subfolder, type} or null on failure.
    /// </summary>
    public async Task<IReadOnlyDictionary<string, object?>?> UploadImageAsync(
        string filename, byte[] imageData,
        string subfolder = "", bool overwrite = false,
        CancellationToken ct = default)
    {
        if (!HasSession) return null;

        using var form = new MultipartFormDataContent();
        var imgContent = new ByteArrayContent(imageData);
        imgContent.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
        form.Add(imgContent, "image", filename);
        if (!string.IsNullOrEmpty(subfolder))
            form.Add(new StringContent(subfolder), "subfolder");
        form.Add(new StringContent("input"), "type");
        if (overwrite) form.Add(new StringContent("true"), "overwrite");

        try
        {
            using var resp = await _http!.PostAsync($"{BaseUrl}/upload/image", form, ct);
            if ((int)resp.StatusCode == 200)
                return await resp.Content.ReadFromJsonAsync<Dictionary<string, object?>>(ct);
            _trace.TraceErr("comfy.http.upload_image", $"status={(int)resp.StatusCode}");
            return null;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            _trace.TraceErr("comfy.http.upload_image", e.Message);
            return null;
        }
    }

    // ════════════════════════════════════════════════════════════════════════
    // HTTP API -- System
    // ════════════════════════════════════════════════════════════════════════

    public async Task<IReadOnlyDictionary<string, object?>?> GetSystemStatsAsync(CancellationToken ct = default)
        => await GetJsonAsync("/system_stats", ct: ct) as IReadOnlyDictionary<string, object?>;

    public async Task<List<string>> GetModelsAsync(string folderName, CancellationToken ct = default)
    {
        var result = await GetJsonAsync($"/models/{folderName}", missingOk: true, ct: ct);
        return result is IEnumerable<object?> list ? list.OfType<string>().ToList() : new();
    }

    public async Task<List<string>> GetEmbeddingsAsync(CancellationToken ct = default)
    {
        var result = await GetJsonAsync("/embeddings", ct: ct);
        return result is IEnumerable<object?> list ? list.OfType<string>().ToList() : new();
    }

    /// <summary>
    /// Request the server to free VRAM / unload models.
    /// </summary>
    public Task FreeMemoryAsync(bool unloadModels = true, bool freeMemory = true, CancellationToken ct = default)
        => PostJsonAsync("/free", new Dictionary<string, object?>
        {
            ["unload_models"] = unloadModels,
            ["free_memory"] = freeMemory,
        }, ct);

    // ════════════════════════════════════════════════════════════════════════
    // WebSocket loop
    // ════════════════════════════════════════════════════════════════════════

    private async Task WsLoopAsync(CancellationToken ct)
    {
        var backoff = TimeSpan.FromMilliseconds(300);
        var maxBackoff = TimeSpan.FromSeconds(5);

        while (_wsShouldRun && !ct.IsCancellationRequested)
        {
            var opened = false;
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
                opened = true;
                backoff = TimeSpan.FromSeconds(1);  // reset on successful connection
                MarkServerAvailable(source: "ws");
                _trace.TraceTransition("comfy.ws", "connecting", "connected");

                await foreach (var frame in ReadWsFramesAsync(_ws, ct))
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
                    _trace.TraceWarn("comfy.ws.retry", $"backoff={backoff.TotalSeconds:F0}s error={e.GetType().Name}");
                }
            }
            finally
            {
                var wasConnected = _wsConnected;
                _wsConnected = false;
                if (_ws is not null)
                    _trace.TraceTransition("comfy.ws", "connected", "disconnected");
                _ws?.Dispose();
                _ws = null;
                if (wasConnected || opened)
                    MarkServerUnavailable(retrying: _wsShouldRun, reason: "ws_closed");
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
                var status = await GetPromptStatusAsync(ct);
                if (status is not null)
                {
                    MarkServerAvailable(source: "heartbeat");
                    if (!_wsConnected)
                        Dispatch("status", new Dictionary<string, object?> { ["status"] = status });
                }
                else if (!_wsConnected)
                {
                    MarkServerUnavailable(retrying: _wsShouldRun, reason: "heartbeat_failed");
                }
            }
            catch (OperationCanceledException) { return; }
            catch (Exception)
            {
                _trace.TraceErr("comfy.status.heartbeat_failed");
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
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        var buf = new byte[16 * 1024];
        while (ws.State == WebSocketState.Open && !ct.IsCancellationRequested)
        {
            using var ms = new MemoryStream();
            WebSocketReceiveResult res;
            do
            {
                res = await ws.ReceiveAsync(new ArraySegment<byte>(buf), ct);
                if (res.MessageType == WebSocketMessageType.Close) yield break;
                ms.Write(buf, 0, res.Count);
            } while (!res.EndOfMessage);

            var bytes = ms.ToArray();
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
            using var doc = JsonDocument.Parse(raw);
            var root = doc.RootElement;
            var etype = root.TryGetProperty("type", out var t) ? t.GetString() ?? "" : "";
            var data = root.TryGetProperty("data", out var d)
                ? JsonElementToDict(d) : new Dictionary<string, object?>();
            Dispatch(etype, data);
        }
        catch (JsonException e)
        {
            _trace.TraceWarn("comfy.ws.bad_json", e.Message);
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
        var btype = BinaryPrimitives.ReadUInt32BigEndian(raw.AsSpan(0, 4));
        // raw[4..8] is the image format; skip past to reach the actual image bytes.
        var payload = raw.AsSpan(8).ToArray();

        if (btype == BinPreviewImage || btype == BinPreviewWithMeta)
        {
            foreach (var cb in _previewCbs)
            {
                try { cb(payload); }
                catch (Exception) { _trace.TraceErr("comfy.ws.preview_cb_failed"); }
            }
        }
    }

    /// <summary>
    /// Fan out a parsed event to all matching registered callbacks.
    /// Invokes type-specific callbacks first, then wildcard listeners.
    /// Exceptions in individual callbacks are logged but don't break the chain.
    /// </summary>
    private void Dispatch(string eventType, IReadOnlyDictionary<string, object?> data)
    {
        if (_eventCbs.TryGetValue(eventType, out var list))
        {
            foreach (var cb in list)
            {
                try { cb(eventType, data); }
                catch (Exception) { _trace.TraceErr("comfy.ws.cb_failed", eventType); }
            }
        }
        foreach (var cb in _eventCbsAll)
        {
            try { cb(eventType, data); }
            catch (Exception) { _trace.TraceErr("comfy.ws.wildcard_cb_failed", eventType); }
        }
    }

    // ════════════════════════════════════════════════════════════════════════
    // HTTP helpers
    // ════════════════════════════════════════════════════════════════════════

    private async Task<object?> GetJsonAsync(
        string path,
        IReadOnlyDictionary<string, string>? queryParams = null,
        bool trace = true, bool missingOk = false,
        CancellationToken ct = default)
    {
        if (!HasSession) return null;

        IDisposable? span = trace ? _trace.TraceSpan($"comfy.http.get {path}") : null;
        try
        {
            var url = BuildUrl(path, queryParams);
            using var resp = await _http!.GetAsync(url, ct);
            if ((int)resp.StatusCode == 200)
            {
                using var doc = await JsonDocument.ParseAsync(await resp.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
                return JsonElementToObject(doc.RootElement);
            }
            if (missingOk && (int)resp.StatusCode == 404) return null;
            _trace.TraceErr($"comfy.http.get {path}", $"status={(int)resp.StatusCode}");
            return null;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            _trace.TraceErr($"comfy.http.get {path}", e.Message);
            return null;
        }
        finally { span?.Dispose(); }
    }

    private async Task<byte[]?> GetBytesAsync(
        string path, IReadOnlyDictionary<string, string>? queryParams = null, CancellationToken ct = default)
    {
        if (!HasSession) return null;

        using var span = _trace.TraceSpan($"comfy.http.get_bytes {path}");
        try
        {
            var url = BuildUrl(path, queryParams);
            using var resp = await _http!.GetAsync(url, ct);
            if ((int)resp.StatusCode == 200) return await resp.Content.ReadAsByteArrayAsync(ct);
            _trace.TraceErr($"comfy.http.get_bytes {path}", $"status={(int)resp.StatusCode}");
            return null;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            _trace.TraceErr($"comfy.http.get_bytes {path}", e.Message);
            return null;
        }
    }

    private async Task<object?> PostJsonAsync(string path, IReadOnlyDictionary<string, object?> body, CancellationToken ct = default)
    {
        if (!HasSession) return null;

        using var span = _trace.TraceSpan($"comfy.http.post {path}");
        try
        {
            var content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
            using var resp = await _http!.PostAsync($"{BaseUrl}{path}", content, ct);
            if ((int)resp.StatusCode == 200)
            {
                var text = await resp.Content.ReadAsStringAsync(ct);
                if (string.IsNullOrWhiteSpace(text)) return null;
                using var doc = JsonDocument.Parse(text);
                return JsonElementToObject(doc.RootElement);
            }
            _trace.TraceErr($"comfy.http.post {path}", $"status={(int)resp.StatusCode}");
            return null;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            _trace.TraceErr($"comfy.http.post {path}", e.Message);
            return null;
        }
    }

    private string BuildUrl(string path, IReadOnlyDictionary<string, string>? queryParams)
    {
        if (queryParams is null || queryParams.Count == 0) return $"{BaseUrl}{path}";
        var qs = string.Join("&", queryParams.Select(kv =>
            $"{Uri.EscapeDataString(kv.Key)}={Uri.EscapeDataString(kv.Value)}"));
        return $"{BaseUrl}{path}?{qs}";
    }

    // ────────────────────────────────────────────────────────────────────────
    // JSON -> loosely-typed conversion.
    // The Python source passes raw dict/list/str/int/float/bool/None through
    // untyped `Any`. We mirror that here with object? so downstream parsers
    // (QueueStatus.FromRaw, ComfyNodeDef.ParseNodeDef, etc.) can pattern-match
    // on IReadOnlyDictionary<string, object?> and IEnumerable<object?>.
    // ────────────────────────────────────────────────────────────────────────
    private static object? JsonElementToObject(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.Object => JsonElementToDict(e),
        JsonValueKind.Array => e.EnumerateArray().Select(JsonElementToObject).ToList(),
        JsonValueKind.String => e.GetString(),
        JsonValueKind.Number => e.TryGetInt64(out var i) ? i : e.GetDouble(),
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        _ => null,
    };

    private static IReadOnlyDictionary<string, object?> JsonElementToDict(JsonElement e)
    {
        var d = new Dictionary<string, object?>();
        foreach (var prop in e.EnumerateObject()) d[prop.Name] = JsonElementToObject(prop.Value);
        return d;
    }

    // ════════════════════════════════════════════════════════════════════════
    // Server-availability state machine
    // ════════════════════════════════════════════════════════════════════════

    private void SetState(ServerConnectionState state)
    {
        if (_state == state) return;
        var prev = _state;
        _state = state;
        _trace.TraceTransition("comfy.server", prev.AsTag(), state.AsTag());
    }

    private void MarkServerAvailable(string source)
    {
        if (_serverAvailable)
        {
            if (_state != ServerConnectionState.Connected) SetState(ServerConnectionState.Connected);
            return;
        }
        _serverAvailable = true;
        var wasEverAvailable = _everServerAvailable;
        _everServerAvailable = true;
        SetState(ServerConnectionState.Connected);
        var eventType = wasEverAvailable ? "server.reconnected" : "server.connected";
        _trace.TraceEvent(eventType, $"source={source}");
        Dispatch(eventType, new Dictionary<string, object?>
        {
            ["address"] = Address,
            ["source"] = source,
            ["reconnected"] = wasEverAvailable,
        });
    }

    private void MarkServerUnavailable(bool retrying, string reason)
    {
        var targetState = retrying ? ServerConnectionState.Reconnecting : ServerConnectionState.Disconnected;
        if (!_serverAvailable && _state == targetState) return;

        var wasAvailable = _serverAvailable;
        _serverAvailable = false;
        SetState(targetState);
        if (wasAvailable)
        {
            _trace.TraceWarn("server.disconnected", $"reason={reason} retrying={retrying}");
            Dispatch("server.disconnected", new Dictionary<string, object?>
            {
                ["address"] = Address,
                ["reason"] = reason,
                ["retrying"] = retrying,
            });
        }
        if (retrying)
        {
            Dispatch("server.reconnecting", new Dictionary<string, object?>
            {
                ["address"] = Address,
                ["reason"] = reason,
            });
        }
    }

    public override string ToString() => $"<ComfyClient {Address} [{_state.AsTag()}]>";
}

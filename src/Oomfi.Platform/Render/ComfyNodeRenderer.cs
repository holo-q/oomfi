using System.Runtime.InteropServices;

using Oomfi.Platform.Graph;
using Oomfi.Platform.Ids;
using Oomfi.Platform.Net;
using Oomfi.Platform.Net.Media;

using Vibekit.Canvas.Overlays;
using Vibekit.Core.Render;
using Vibekit.Core.Util;
using Vibekit.Core.Widgets;
using Vibekit.Nodes.CanvasIntegration;
using Vibekit.Nodes.Editor;
using Vibekit.Nodes.Identity;
using Vibekit.Nodes.Model;
using Vibekit.Nodes.Render;
using Vibekit.Nodes.Schema;
using Vibekit.Nodes.State;

namespace Oomfi.Platform.Render;

/// <summary>
/// ComfyUI's visual node-render delegate used by Vibekit.Widgets.Nodes.
/// Port of <c>comfy_node_render_delegate.py</c>.
///
/// The delegate keeps ComfyUI's node-local chrome in the platform layer:
/// missing-node telegraphy, connection compatibility, drag policy, gallery
/// image drops, and screen-space widget/text overlays.
/// </summary>
public sealed class ComfyNodeRenderer : INodeRenderer
{
    private static readonly TraceLogger _log = TraceLogger.Get("oomfi.comfy.renderer");

    private const float MULTILINE_H              = 80.0f;
    private const float NODE_IMAGE_PREVIEW_MAX_W = 160.0f;
    private const float NODE_IMAGE_PREVIEW_MAX_H = 110.0f;

    private static readonly Color4                      MISSING_NODE_BODY_WASH = new(0.55f, 0.12f, 0.10f, 0.13f);
    private static readonly (string Text, Color4 Color) MISSING_NODE_BADGE     = ("!", new Color4(0.90f, 0.34f, 0.28f, 1.0f));

    private readonly HashSet<string>                                                   _missingNodeIds      = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (string Title, string Detail)>                 _hoveredBodyBalloons = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (NodeDef TypeDef, NodeDragPolicy? Policy)> _dragPolicyCache     = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (NodeDef TypeDef, bool IsMissing)>         _missingTypeCache    = new(StringComparer.Ordinal);

    // Image-side chrome lives on the renderer now. The store's core deps
    // ((ComfyNet, NodeEditorWidget)) match what the renderer already owns,
    // while app-owned hooks enter through this constructor so the store is
    // fully wired before the editor sees the renderer.
    private readonly NodeImageStore _images;

    private readonly NodeEditorWidget _editor;
    private readonly ComfyNet         _net;
    private readonly TextureManager   _textures;
    private readonly Func<ArtifactId, TextureRef?> _getArtifactTexture;
    private readonly Func<ComfyRenderImage, string, bool> _revealArtifactEntry;

    private sealed record PreviewRecord(object Source, int Width, int Height, string Filename, IntPtr TextureId);

    public ComfyNodeRenderer(
        NodeEditorWidget editor,
        ComfyNet net,
        TextureManager textures,
        Func<ArtifactId, TextureRef?> getArtifactTexture,
        Func<ComfyRenderImage, string, bool> revealArtifactEntry,
        INotifier? notifier,
        Func<int, string?>? galleryDragResolver)
    {
        this._editor = editor;
        _net      = net;
        _textures = textures;
        _getArtifactTexture = getArtifactTexture;
        _revealArtifactEntry = revealArtifactEntry;
        _images = new NodeImageStore(_net, _editor, _textures, notifier, galleryDragResolver);
    }

    /// <summary>Renderer-owned LoadImage / SaveImage preview and assignment state.</summary>
    public NodeImageStore Images => _images;

    /// <summary>Frame-thread drain for async image-picker dialogs.</summary>
    public void DrainImageDialogs() => _images.DrainDialogs();

    /// <summary>Frame-thread drain for pending preview/assignment uploads.</summary>
    public void DrainImages() => _images.Drain();

    /// <summary>Exit cleanup — release GPU textures and pending state.</summary>
    public void ClearImageState() => _images.Reset();

    public void RefreshPromptShortcutCapture()
    {
        _editor.Overlays.SyncShortcutCapture();
        _log.TraceEvent("comfy.delegate.shortcut.refresh");
    }

    public void ReleasePromptShortcutCapture()
    {
        _editor.Overlays.ReleaseShortcutCapture();
        _log.TraceEvent("comfy.delegate.shortcut.release");
    }

    private static string GetMultilineEditorKey(GraphNode node, PinDef pin) => $"{node.id}:{pin.Name}";

    private static string GetWidgetOverlayKey(GraphNode node, PinDef pin) => $"{node.id}:{pin.Name}:widget";

    private bool IsMissing(NodeDef? typeDef)
    {
        if (typeDef is null) return false;
        string tid = typeDef.TypeId;
        if (_missingTypeCache.TryGetValue(tid, out (NodeDef TypeDef, bool IsMissing) cached) &&
            ReferenceEquals(cached.TypeDef, typeDef))
            return cached.IsMissing;
        bool result = (typeDef.Description ?? string.Empty).StartsWith("[missing-node]", StringComparison.Ordinal);
        _missingTypeCache[tid] = (typeDef, result);
        return result;
    }

    private static string MissingNodeOverlayDetail(NodeDef typeDef)
    {
        string description = typeDef.Description ?? string.Empty;
        string detail = description.StartsWith("[missing-node]", StringComparison.Ordinal)
            ? description["[missing-node]".Length..].Trim()
            : description.Trim();
        return detail.Length > 0
            ? detail
            : "This node type is unavailable from the connected server.";
    }

    private static bool PinClaimsTextLane(PinDef pin)
    {
        if (pin.VirtualWidget) return false;
        if (pin.Options is not null) return false;
        return pin.TypeName == "STRING";
    }

    private static Vec2 GetImagePreviewSize(int width, int height)
    {
        if (width <= 0 || height <= 0)
            return new Vec2(NODE_IMAGE_PREVIEW_MAX_W, NODE_IMAGE_PREVIEW_MAX_H);
        float scale = MathF.Min(NODE_IMAGE_PREVIEW_MAX_W / width, NODE_IMAGE_PREVIEW_MAX_H / height);
        return new Vec2(MathF.Max(1.0f, width * scale), MathF.Max(1.0f, height * scale));
    }


    private bool AcceptGalleryImageDrop(NodeKey node, string pinName)
    {
        if (!ImGui.BeginDragDropTarget()) return false;
        try
        {
            int? dragId = AcceptIntPayload("GALLERY_PNG");
            if (dragId is null) return false;
            _images.AssignGalleryEntry(node, pinName, dragId.Value);
            _log.TraceEvent("comfy.delegate.gallery_drop", $"node={node} pin={pinName} drag_id={dragId.Value}");
            return true;
        } finally
        {
            ImGui.EndDragDropTarget();
        }
    }

    public void GUI_Body(GraphNode node, NodeDef typeDef)
    {
        string type = node.typeId;
        if (!IsMissing(typeDef))
        {
            if (type.StartsWith("LoadImage", StringComparison.Ordinal))
                GUI_LoadImageBody(node, typeDef);
            else if (type.StartsWith("SaveImage", StringComparison.Ordinal))
                GUI_SaveImageBody(node);
            return;
        }
        _missingNodeIds.Add(node.id);
    }

    private void GUI_SaveImageBody(GraphNode node)
    {
        // TODO the "save image" thing is misguided and comes from Save Image node in ComfyUI. Any node that can output image can do this, not just the Save Image node... UNLESS this is a specific drawer for Save Image
        PreviewRecord? entry = GetLatestArtifactForNode(node.id);
        ImGui.Spacing();
        ImGui.Separator();
        ImGui.TextDisabled("Latest artifact");
        if (entry is null || entry.TextureId == IntPtr.Zero || entry.Height <= 0)
        {
            ImGui.TextDisabled("Queue a run to pin an artifact here");
            return;
        }

        Vec2 size = GetImagePreviewSize(entry.Width, entry.Height);
        if (ImGui.ImageButton($"##save_image_preview_{node.id}", entry.TextureId, size))
            RevealArtifactEntry(entry.Source, "bench");
        if (ImGui.IsItemHovered())
            _hoveredBodyBalloons[node.id] = ("Latest artifact",
                string.IsNullOrEmpty(entry.Filename)
                    ? "Latest generated artifact from this workflow."
                    : entry.Filename);
        if (ImGui.SmallButton($"Bench##save_image_bench_{node.id}"))
            RevealArtifactEntry(entry.Source, "bench");
        ImGui.SameLine();
        if (ImGui.SmallButton($"Preview##save_image_preview_button_{node.id}"))
            RevealArtifactEntry(entry.Source, "preview");
    }

    private void GUI_LoadImageBody(GraphNode node, NodeDef typeDef)
    {
        static PinDef? LoadImagePin(NodeDef typeDef)
        {
            for (int i = 0; i < typeDef.Inputs.Count; i++)
                if (string.Equals(typeDef.Inputs[i].Name, "image", StringComparison.OrdinalIgnoreCase))
                    return typeDef.Inputs[i];
            for (int i = 0; i < typeDef.Inputs.Count; i++)
                if (typeDef.Inputs[i].TypeName == "STRING")
                    return typeDef.Inputs[i];
            return null;
        }

        // TODO Save situation idem as above in GUI_SaveImageBody
        PinDef? pin = LoadImagePin(typeDef);
        if (pin is null)
            return;

        node.@params.TryGetValue(pin.Name, out NodeValue? rawPath);
        rawPath ??= NodeValue.FromLegacyObject(pin.Default);
        string imagePath = (NodeValue.ToLegacyObject(rawPath)?.ToString() ?? string.Empty).Trim();

        ImGui.Spacing();
        ImGui.Separator();
        ImGui.TextDisabled("Input image");
        if (imagePath.Length > 0)
        {
            RequestPreview(imagePath, "input");
            ImGui.PushTextWrapPos(0.0f);
            ImGui.TextWrapped(imagePath);
            ImGui.PopTextWrapPos();
            if (ImGui.IsItemHovered())
                _hoveredBodyBalloons[node.id] = ("Input image", imagePath);

            PreviewRecord? preview = PreviewInfo(imagePath, "input");
            if (preview is not null && preview.TextureId != IntPtr.Zero)
            {
                Vec2 size = GetImagePreviewSize(preview.Width, preview.Height);
                if (ImGui.ImageButton($"##load_image_preview_{node.id}", preview.TextureId, size))
                {
                    // Image button is intentionally just a preview affordance here.
                }
                AcceptGalleryImageDrop(node.id, pin.Name);
                if (ImGui.IsItemHovered())
                    _hoveredBodyBalloons[node.id] = ("Input image", imagePath);
            } else
            {
                ImGui.Button("Loading preview...", new Vec2(NODE_IMAGE_PREVIEW_MAX_W, 0.0f));
                AcceptGalleryImageDrop(node.id, pin.Name);
            }
        } else
        {
            ImGui.Button("Drop image here", new Vec2(NODE_IMAGE_PREVIEW_MAX_W, 0.0f));
            AcceptGalleryImageDrop(node.id, pin.Name);
        }

        if (ImGui.Button($"Upload##load_image_upload_{node.id}"))
            _images.OpenPicker(node.id, pin.Name);
        if (imagePath.Length > 0)
        {
            ImGui.SameLine();
            ImGui.TextDisabled(pin.Name);
        }
    }

    public object? GUI_Pin(PinDef pin, bool connected)
    {
        _ = connected;
        // perf: no-op, required by the contract; return null so Vibekit draws
        // the default pin circle and label.
        return null;
    }

    public Color4 GetPinColor(string typeName)
    {
        string key = typeName.ToUpperInvariant();
        return NodeLayoutBuilder.DefaultTypeColors.TryGetValue(key, out Color4 color)
            ? color
            : new Color4(0.7f, 0.7f, 0.7f, 1.0f);
    }

    public Color4? GetNodeBodyTint(GraphNode node, NodeDef? typeDef)
    {
        _ = node;
        return IsMissing(typeDef) ? MISSING_NODE_BODY_WASH : null;
    }

    public (string Text, Color4 Color)? GetNodeHeaderBadge(GraphNode node, NodeDef? typeDef)
    {
        _ = node;
        return IsMissing(typeDef) ? MISSING_NODE_BADGE : null;
    }

    public bool CanConnect(string srcType, string dstType)
    {
        if (srcType == dstType) return true;
        if (srcType == "*" || dstType == "*") return true;
        return false;
    }

    public NodeDragPolicy? GetNodeDragPolicy(GraphNode node, NodeDef? typeDef)
    {
        _ = node;
        if (typeDef is null) return null;
        string tid = typeDef.TypeId;
        if (_dragPolicyCache.TryGetValue(tid, out (NodeDef TypeDef, NodeDragPolicy? Policy) cached) &&
            ReferenceEquals(cached.TypeDef, typeDef))
            return cached.Policy;

        NodeDragPolicy? policy = null;
        for (int i = 0; i < typeDef.Inputs.Count; i++)
        {
            if (!PinClaimsTextLane(typeDef.Inputs[i])) continue;
            policy = NodeDragPolicy.BodyExceptInteractive;
            break;
        }
        _dragPolicyCache[tid] = (typeDef, policy);
        return policy;
    }

    public bool RenderInputWidget(GraphNode node, PinDef pin, Action<string, NodeValue> setParam)
    {
        node.@params.TryGetValue(pin.Name, out NodeValue? val);
        ComfyValue comfyVal = WorkflowGraph.ToComfyValue(val ?? NodeValue.FromLegacyObject(pin.Default));
        string mode = pin.TypeName == "STRING" && pin.Multiline
            ? "multiline"
            : pin.Options is not null
                ? "options"
                : pin.VirtualWidget
                    ? "virtual"
                    : pin.TypeName.ToLowerInvariant();
        string wid = $"##{node.id}_{pin.Name}";

        _log.TraceEvent(
            "nodes.editor.widget.control",
            $"type_id={node.typeId} pin={pin.Name} widget={mode}");

        if (pin.VirtualWidget)
        {
            ImGui.PushTextWrapPos(0.0f);
            string text = ComfyParamRender.DisplayString(comfyVal);
            if (text.Length > 0)
                ImGui.TextWrapped(text);
            else
                ImGui.TextDisabled(string.Empty);
            ImGui.PopTextWrapPos();
            return true;
        }

        if (HasDynamicComboOptions(pin))
        {
            return ReserveDynamicComboOverlay(
                node,
                pin,
                comfyVal,
                setParam);
        }

        if (pin.Options is { Count: > 0 })
        {
            return ReserveWidgetOverlay(node, pin, comfyVal, setParam);
        }

        switch (pin.TypeName)
        {
            case "FLOAT":
                return ReserveWidgetOverlay(node, pin, comfyVal, setParam, ImGuiMouseCursor.TextInput);
            case "INT":
                return ReserveWidgetOverlay(node, pin, comfyVal, setParam, ImGuiMouseCursor.TextInput);
            case "STRING":
            {
                string text = ComfyParamRender.DisplayString(comfyVal);
                if (pin.Multiline)
                {
                    TextEditorChrome? chrome = pin.WidgetEmbedsLabel ? new TextEditorChrome(pin.Name) : null;
                    _editor.Overlays.ReserveTextEditor(
                        GetMultilineEditorKey(node, pin),
                        node.id,
                        pin.Name,
                        text,
                        setParam,
                        height: pin.MultilineHeight is > 0.0f ? pin.MultilineHeight.Value : MULTILINE_H,
                        chrome: chrome,
                        shortcutHook: GetPromptEditorShortcut);
                } else
                    return ReserveWidgetOverlay(node, pin, comfyVal, setParam, ImGuiMouseCursor.TextInput);
                return true;
            }
            case "BOOLEAN":
                return ReserveWidgetOverlay(node, pin, comfyVal, setParam);
            default:
                return false;
        }
    }

    public string? GetInputWidgetDisplayValue(GraphNode node, PinDef pin)
    {
        node.@params.TryGetValue(pin.Name, out NodeValue? value);
        ComfyValue comfyValue = WorkflowGraph.ToComfyValue(value ?? NodeValue.FromLegacyObject(pin.Default));
        if (pin.VirtualWidget)
        {
            string text = ComfyParamRender.DisplayString(comfyValue);
            return text.Length > 0 ? text : "(empty)";
        }
        if (HasDynamicComboOptions(pin))
        {
            (string Key, IReadOnlyList<PinDef> Children) resolved = ComfyDynamicComboRender.ResolvedDynamicComboBranch(pin, comfyValue);
            return resolved.Key is "<none>" or "<selected>" ? null : resolved.Key;
        }
        if (pin.Options is not null)
        {
            bool isEmpty = value is null
                           || value is NodeValue.Null
                           || (value is NodeValue.Text t && t.Value.Length == 0);
            if (isEmpty && pin.Options.Count > 0)
                value = new NodeValue.Text(pin.Options[0]);
            string s = ComfyParamRender.DisplayString(comfyValue);
            return s.Length == 0 ? null : s;
        }
        if (pin.TypeName == "BOOLEAN") return comfyValue is ComfyValue.Bool { Value: true } ? "true" : "false";
        if (pin.TypeName == "FLOAT")
        {
            try { return ComfyWidgets.CoerceFloat(comfyValue).ToString("F3"); } catch (Exception e) when (e is FormatException or InvalidCastException or OverflowException) { return null; }
        }
        if (pin.TypeName == "INT")
        {
            try { return ComfyWidgets.CoerceInt(comfyValue).ToString(); } catch (Exception e) when (e is FormatException or InvalidCastException or OverflowException) { return null; }
        }
        if (pin.TypeName == "STRING")
        {
            string text = ComfyParamRender.DisplayString(comfyValue);
            return text.Length == 0 ? null : text;
        }
        return null;
    }

    public int CountNodeOverlays(GraphNode node)
    {
        int count = _missingNodeIds.Contains(node.id) ? 1 : 0;
        if (_hoveredBodyBalloons.ContainsKey(node.id)) count++;
        return count;
    }

    public void GUI_ScreenOverlays(CanvasOverlayHost overlayHost)
    {
        if (overlayHost.Node is null)
        {
            _missingNodeIds.Clear();
            _hoveredBodyBalloons.Clear();
            return;
        }

        if (overlayHost.Node is not { } node) return;
        string nid = node;
        bool    hasMissing     = _missingNodeIds.Contains(nid);
        bool    hasBodyBalloon = _hoveredBodyBalloons.ContainsKey(nid);
        if (!hasMissing && !hasBodyBalloon) return;

        NodeState? state = overlayHost.Scene.Node(node);
        if (state is null || state.bodyBounds.w <= 0.0f || state.bodyBounds.h <= 0.0f)
            return;
        Rect canvasClip = overlayHost.Canvas.View.GetScreenViewportRect();
        (Vec2 bodyMin, Vec2 bodyMax) = overlayHost.Canvas.View.WorldRectToScreenSnapped(
            state.bodyBounds.xmin,
            state.bodyBounds.ymin,
            state.bodyBounds.xmax,
            state.bodyBounds.ymax);
        Rect bodyClip = Rect.MinMax(bodyMin, bodyMax);

        if (hasMissing && overlayHost.IsNodeHovered())
        {
            GraphNode?   graphNode = overlayHost.Widget.Model.GetNode(node);
            NodeDef? tdef      = graphNode is null ? null : overlayHost.Widget.ResolveNodeDef(graphNode.typeId);
            if (tdef is not null && IsMissing(tdef))
                DrawAnchoredBalloon(overlayHost, "Missing node type", MissingNodeOverlayDetail(tdef), BalloonVariant.Danger, bodyClip, canvasClip, $"##balloon_missing:{nid}");
        }

        if (hasBodyBalloon)
        {
            (string Title, string Detail) balloon = _hoveredBodyBalloons[nid];
            DrawAnchoredBalloon(overlayHost, balloon.Title, balloon.Detail, BalloonVariant.Info, bodyClip, canvasClip, $"##balloon_body:{nid}");
        }
    }

    public bool GetScreenOverlaysFollowNodeZOrder() => true;

    private static bool HasDynamicComboOptions(PinDef pin)
    {
        return pin.Metadata is not null &&
               pin.Metadata.TryGetValue("dynamic_combo_options", out object? raw) &&
               raw is not null;
    }

    private bool ReserveWidgetOverlay(
        GraphNode node,
        PinDef pin,
        ComfyValue? value,
        Action<string, NodeValue> setParam,
        ImGuiMouseCursor? hoveredCursor = null,
        float? reservedH = null)
    {
        _editor.Overlays.ReserveControl(
            GetWidgetOverlayKey(node, pin),
            node.id,
            value is null ? NodeValue.NullValue : WorkflowGraph.ToNodeValue(value),
            setParam,
            GuiWidgetOverlayControl,
            node.@params,
            height: reservedH,
            hoveredCursor: hoveredCursor);
        return true;
    }

    private bool ReserveDynamicComboOverlay(
        GraphNode node,
        PinDef pin,
        ComfyValue? value,
        Action<string, NodeValue> setParam)
    {
        (float pinColW, float labelW, float inlineGap, float rowGap) = ComfyDynamicComboRender.GetDynamicComboLaneMetrics(node.id, _editor);
        ComfyDynamicComboRender.DynamicComboBranchLayout layout =
            ComfyDynamicComboRender.CalcDynamicComboBranchLayout(pin, value, rowGap, _editor.Canvas.zoom);

        _editor.Overlays.ReserveControl(
            GetWidgetOverlayKey(node, pin),
            node.id,
            value is null ? NodeValue.NullValue : WorkflowGraph.ToNodeValue(value),
            setParam,
            GuiWidgetOverlayControl,
            node.@params,
            height: layout.ReservedHWorld);
        ComfyDynamicComboRender.DrawDynamicComboBodyLabels(
            node,
            pin,
            value,
            ImGui.GetItemRectMin(),
            layout,
            _editor);
        return true;
    }

    private void GuiWidgetOverlayControl(
        CanvasOverlayManager.ControlOverlayState state,
        CanvasOverlayHost overlayHost,
        OverlayChildFrame frame)
    {
        PinDef? pin = ResolvePinFromOverlayKey(state.key);
        if (pin is null) return;
        string wid = $"##widget_overlay_{state.key}";
        ImGui.PushItemWidth(-1.0f);
        try
        {
            if (HasDynamicComboOptions(pin))
            {
                if (overlayHost.Widget.Model is not INodeParamHost paramHost)
                    return;
                ParamEditContext ctx = ComfyParamRender.CreateEditContext(
                    paramHost,
                    state.node,
                    state.@params);
                state.captureActive = ComfyDynamicComboRender.GuiDynamicCombo(
                    ctx,
                    pin,
                    overlayHost,
                    state.setParam);
                return;
            }
            state.captureActive = GuiOverlayPinValue(pin, WorkflowGraph.ToComfyValue(state.value), wid, state.setParam);
        } finally
        {
            ImGui.PopItemWidth();
        }
    }

    private static bool GuiOverlayPinValue(
        PinDef pin,
        ComfyValue? value,
        string wid,
        Action<string, NodeValue>? setParam)
    {
        switch (pin.TypeName)
        {
            case "FLOAT":
            {
                float f = ComfyWidgets.CoerceFloat(value);
                if (ImGui.DragFloat(wid, ref f, 0.05f, pin.MinValue ?? 0.0f, pin.MaxValue ?? 0.0f))
                    setParam?.Invoke(pin.Name, new NodeValue.Number(f, false));
                return ImGui.IsItemActive();
            }
            case "INT":
            {
                float f = (float)ComfyWidgets.CoerceInt(value);
                if (ImGui.DragFloat(wid, ref f, 1.0f, pin.MinValue ?? 0.0f, pin.MaxValue ?? 0.0f, "%.0f"))
                    setParam?.Invoke(pin.Name, new NodeValue.Number((int)MathF.Round(f), true));
                return ImGui.IsItemActive();
            }
            case "STRING":
            {
                string? text = ComfyParamRender.DisplayString(value);
                if (ImGui.InputText(wid, ref text, 4096))
                    setParam?.Invoke(pin.Name, new NodeValue.Text(text));
                return ImGui.IsItemActive();
            }
            case "BOOLEAN":
            {
                bool b = value is ComfyValue.Bool { Value: true };
                if (ImGui.Checkbox(wid, ref b))
                    setParam?.Invoke(pin.Name, new NodeValue.Bool(b));
                return ImGui.IsItemActive();
            }
            default:
            {
                if (pin.Options is not { Count: > 0 }) return false;
                string preview                   = ComfyParamRender.DisplayString(value);
                if (preview.Length == 0) preview = pin.Options[0];
                bool capture                     = false;
                if (ImGui.BeginCombo(wid, preview))
                {
                    capture = true;
                    try
                    {
                        for (int i = 0; i < pin.Options.Count; i++)
                        {
                            string item     = pin.Options[i];
                            bool   selected = item == preview;
                            if (ImGui.Selectable(item, selected))
                                setParam?.Invoke(pin.Name, new NodeValue.Text(item));
                            if (selected) ImGui.SetItemDefaultFocus();
                        }
                    } finally
                    {
                        ImGui.EndCombo();
                    }
                }
                return capture || ImGui.IsItemActive();
            }
        }
    }

    private PinDef? ResolvePinFromOverlayKey(string key)
    {
        string[] parts = key.Split(':');
        if (parts.Length < 3) return null;
        string     nodeId  = parts[0];
        string     pinName = parts[1];
        GraphNode? node    = _editor?.Model.GetNode(NodeKey.New(nodeId));
        if (node is null || _editor is null)
            return null;
        NodeDef? tdef = _editor.ResolveNodeDef(node.typeId);
        if (tdef is null) return null;
        for (int i = 0; i < tdef.Inputs.Count; i++)
            if (tdef.Inputs[i].Name == pinName)
                return tdef.Inputs[i];
        return null;
    }

    private bool GetPromptEditorShortcut(TextEditorState editor) => ComfyWidgets.ApplyPromptEditorShortcut(editor);

    private static void DrawAnchoredBalloon(
        CanvasOverlayHost overlayHost,
        string title,
        string detail,
        BalloonVariant variant,
        Rect bodyClip,
        Rect canvasClip,
        string childId)
    {
        Balloon.DrawAnchored(
            overlayHost.Canvas,
            title,
            detail,
            variant,
            bodyClip,
            canvasClip,
            childId);
    }

    private static int? AcceptIntPayload(string type)
    {
        ImGuiPayloadPtr payload = ImGui.AcceptDragDropPayload(type, ImGuiDragDropFlags.None);
        if (payload.DataSize < sizeof(int) || payload.Data == IntPtr.Zero) return null;
        byte[] buffer = new byte[Math.Min(payload.DataSize, sizeof(int))];
        Marshal.Copy(payload.Data, buffer, 0, buffer.Length);
        return BitConverter.ToInt32(buffer, 0);
    }

    private PreviewRecord? PreviewInfo(string imagePath, string folderType)
    {
        NodeImagePreview? preview = _images.Preview(imagePath, folderType);
        if (preview is null) return null;
        return new PreviewRecord(
            preview,
            preview.width,
            preview.height,
            preview.imagePath,
            preview.TextureId);
    }

    private void RequestPreview(string imagePath, string folderType) => _images.RequestPreview(imagePath, folderType);

    private PreviewRecord? GetLatestArtifactForNode(NodeKey node)
    {
        if (WorkflowId.FromNullable(_net.workspace.Active?.ID) is not { } workflow) return null;

        // Artifact history is protocol/media state keyed by ComfyUI node ids.
        // Keep the editor graph identity local until this lookup boundary.
        ImageArtifact? source = _net.workspace.GetLatestArtifact(workflow, NodeId.From(node));
        if (source is null) return null;
        if (_getArtifactTexture(source.artifact) is not { IsDisposed: false } texture) return null;
        return new PreviewRecord(
            source,
            source.width,
            source.height,
            source.filename,
            texture.ImGuiId);
    }

    private void RevealArtifactEntry(object entry, string target)
    {
        if (entry is not ImageArtifact artifact) return;

        nint textureId = _getArtifactTexture(artifact.artifact)?.ImGuiId ?? 0;
        _revealArtifactEntry(
            new ComfyRenderImage(
                artifact,
                artifact.width,
                artifact.height,
                artifact.filename,
                textureId),
            target);
    }

}

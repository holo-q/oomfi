using System.Reflection;
using Vibekit.Core.Util;

namespace Oomfi.Platform;

/// <summary>
/// ComfyUI's visual node-render delegate used by Vibekit.Nodes.
/// Port of <c>comfy_node_render_delegate.py</c>.
///
/// The C# render stack is mid-port: the generic overlay manager and widget
/// row owner still contain TODO[integration] shells. This delegate therefore
/// preserves the Python public contract, decision ordering, missing-node
/// telegraphy, connection compatibility, drag policy, and direct ImGui widget
/// fallback while marking the blocked screen-space overlay path precisely.
/// </summary>
public sealed class ComfyNodeRenderDelegate : INodeRenderDelegate
{
    private static readonly TraceLogger _trace = TraceLogger.Get("oomfi.comfy.renderer");

    private const float MultilineH           = 80.0f;
    private const float NodeImagePreviewMaxW = 160.0f;
    private const float NodeImagePreviewMaxH = 110.0f;

    private static readonly Color4                      MissingNodeBodyWash = new(0.55f, 0.12f, 0.10f, 0.13f);
    private static readonly (string Text, Color4 Color) MissingNodeBadge    = ("!", new Color4(0.90f, 0.34f, 0.28f, 1.0f));

    private readonly HashSet<string>                                                   missingNodeIds      = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (string Title, string Detail)>                 hoveredBodyBalloons = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (NodeTypeDef TypeDef, NodeDragPolicy? Policy)> dragPolicyCache     = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (NodeTypeDef TypeDef, bool IsMissing)>         missingTypeCache    = new(StringComparer.Ordinal);

    // Platform cannot reference the desktop Oomfi assembly. The Python
    // delegate keeps _app: OmfiApp; the C# platform seam keeps it object? and
    // reaches optional app-owned services by reflection until an IOomfiHost
    // contract lands.
    private object? app;

    /// <summary>Bridge app-owned image/history actions into node-local chrome.</summary>
    public void BindApp(object app)
    {
        this.app = app;
        _trace.TraceEvent("comfy.delegate.bound", $"app={app.GetType().Name}");
    }

    public void RefreshPromptShortcutCapture()
    {
        var widget = GetActiveEditorWidget();
        InvokePath(widget, "Overlays._sync_shortcut_capture");
        _trace.TraceEvent("comfy.delegate.shortcut.refresh");
    }

    public void ReleasePromptShortcutCapture()
    {
        var widget = GetActiveEditorWidget();
        InvokePath(widget, "Overlays.release_shortcut_capture");
        _trace.TraceEvent("comfy.delegate.shortcut.release");
    }

    private static string GetMultilineEditorKey(GraphNode node, PinDef pin) => $"{node.id}:{pin.Name}";

    private static string GetWidgetOverlayKey(GraphNode node, PinDef pin) => $"{node.id}:{pin.Name}:widget";

    private NodeEditorWidget? GetActiveEditorWidget()
    {
        var candidate = GetPath(app, "WindowSet.Editor.ActiveWidget")
                        ?? GetPath(app, "windowset.editor.active_widget")
                        ?? GetPath(app, "Windowset.Editor.ActiveWidget");
        return candidate as NodeEditorWidget;
    }

    private float GetActiveCanvasZoom()
    {
        var widget = GetActiveEditorWidget();
        return widget is null ? 1.0f : widget.Canvas.Zoom;
    }

    private bool IsMissing(NodeTypeDef? typeDef)
    {
        if (typeDef is null) return false;
        var tid = typeDef.TypeId;
        if (missingTypeCache.TryGetValue(tid, out var cached) &&
            ReferenceEquals(cached.TypeDef, typeDef))
            return cached.IsMissing;
        var result = (typeDef.Description ?? string.Empty).StartsWith("[missing-node]", StringComparison.Ordinal);
        missingTypeCache[tid] = (typeDef, result);
        return result;
    }

    private static string MissingNodeOverlayDetail(NodeTypeDef typeDef)
    {
        var description = typeDef.Description ?? string.Empty;
        var detail = description.StartsWith("[missing-node]", StringComparison.Ordinal)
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
            return new Vec2(NodeImagePreviewMaxW, NodeImagePreviewMaxH);
        var scale = MathF.Min(NodeImagePreviewMaxW / width, NodeImagePreviewMaxH / height);
        return new Vec2(MathF.Max(1.0f, width * scale), MathF.Max(1.0f, height * scale));
    }

    private static PinDef? LoadImagePin(NodeTypeDef typeDef)
    {
        for (var i = 0; i < typeDef.Inputs.Count; i++)
            if (string.Equals(typeDef.Inputs[i].Name, "image", StringComparison.OrdinalIgnoreCase))
                return typeDef.Inputs[i];
        for (var i = 0; i < typeDef.Inputs.Count; i++)
            if (typeDef.Inputs[i].TypeName == "STRING")
                return typeDef.Inputs[i];
        return null;
    }

    private bool AcceptGalleryImageDrop(string nodeId, string pinName)
    {
        if (!ImGui.BeginDragDropTarget()) return false;
        try
        {
            // TODO[integration]: ImGuiNET payload plumbing for GALLERY_PNG,
            // app.NodeImages.AssignGalleryEntry; see comfy_node_render_delegate.py:253.
            _ = (nodeId, pinName);
            return false;
        }
        finally
        {
            ImGui.EndDragDropTarget();
        }
    }

    public void GuiNodeBody(GraphNode node, NodeTypeDef typeDef)
    {
        if (!IsMissing(typeDef))
        {
            if (node.typeId.StartsWith("LoadImage", StringComparison.Ordinal))
                GuiLoadImageBody(node, typeDef);
            else if (node.typeId.StartsWith("SaveImage", StringComparison.Ordinal))
                GuiSaveImageBody(node);
            return;
        }
        missingNodeIds.Add(node.id);
    }

    private void GuiLoadImageBody(GraphNode node, NodeTypeDef typeDef)
    {
        if (app is null) return;
        var pin = LoadImagePin(typeDef);
        if (pin is null) return;

        node.@params.TryGetValue(pin.Name, out var rawPath);
        rawPath ??= pin.Default;
        var imagePath = (rawPath?.ToString() ?? string.Empty).Trim();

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
                hoveredBodyBalloons[node.id] = ("Input image", imagePath);

            var preview = PreviewInfo(imagePath, "input");
            if (preview is not null && preview.TextureId != IntPtr.Zero)
            {
                var size = GetImagePreviewSize(preview.Width, preview.Height);
                if (ImGui.ImageButton($"##load_image_preview_{node.id}", preview.TextureId, size))
                {
                    // Image button is intentionally just a preview affordance here.
                }
                AcceptGalleryImageDrop(node.id, pin.Name);
                if (ImGui.IsItemHovered())
                    hoveredBodyBalloons[node.id] = ("Input image", imagePath);
            }
            else
            {
                ImGui.Button("Loading preview...", new Vec2(NodeImagePreviewMaxW, 0.0f));
                AcceptGalleryImageDrop(node.id, pin.Name);
            }
        }
        else
        {
            ImGui.Button("Drop image here", new Vec2(NodeImagePreviewMaxW, 0.0f));
            AcceptGalleryImageDrop(node.id, pin.Name);
        }

        if (ImGui.Button($"Upload##load_image_upload_{node.id}"))
            InvokePath(app, "NodeImages.OpenPicker", node.id, pin.Name);
        if (imagePath.Length > 0)
        {
            ImGui.SameLine();
            ImGui.TextDisabled(pin.Name);
        }
    }

    private void GuiSaveImageBody(GraphNode node)
    {
        if (app is null) return;

        var entry = LatestOutputForNode(node.id);
        ImGui.Spacing();
        ImGui.Separator();
        ImGui.TextDisabled("Latest output");
        if (entry is null || entry.TextureId == IntPtr.Zero || entry.Height <= 0)
        {
            ImGui.TextDisabled("Queue a run to pin output here");
            return;
        }

        var size = GetImagePreviewSize(entry.Width, entry.Height);
        if (ImGui.ImageButton($"##save_image_preview_{node.id}", entry.TextureId, size))
            RevealOutputEntry(entry.Source, "bench");
        if (ImGui.IsItemHovered())
            hoveredBodyBalloons[node.id] = ("Latest output",
                string.IsNullOrEmpty(entry.Filename)
                    ? "Latest generated output from this workflow."
                    : entry.Filename);
        if (ImGui.SmallButton($"Bench##save_image_bench_{node.id}"))
            RevealOutputEntry(entry.Source, "bench");
        ImGui.SameLine();
        if (ImGui.SmallButton($"Preview##save_image_preview_button_{node.id}"))
            RevealOutputEntry(entry.Source, "preview");
    }

    public object? GuiPin(PinDef pin, bool connected)
    {
        _ = connected;
        // perf: no-op, required by the contract; return null so Vibekit draws
        // the default pin circle and label.
        return null;
    }

    public Color4 GetPinColor(string typeName)
    {
        var key = typeName.ToUpperInvariant();
        return NodeLayoutBuilder.DefaultTypeColors.TryGetValue(key, out var color)
            ? color
            : new Color4(0.7f, 0.7f, 0.7f, 1.0f);
    }

    public Color4? GetNodeBodyTint(GraphNode node, NodeTypeDef? typeDef)
    {
        _ = node;
        return IsMissing(typeDef) ? MissingNodeBodyWash : null;
    }

    public (string Text, Color4 Color)? GetNodeHeaderBadge(GraphNode node, NodeTypeDef? typeDef)
    {
        _ = node;
        return IsMissing(typeDef) ? MissingNodeBadge : null;
    }

    public bool CanConnect(string srcType, string dstType)
    {
        if (srcType == dstType) return true;
        if (srcType == "*" || dstType == "*") return true;
        return false;
    }

    public NodeDragPolicy? GetNodeDragPolicy(GraphNode node, NodeTypeDef? typeDef)
    {
        _ = node;
        if (typeDef is null) return null;
        var tid = typeDef.TypeId;
        if (dragPolicyCache.TryGetValue(tid, out var cached) &&
            ReferenceEquals(cached.TypeDef, typeDef))
            return cached.Policy;

        NodeDragPolicy? policy = null;
        for (var i = 0; i < typeDef.Inputs.Count; i++)
        {
            if (!PinClaimsTextLane(typeDef.Inputs[i])) continue;
            policy = NodeDragPolicy.BodyExceptInteractive;
            break;
        }
        dragPolicyCache[tid] = (typeDef, policy);
        return policy;
    }

    public bool RenderInputWidget(GraphNode node, PinDef pin, Action<string, object?> setParam)
    {
        node.@params.TryGetValue(pin.Name, out var val);
        val ??= pin.Default;
        var mode = pin.TypeName == "STRING" && pin.Multiline
            ? "multiline"
            : pin.Options is not null
                ? "options"
                : pin.VirtualWidget
                    ? "virtual"
                    : pin.TypeName.ToLowerInvariant();
        var wid = $"##{node.id}_{pin.Name}";

        _trace.TraceEvent(
            "nodes.editor.widget.control",
            $"type_id={node.typeId} pin={pin.Name} widget={mode}");

        if (pin.VirtualWidget)
        {
            ImGui.PushTextWrapPos(0.0f);
            if (val is string s)
                ImGui.TextWrapped(s.Length > 0 ? s : "(empty)");
            else
                ImGui.TextDisabled(val?.ToString() ?? string.Empty);
            ImGui.PopTextWrapPos();
            return true;
        }

        if (HasDynamicComboOptions(pin))
        {
            // TODO[integration]: waiting on Vibekit.Nodes.EditorWidgets.DrawInputRow
            // and CanvasOverlayManager.RenderNodeOverlay to restore Python's
            // _reserve_dynamic_combo_overlay path; see
            // comfy_node_render_delegate.py:173.
            return ComfyDynamicComboRender.GuiDynamicCombo(
                node,
                node.id,
                pin,
                node.@params,
                setParam: setParam);
        }

        if (pin.Options is { Count: > 0 })
        {
            var preview = (val ?? pin.Options[0])?.ToString() ?? string.Empty;
            if (ImGui.BeginCombo(wid, preview))
            {
                try
                {
                    for (var i = 0; i < pin.Options.Count; i++)
                    {
                        var item     = pin.Options[i];
                        var selected = item == preview;
                        if (ImGui.Selectable(item, selected)) setParam(pin.Name, item);
                        if (selected) ImGui.SetItemDefaultFocus();
                    }
                }
                finally
                {
                    ImGui.EndCombo();
                }
            }
            return true;
        }

        switch (pin.TypeName)
        {
            case "FLOAT":
            {
                var f = ComfyWidgets.CoerceFloat(val);
                if (ImGui.DragFloat(wid, ref f, 0.05f, pin.MinValue ?? 0.0f, pin.MaxValue ?? 0.0f))
                    setParam(pin.Name, f);
                return true;
            }
            case "INT":
            {
                var f = (float)ComfyWidgets.CoerceInt(val);
                if (ImGui.DragFloat(wid, ref f, 1.0f, pin.MinValue ?? 0.0f, pin.MaxValue ?? 0.0f, "%.0f"))
                    setParam(pin.Name, (int)MathF.Round(f));
                return true;
            }
            case "STRING":
            {
                var text = val?.ToString() ?? string.Empty;
                if (pin.Multiline)
                {
                    // TODO[integration]: waiting on Vibekit.Nodes.CanvasOverlayManager
                    // text-editor reservation; see comfy_node_render_delegate.py:645.
                    var h = pin.MultilineHeight is > 0.0f ? pin.MultilineHeight.Value : MultilineH;
                    if (ImGui.InputTextMultiline(wid, ref text, 4096, new Vec2(0.0f, h)))
                        setParam(pin.Name, text);
                }
                else if (ImGui.InputText(wid, ref text, 4096))
                {
                    setParam(pin.Name, text);
                }
                return true;
            }
            case "BOOLEAN":
            {
                var b = val is bool bb && bb;
                if (ImGui.Checkbox(wid, ref b)) setParam(pin.Name, b);
                return true;
            }
            default:
                return false;
        }
    }

    public string? GetInputWidgetDisplayValue(GraphNode node, PinDef pin)
    {
        node.@params.TryGetValue(pin.Name, out var value);
        value ??= pin.Default;
        if (pin.VirtualWidget)
        {
            if (value is string s) return s.Length > 0 ? s : "(empty)";
            return value is null ? string.Empty : value.ToString();
        }
        if (HasDynamicComboOptions(pin))
        {
            var resolved = ComfyDynamicComboRender.ResolvedDynamicComboBranch(pin, value);
            return resolved.Key is "<none>" or "<selected>" ? null : resolved.Key;
        }
        if (pin.Options is not null)
        {
            if ((value is null || value is "") && pin.Options.Count > 0)
                value = pin.Options[0];
            return value is null || value is "" ? null : value.ToString();
        }
        if (pin.TypeName == "BOOLEAN") return value is bool b && b ? "true" : "false";
        if (pin.TypeName == "FLOAT")
        {
            try { return ComfyWidgets.CoerceFloat(value).ToString("F3"); }
            catch (Exception e) when (e is FormatException or InvalidCastException or OverflowException) { return null; }
        }
        if (pin.TypeName == "INT")
        {
            try { return ComfyWidgets.CoerceInt(value).ToString(); }
            catch (Exception e) when (e is FormatException or InvalidCastException or OverflowException) { return null; }
        }
        if (pin.TypeName == "STRING") return value is null || value is "" ? null : value.ToString();
        return null;
    }

    public int CountNodeOverlays(GraphNode node)
    {
        var count = missingNodeIds.Contains(node.id) ? 1 : 0;
        if (hoveredBodyBalloons.ContainsKey(node.id)) count++;
        return count;
    }

    public void GuiScreenOverlays(NodeEditorOverlayHost overlayHost)
    {
        if (overlayHost.NodeId is null)
        {
            missingNodeIds.Clear();
            hoveredBodyBalloons.Clear();
            return;
        }

        var nodeId         = overlayHost.NodeId;
        var hasMissing     = missingNodeIds.Contains(nodeId);
        var hasBodyBalloon = hoveredBodyBalloons.ContainsKey(nodeId);
        if (!hasMissing && !hasBodyBalloon) return;

        var state = overlayHost.Scene.Node(nodeId);
        if (state is null || state.bodyBounds.w <= 0.0f || state.bodyBounds.h <= 0.0f)
            return;

        if (hasMissing && overlayHost.IsNodeHovered())
        {
            var node = overlayHost.Widget.Model.GetNode(nodeId);
            var tdef = node is null ? null : overlayHost.Widget.Model.GetNodeType(node.typeId);
            if (tdef is not null && IsMissing(tdef))
                DrawBalloonFallback("Missing node type", MissingNodeOverlayDetail(tdef), state.bodyBounds);
        }

        if (hasBodyBalloon)
        {
            var balloon = hoveredBodyBalloons[nodeId];
            DrawBalloonFallback(balloon.Title, balloon.Detail, state.bodyBounds);
        }
    }

    public bool GetScreenOverlaysFollowNodeZOrder() => true;

    private static bool HasDynamicComboOptions(PinDef pin)
    {
        return pin.Metadata is not null &&
               pin.Metadata.TryGetValue("dynamic_combo_options", out var raw) &&
               raw is not null;
    }

    private static void DrawBalloonFallback(string title, string detail, Rect bodyBounds)
    {
        // TODO[integration]: use Vibekit.Canvas.Balloon.draw_anchored_balloon
        // equivalent once the C# anchored-balloon helper lands; see
        // comfy_node_render_delegate.py:710.
        ImGui.SetTooltip($"{title}\n{detail}");
        _ = bodyBounds;
    }

    private PreviewRecord? PreviewInfo(string imagePath, string folderType)
    {
        var source = InvokePath(app, "NodeImages.Preview", imagePath, folderType)
                     ?? InvokePath(app, "node_images.preview", imagePath, folderType);
        if (source is null) return null;
        return new PreviewRecord(
            source,
            ReadInt(source, "Width", "width"),
            ReadInt(source, "Height", "height"),
            ReadString(source, "Filename", "filename"),
            ReadTextureId(source, "TextureId", "texture_id"));
    }

    private void RequestPreview(string imagePath, string folderType)
    {
        InvokePath(app, "NodeImages.RequestPreview", imagePath, folderType);
        InvokePath(app, "node_images.request_preview", imagePath, folderType);
    }

    private PreviewRecord? LatestOutputForNode(string nodeId)
    {
        var workspaceId = GetPath(app, "Workspace.ActiveId")
                          ?? GetPath(app, "workspace.active_id");
        var source = InvokePath(app, "OutputHistory.LatestOutputForNode", workspaceId, nodeId)
                     ?? InvokePath(app, "output_history.latest_output_for_node", workspaceId, nodeId);
        if (source is null) return null;
        return new PreviewRecord(
            source,
            ReadInt(source, "Width", "width"),
            ReadInt(source, "Height", "height"),
            ReadString(source, "Filename", "filename"),
            ReadTextureId(source, "TextureId", "texture_id"));
    }

    private void RevealOutputEntry(object entry, string target)
    {
        InvokePath(app, "Workspace.RevealOutputEntry", entry, target);
        InvokePath(app, "workspace.reveal_output_entry", entry, target);
    }

    private static object? GetPath(object? root, string dottedPath)
    {
        var current = root;
        foreach (var part in dottedPath.Split('.'))
        {
            if (current is null) return null;
            var type = current.GetType();
            var prop = type.GetProperty(part, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.IgnoreCase);
            if (prop is not null)
            {
                current = prop.GetValue(current);
                continue;
            }
            var field = type.GetField(part, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.IgnoreCase);
            current = field?.GetValue(current);
        }
        return current;
    }

    private static object? InvokePath(object? root, string dottedPath, params object?[] args) // TODO this is terrible stuff, eradicate this
    {
        var lastDot    = dottedPath.LastIndexOf('.');
        var target     = lastDot < 0 ? root : GetPath(root, dottedPath[..lastDot]);
        var methodName = lastDot < 0 ? dottedPath : dottedPath[(lastDot + 1)..];
        if (target is null) return null;
        var methods = target.GetType().GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
        for (var i = 0; i < methods.Length; i++)
        {
            var method = methods[i];
            if (!string.Equals(method.Name, methodName, StringComparison.OrdinalIgnoreCase)) continue;
            if (method.GetParameters().Length != args.Length) continue;
            return method.Invoke(target, args);
        }
        return null;
    }

    private static int ReadInt(object source, params string[] names) // TODO this is terrible stuff, eradicate this
    {
        var value = ReadMember(source, names);
        return value switch
        {
            int i    => i,
            long l   => (int)l,
            float f  => (int)f,
            double d => (int)d,
            _        => int.TryParse(value?.ToString(), out var parsed) ? parsed : 0,
        };
    }

    private static string ReadString(object source, params string[] names) // TODO this is terrible stuff, eradicate this
        => ReadMember(source, names)?.ToString() ?? string.Empty;

    private static IntPtr ReadTextureId(object source, params string[] names)
    {
        var value = ReadMember(source, names);
        // nint is an alias of IntPtr, nuint of UIntPtr — separate arms
        // would be unreachable (CS8510). Cover the remaining integer widths
        // explicitly for the object-boxed cases.
        return value switch
        {
            IntPtr p  => p,
            UIntPtr p => (IntPtr)(long)(ulong)p,
            int i     => (IntPtr)i,
            uint u    => (IntPtr)u,
            long l    => (IntPtr)l,
            ulong l   => (IntPtr)(long)l,
            _         => IntPtr.Zero,
        };
    }

    private static object? ReadMember(object source, params string[] names) // TODO this is terrible stuff, eradicate this
    {
        for (var i = 0; i < names.Length; i++)
        {
            var name = names[i];
            var prop = source.GetType().GetProperty(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.IgnoreCase);
            if (prop is not null) return prop.GetValue(source);
            var field = source.GetType().GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.IgnoreCase);
            if (field is not null) return field.GetValue(source);
        }
        return null;
    }

    private sealed record PreviewRecord(object Source, int Width, int Height, string Filename, IntPtr TextureId);
}

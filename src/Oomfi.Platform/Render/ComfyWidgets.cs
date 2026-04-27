using System.Text.RegularExpressions;

using Oomfi.Platform.Graph;

using Vibekit.Core.Widgets;
using Vibekit.Nodes.Schema;

namespace Oomfi.Platform.Render;

/// <summary>
/// Shared ComfyUI widget helpers for value coercion and prompt grammar.
///
/// Used by both the node editor overlay path (NodeRender) and the properties
/// inspector (<see cref="Windows.PropertiesWindow"/>) to speak the same
/// ComfyUI parameter vocabulary without duplicating coercion or shortcut
/// logic.
/// </summary>
public static class ComfyWidgets
{
    private static readonly TraceLogger _log = TraceLogger.Get("oomfi.widgets.comfy");

    // ── Prompt weighting ────────────────────────────────────────────────

    private const           float PROMPT_WEIGHT_STEP = 0.1f;
    private static readonly Regex promptWeightRe   = new(@"^\((.+):([+-]?\d+(?:\.\d+)?)\)$", RegexOptions.Singleline | RegexOptions.Compiled);

    /// <summary>Format prompt weights with one decimal like ComfyUI's common syntax.</summary>
    private static string FormatPromptWeight(float value) => Math.Max(0.0f, value).ToString("F1");

    /// <summary>
    /// Wrap or adjust a selected prompt fragment using ComfyUI-style weighting.
    /// Returns null if the selection is empty or out of range.
    /// </summary>
    public static (string Text, int NewStart, int NewEnd)? TransformPromptSelection(
        string text,
        int selectionStart,
        int selectionEnd,
        float delta)
    {
        int start = Math.Min(selectionStart, selectionEnd);
        int end   = Math.Max(selectionStart, selectionEnd);
        if (start == end || start < 0 || end > text.Length) return null;
        string    selected = text[start..end];
        Match  m        = promptWeightRe.Match(selected);
        string replacement;
        if (m.Success && m.Length == selected.Length)
        {
            string inner  = m.Groups[1].Value;
            float weight = float.Parse(m.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture) + delta;
            replacement = $"({inner}:{FormatPromptWeight(weight)})";
        }
        else
        {
            replacement = $"({selected}:{FormatPromptWeight(1.0f + delta)})";
        }
        string newText = text[..start] + replacement + text[end..];
        return (newText, start, start + replacement.Length);
    }

    /// <summary>
    /// Apply Comfy-style prompt weighting shortcuts to an owned text editor.
    ///
    /// The node editor, Drawer, and Properties should all speak the same
    /// prompt grammar once oomfi has opted into the owned multiline editor
    /// path. Keeping the transform here avoids fragmenting prompt behavior
    /// across UI surfaces.
    ///
    /// </summary>
    public static bool ApplyPromptEditorShortcut(TextEditorState editor)
    {
        if (!editor.HasSelection) return false;
        if (!ImGui.IsKeyDown(ImGuiKey.ModCtrl)) return false;

        float delta = 0.0f;
        if (ImGui.IsKeyPressed(ImGuiKey.UpArrow, false))
            delta = PROMPT_WEIGHT_STEP;
        else if (ImGui.IsKeyPressed(ImGuiKey.DownArrow, false))
            delta = -PROMPT_WEIGHT_STEP;
        if (MathF.Abs(delta) <= 1e-9f) return false;

        (string Text, int NewStart, int NewEnd)? transformed = TransformPromptSelection(
            editor.text,
            editor.SelectionStart,
            editor.SelectionEnd,
            delta);
        if (transformed is null) return false;

        (string newText, int newStart, int newEnd) = transformed.Value;
        bool changed = editor.ApplyTextState(
            newText,
            newEnd,
            newStart,
            true);
        if (changed)
        {
            _log.TraceEvent(
                "prompt.weight.transform",
                $"start={newStart} end={newEnd} delta={delta:0.00} result_chars={newEnd - newStart}");
        }
        return changed;
    }

    // ── Value coercion ──────────────────────────────────────────────────
    // ComfyUI node parameters arrive as arbitrary JSON values. These
    // coercers normalize to the expected .NET type before feeding into
    // imgui widgets, handling the full matrix of bool/int/float/str/None
    // that ComfyUI emits.

    /// <summary>Best-effort float coercion for node widget text fields.</summary>
    public static float CoerceFloat(ComfyValue? value) => value switch
    {
        ComfyValue.Bool b   => b.Value ? 1.0f : 0.0f,
        ComfyValue.Number n => (float)n.Value,
        ComfyValue.Text s => float.TryParse(s.Value, System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out float r)
            ? r
            : 0.0f,
        null or ComfyValue.Null => 0.0f,
        var _                   => 0.0f
    };

    /// <summary>Legacy coercion shim for non-render callers still holding decoded JSON.</summary>
    public static float CoerceFloat(object? value) => CoerceFloat(ComfyParamSurfaceHelpers.ToComfyValue(value));

    /// <summary>Best-effort int coercion for node widget fields.</summary>
    public static int CoerceInt(ComfyValue? value) => value switch
    {
        ComfyValue.Bool b       => b.Value ? 1 : 0,
        ComfyValue.Number n     => (int)n.Value,
        ComfyValue.Text s       => int.TryParse(s.Value, out int r) ? r : 0,
        null or ComfyValue.Null => 0,
        var _                   => 0
    };

    /// <summary>Legacy coercion shim for non-render callers still holding decoded JSON.</summary>
    public static int CoerceInt(object? value) => CoerceInt(ComfyParamSurfaceHelpers.ToComfyValue(value));

    /// <summary>Return normalized dynamic-combo option metadata from a pin.</summary>
    public static IReadOnlyList<DynamicComboOption> GetDynamicComboOptions(PinDef pin)
    {
        if (pin.Metadata is null ||
            !pin.Metadata.TryGetValue("dynamic_combo_options", out object? raw) ||
            raw is null)
            return [];

        if (raw is IReadOnlyList<DynamicComboOption> typed) return typed;
        if (raw is ImmutableArray<DynamicComboOption> immutable) return immutable;
        return [];
    }

    public static IReadOnlyList<DynamicComboOption> GetDynamicComboOptions(object pin) =>
        pin is PinDef p ? GetDynamicComboOptions(p) : [];

    /// <summary>Resolve the active dynamic-combo branch, defaulting to the first option.</summary>
    public static DynamicComboOption? ResolveDynamicComboOption(PinDef pin, ComfyValue? value)
    {
        IReadOnlyList<DynamicComboOption> options = GetDynamicComboOptions(pin);
        if (options.Count == 0) return null;
        if (value is ComfyValue.Text s)
            foreach (DynamicComboOption o in options)
                if (o.Key == s.Value)
                    return o;
        return options[0];
    }

    public static DynamicComboOption? ResolveDynamicComboOption(object pin, object? value) =>
        pin is PinDef p ? ResolveDynamicComboOption(p, ComfyParamSurfaceHelpers.ToComfyValue(value)) : null;

    /// <summary>Return child widget pins for the active dynamic-combo branch.</summary>
    public static IReadOnlyList<PinDef> DynamicComboInputs(PinDef pin, ComfyValue? value)
    {
        DynamicComboOption? o = ResolveDynamicComboOption(pin, value);
        return o?.Inputs ?? [];
    }

    public static IReadOnlyList<PinDef> DynamicComboInputs(object pin, object? value) =>
        pin is PinDef p ? DynamicComboInputs(p, ComfyParamSurfaceHelpers.ToComfyValue(value)) : [];
}

/// <summary>One branch of a dynamic-combo widget (key + child pins).</summary>
public sealed record DynamicComboOption(string Key, IReadOnlyList<PinDef> Inputs);

using System.Text.RegularExpressions;
using Vibekit.Core.Widgets;

namespace Oomfi.Platform;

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
    private static readonly TraceLogger _trace = TraceLogger.Get("oomfi.widgets.comfy");

    // ── Prompt weighting ────────────────────────────────────────────────

    private const float PromptWeightStep = 0.1f;
    private static readonly Regex PromptWeightRe =
        new(@"^\((.+):([+-]?\d+(?:\.\d+)?)\)$", RegexOptions.Singleline | RegexOptions.Compiled);

    /// <summary>Format prompt weights with one decimal like ComfyUI's common syntax.</summary>
    private static string FormatPromptWeight(float value) => Math.Max(0.0f, value).ToString("F1");

    /// <summary>
    /// Wrap or adjust a selected prompt fragment using ComfyUI-style weighting.
    /// Returns null if the selection is empty or out of range.
    /// </summary>
    public static (string Text, int NewStart, int NewEnd)? TransformPromptSelection(
        string text, int selectionStart, int selectionEnd, float delta)
    {
        var start = Math.Min(selectionStart, selectionEnd);
        var end = Math.Max(selectionStart, selectionEnd);
        if (start == end || start < 0 || end > text.Length) return null;
        var selected = text[start..end];
        var m = PromptWeightRe.Match(selected);
        string replacement;
        if (m.Success && m.Length == selected.Length)
        {
            var inner = m.Groups[1].Value;
            var weight = float.Parse(m.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture) + delta;
            replacement = $"({inner}:{FormatPromptWeight(weight)})";
        }
        else
        {
            replacement = $"({selected}:{FormatPromptWeight(1.0f + delta)})";
        }
        var newText = text[..start] + replacement + text[end..];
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

        var delta = 0.0f;
        if (ImGui.IsKeyPressed(ImGuiKey.UpArrow, false))
            delta = PromptWeightStep;
        else if (ImGui.IsKeyPressed(ImGuiKey.DownArrow, false))
            delta = -PromptWeightStep;
        if (MathF.Abs(delta) <= 1e-9f) return false;

        var transformed = TransformPromptSelection(
            editor.Text,
            editor.SelectionStart,
            editor.SelectionEnd,
            delta);
        if (transformed is null) return false;

        var (newText, newStart, newEnd) = transformed.Value;
        var changed = editor.ApplyTextState(
            newText,
            cursor: newEnd,
            anchor: newStart,
            recordUndo: true);
        if (changed)
        {
            _trace.TraceEvent(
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
    public static float CoerceFloat(object? value) => value switch
    {
        bool b => b ? 1.0f : 0.0f,
        float f => f,
        double d => (float)d,
        int i => i,
        long l => l,
        string s => float.TryParse(s, System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out var r) ? r : 0.0f,
        null => 0.0f,
        _ => float.TryParse(value.ToString(), System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out var r) ? r : 0.0f,
    };

    /// <summary>
    /// Best-effort int coercion for node widget fields. Handles the full
    /// type matrix ComfyUI can emit: bool → int, int passthrough, float →
    /// truncation, str → parse, fallback 0.
    /// </summary>
    public static int CoerceInt(object? value) => value switch
    {
        bool b => b ? 1 : 0,
        int i => i,
        long l => (int)l,
        float f => (int)f,
        double d => (int)d,
        string s => int.TryParse(s, out var r) ? r : 0,
        null => 0,
        _ => 0,
    };

    /// <summary>Return normalized dynamic-combo option metadata from a pin.</summary>
    public static IReadOnlyList<DynamicComboOption> GetDynamicComboOptions(object pin)
    {
        if (pin is not PinDef p ||
            p.Metadata is null ||
            !p.Metadata.TryGetValue("dynamic_combo_options", out var raw) ||
            raw is null)
            return [];

        if (raw is IReadOnlyList<DynamicComboOption> typed) return typed;

        var options = new List<DynamicComboOption>();
        if (raw is IEnumerable<Dictionary<string, object?>> dicts)
        {
            foreach (var item in dicts)
                if (TryReadOption(item, out var option)) options.Add(option);
            return options;
        }
        if (raw is IEnumerable<object?> objects)
        {
            foreach (var item in objects)
            {
                if (item is Dictionary<string, object?> dict && TryReadOption(dict, out var option))
                    options.Add(option);
                else if (item is JsonElement element && TryReadOption(element, out var jsonOption))
                    options.Add(jsonOption);
            }
        }
        else if (raw is JsonElement { ValueKind: JsonValueKind.Array } array)
        {
            foreach (var item in array.EnumerateArray())
                if (TryReadOption(item, out var option)) options.Add(option);
        }
        return options;
    }

    /// <summary>Resolve the active dynamic-combo branch, defaulting to the first option.</summary>
    public static DynamicComboOption? ResolveDynamicComboOption(object pin, object? value)
    {
        var options = GetDynamicComboOptions(pin);
        if (options.Count == 0) return null;
        if (value is string s)
            foreach (var o in options)
                if (o.Key == s) return o;
        return options[0];
    }

    /// <summary>Return child widget pins for the active dynamic-combo branch.</summary>
    public static IReadOnlyList<PinDef> DynamicComboInputs(object pin, object? value)
    {
        var o = ResolveDynamicComboOption(pin, value);
        return o?.Inputs ?? [];
    }

    private static bool TryReadOption(Dictionary<string, object?> dict, out DynamicComboOption option)
    {
        var key = dict.TryGetValue("key", out var rawKey) ? rawKey?.ToString() ?? string.Empty : string.Empty;
        var inputs = ReadInputList(dict.TryGetValue("inputs", out var rawInputs) ? rawInputs : null);
        option = new DynamicComboOption(key, inputs);
        return !string.IsNullOrEmpty(key);
    }

    private static bool TryReadOption(JsonElement element, out DynamicComboOption option)
    {
        option = new DynamicComboOption(string.Empty, []);
        if (element.ValueKind != JsonValueKind.Object) return false;

        var key = element.TryGetProperty("key", out var keyElement)
            ? keyElement.ToString()
            : string.Empty;
        var inputs = element.TryGetProperty("inputs", out var inputsElement)
            ? ReadInputList(inputsElement)
            : [];
        option = new DynamicComboOption(key, inputs);
        return !string.IsNullOrEmpty(key);
    }

    private static IReadOnlyList<PinDef> ReadInputList(object? raw)
    {
        if (raw is null) return [];
        if (raw is IReadOnlyList<PinDef> typed) return typed;
        if (raw is ImmutableArray<PinDef> immutable) return immutable;

        var result = new List<PinDef>();
        if (raw is IEnumerable<PinDef> pins)
        {
            foreach (var child in pins) result.Add(child);
            return result;
        }
        if (raw is IEnumerable<object?> objects)
            foreach (var child in objects)
                if (child is PinDef p) result.Add(p);
        return result;
    }

    private static IReadOnlyList<PinDef> ReadInputList(JsonElement raw)
    {
        _ = raw;
        return [];
    }
}

/// <summary>One branch of a dynamic-combo widget (key + child pins).</summary>
public sealed record DynamicComboOption(string Key, IReadOnlyList<PinDef> Inputs);

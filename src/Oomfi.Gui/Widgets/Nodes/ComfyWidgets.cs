using System.Text.RegularExpressions;

namespace Oomfi.Gui.Widgets.Nodes;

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
    /// TODO[integration]: TextEditorState (vibekit widgets, W1-W11).
    /// </summary>
    public static bool ApplyPromptEditorShortcut(object editor)
    {
        _ = editor;
        return false; // TODO[integration]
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
        _ = pin;
        return []; // TODO[integration]: PinDef.Metadata (W9)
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
    public static IReadOnlyList<object> DynamicComboInputs(object pin, object? value)
    {
        var o = ResolveDynamicComboOption(pin, value);
        return o?.Inputs ?? [];
    }
}

/// <summary>One branch of a dynamic-combo widget (key + child pins).</summary>
public sealed record DynamicComboOption(string Key, IReadOnlyList<object> Inputs);

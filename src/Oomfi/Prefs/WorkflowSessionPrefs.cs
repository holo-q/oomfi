// TODO[integration]: Oomfi.Prefs worker ports the full prefs registry and
// section types. This file is a forward declaration of the shapes that
// Oomfi.Session depends on so WorkspaceSession compiles ahead of the
// Prefs port. When the Prefs worker lands real types, these stubs should
// be replaced in place (same namespace + same field names).

using System.Text.Json.Nodes;
using Oomfi.Platform;
using Vibekit.Nodes;

namespace Oomfi;

/// <summary>
/// Durable workspace session payload — the projection of every open
/// workflow tab into a form that can survive a restart.
/// </summary>
public sealed class WorkflowSessionPrefs : Prefs, IEquatable<WorkflowSessionPrefs>
{
    public string                                 ActiveTabId    { get; init; } = string.Empty;
    public int                                    NextTabCounter { get; init; }
    public IReadOnlyList<WorkflowTabSessionPrefs> Tabs           { get; init; } = new List<WorkflowTabSessionPrefs>();

    public bool Equals(WorkflowSessionPrefs? other)
    {
        if (other is null) return false;
        if (ActiveTabId != other.ActiveTabId) return false;
        if (NextTabCounter != other.NextTabCounter) return false;
        if (Tabs.Count != other.Tabs.Count) return false;
        for (int i = 0; i < Tabs.Count; i++)
            if (!Tabs[i].Equals(other.Tabs[i]))
                return false;
        return true;
    }

    public override bool Equals(object? obj) => obj is WorkflowSessionPrefs w && Equals(w);
    public override int GetHashCode() => HashCode.Combine(ActiveTabId, NextTabCounter, Tabs.Count);
}

/// <summary>One workflow tab, serialized for persistence.</summary>
public sealed class WorkflowTabSessionPrefs : IEquatable<WorkflowTabSessionPrefs>
{
    public string             TabId        { get; init; } = string.Empty;
    public string             Name         { get; init; } = string.Empty;
    public string             BirthName    { get; init; } = string.Empty;
    public WorkflowNameOrigin NameOrigin   { get; init; } = WorkflowNameOrigin.Explicit;
    public string?            SavePath     { get; init; }
    public JsonObject?        WorkflowData { get; init; }
    public EditorSessionState Editor       { get; init; } = new();

    public bool Equals(WorkflowTabSessionPrefs? other)
    {
        if (other is null) return false;
        return TabId == other.TabId
               && Name == other.Name
               && BirthName == other.BirthName
               && NameOrigin == other.NameOrigin
               && SavePath == other.SavePath;
    }

    public override bool Equals(object? obj) => obj is WorkflowTabSessionPrefs w && Equals(w);
    public override int GetHashCode() => HashCode.Combine(TabId, Name, BirthName, NameOrigin, SavePath);
}

/// <summary>
/// Active dock-layout preset selection. Stub for WorkspaceSession; actual
/// section is owned by the real prefs worker.
/// </summary>
public sealed class ActiveLayoutPrefs : Prefs
{
    // Python default is 'Nodes' — mirrors NODES_LAYOUT_NAME in app_layouts.
    // Kept as a literal here to avoid a cycle: app_layouts imports this
    // section for migrate_layout_prefs' signature.
    //
    // TODO[integration]: OomfiApp.Layouts assigns this property (CS8852);
    // the init-only setter needs to become a regular setter when the
    // layout migration code is folded into the integration pass.
    public string Value { get; set; } = "Nodes";
}

/// <summary>
/// Minimum surface WorkspaceSession needs from the prefs registry.
/// The real implementation (PrefsRegistry) will ship under Vibekit.Platform
/// by the prefs worker.
/// </summary>
public interface IPrefsRegistry
{
    T Get<T>() where T : new();
    void Save<T>(T value);
}

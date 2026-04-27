using System.Text.Json.Nodes;

using Vibekit.Nodes.State;
using Vibekit.Platform.Workspace;

namespace Oomfi.Prefs;

/// <summary>
/// Durable workspace session payload — the projection of every open
/// workflow tab into a form that can survive a restart.
/// </summary>
public sealed class WorkflowSessionPrefs : Vibekit.Platform.Storage.Prefs, IEquatable<WorkflowSessionPrefs>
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
    public SessionNameOrigin  NameOrigin   { get; init; } = SessionNameOrigin.Explicit;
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

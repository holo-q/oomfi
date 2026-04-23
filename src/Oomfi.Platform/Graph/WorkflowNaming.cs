using System.Text;
using System.Text.RegularExpressions;

namespace Oomfi.Platform;

/// <summary>
/// Resolved naming family anchored to a specific node near workflow output.
///
/// Direct port of Python <c>WorkflowNameSignal</c> (frozen dataclass).
/// </summary>
public sealed record WorkflowNameSignal(
    string Family,
    string NodeId,
    string NodeType,
    int Distance,
    string Rule);

/// <summary>
/// Naming rule for <see cref="WorkflowNaming"/>.
/// Matches by text tokens in the node's label/description/type id OR by
/// pin types surfaced on the node.
///
/// Previously `file`-local when WorkflowNaming lived alone in Oomfi.Graph.
/// After the Oomfi.Platform consolidation the namespace surface is wider,
/// so this record becomes internal — C# forbids `file` types leaking into
/// a non-file-local static's signature (CS9051).
/// </summary>
internal sealed record WorkflowNameRule(
    string Family,
    string Rule,
    ImmutableArray<string> TextTokens,
    ImmutableArray<string> PinTypes);

/// <summary>
/// Per-node precomputed facts used by the naming walk.
/// Python dataclass with <c>frozen=True</c>. Internal — see WorkflowNameRule.
/// </summary>
internal sealed record NodeFacts(
    string NodeId,
    string TypeId,
    string Text,
    ImmutableHashSet<string> PinTypes);

/// <summary>
/// Workflow tab naming — infer a human-meaningful family label (Voice,
/// Image, ...) by walking backwards from the terminal/output nodes of the
/// graph and matching node facts (type id, label, pin types) against a
/// small rule table.
///
/// <para>Managed tabs fall back to their birth name when no policy rule
/// matches the current graph. When a rule does match, numbering is
/// family-local across the open workspace so multiple image/voice
/// workflows remain readable.</para>
///
/// Direct port of Python <c>oomfi.graph.workflow_naming</c>.
/// </summary>
public static class WorkflowNaming
{
    private static readonly Regex _defaultBirthName = new(@"^(?:Workflow|New Workflow|Untitled Workflow)(?: \d+)?$", RegexOptions.Compiled);

    private static readonly ImmutableArray<WorkflowNameRule> _rules = ImmutableArray.Create(
        new WorkflowNameRule(
            "Voice",
            "voice/audio",
            ImmutableArray.Create(
                "voice", "audio", "speech", "tts",
                "speaker", "narrat", "podcast", "eleven"),
            ImmutableArray.Create("AUDIO", "VOICE", "SOUND")),
        new WorkflowNameRule(
            "Image",
            "image",
            ImmutableArray.Create(
                "image", "photo", "picture", "render",
                "previewimage", "saveimage", "loadimage"),
            ImmutableArray.Create("IMAGE")));

    public static bool IsDefaultBirthName(string? name) =>
        _defaultBirthName.IsMatch((name ?? string.Empty).Trim());

    /// <summary>
    /// Work out whether an incoming name/save_path combination should be
    /// tagged as default, auto, or explicit.
    /// </summary>
    public static WorkflowNameOrigin InferNameOrigin(
        object? raw,
        string name,
        string? savePath,
        string birthName = "")
    {
        var normalizedBirth = (birthName ?? string.Empty).Trim();
        if (savePath is null &&
            !string.IsNullOrEmpty(normalizedBirth) &&
            name == normalizedBirth &&
            IsDefaultBirthName(normalizedBirth))
        {
            return WorkflowNameOrigin.Default;
        }

        var text = (raw?.ToString() ?? string.Empty).Trim();
        if (text == WorkflowNameOrigins.DefaultValue) return WorkflowNameOrigin.Default;
        if (text == WorkflowNameOrigins.AutoValue) return WorkflowNameOrigin.Auto;
        if (text == WorkflowNameOrigins.ExplicitValue) return WorkflowNameOrigin.Explicit;

        if (savePath is null && IsDefaultBirthName(name))
            return WorkflowNameOrigin.Default;
        return WorkflowNameOrigin.Explicit;
    }

    /// <summary>Resolve the canonical birth name if the raw value is blank.</summary>
    public static string InferBirthName(object? raw, string name)
    {
        var text = (raw?.ToString() ?? string.Empty).Trim();
        if (!string.IsNullOrEmpty(text)) return text;
        return IsDefaultBirthName(name) ? name : string.Empty;
    }

    /// <summary>
    /// Return the managed workflow label for one tab.
    ///
    /// Managed tabs fall back to their birth name when no policy rule
    /// matches the current graph. When a rule does match, numbering is
    /// family-local across the open workspace so multiple image/voice
    /// workflows remain readable.
    /// </summary>
    public static (string Name, WorkflowNameSignal? Signal) ResolveManagedWorkflowName(
        WorkflowGraph workflow,
        string birthName,
        string currentName,
        IReadOnlyList<string> siblingNames)
    {
        WorkflowNameSignal? signal = ResolveWorkflowNameSignal(workflow);
        if (signal is null)
        {
            var fallback = !string.IsNullOrWhiteSpace(birthName) ? birthName.Trim() : currentName.Trim();
            return (fallback, null);
        }
        var name = AllocateFamilyName(signal.Family, currentName, siblingNames);
        return (name, signal);
    }

    public static WorkflowNameSignal? ResolveWorkflowNameSignal(WorkflowGraph workflow)
    {
        Dictionary<string, GraphNode> nodes = workflow.GetNodes().ToDictionary(n => n.id, n => n);
        if (nodes.Count == 0) return null;

        Dictionary<string, List<string>> incoming  = nodes.Keys.ToDictionary(k => k, _ => new List<string>());
        Dictionary<string, int>          outDegree = nodes.Keys.ToDictionary(k => k, _ => 0);
        foreach (GraphEdge edge in workflow.GetEdges())
        {
            if (nodes.ContainsKey(edge.srcNode) && nodes.ContainsKey(edge.dstNode))
            {
                incoming[edge.dstNode].Add(edge.srcNode);
                outDegree[edge.srcNode] += 1;
            }
        }

        Dictionary<string, NodeFacts> facts = nodes.Keys.ToDictionary(id => id, id => ComputeNodeFacts(workflow, id));

        List<string> roots = new();
        foreach ((var id, GraphNode node) in nodes)
        {
            NodeTypeDef? tdef = workflow.GetNodeType(node.typeId);
            if (tdef is not null && tdef.IsOutputNode)
                roots.Add(id);
        }
        if (roots.Count == 0)
            roots = outDegree.Where(kv => kv.Value == 0).Select(kv => kv.Key).ToList();
        if (roots.Count == 0)
            roots = nodes.Keys.ToList();

        roots.Sort(SortCompare);
        WorkflowNameSignal?                  best  = null;
        Dictionary<string, int>              seen  = new();
        Queue<(string NodeId, int Distance)> queue = new();
        foreach (var r in roots) queue.Enqueue((r, 0));

        while (queue.Count > 0)
        {
            (var nodeId, var distance) = queue.Dequeue();
            if (seen.TryGetValue(nodeId, out var prev) && prev <= distance) continue;
            seen[nodeId] = distance;
            WorkflowNameSignal? match           = MatchNode(facts[nodeId], distance);
            if (SignalBetter(match, best)) best = match;
            if (incoming.TryGetValue(nodeId, out List<string>? parents))
            {
                List<string> sortedParents = new(parents);
                sortedParents.Sort(SortCompare);
                foreach (var src in sortedParents) queue.Enqueue((src, distance + 1));
            }
        }

        return best;
    }

    private static NodeFacts ComputeNodeFacts(WorkflowGraph workflow, string nodeId)
    {
        GraphNode       node      = workflow.GetNode(nodeId) ?? throw new InvalidOperationException($"node {nodeId} not found");
        NodeTypeDef?    tdef      = workflow.GetNodeType(node.typeId);
        List<string>    textParts = new() { node.typeId };
        HashSet<string> pinTypes  = new(StringComparer.Ordinal);
        if (tdef is not null)
        {
            textParts.Add(tdef.Label);
            textParts.Add(tdef.Category);
            textParts.Add(tdef.Description);
            foreach (PinDef pin in tdef.Inputs.Concat(tdef.Outputs))
                pinTypes.Add((pin.TypeName ?? string.Empty).ToUpperInvariant());
        }
        var joined = string.Join(" ", textParts.Where(s => !string.IsNullOrEmpty(s)));
        return new NodeFacts(
            nodeId,
            node.typeId,
            NormalizeText(joined),
            pinTypes.ToImmutableHashSet());
    }

    private static WorkflowNameSignal? MatchNode(NodeFacts facts, int distance)
    {
        foreach (WorkflowNameRule rule in _rules)
        {
            if (rule.PinTypes.Length > 0 && rule.PinTypes.Any(p => facts.PinTypes.Contains(p)))
            {
                return new WorkflowNameSignal(
                    rule.Family,
                    facts.NodeId,
                    facts.TypeId,
                    distance,
                    rule.Rule);
            }
            if (rule.TextTokens.Any(t => facts.Text.Contains(t, StringComparison.Ordinal)))
            {
                return new WorkflowNameSignal(
                    rule.Family,
                    facts.NodeId,
                    facts.TypeId,
                    distance,
                    rule.Rule);
            }
        }
        return null;
    }

    private static bool SignalBetter(WorkflowNameSignal? candidate, WorkflowNameSignal? current)
    {
        if (candidate is null) return false;
        if (current is null) return true;
        if (candidate.Distance != current.Distance)
            return candidate.Distance < current.Distance;
        if (!string.Equals(candidate.Family, current.Family, StringComparison.Ordinal))
            return string.CompareOrdinal(candidate.Family, current.Family) < 0;
        return SortKey(candidate.NodeId).CompareTo(SortKey(current.NodeId)) < 0;
    }

    private static string AllocateFamilyName(string family, string currentName, IReadOnlyList<string> siblingNames)
    {
        var          currentIdx = FamilyNameIndex(currentName, family);
        HashSet<int> used       = new();
        foreach (var name in siblingNames)
        {
            var idx = FamilyNameIndex(name, family);
            if (idx is { } i) used.Add(i);
        }
        if (currentIdx is { } cur && !used.Contains(cur))
            return currentName;

        var slot = 1;
        while (used.Contains(slot)) slot++;
        return $"{family} {slot}";
    }

    private static int? FamilyNameIndex(string name, string family)
    {
        var prefix = $"{family} ";
        if (!name.StartsWith(prefix, StringComparison.Ordinal)) return null;
        var suffix = name.Substring(prefix.Length).Trim();
        if (!int.TryParse(suffix, out var val)) return null;
        return val;
    }

    private static string NormalizeText(string text)
    {
        StringBuilder sb = new(text.Length);
        foreach (var ch in text)
            if (char.IsLetterOrDigit(ch))
                sb.Append(char.ToLowerInvariant(ch));
        return sb.ToString();
    }

    internal static (int, string) SortKey(string nodeId)
    {
        if (int.TryParse(nodeId, out var n))
            return (0, n.ToString("D16"));
        return (1, nodeId);
    }

    private static int SortCompare(string a, string b) => SortKey(a).CompareTo(SortKey(b));
}

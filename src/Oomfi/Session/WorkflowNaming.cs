using System.Text;
using System.Text.RegularExpressions;

using Oomfi.Platform.Graph;

using Vibekit.Nodes.Identity;
using Vibekit.Nodes.Model;
using Vibekit.Nodes.Schema;
using Vibekit.Platform.Workspace;

namespace Oomfi.Session;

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
    NodeKey Node,
    NodeTypeKey Type,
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

    private static readonly ImmutableArray<WorkflowNameRule> _rules = [
        new WorkflowNameRule(
            "Voice",
            "voice/audio",
            [
                "voice", "audio", "speech", "tts",
                "speaker", "narrat", "podcast", "eleven"
            ],
            ["AUDIO", "VOICE", "SOUND"]),
        new WorkflowNameRule(
            "Image",
            "image",
            [
                "image", "photo", "picture", "render",
                "previewimage", "saveimage", "loadimage"
            ],
            ["IMAGE"])
    ];

    public static bool IsDefaultBirthName(string? name) =>
        _defaultBirthName.IsMatch((name ?? string.Empty).Trim());

    /// <summary>
    /// Work out whether an incoming name/save_path combination should be
    /// tagged as default, auto, or explicit.
    /// </summary>
    public static SessionNameOrigin InferNameOrigin(
        object? raw,
        string name,
        string? savePath,
        string birthName = "")
    {
        string normalizedBirth = (birthName ?? string.Empty).Trim();
        if (savePath is null &&
            !string.IsNullOrEmpty(normalizedBirth) &&
            name == normalizedBirth &&
            IsDefaultBirthName(normalizedBirth))
        {
            return SessionNameOrigin.Default;
        }

        string text = (raw?.ToString() ?? string.Empty).Trim();
        if (text == SessionNameOrigins.DEFAULT_VALUE) return SessionNameOrigin.Default;
        if (text == SessionNameOrigins.AUTO_VALUE) return SessionNameOrigin.Auto;
        if (text == SessionNameOrigins.EXPLICIT_VALUE) return SessionNameOrigin.Explicit;

        if (savePath is null && IsDefaultBirthName(name))
            return SessionNameOrigin.Default;
        return SessionNameOrigin.Explicit;
    }

    /// <summary>Resolve the canonical birth name if the raw value is blank.</summary>
    public static string InferBirthName(object? raw, string name)
    {
        string text = (raw?.ToString() ?? string.Empty).Trim();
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
        IReadOnlyList<string> siblingNames,
        INodeProvider? nodeProvider = null)
    {
        WorkflowNameSignal? signal = ResolveWorkflowNameSignal(workflow, nodeProvider);
        if (signal is null)
        {
            string fallback = !string.IsNullOrWhiteSpace(birthName) ? birthName.Trim() : currentName.Trim();
            return (fallback, null);
        }
        string name = AllocateFamilyName(signal.Family, currentName, siblingNames);
        return (name, signal);
    }

    public static WorkflowNameSignal? ResolveWorkflowNameSignal(
        WorkflowGraph workflow,
        INodeProvider? nodeProvider = null)
    {
        Dictionary<NodeKey, GraphNode> nodes = workflow.GetNodes().ToDictionary(n => n.id, n => n);
        if (nodes.Count == 0) return null;

        Dictionary<NodeKey, List<NodeKey>> incoming  = nodes.Keys.ToDictionary(k => k, _ => new List<NodeKey>());
        Dictionary<NodeKey, int>           outDegree = nodes.Keys.ToDictionary(k => k, _ => 0);
        foreach (GraphEdge edge in workflow.GetEdges())
        {
            if (nodes.ContainsKey(edge.srcNode) && nodes.ContainsKey(edge.dstNode))
            {
                incoming[edge.dstNode].Add(edge.srcNode);
                outDegree[edge.srcNode] += 1;
            }
        }

        Dictionary<NodeKey, NodeFacts> facts = nodes.Keys.ToDictionary(node => node, node => ComputeNodeFacts(workflow, node, nodeProvider));

        List<NodeKey> roots = [];
        foreach ((NodeKey key, GraphNode node) in nodes)
        {
            NodeDef? tdef = ResolveNodeDef(nodeProvider, node.typeId);
            if (tdef is not null && tdef.IsOutputNode)
                roots.Add(key);
        }
        if (roots.Count == 0)
            roots = outDegree.Where(kv => kv.Value == 0).Select(kv => kv.Key).ToList();
        if (roots.Count == 0)
            roots = nodes.Keys.ToList();

        roots.Sort(SortCompare);
        WorkflowNameSignal?                 best  = null;
        Dictionary<NodeKey, int>            seen  = new();
        Queue<(NodeKey Node, int Distance)> queue = new();
        foreach (NodeKey root in roots) queue.Enqueue((root, 0));

        while (queue.Count > 0)
        {
            (NodeKey node, int distance) = queue.Dequeue();
            if (seen.TryGetValue(node, out int prev) && prev <= distance) continue;
            seen[node] = distance;
            WorkflowNameSignal? match           = MatchNode(facts[node], distance);
            if (SignalBetter(match, best)) best = match;
            if (incoming.TryGetValue(node, out List<NodeKey>? parents))
            {
                List<NodeKey> sortedParents = new(parents);
                sortedParents.Sort(SortCompare);
                foreach (NodeKey src in sortedParents) queue.Enqueue((src, distance + 1));
            }
        }

        return best;
    }

    private static NodeFacts ComputeNodeFacts(
        WorkflowGraph workflow,
        NodeKey nodeId,
        INodeProvider? nodeProvider)
    {
        GraphNode       node      = workflow.GetNode(nodeId) ?? throw new InvalidOperationException($"node {nodeId} not found");
        NodeDef?    tdef      = ResolveNodeDef(nodeProvider, node.typeId);
        List<string>    textParts = [node.typeId];
        HashSet<string> pinTypes  = new(StringComparer.Ordinal);
        if (tdef is not null)
        {
            textParts.Add(tdef.Label);
            textParts.Add(tdef.Category);
            textParts.Add(tdef.Description);
            foreach (PinDef pin in tdef.Inputs.Concat(tdef.Outputs))
                pinTypes.Add((pin.TypeName ?? string.Empty).ToUpperInvariant());
        }
        string joined = string.Join(" ", textParts.Where(s => !string.IsNullOrEmpty(s)));
        return new NodeFacts(
            nodeId,
            node.typeId,
            NormalizeText(joined),
            pinTypes.ToImmutableHashSet());
    }

    private static NodeDef? ResolveNodeDef(INodeProvider? nodeProvider, NodeTypeKey type) =>
        nodeProvider?.GetNodeDef(type);

    private static WorkflowNameSignal? MatchNode(NodeFacts facts, int distance)
    {
        foreach (WorkflowNameRule rule in _rules)
        {
            if (rule.PinTypes.Length > 0 && rule.PinTypes.Any(p => facts.PinTypes.Contains(p)))
            {
                return new WorkflowNameSignal(
                    rule.Family,
                    facts.Node,
                    facts.Type,
                    distance,
                    rule.Rule);
            }
            if (rule.TextTokens.Any(t => facts.Text.Contains(t, StringComparison.Ordinal)))
            {
                return new WorkflowNameSignal(
                    rule.Family,
                    facts.Node,
                    facts.Type,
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
        int?          currentIdx = FamilyNameIndex(currentName, family);
        HashSet<int> used       = [];
        foreach (string name in siblingNames)
        {
            int? idx = FamilyNameIndex(name, family);
            if (idx is { } i) used.Add(i);
        }
        if (currentIdx is { } cur && !used.Contains(cur))
            return currentName;

        int slot = 1;
        while (used.Contains(slot)) slot++;
        return $"{family} {slot}";
    }

    private static int? FamilyNameIndex(string name, string family)
    {
        string prefix = $"{family} ";
        if (!name.StartsWith(prefix, StringComparison.Ordinal)) return null;
        string suffix = name.Substring(prefix.Length).Trim();
        if (!int.TryParse(suffix, out int val)) return null;
        return val;
    }

    private static string NormalizeText(string text)
    {
        StringBuilder sb = new(text.Length);
        foreach (char ch in text)
            if (char.IsLetterOrDigit(ch))
                sb.Append(char.ToLowerInvariant(ch));
        return sb.ToString();
    }

    internal static (int, string) SortKey(string nodeId)
    {
        if (int.TryParse(nodeId, out int n))
            return (0, n.ToString("D16"));
        return (1, nodeId);
    }

    private static (int, string) SortKey(NodeKey node) => SortKey(node.Value);

    private static int SortCompare(string a, string b) => SortKey(a).CompareTo(SortKey(b));

    private static int SortCompare(NodeKey a, NodeKey b) => SortKey(a).CompareTo(SortKey(b));
}

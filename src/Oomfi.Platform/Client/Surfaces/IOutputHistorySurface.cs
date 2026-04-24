using System.Text.Json.Nodes;

namespace Oomfi.Platform;

/// <summary>
/// App-side contract exposing output-history state to platform surfaces.
///
/// Platform surfaces need the same list/selection/write path as the app
/// history actor, but must not late-bind into the concrete Oomfi session type.
/// The record mirrors the current app entry payload and keeps a JsonNode tail
/// for future ComfyUI metadata without changing the interface shape.
/// </summary>
public interface IOutputHistorySurface
{
    IReadOnlyList<OutputEntry> Entries  { get; }
    OutputEntry?               Selected { get; }

    /// <summary>
    /// Monotonic mutation counter. Increments on any add/remove/clear so
    /// per-frame consumers can cache derived views (filtered lists,
    /// projections) and reuse them across frames until a write lands.
    /// </summary>
    int Version { get; }
    string? WorkflowForPrompt(string? promptId);
    string? ActiveNodeForPrompt(string? promptId);
    void Select(OutputEntry entry);
    void Reveal(OutputEntry entry);

    void RecordLivePreview(
        string workflowId,
        int textureId,
        int width,
        int height,
        string? promptId = null,
        string? nodeId = null,
        byte[]? imageBytes = null);

    void RecordOutput(
        string workflowId,
        int textureId,
        int width,
        int height,
        string filename,
        string? promptId = null,
        string? nodeId = null,
        byte[]? imageBytes = null);
}

public sealed record OutputEntry(
    string ID,
    string WorkflowId,
    string? NodeId,
    string? PromptId,
    string? Label,
    DateTime CreatedAtUtc,
    IReadOnlyList<string> ImagePaths,
    JsonNode? Meta,
    int Ordinal,
    int TextureId,
    int Width,
    int Height,
    string Filename,
    double CreatedAt);

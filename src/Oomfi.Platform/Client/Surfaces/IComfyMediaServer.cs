namespace Oomfi.Platform;

/// <summary>
/// App-side contract for ComfyUI media: image previews and node-image uploads.
/// NodeImageStore speaks this instead of reflecting over the app network actor.
/// </summary>
public interface IComfyMediaServer
{
    Task<string?> RequestNodeImagePreview(
        string imagePath,
        string folderType = "input",
        CancellationToken ct = default);

    Task<bool> UploadNodeImageAssignment(
        string workflowId,
        string nodeId,
        string pinName,
        string sourcePath,
        CancellationToken ct = default);
}

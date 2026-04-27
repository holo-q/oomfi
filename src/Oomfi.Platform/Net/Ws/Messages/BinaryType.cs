namespace Oomfi.Platform.Net.Ws.Messages;

/// <summary>
/// Binary WebSocket message type prefix (first 4 bytes, big-endian).
/// Port of <c>client/binary_type.py:BinaryType</c>.
/// </summary>
public enum BinaryType
{
    PreviewImage             = 1,
    PreviewImageWithMetadata = 4
}

/// <summary>
/// Decoded binary preview frame from the WebSocket stream.
///
/// ComfyUI sends preview frames as binary WS messages:
/// 4-byte BE type prefix + 4-byte BE format (1=JPEG, 2=PNG) + raw image bytes.
/// Port of <c>client/binary_type.py:BinaryPreview</c>.
/// </summary>
public sealed record BinaryPreview(BinaryType Type, byte[] Data);

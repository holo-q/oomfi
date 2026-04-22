namespace Oomfi.Platform;

// TODO[integration]: TexturePool is ported by W6 under
// Vibekit.Core/Render/TexturePool.cs (Python
// imgui_vibekit.core.render.texture_pool). Referenced by the expected
// name below; this file lights up cleanly once the sibling worker lands it.
// Likewise, JPEG decoding needs an image library. SixLabors.ImageSharp is
// the cross-platform choice that matches .NET 10's trim-friendly posture;
// the decode stub below documents the required shape.

/// <summary>
/// Texture bridge — decode image bytes to GL textures via
/// <c>TexturePool</c>.
///
/// <para>
/// All GL operations (rent/update/release) MUST run on the main/GUI
/// thread. The async thread fetches raw bytes; this module handles the
/// decode + upload.
/// </para>
///
/// Direct port of Python <c>oomfi.utils.texture_loading</c>.
/// </summary>
public static class TextureLoading
{
    private static readonly TraceLogger _trace = TraceLogger.Get("oomfi.texture_loading");

    /// <summary>
    /// Static thresholds (milliseconds) used by the Python tracing planes
    /// to arm expensive decode/upload traces. Preserved as constants so
    /// the integration pass can wire them straight into the real tracing
    /// plane registry when that lands.
    /// </summary>
    public const double DecodeThresholdMs = 6.0;
    public const double UploadThresholdMs = 6.0;

    /// <summary>
    /// Decode JPEG -&gt; raw RGB -&gt; GL texture.
    /// Returns <c>(textureId, width, height)</c>.
    ///
    /// <para>Stubbed — requires both the texture pool (W6) and an image
    /// decoder (ImageSharp vs SkiaSharp to be decided during integration).
    /// Python reference:</para>
    /// <code>
    /// img = Image.open(io.BytesIO(jpeg_bytes))
    /// arr = np.array(img)           # HxWx3 uint8
    /// tex = texture_pool.rent()
    /// texture_pool.update_texture(tex, arr)
    /// return tex, img.width, img.height
    /// </code>
    /// </summary>
    public static (int TextureId, int Width, int Height) ConvertJpegToTexture(
        ReadOnlySpan<byte> jpegBytes)
    {
        _trace.TraceEvent("textures.jpeg", $"bytes={jpegBytes.Length}");
        throw new NotImplementedException(
            "cross-worker: needs Vibekit.Core.Render.TexturePool (W6) "
            + "+ JPEG decoder (ImageSharp/SkiaSharp). Python reference: "
            + "oomfi/utils/texture_loading.py:convert_jpeg_to_texture.");
    }

    /// <summary>Return texture to pool.</summary>
    public static void ReleaseTexture(int texId)
    {
        _trace.TraceEvent("textures.release", $"id={texId}");
        throw new NotImplementedException(
            "cross-worker: needs Vibekit.Core.Render.TexturePool (W6). "
            + "Python reference: oomfi/utils/texture_loading.py:release_texture.");
    }

}

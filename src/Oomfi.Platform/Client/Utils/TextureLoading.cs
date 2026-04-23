using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using Vibekit.Core.Render;

namespace Oomfi.Platform;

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
    private static readonly TraceLogger  trace = TraceLogger.Get("oomfi.texture_loading");
    private static          TexturePool? _texturePool;

    /// <summary>
    /// Static thresholds (milliseconds) used by the Python tracing planes
    /// to arm expensive decode/upload traces. Preserved as constants so
    /// the integration pass can wire them straight into the real tracing
    /// plane registry when that lands.
    /// </summary>
    public const double DecodeThresholdMs = 6.0;
    public const double UploadThresholdMs = 6.0;

    /// <summary>
    /// Install the GUI-thread texture pool used by module-level helpers.
    /// Mirrors Python's imported <c>texture_pool</c> singleton while keeping
    /// the C# GL handle explicit at composition time.
    /// </summary>
    public static void ConfigureTexturePool(TexturePool pool)
    {
        _texturePool = pool;
    }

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
        if (_texturePool is null)
        {
            throw new InvalidOperationException(
                "TODO[integration]: call TextureLoading.ConfigureTexturePool(new TexturePool(gl)) "
                + "on the GUI thread before decoding textures, see "
                + "/home/nuck/holoq/repositories/oomfi/src/oomfi/utils/texture_loading.py:23.");
        }

        Image<Rgb24> image;
        using (trace.TraceSpan("textures.jpeg"))
        {
            using var stream = new MemoryStream(jpegBytes.ToArray());
            image = Image.Load<Rgb24>(stream);
        }

        try
        {
            var bytes = new byte[checked(image.Width * image.Height * 3)];
            image.CopyPixelDataTo(bytes);

            uint tex;
            using (trace.TraceSpan("textures.upload"))
            {
                tex = _texturePool.Rent();
                _texturePool.UpdateTexture(tex, image.Width, image.Height, bytes);
            }

            return (checked((int)tex), image.Width, image.Height);
        }
        finally
        {
            image.Dispose();
        }
    }

    /// <summary>Return texture to pool.</summary>
    public static void ReleaseTexture(int texId)
    {
        if (_texturePool is null)
        {
            throw new InvalidOperationException(
                "TODO[integration]: call TextureLoading.ConfigureTexturePool(new TexturePool(gl)) "
                + "before releasing textures, see "
                + "/home/nuck/holoq/repositories/oomfi/src/oomfi/utils/texture_loading.py:52.");
        }

        _texturePool.Release(checked((uint)texId));
    }
}

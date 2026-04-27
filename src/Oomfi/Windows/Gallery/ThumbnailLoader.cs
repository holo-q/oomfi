using System.Collections.Concurrent;

namespace Oomfi.Windows.Gallery;

/// <summary>
/// Result tuple: (Index, Pixels or null, Width, Height, HasWorkflow).
///
/// Pixels are byte[] of packed RGB data; null on decode failure.
/// </summary>
public sealed record ThumbnailResult(int Index, byte[]? Pixels, int Width, int Height, bool HasWorkflow);

/// <summary>
/// Background thumbnail decoder.
///
/// Accepts load requests via <see cref="Request"/>, processes them on a
/// persistent daemon thread, and delivers decoded image buffers via
/// <see cref="Drain"/>. The GUI thread is responsible for uploading to GL
/// textures.
/// </summary>
public sealed class ThumbnailLoader
{
    private static readonly TraceLogger _trace = TraceLogger.Get("oomfi.gallery.thumbnails");

    private readonly BlockingCollection<(int Index, string Path, int MaxSize)?> _work    = new();
    private readonly ConcurrentQueue<ThumbnailResult>                           _results = new();
    private readonly Thread                                                     _thread;

    public ThumbnailLoader()
    {
        _thread = new Thread(DecodeThread) { IsBackground = true, Name = "thumbnail-loader" };
        _thread.Start();
    }

    /// <summary>Queue a thumbnail load request. Non-blocking.</summary>
    public void Request(int index, string path, int maxSize) =>
        _work.Add((index, path, maxSize));

    /// <summary>
    /// Poll for completed thumbnails. Returns up to <paramref name="maxItems"/>
    /// results. Limiting per-frame drains prevents stalling the GUI when many
    /// thumbnails complete at once.
    /// </summary>
    public List<ThumbnailResult> Drain(int maxItems = 8)
    {
        List<ThumbnailResult> results = new();
        for (int i = 0; i < maxItems; i++)
        {
            if (!_results.TryDequeue(out ThumbnailResult? r)) break;
            results.Add(r);
        }
        return results;
    }

    /// <summary>Discard all pending work (e.g. on directory change).</summary>
    public void Clear()
    {
        while (_work.TryTake(out (int Index, string Path, int MaxSize)? _)) { }
    }

    private void DecodeThread()
    {
        // TODO[integration]: image decoding (PIL equivalent) — StbImageSharp or
        // SixLabors.ImageSharp. Extract PNG text chunks for workflow metadata.
        foreach ((int Index, string Path, int MaxSize)? req in _work.GetConsumingEnumerable())
        {
            if (req is null) break;
            (int idx, string path, int maxSize) = req.Value;
            _                                = maxSize;
            try
            {
                // TODO[integration]: decode + thumbnail + has-workflow probe.
                _results.Enqueue(new ThumbnailResult(idx, null, 0, 0, false));
            }
            catch
            {
                _results.Enqueue(new ThumbnailResult(idx, null, 0, 0, false));
            }
        }
    }
}

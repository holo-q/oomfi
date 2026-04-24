using System.Collections.Concurrent;
using System.IO;

namespace Oomfi;

/// <summary>
/// Background directory scanner.
///
/// Call <see cref="Scan"/> to kick off a listing; poll <see cref="Drain"/>
/// each frame for results. Safe to call Scan while a previous scan is still
/// running — the new scan replaces any pending results.
/// </summary>
public sealed class GalleryScanner
{
    private static readonly TraceLogger _log = TraceLogger.Get("oomfi.gallery.scanner");

    /// <summary>Extensions considered as gallery images (case-insensitive).</summary>
    private static readonly HashSet<string> imageExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".webp"
    };

    private readonly ConcurrentQueue<List<GalleryEntry>> _results = new();

    /// <summary>Start a background scan of <paramref name="directory"/>. Non-blocking.</summary>
    public void Scan(string directory, string sortOrder) => _ = Task.Run(() => ScanThread(directory, sortOrder, _results));

    /// <summary>
    /// Poll for completed scan results. Returns null if nothing new.
    /// If multiple scans completed between polls, returns only the latest.
    /// </summary>
    public List<GalleryEntry>? Drain()
    {
        List<GalleryEntry>? latest                                    = null;
        while (_results.TryDequeue(out List<GalleryEntry>? r)) latest = r;
        return latest;
    }

    private static void ScanThread(string directory, string sortOrder, ConcurrentQueue<List<GalleryEntry>> @out)
    {
        if (!Directory.Exists(directory))
        {
            @out.Enqueue([]);
            return;
        }

        List<GalleryEntry> entries = new();
        try
        {
            foreach (string p in Directory.EnumerateFiles(directory))
            {
                string ext = Path.GetExtension(p);
                if (!imageExts.Contains(ext)) continue;
                try
                {
                    FileInfo fi = new(p);
                    entries.Add(new GalleryEntry
                    {
                        Path     = p,
                        Mtime    = ((DateTimeOffset)fi.LastWriteTimeUtc).ToUnixTimeMilliseconds() / 1000.0,
                        Filename = fi.Name
                    });
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
        catch (IOException)
        {
            @out.Enqueue([]);
            return;
        }

        entries = sortOrder switch
        {
            "newest"    => entries.OrderByDescending(e => e.Mtime).ToList(),
            "oldest"    => entries.OrderBy(e => e.Mtime).ToList(),
            "name_asc"  => entries.OrderBy(e => e.Filename, StringComparer.OrdinalIgnoreCase).ToList(),
            "name_desc" => entries.OrderByDescending(e => e.Filename, StringComparer.OrdinalIgnoreCase).ToList(),
            var _       => entries.OrderByDescending(e => e.Mtime).ToList()
        };

        @out.Enqueue(entries);
    }
}

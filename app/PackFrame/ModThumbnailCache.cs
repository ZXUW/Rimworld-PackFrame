using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Avalonia.Media.Imaging;

namespace PackFrame;

// 16:9 thumbnails decoded straight to display size and shared by every pane.
internal static class ModThumbnailCache
{
    private const int DecodeWidth = 88;
    private const long MaxBytes = 8L * 1024 * 1024;
    // A decoded Bitmap also keeps its encoded source alive (~0.2-4 MB per preview),
    // so the entry count matters more than the pixel budget.
    private const int MaxEntries = 96;

    private sealed class Entry
    {
        public required Bitmap Bitmap { get; init; }
        public long Bytes { get; init; }
        public DateTime Stamp { get; init; }
        public long Length { get; init; }
        public required LinkedListNode<string> Node { get; init; }
    }

    private static readonly object Gate = new();
    private static readonly Dictionary<string, Entry> Entries = new(StringComparer.OrdinalIgnoreCase);
    private static readonly LinkedList<string> Lru = new();
    private static readonly HashSet<string> Loading = new(StringComparer.OrdinalIgnoreCase);
    private static long _bytes;

    public static void Clear()
    {
        lock (Gate)
        {
            Entries.Clear();
            Lru.Clear();
            _bytes = 0;
        }
    }

    public static Bitmap? TryGet(string path)
    {
        lock (Gate)
        {
            if (!Entries.TryGetValue(path, out var entry)) return null;
            Lru.Remove(entry.Node);
            Lru.AddFirst(entry.Node);
            return entry.Bitmap;
        }
    }

    public static async Task<Bitmap?> LoadAsync(string path)
    {
        FileInfo info;
        try
        {
            info = new FileInfo(path);
            if (!info.Exists) return null;
        }
        catch
        {
            return null;
        }

        lock (Gate)
        {
            if (Entries.TryGetValue(path, out var entry) &&
                entry.Stamp == info.LastWriteTimeUtc && entry.Length == info.Length)
            {
                Lru.Remove(entry.Node);
                Lru.AddFirst(entry.Node);
                return entry.Bitmap;
            }

            if (!Loading.Add(path)) return null;   // already being decoded
        }

        Bitmap? bitmap = null;
        try
        {
            bitmap = await Task.Run(() =>
            {
                using var stream = File.OpenRead(path);
                return Bitmap.DecodeToWidth(stream, DecodeWidth);
            });
        }
        catch
        {
            bitmap = null;
        }
        finally
        {
            lock (Gate)
            {
                Loading.Remove(path);
            }
        }

        if (bitmap is null) return null;
        lock (Gate)
        {
            if (Entries.ContainsKey(path)) return bitmap;
            var node = Lru.AddFirst(path);
            var bytes = (long)bitmap.PixelSize.Width * bitmap.PixelSize.Height * 4;
            Entries[path] = new Entry
            {
                Bitmap = bitmap,
                Bytes = bytes,
                Stamp = info.LastWriteTimeUtc,
                Length = info.Length,
                Node = node
            };
            _bytes += bytes;
            // Evicted bitmaps are left to the GC: a visible row may still be painting one.
            while ((_bytes > MaxBytes || Entries.Count > MaxEntries) && Lru.Last is { } last &&
                   !string.Equals(last.Value, path, StringComparison.OrdinalIgnoreCase))
            {
                if (!Entries.Remove(last.Value, out var dropped)) break;
                Lru.RemoveLast();
                _bytes -= dropped.Bytes;
            }
        }

        return bitmap;
    }
}

using System.Net.Http;
using Android.Content;
using Android.Graphics;
using MiiBmsReader.Core;
using SkiaSharp;

namespace MiiBmsReader.Platform;

/// <summary>Karte konnte für das Video nicht geladen werden (meist: kein Internet).</summary>
public sealed class MapTilesException(Exception? inner) : Exception("Kartenkacheln", inner);

/// <summary>Erzeugt das Video einer Fahrt: Kacheln laden, Bilder zeichnen, als MP4 schreiben.</summary>
public static class TripVideoExporter
{
    private static readonly TimeSpan TileCacheAge = TimeSpan.FromDays(7); // Mindestdauer laut OSM-Kachelrichtlinie

    /// <param name="progress">Fortschritt 0…100.</param>
    public static Task ExportAsync(Context ctx, TripTimeline timeline, TripVideoOptions options, double lineWidth,
                                   string path, IProgress<int> progress, CancellationToken ct)
    {
        var tileDir = System.IO.Path.Combine(ctx.CacheDir!.AbsolutePath, "tiles");
        // eigener Thread: der OpenGL-Kontext des Encoders ist an ihn gebunden
        return Task.Factory.StartNew(() => Export(timeline, options, lineWidth, path, tileDir, progress, ct),
                                     ct, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    private static void Export(TripTimeline timeline, TripVideoOptions options, double lineWidth, string path,
                               string tileDir, IProgress<int> progress, CancellationToken ct)
    {
        bool done = false;
        try
        {
            using (var encoder = new TripVideoEncoder(path, TripVideoOptions.SizeCandidates(options.Aspect, options.ShortSide), TripVideoOptions.Fps))
            using (var renderer = new TripVideoRenderer(timeline, options, encoder.Width, encoder.Height, lineWidth))
            using (var bitmap = Bitmap.CreateBitmap(encoder.Width, encoder.Height, Bitmap.Config.Argb8888!)!)
            {
                LoadTiles(renderer, tileDir, ct);
                var info = new SKImageInfo(encoder.Width, encoder.Height, SKColorType.Rgba8888, SKAlphaType.Premul);
                int frames = options.FrameCount, percent = -1;
                for (int i = 0; i < frames; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    // Skia zeichnet direkt in den Speicher der Android-Bitmap
                    var pixels = bitmap.LockPixels();
                    try
                    {
                        using var surface = SKSurface.Create(info, pixels, bitmap.RowBytes);
                        renderer.Render(i, surface.Canvas);
                    }
                    finally { bitmap.UnlockPixels(); }
                    encoder.AddFrame(bitmap, i);
                    if ((i + 1) * 100 / frames is var p && p != percent) progress.Report(percent = p);
                }
                encoder.Finish();
            }
            done = true;
        }
        finally
        {
            if (!done) try { File.Delete(path); } catch (IOException) { }
        }
    }

    /// <summary>Nur die Kacheln des sichtbaren Ausschnitts, höchstens zwei gleichzeitig, mit Zwischenspeicher.</summary>
    private static void LoadTiles(TripVideoRenderer renderer, string dir, CancellationToken ct)
    {
        Directory.CreateDirectory(dir);
        foreach (var f in Directory.GetFiles(dir))
            if (DateTime.UtcNow - File.GetLastWriteTimeUtc(f) > TileCacheAge) File.Delete(f);

        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", TrackMapView.TileUserAgent);

        var tiles = renderer.Map.Tiles();
        var data = new byte[tiles.Count][];
        try
        {
            Parallel.For(0, tiles.Count, new ParallelOptions { MaxDegreeOfParallelism = 2, CancellationToken = ct }, i =>
            {
                var t = tiles[i];
                var file = System.IO.Path.Combine(dir, $"{t.Z}-{t.X}-{t.Y}.png");
                if (File.Exists(file)) { data[i] = File.ReadAllBytes(file); return; }
                for (int attempt = 1; ; attempt++)
                {
                    try
                    {
                        data[i] = http.GetByteArrayAsync($"https://tile.openstreetmap.org/{t.Z}/{t.X}/{t.Y}.png", ct).GetAwaiter().GetResult();
                        // z. B. Anmeldeseite eines WLAN-Hotspots statt der Kachel
                        if (!data[i].AsSpan().StartsWith((ReadOnlySpan<byte>)[0x89, (byte)'P', (byte)'N', (byte)'G'])) throw new HttpRequestException("keine PNG-Datei");
                        break;
                    }
                    catch (Exception ex) when (attempt < 3 && !ct.IsCancellationRequested && ex is HttpRequestException or System.OperationCanceledException)
                    {
                        ct.WaitHandle.WaitOne(500 * attempt);
                    }
                }
                File.WriteAllBytes(file + ".tmp", data[i]); // nie eine halbe Kachel im Zwischenspeicher
                File.Move(file + ".tmp", file, overwrite: true);
            });
        }
        catch (AggregateException ex) when (!ct.IsCancellationRequested)
        {
            throw new MapTilesException(ex.InnerException);
        }
        catch (AggregateException) { throw new System.OperationCanceledException(ct); }

        for (int i = 0; i < tiles.Count; i++) renderer.DrawTile(tiles[i], data[i]);
    }
}

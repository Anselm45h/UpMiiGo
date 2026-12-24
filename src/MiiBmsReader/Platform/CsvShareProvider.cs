using Android.Content;
using Android.Database;
using Android.OS;
using Android.Provider;

namespace MiiBmsReader.Platform;

/// <summary>
/// Minimaler ContentProvider, damit exportierte CSV-Dateien, Kartenbilder und Videos über das Android-Teilen-Menü
/// an andere Apps (Mail, Drive …) gegeben werden können – ohne AndroidX-Abhängigkeit.
/// Gibt nur Dateien aus dem Cache-Ordner "export" heraus, und nur lesend.
/// </summary>
[ContentProvider([Authority], Exported = false, GrantUriPermissions = true)]
public class CsvShareProvider : ContentProvider
{
    public const string Authority = "de.upmiigo.miibmsreader.csvshare";

    public static string ExportDirectory(Context ctx) => System.IO.Path.Combine(ctx.CacheDir!.AbsolutePath, "export");

    public static Android.Net.Uri UriFor(string fileName) =>
        Android.Net.Uri.Parse($"content://{Authority}/{Android.Net.Uri.Encode(fileName)}")!;

    private Java.IO.File? Resolve(Android.Net.Uri? uri)
    {
        var name = uri?.LastPathSegment;
        if (string.IsNullOrEmpty(name) || name.Contains('/') || name.Contains("..")) return null;
        var f = new Java.IO.File(ExportDirectory(Context!), name);
        return f.Exists() ? f : null;
    }

    public override bool OnCreate() => true;

    public override string? GetType(Android.Net.Uri uri) =>
        System.IO.Path.GetExtension(uri.LastPathSegment ?? "").ToLowerInvariant() switch
        {
            ".png" => "image/png",
            ".mp4" => "video/mp4",
            _ => "text/csv",
        };

    public override ParcelFileDescriptor? OpenFile(Android.Net.Uri uri, string mode)
    {
        var f = Resolve(uri) ?? throw new Java.IO.FileNotFoundException(uri.ToString());
        return ParcelFileDescriptor.Open(f, ParcelFileMode.ReadOnly);
    }

    public override ICursor? Query(Android.Net.Uri uri, string[]? projection, string? selection,
                                   string[]? selectionArgs, string? sortOrder)
    {
        var f = Resolve(uri);
        if (f is null) return null;
        var cols = new[] { IOpenableColumns.DisplayName, IOpenableColumns.Size };
        var c = new MatrixCursor(cols, 1);
        c.AddRow(new Java.Lang.Object[] { f.Name!, f.Length() });
        return c;
    }

    public override Android.Net.Uri? Insert(Android.Net.Uri uri, ContentValues? values) => null;
    public override int Delete(Android.Net.Uri uri, string? selection, string[]? selectionArgs) => 0;
    public override int Update(Android.Net.Uri uri, ContentValues? values, string? selection, string[]? selectionArgs) => 0;
}

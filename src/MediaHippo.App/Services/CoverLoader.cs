using Avalonia.Media.Imaging;

namespace MediaHippo.App.Services;

/// <summary>
/// Carica la copertina di un brano: prima quella incorporata nel file, poi cover/folder.jpg
/// nella cartella. Le immagini vengono ridotte e tenute in una piccola cache in memoria.
/// </summary>
public static class CoverLoader
{
    private static readonly string[] FolderImages = ["cover.jpg", "folder.jpg", "front.jpg", "cover.png", "folder.png", "albumart.jpg"];
    private static readonly Dictionary<string, Bitmap?> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly LinkedList<string> Order = new();
    private const int MaxCached = 64;

    /// <summary>Dimentica le copertine di un file, dopo che è stata cambiata.</summary>
    public static void Invalidate(string absolutePath)
    {
        lock (Cache)
        {
            var prefix = absolutePath + "|";
            foreach (var key in Cache.Keys.Where(k => k.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToList())
            {
                Cache.Remove(key);
                Order.Remove(key);
            }
        }
    }

    public static Task<Bitmap?> LoadAsync(string absolutePath, int size) => Task.Run(() => Load(absolutePath, size));

    private static Bitmap? Load(string absolutePath, int size)
    {
        var key = absolutePath + "|" + size;
        lock (Cache)
            if (Cache.TryGetValue(key, out var cached)) return cached;

        Bitmap? bitmap = null;
        try
        {
            using (var file = TagLib.File.Create(absolutePath, TagLib.ReadStyle.None))
            {
                var picture = file.Tag.Pictures?.FirstOrDefault(p => p.Type == TagLib.PictureType.FrontCover)
                              ?? file.Tag.Pictures?.FirstOrDefault();
                if (picture is not null)
                {
                    using var stream = new MemoryStream(picture.Data.Data);
                    bitmap = Bitmap.DecodeToWidth(stream, size);
                }
            }
        }
        catch (Exception)
        {
            // Nessuna copertina incorporata leggibile.
        }

        if (bitmap is null)
        {
            var folder = Path.GetDirectoryName(absolutePath);
            if (folder is not null)
            {
                foreach (var name in FolderImages)
                {
                    var candidate = Path.Combine(folder, name);
                    if (!File.Exists(candidate)) continue;
                    try
                    {
                        using var stream = File.OpenRead(candidate);
                        bitmap = Bitmap.DecodeToWidth(stream, size);
                        break;
                    }
                    catch (Exception)
                    {
                        // Immagine danneggiata: si prova la successiva.
                    }
                }
            }
        }

        lock (Cache)
        {
            Cache[key] = bitmap;
            Order.AddLast(key);
            while (Order.Count > MaxCached)
            {
                Cache.Remove(Order.First!.Value);
                Order.RemoveFirst();
            }
        }
        return bitmap;
    }
}

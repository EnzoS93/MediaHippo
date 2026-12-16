using System.Text;

namespace MediaHippo.Core.Library;

/// <summary>Import ed export di playlist M3U/M3U8 (percorsi relativi alla cartella della playlist quando possibile).</summary>
public static class M3uPlaylist
{
    public static void Export(string playlistFile, IEnumerable<(string AbsolutePath, Track Track)> items)
    {
        var folder = Path.GetDirectoryName(Path.GetFullPath(playlistFile)) ?? "";
        var sb = new StringBuilder("#EXTM3U\n");
        foreach (var (absolute, track) in items)
        {
            var seconds = track.DurationMs / 1000;
            sb.Append("#EXTINF:").Append(seconds).Append(',').Append(track.Artist).Append(" - ").Append(track.Title).Append('\n');
            var relative = Path.GetRelativePath(folder, absolute);
            sb.Append(Path.IsPathRooted(relative) ? absolute : relative).Append('\n');
        }
        File.WriteAllText(playlistFile, sb.ToString(), new UTF8Encoding(false));
    }

    /// <summary>Restituisce i percorsi assoluti elencati nella playlist.</summary>
    public static List<string> Import(string playlistFile)
    {
        var folder = Path.GetDirectoryName(Path.GetFullPath(playlistFile)) ?? "";
        var encoding = playlistFile.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase) ? Encoding.UTF8 : Encoding.Latin1;
        var bytes = File.ReadAllBytes(playlistFile);
        // Molti .m3u moderni sono comunque in UTF-8 con BOM.
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF) encoding = Encoding.UTF8;
        var text = encoding.GetString(bytes).TrimStart('﻿');

        var result = new List<string>();
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith('#')) continue;
            var normalized = line.Replace('\\', Path.DirectorySeparatorChar).Replace('/', Path.DirectorySeparatorChar);
            result.Add(Path.GetFullPath(Path.IsPathRooted(normalized) ? normalized : Path.Combine(folder, normalized)));
        }
        return result;
    }
}

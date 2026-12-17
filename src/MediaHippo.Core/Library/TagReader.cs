namespace MediaHippo.Core.Library;

public interface ITagReader
{
    /// <summary>Legge i metadati di un file. Non deve mai lanciare eccezioni per file danneggiati.</summary>
    Track Read(string absolutePath);
}

/// <summary>
/// Legge i tag con TagLib#, caricando solo l'intestazione e senza caricare le immagini,
/// così ogni file costa poche letture sulla SD.
/// </summary>
public sealed class TagLibTagReader : ITagReader
{
    public Track Read(string absolutePath)
    {
        var track = new Track { Codec = System.IO.Path.GetExtension(absolutePath).TrimStart('.').ToUpperInvariant() };
        try
        {
            using var file = TagLib.File.Create(absolutePath, TagLib.ReadStyle.Average | TagLib.ReadStyle.PictureLazy);
            var tag = file.Tag;
            track.Title = tag.Title?.Trim() ?? "";
            track.Artist = Join(tag.Performers);
            track.AlbumArtist = Join(tag.AlbumArtists);
            track.Album = tag.Album?.Trim() ?? "";
            track.Genre = Join(tag.Genres);
            track.Year = (int)tag.Year;
            track.TrackNumber = (int)tag.Track;
            track.DiscNumber = (int)tag.Disc;
            track.HasEmbeddedCover = tag.Pictures is { Length: > 0 };
            track.TrackGain = Gain(tag.ReplayGainTrackGain);
            track.AlbumGain = Gain(tag.ReplayGainAlbumGain);
            track.Peak = tag.ReplayGainTrackPeak is var peak && double.IsFinite(peak) && peak > 0 ? peak : null;

            var props = file.Properties;
            if (props is not null)
            {
                track.DurationMs = (int)props.Duration.TotalMilliseconds;
                track.Bitrate = props.AudioBitrate;
                track.SampleRate = props.AudioSampleRate;
            }
        }
        catch (Exception)
        {
            // File non leggibile o tag danneggiati: il brano entra comunque in libreria con il nome del file.
        }

        if (string.IsNullOrWhiteSpace(track.Title))
            track.Title = System.IO.Path.GetFileNameWithoutExtension(absolutePath);
        return track;
    }

    /// <summary>TagLib restituisce NaN se il tag manca; valori assurdi vengono scartati.</summary>
    internal static double? Gain(double value) => double.IsFinite(value) && Math.Abs(value) <= 30 ? value : null;

    private static string Join(string[]? values) =>
        values is { Length: > 0 } ? string.Join("; ", values.Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => v.Trim())) : "";
}

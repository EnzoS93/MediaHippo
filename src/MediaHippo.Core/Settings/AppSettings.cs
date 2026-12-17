using System.Text.Json;
using System.Text.Json.Serialization;

namespace MediaHippo.Core.Settings;

public sealed class AppSettings
{
    /// <summary>Cartelle musicali, salvate in forma portatile (vedi PortablePaths).</summary>
    public List<string> LibraryFolders { get; set; } = [];

    /// <summary>Quanti file leggere in parallelo durante la scansione. 2–4 è ideale per una SD.</summary>
    public int ScanThreads { get; set; } = 3;

    public double Volume { get; set; } = 0.8;

    public bool Gapless { get; set; } = true;

    /// <summary>Dissolvenza incrociata tra i brani, in secondi (0 = spenta).</summary>
    public double CrossfadeSeconds { get; set; }

    /// <summary>Equalizzatore acceso.</summary>
    public bool EqualizerEnabled { get; set; }

    /// <summary>Guadagno in dB delle 10 bande dell'equalizzatore.</summary>
    public List<double> EqualizerGains { get; set; } = [0, 0, 0, 0, 0, 0, 0, 0, 0, 0];

    /// <summary>Volume uniforme (ReplayGain): "Off", "Track" o "Album".</summary>
    public string ReplayGainMode { get; set; } = "Track";

    /// <summary>Correzione in dB sul volume uniforme (da -12 a +12).</summary>
    public double ReplayGainPreamp { get; set; }

    /// <summary>Schema per organizzare i file (vuoto = predefinito).</summary>
    public string OrganizePattern { get; set; } = "";

    /// <summary>Cartella in cui organizzare, in forma portatile (vuoto = la cartella musicale di ogni brano).</summary>
    public string OrganizeDestination { get; set; } = "";

    /// <summary>Organizza da solo i brani nuovi o con i tag cambiati (scansione, rilettura, modifica dei tag).</summary>
    public bool AutoOrganize { get; set; }

    /// <summary>Aggiorna la libreria da sola quando si aggiungono, cambiano o tolgono file mentre l'app è aperta.</summary>
    public bool WatchFolders { get; set; } = true;

    public string? LastView { get; set; }

    /// <summary>Tema dell'interfaccia: "Dark" (Vetro scuro), "Light" (Vetro chiaro) o "System" (come Windows).</summary>
    public string Theme { get; set; } = "Dark";

    /// <summary>Altezza della sezione copertina nel pannello "In riproduzione".</summary>
    public double NowPlayingHeight { get; set; } = 460;

    /// <summary>Pulsanti della barra strumenti, in ordine (vedi MainWindow.ToolbarActions).</summary>
    public List<string> ToolbarButtons { get; set; } = ["delete-selected", "rate-playing-1", "properties-playing", "online-tags-selected"];

    /// <summary>Aggiornamenti delle impostazioni già applicati (per aggiungere una volta sola i pulsanti nuovi).</summary>
    public int Revision { get; set; }

    /// <summary>Larghezze dei pannelli laterali, regolabili trascinandone il bordo.</summary>
    public double LeftPanelWidth { get; set; } = 220;
    public double RightPanelWidth { get; set; } = 300;

    /// <summary>Dimensioni del mini player.</summary>
    public double MiniWidth { get; set; } = 400;
    public double MiniHeight { get; set; } = 116;

    /// <summary>Colonne della tabella brani: ordine, larghezza e visibilità (vuoto = predefinite).</summary>
    public List<GridColumnSetting> TrackColumns { get; set; } = [];

    public static AppSettings Load(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                using var stream = File.OpenRead(path);
                return Upgrade(JsonSerializer.Deserialize(stream, SettingsJsonContext.Default.AppSettings) ?? new AppSettings());
            }
        }
        catch (JsonException)
        {
            // File danneggiato: si riparte dalle impostazioni predefinite.
        }
        return Upgrade(new AppSettings());
    }

    private const int CurrentRevision = 1;

    private static AppSettings Upgrade(AppSettings settings)
    {
        // 1: pulsante "Cerca tag online" nella barra strumenti, chiesto anche per chi l'aveva già configurata.
        if (settings.Revision < 1 && !settings.ToolbarButtons.Contains("online-tags-selected"))
            settings.ToolbarButtons.Add("online-tags-selected");
        settings.Revision = CurrentRevision;
        return settings;
    }

    /// <summary>Salva in modo sicuro: scrive un file temporaneo e poi lo sostituisce.</summary>
    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + ".tmp";
        using (var stream = File.Create(temp))
        {
            JsonSerializer.Serialize(stream, this, SettingsJsonContext.Default.AppSettings);
            stream.Flush(flushToDisk: true);
        }
        File.Move(temp, path, overwrite: true);
    }
}

/// <summary>Stato salvato di una colonna della tabella brani.</summary>
public sealed class GridColumnSetting
{
    public string Id { get; set; } = "";
    public double Width { get; set; }
    public bool Visible { get; set; } = true;
}

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(AppSettings))]
internal partial class SettingsJsonContext : JsonSerializerContext;

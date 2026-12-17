using MediaHippo.Core.Audio;
using MediaHippo.Core.Library;
using MediaHippo.Core.Playback;
using MediaHippo.Core.Portable;
using MediaHippo.Core.Settings;

namespace MediaHippo.App.Services;

/// <summary>Tutti i servizi dell'app, creati una volta all'avvio.</summary>
public sealed class AppServices : IDisposable
{
    private AppServices(PortablePaths paths, AppSettings settings, LibraryDatabase database,
        MusicLibrary library, LibraryScanner scanner, Player player, FolderWatcher watcher)
    {
        Paths = paths;
        Settings = settings;
        Database = database;
        Library = library;
        Scanner = scanner;
        Player = player;
        Watcher = watcher;
    }

    public PortablePaths Paths { get; }
    public AppSettings Settings { get; }
    public LibraryDatabase Database { get; }
    public MusicLibrary Library { get; }
    public LibraryScanner Scanner { get; }
    public Player Player { get; }
    public FolderWatcher Watcher { get; }

    public static AppServices Create()
    {
        var paths = PortablePaths.ForCurrentApp();
        paths.EnsureDataDirectory();
        var settings = AppSettings.Load(paths.SettingsPath);
        var database = new LibraryDatabase(paths.DatabasePath);
        var library = new MusicLibrary(database);
        var scanner = new LibraryScanner(database, paths, new TagLibTagReader());
        scanner.BatchSaved += library.Apply;
        scanner.TracksRemoved += library.Remove;
        var engine = new BassAudioEngine(paths.AppDirectory)
        {
            Volume = settings.Volume,
            Gapless = settings.Gapless,
            CrossfadeSeconds = settings.CrossfadeSeconds,
        };
        var player = new Player(engine, library, paths);
        var services = new AppServices(paths, settings, database, library, scanner, player, new FolderWatcher());
        services.ApplyReplayGain();
        services.ApplyEqualizer();
        return services;
    }

    /// <summary>Passa al motore audio l'equalizzatore delle impostazioni.</summary>
    public void ApplyEqualizer() =>
        Player.Engine.SetEqualizer(Settings.EqualizerEnabled ? Settings.EqualizerGains : null);

    /// <summary>Passa al lettore le impostazioni del volume uniforme (valgono dal prossimo brano).</summary>
    public void ApplyReplayGain()
    {
        Player.ReplayGainMode = Enum.TryParse<ReplayGainMode>(Settings.ReplayGainMode, out var mode) ? mode : ReplayGainMode.Track;
        Player.ReplayGainPreamp = Math.Clamp(Settings.ReplayGainPreamp, -12, 12);
    }

    public void SaveSettings() => Settings.Save(Paths.SettingsPath);

    /// <summary>Allinea il monitor alle cartelle e all'opzione nelle impostazioni.</summary>
    public void UpdateWatcher() => Watcher.SetRoots(Settings.WatchFolders
        ? Settings.LibraryFolders.Select(Paths.ToAbsolute)
        : []);

    public void Dispose()
    {
        Watcher.Dispose();
        Player.Dispose();
        Database.Dispose();
    }
}

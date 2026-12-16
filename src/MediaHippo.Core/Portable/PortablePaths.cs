namespace MediaHippo.Core.Portable;

/// <summary>
/// Converte i percorsi in forma "portatile": se un percorso sta sulla stessa unità
/// del programma, viene salvato senza lettera di unità (prefisso <see cref="SameDrivePrefix"/>),
/// così la libreria continua a funzionare quando Windows assegna alla SD una lettera diversa
/// o quando la cartella viene copiata su un SSD.
/// </summary>
public sealed class PortablePaths
{
    /// <summary>Prefisso usato per i percorsi relativi alla radice dell'unità del programma.</summary>
    public const string SameDrivePrefix = "@/";

    public PortablePaths(string appDirectory)
    {
        AppDirectory = Path.GetFullPath(appDirectory);
        DriveRoot = Path.GetPathRoot(AppDirectory) ?? "/";
        DataDirectory = Path.Combine(AppDirectory, "Data");
    }

    /// <summary>Cartella dell'eseguibile.</summary>
    public string AppDirectory { get; }

    /// <summary>Radice dell'unità che contiene il programma (es. "E:\").</summary>
    public string DriveRoot { get; }

    /// <summary>Cartella con database, impostazioni e cache.</summary>
    public string DataDirectory { get; }

    public string DatabasePath => Path.Combine(DataDirectory, "library.db");
    public string SettingsPath => Path.Combine(DataDirectory, "settings.json");
    public string CoverCachePath => Path.Combine(DataDirectory, "covers.db");

    public static PortablePaths ForCurrentApp() => new(AppContext.BaseDirectory);

    public void EnsureDataDirectory() => Directory.CreateDirectory(DataDirectory);

    /// <summary>Trasforma un percorso assoluto nella forma da salvare nel database.</summary>
    public string ToStored(string absolutePath)
    {
        var full = Path.GetFullPath(absolutePath);
        var root = Path.GetPathRoot(full);
        if (root is not null && string.Equals(root, DriveRoot, StringComparison.OrdinalIgnoreCase))
        {
            var rest = full[root.Length..].Replace('\\', '/');
            return SameDrivePrefix + rest;
        }
        return full;
    }

    /// <summary>Trasforma un percorso salvato nel percorso assoluto valido su questo PC.</summary>
    public string ToAbsolute(string storedPath)
    {
        if (storedPath.StartsWith(SameDrivePrefix, StringComparison.Ordinal))
        {
            var rest = storedPath[SameDrivePrefix.Length..].Replace('/', Path.DirectorySeparatorChar);
            return Path.Combine(DriveRoot, rest);
        }
        return storedPath;
    }
}

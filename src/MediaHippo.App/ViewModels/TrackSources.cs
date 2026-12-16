using MediaHippo.Core.Portable;

namespace MediaHippo.App.ViewModels;

/// <summary>
/// Converte i percorsi salvati in percorsi completi e trova la cartella della libreria
/// che contiene ogni brano (colonna "Fonte").
/// </summary>
public sealed class TrackSources
{
    private readonly PortablePaths _paths;
    private readonly (string Root, string Label)[] _roots;

    public TrackSources(PortablePaths paths, IEnumerable<string> storedFolders)
    {
        _paths = paths;
        _roots = storedFolders
            .Select(f => paths.ToAbsolute(f).TrimEnd('\\', '/'))
            .Where(f => f.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(f => f.Length)
            .Select(f => (f, LabelOf(f)))
            .ToArray();
    }

    public string ToAbsolute(string storedPath) => _paths.ToAbsolute(storedPath);

    public string SourceOf(string fullPath)
    {
        foreach (var (root, label) in _roots)
        {
            if (fullPath.Length > root.Length
                && fullPath.StartsWith(root, StringComparison.OrdinalIgnoreCase)
                && fullPath[root.Length] is '\\' or '/')
                return label;
        }
        return "";
    }

    private static string LabelOf(string folder)
    {
        var name = System.IO.Path.GetFileName(folder);
        return string.IsNullOrEmpty(name) ? folder : name;
    }
}

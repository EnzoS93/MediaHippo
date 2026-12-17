using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using MediaHippo.Core.Library;

namespace MediaHippo.App.ViewModels;

public enum NavKind
{
    AllTracks,
    Grouped,
    Playlist,
    Duplicates,
    Health,
    Queue,
}

/// <summary>Voce della barra laterale (libreria, playlist, coda).</summary>
public sealed partial class NavItem : ObservableObject
{
    public NavItem(string name, Geometry? icon, NavKind kind, LibraryGrouping? grouping = null, long playlistId = 0)
    {
        Name = name;
        Icon = icon;
        Kind = kind;
        Grouping = grouping;
        PlaylistId = playlistId;
    }

    [ObservableProperty]
    public partial string Name { get; set; }

    public Geometry? Icon { get; }
    public NavKind Kind { get; }
    public LibraryGrouping? Grouping { get; }
    public long PlaylistId { get; }

    /// <summary>Regole della playlist automatica; null per le playlist normali.</summary>
    public SmartPlaylist? Smart { get; set; }
    public bool IsSmart => Smart is not null;

    [ObservableProperty]
    public partial string Count { get; set; } = "";
}

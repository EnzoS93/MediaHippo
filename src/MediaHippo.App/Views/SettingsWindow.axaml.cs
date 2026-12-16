using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using MediaHippo.App.Services;

namespace MediaHippo.App.Views;

public partial class SettingsWindow : Window
{
    private readonly AppServices _services;
    private readonly List<string> _folders;

    public SettingsWindow() : this(null!) { }

    public SettingsWindow(AppServices services)
    {
        InitializeComponent();
        _services = services;
        if (services is null) { _folders = []; return; }
        _folders = [.. services.Settings.LibraryFolders];
        ThreadsBox.Value = services.Settings.ScanThreads;
        GaplessBox.IsChecked = services.Settings.Gapless;
        RefreshFolders();
    }

    public bool Changed { get; private set; }
    public bool FoldersChanged { get; private set; }

    private void RefreshFolders() =>
        FolderList.ItemsSource = _folders.Select(f => _services.Paths.ToAbsolute(f)).ToList();

    private async void OnAddFolderClick(object? sender, RoutedEventArgs e)
    {
        var picked = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Scegli una cartella musicale",
            AllowMultiple = true,
        });
        foreach (var folder in picked)
        {
            var path = folder.TryGetLocalPath();
            if (path is null) continue;
            var stored = _services.Paths.ToStored(path);
            if (_folders.Contains(stored, StringComparer.OrdinalIgnoreCase)) continue;
            _folders.Add(stored);
            FoldersChanged = true;
        }
        RefreshFolders();
    }

    private void OnRemoveFolderClick(object? sender, RoutedEventArgs e)
    {
        var index = FolderList.SelectedIndex;
        if (index < 0) return;
        var stored = _folders[index];
        _folders.RemoveAt(index);
        FoldersChanged = true;
        RefreshFolders();

        // Toglie dalla libreria i brani della cartella rimossa.
        var prefix = stored.TrimEnd('/', '\\');
        var ids = _services.Library.Snapshot()
            .Where(t => t.Path.StartsWith(prefix + "/", StringComparison.OrdinalIgnoreCase)
                     || t.Path.StartsWith(prefix + "\\", StringComparison.OrdinalIgnoreCase))
            .Select(t => t.Id)
            .ToList();
        _services.Database.DeleteTracks(ids);
        _services.Library.Remove(ids);
    }

    private void OnCloseClick(object? sender, RoutedEventArgs e)
    {
        _services.Settings.LibraryFolders = _folders;
        _services.Settings.ScanThreads = (int)(ThreadsBox.Value ?? 3);
        _services.Settings.Gapless = GaplessBox.IsChecked == true;
        Changed = true;
        Close();
    }
}

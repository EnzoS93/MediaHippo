using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using MediaHippo.App.Services;
using MediaHippo.Core.Library;

namespace MediaHippo.App.Views;

/// <summary>Riga dell'anteprima: percorso nuovo sopra, vecchio sotto.</summary>
public sealed record OrganizePreviewRow(string To, string From);

/// <summary>Rinomina e sposta i file selezionati secondo uno schema basato sui tag, con anteprima.</summary>
public partial class OrganizeWindow : Window
{
    private const int PreviewLimit = 500;

    private readonly AppServices? _services;
    private readonly IReadOnlyList<Track> _tracks = [];
    private readonly Track? _playing;
    private readonly DispatcherTimer _debounce = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private List<FileMove> _plan = [];
    private bool _working;

    public OrganizeWindow() => InitializeComponent();

    public OrganizeWindow(AppServices services, IReadOnlyList<Track> tracks, Track? playing) : this()
    {
        _services = services;
        _tracks = tracks;
        _playing = playing;
        HeaderTitle.Text = tracks.Count == 1 ? "Organizza 1 file" : $"Organizza {tracks.Count:N0} file";

        foreach (var (token, description) in FileOrganizer.Tokens)
        {
            var button = new Button { Content = token, Margin = new(0, 0, 6, 6), Padding = new(10, 4), FontSize = 12 };
            button.Classes.Add("pill");
            ToolTip.SetTip(button, description);
            button.Click += (_, _) => InsertToken(token);
            TokenPanel.Children.Add(button);
        }

        DestinationBox.Items.Add(new ComboBoxItem { Content = "Nella stessa cartella musicale di ogni brano", Tag = null });
        DestinationBox.Items.Add(new ComboBoxItem { Content = "Nella cartella attuale (solo rinomina)", Tag = FileOrganizer.KeepFolder });
        foreach (var folder in services.Settings.LibraryFolders)
            DestinationBox.Items.Add(new ComboBoxItem { Content = services.Paths.ToAbsolute(folder), Tag = services.Paths.ToAbsolute(folder) });
        var saved = services.Settings.OrganizeDestination;
        DestinationBox.SelectedIndex = saved == FileOrganizer.KeepFolder ? 1
            : saved == "" ? 0 : Math.Max(0, services.Settings.LibraryFolders.IndexOf(saved) + 2);

        PatternBox.Text = string.IsNullOrWhiteSpace(services.Settings.OrganizePattern)
            ? FileOrganizer.DefaultPattern
            : services.Settings.OrganizePattern;
        _debounce.Tick += (_, _) => { _debounce.Stop(); UpdatePreview(); };
        Closing += (_, e) => e.Cancel = _working;
        Opened += (_, _) => UpdatePreview();
    }

    /// <summary>Vero se almeno un file è stato spostato.</summary>
    public bool Moved { get; private set; }

    private void InsertToken(string token)
    {
        var text = PatternBox.Text ?? "";
        var caret = Math.Clamp(PatternBox.CaretIndex, 0, text.Length);
        PatternBox.Text = text.Insert(caret, token);
        PatternBox.CaretIndex = caret + token.Length;
        PatternBox.Focus();
    }

    private void OnPatternChanged(object? sender, TextChangedEventArgs e) { _debounce.Stop(); _debounce.Start(); }

    private void OnDestinationChanged(object? sender, SelectionChangedEventArgs e) { if (_services is not null) UpdatePreview(); }

    private string? Destination => (DestinationBox.SelectedItem as ComboBoxItem)?.Tag as string;

    private void UpdatePreview()
    {
        if (_services is null) return;
        var pattern = PatternBox.Text ?? "";
        if (string.IsNullOrWhiteSpace(pattern) || !pattern.Contains('<'))
        {
            _plan = [];
            PreviewList.ItemsSource = null;
            PreviewSummary.Text = "Scrivi uno schema con almeno un segnaposto, per esempio <Titolo>.";
            ApplyButton.IsEnabled = false;
            return;
        }
        var organizer = new FileOrganizer(_services.Database, _services.Paths);
        var roots = _services.Settings.LibraryFolders.Select(_services.Paths.ToAbsolute).ToList();
        // Il brano in riproduzione è aperto: su Windows non si può spostare.
        var tracks = _tracks.Where(t => _playing is null || t.Id != _playing.Id).ToList();
        _plan = organizer.Plan(tracks, pattern, roots, Destination);
        var changes = _plan.Where(m => m.Changes).ToList();
        PreviewList.ItemsSource = changes.Take(PreviewLimit).Select(m => new OrganizePreviewRow(m.To, m.From)).ToList();
        var skipped = _tracks.Count - tracks.Count;
        PreviewSummary.Text = (changes.Count == 0 ? "Nessun file da spostare: sono già al posto giusto."
                : $"{changes.Count:N0} file da spostare o rinominare" + (changes.Count > PreviewLimit ? $" (anteprima dei primi {PreviewLimit})" : "")
                  + $", {_plan.Count - changes.Count:N0} già a posto.")
            + (skipped > 0 ? " Il brano in riproduzione viene saltato." : "");
        ApplyButton.IsEnabled = changes.Count > 0;
    }

    private async void OnApplyClick(object? sender, RoutedEventArgs e)
    {
        if (_services is null || _working) return;
        var changes = _plan.Where(m => m.Changes).ToList();
        if (changes.Count == 0) return;
        if (!await ConfirmDialog.ShowAsync(this, "Spostare i file?",
                $"{changes.Count:N0} file verranno spostati o rinominati sul disco. Un registro con i percorsi di prima resta nella cartella Data.",
                "Sposta e rinomina"))
            return;

        _working = true;
        ApplyButton.IsEnabled = CancelButton.IsEnabled = PatternBox.IsEnabled = DestinationBox.IsEnabled = TokenPanel.IsEnabled = false;
        _services.Settings.OrganizePattern = PatternBox.Text ?? FileOrganizer.DefaultPattern;
        _services.SaveSettings();
        var progress = new Progress<(int Done, int Total)>(p => StatusText.Text = $"Spostamento {p.Done:N0} di {p.Total:N0}…");
        var organizer = new FileOrganizer(_services.Database, _services.Paths);
        try
        {
            var result = await Task.Run(() => organizer.Execute(changes, progress));
            Moved = result.Moved > 0;
            StatusText.Text = $"Spostati {result.Moved:N0} file."
                + (result.Errors.Count > 0 ? $" {result.Errors.Count:N0} errori, per esempio {result.Errors[0]}" : "")
                + (result.LogPath is null ? "" : $" Registro: {Path.GetFileName(result.LogPath)}");
        }
        catch (Exception ex)
        {
            StatusText.Text = "Errore: " + ex.Message;
        }
        finally
        {
            _working = false;
            CancelButton.IsEnabled = PatternBox.IsEnabled = DestinationBox.IsEnabled = TokenPanel.IsEnabled = true;
            UpdatePreview();
        }
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close();
}

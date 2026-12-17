using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using MediaHippo.Core.Library;

namespace MediaHippo.App.Views;

/// <summary>Crea o modifica una playlist automatica: nome, regole, ordine e limite.</summary>
public partial class SmartPlaylistWindow : Window
{
    private static readonly (SmartField Field, string Label)[] Fields =
    [
        (SmartField.Title, "Titolo"), (SmartField.Artist, "Artista"), (SmartField.AlbumArtist, "Artista album"),
        (SmartField.Album, "Album"), (SmartField.Genre, "Genere"), (SmartField.Year, "Anno"),
        (SmartField.Rating, "Voto (stelle)"), (SmartField.PlayCount, "Ascolti"), (SmartField.LastPlayed, "Ultimo ascolto"),
        (SmartField.Added, "Aggiunto"), (SmartField.DurationSeconds, "Durata (secondi)"), (SmartField.Bitrate, "Bitrate (kbps)"),
        (SmartField.Path, "Percorso"), (SmartField.Playlist, "Playlist"),
    ];

    private static string OperatorLabel(SmartOperator op) => op switch
    {
        SmartOperator.Contains => "contiene",
        SmartOperator.NotContains => "non contiene",
        SmartOperator.Is => "è",
        SmartOperator.IsNot => "non è",
        SmartOperator.StartsWith => "inizia con",
        SmartOperator.Equals => "uguale a",
        SmartOperator.NotEquals => "diverso da",
        SmartOperator.AtLeast => "almeno",
        SmartOperator.AtMost => "al massimo",
        SmartOperator.InLastDays => "negli ultimi … giorni",
        SmartOperator.NotInLastDays => "non negli ultimi … giorni",
        _ => op.ToString(),
    };

    private readonly Func<SmartPlaylist, int>? _count;
    private readonly List<RuleRow> _rows = [];
    private bool _loading;

    public SmartPlaylistWindow() => InitializeComponent();

    public SmartPlaylistWindow(string name, SmartPlaylist? existing, Func<SmartPlaylist, int> count) : this()
    {
        _count = count;
        _loading = true;
        Title = existing is null ? "Nuova playlist automatica" : "Modifica playlist automatica";
        NameBox.Text = name;
        NameBox.TextChanged += (_, _) => UpdatePreview();

        SortBox.Items.Add(new ComboBoxItem { Content = "Album (predefinito)" });
        foreach (var (field, label) in Fields)
            if (field != SmartField.Playlist) SortBox.Items.Add(new ComboBoxItem { Content = label });
        SortBox.Items.Add(new ComboBoxItem { Content = "Casuale" });

        var smart = existing ?? new SmartPlaylist
        {
            Rules =
            [
                new SmartRule { Field = SmartField.Rating, Operator = SmartOperator.AtLeast, Value = "4" },
                new SmartRule { Field = SmartField.LastPlayed, Operator = SmartOperator.NotInLastDays, Value = "30" },
            ],
        };
        MatchBox.SelectedIndex = smart.MatchAll ? 0 : 1;
        SortBox.SelectedIndex = smart.Random ? RandomSortIndex
            : smart.SortBy is { } sort ? Array.FindIndex(Fields, f => f.Field == sort) + 1 : 0;
        SortDirBox.SelectedIndex = smart.SortDescending ? 1 : 0;
        LimitBox.Text = smart.Limit > 0 ? smart.Limit.ToString() : "";
        foreach (var rule in smart.Rules) AddRow(rule);
        _loading = false;
        UpdatePreview();
        Opened += (_, _) => NameBox.Focus();
    }

    /// <summary>"Casuale" è l'ultima voce di "Ordina per", dopo "Album (predefinito)" e i campi tranne Playlist.</summary>
    private static int RandomSortIndex => Fields.Length;

    /// <summary>Il risultato, impostato quando l'utente salva.</summary>
    public SmartPlaylist? Result { get; private set; }
    public string ResultName { get; private set; } = "";

    // ---------- Righe delle regole ----------

    private sealed class RuleRow
    {
        public required Grid Root { get; init; }
        public required ComboBox FieldBox { get; init; }
        public required ComboBox OperatorBox { get; init; }
        public required TextBox ValueBox { get; init; }
        public List<SmartOperator> Operators { get; set; } = [];
    }

    private void AddRow(SmartRule rule)
    {
        var fieldBox = new ComboBox { Width = 170 };
        foreach (var (_, label) in Fields) fieldBox.Items.Add(new ComboBoxItem { Content = label });
        var operatorBox = new ComboBox { Width = 210 };
        var valueBox = new TextBox { VerticalAlignment = VerticalAlignment.Center };
        var remove = new Button { Classes = { "icon" }, Width = 30, Height = 30 };
        ToolTip.SetTip(remove, "Togli regola");
        remove.Content = new StrokeIcon
        {
            Data = (Avalonia.Media.Geometry)this.FindResource("IconPlus")!, Width = 13, Height = 13,
            RenderTransform = new Avalonia.Media.RotateTransform(45),
        };

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,8,Auto,8,*,4,Auto") };
        Grid.SetColumn(operatorBox, 2);
        Grid.SetColumn(valueBox, 4);
        Grid.SetColumn(remove, 6);
        grid.Children.AddRange([fieldBox, operatorBox, valueBox, remove]);

        var row = new RuleRow { Root = grid, FieldBox = fieldBox, OperatorBox = operatorBox, ValueBox = valueBox };
        _rows.Add(row);
        RulesPanel.Children.Add(grid);

        fieldBox.SelectedIndex = Math.Max(0, Array.FindIndex(Fields, f => f.Field == rule.Field));
        FillOperators(row, rule.Operator);
        valueBox.Text = rule.Value;

        fieldBox.SelectionChanged += (_, _) => { FillOperators(row, null); UpdatePreview(); };
        operatorBox.SelectionChanged += (_, _) => UpdatePreview();
        valueBox.TextChanged += (_, _) => UpdatePreview();
        remove.Click += (_, _) =>
        {
            _rows.Remove(row);
            RulesPanel.Children.Remove(grid);
            UpdatePreview();
        };
    }

    private void FillOperators(RuleRow row, SmartOperator? wanted)
    {
        var field = Fields[Math.Max(0, row.FieldBox.SelectedIndex)].Field;
        row.Operators = SmartPlaylist.OperatorsFor(field).ToList();
        row.OperatorBox.Items.Clear();
        foreach (var op in row.Operators) row.OperatorBox.Items.Add(new ComboBoxItem { Content = OperatorLabel(op) });
        var index = wanted is { } w ? row.Operators.IndexOf(w) : -1;
        row.OperatorBox.SelectedIndex = index >= 0 ? index : 0;
        row.ValueBox.PlaceholderText = field == SmartField.Rating ? "stelle, anche 3.5" : SmartPlaylist.KindOf(field) switch
        {
            SmartFieldKind.Date => "giorni, es. 30",
            SmartFieldKind.Number => "numero; più valori separati da ;",
            SmartFieldKind.Playlist => "nome della playlist",
            _ => "testo; più valori separati da ;",
        };
    }

    private void OnAddRuleClick(object? sender, RoutedEventArgs e)
    {
        AddRow(new SmartRule { Field = SmartField.Genre, Operator = SmartOperator.Contains });
        _rows[^1].ValueBox.Focus();
        UpdatePreview();
    }

    // ---------- Anteprima e salvataggio ----------

    private SmartPlaylist Build()
    {
        var sortIndex = SortBox.SelectedIndex;
        return new SmartPlaylist
        {
            MatchAll = MatchBox.SelectedIndex != 1,
            Rules = _rows.Select(r => new SmartRule
            {
                Field = Fields[Math.Max(0, r.FieldBox.SelectedIndex)].Field,
                Operator = r.Operators[Math.Max(0, r.OperatorBox.SelectedIndex)],
                Value = (r.ValueBox.Text ?? "").Trim(),
            }).ToList(),
            SortBy = sortIndex > 0 && sortIndex != RandomSortIndex ? Fields[sortIndex - 1].Field : null,
            Random = sortIndex == RandomSortIndex,
            SortDescending = SortDirBox.SelectedIndex == 1,
            Limit = int.TryParse(LimitBox.Text, out var limit) && limit > 0 ? limit : 0,
        };
    }

    private void OnAnyChanged(object? sender, SelectionChangedEventArgs e) => UpdatePreview();
    private void OnAnyTextChanged(object? sender, TextChangedEventArgs e) => UpdatePreview();

    private void UpdatePreview()
    {
        if (_loading || _count is null || PreviewText is null) return;
        var n = _count(Build());
        PreviewText.Text = n == 1 ? "1 brano" : $"{n:N0} brani";
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e) => Close();

    private void OnSaveClick(object? sender, RoutedEventArgs e)
    {
        var name = (NameBox.Text ?? "").Trim();
        if (name.Length == 0)
        {
            PreviewText.Text = "Dai un nome alla playlist.";
            NameBox.Focus();
            return;
        }
        ResultName = name;
        Result = Build();
        Close();
    }
}

using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform;
using Avalonia.VisualTree;

namespace MediaHippo.App.Views;

/// <summary>Finestrella sempre in primo piano con copertina, titolo, stelle e comandi essenziali.</summary>
public partial class MiniPlayerWindow : Window
{
    /// <summary>Da questa altezza la finestrella passa al formato grande, con la copertina in alto.</summary>
    private const double TallFrom = 220;

    public MiniPlayerWindow()
    {
        InitializeComponent();
        SizeChanged += (_, e) => ApplyLayout(e.NewSize);
    }

    /// <summary>Adatta il contenuto alle dimensioni: copertina, stelle e pulsanti crescono o spariscono.</summary>
    private void ApplyLayout(Size size)
    {
        var tall = size.Height >= TallFrom;
        CompactLayout.IsVisible = !tall;
        TallLayout.IsVisible = tall;
        if (tall)
        {
            // Copertina quadrata, la più grande che lascia spazio a testo e comandi (circa 200 px).
            var side = Math.Max(60, Math.Min(size.Width - 32, size.Height - 26 - 200));
            TallCover.Width = TallCover.Height = side;
        }
        else
        {
            var side = Math.Clamp(size.Height - 60, 40, 110);
            CompactCover.Width = CompactCover.Height = side;
            CompactStars.IsVisible = size.Width >= 360 && size.Height >= 112;
            CompactPrevious.IsVisible = size.Width >= 330;
            CompactExpand.IsVisible = size.Width >= 310;
        }
    }

    private void OnGripPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Border { Tag: string tag } || !Enum.TryParse<WindowEdge>(tag, out var edge)) return;
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        BeginResizeDrag(edge, e);
        e.Handled = true;
    }

    /// <summary>Chiesto quando si vuole tornare alla finestra completa.</summary>
    public event EventHandler? ExpandRequested;

    /// <summary>Mette la finestrella in basso a destra dello schermo indicato, sopra la barra delle applicazioni.</summary>
    public void PlaceBottomRight(Screen? screen)
    {
        if (screen is null) return;
        var area = screen.WorkingArea;
        var scale = screen.Scaling;
        var width = (int)(Width * scale);
        var height = (int)(Height * scale);
        var margin = (int)(16 * scale);
        Position = new PixelPoint(area.Right - width - margin, area.Bottom - height - margin);
    }

    private void OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        // Si trascina da qualunque zona che non sia un comando.
        if (e.Source is Visual source
            && source.FindAncestorOfType<Button>(includeSelf: true) is null
            && source.FindAncestorOfType<Slider>(includeSelf: true) is null
            && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            if (e.ClickCount == 2) ExpandRequested?.Invoke(this, EventArgs.Empty);
            else BeginMoveDrag(e);
        }
    }

    private void OnExpandClick(object? sender, RoutedEventArgs e) => ExpandRequested?.Invoke(this, EventArgs.Empty);
}

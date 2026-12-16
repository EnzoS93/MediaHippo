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
    public MiniPlayerWindow()
    {
        InitializeComponent();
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

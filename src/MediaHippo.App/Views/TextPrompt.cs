using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace MediaHippo.App.Views;

/// <summary>Piccola finestra per chiedere un testo (nome playlist).</summary>
public static class TextPrompt
{
    public static async Task<string?> ShowAsync(Window owner, string title, string initial = "")
    {
        var box = new TextBox { Text = initial, Width = 300 };
        var ok = new Button { Content = "OK", IsDefault = true, Classes = { "accent" } };
        var cancel = new Button { Content = "Annulla", IsCancel = true, Classes = { "pill" } };
        var dialog = new Window
        {
            Title = title,
            SizeToContent = SizeToContent.WidthAndHeight,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel
            {
                Margin = new Thickness(20),
                Spacing = 14,
                Children =
                {
                    new TextBlock { Text = title, FontWeight = FontWeight.SemiBold },
                    box,
                    new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { cancel, ok } },
                },
            },
        };
        // Colore di sfondo dal tema attivo (scuro o chiaro), aggiornato se il tema cambia.
        dialog.Bind(Window.BackgroundProperty, dialog.GetResourceObservable("MhBackground"));
        string? result = null;
        ok.Click += (_, _) => { result = box.Text?.Trim(); dialog.Close(); };
        cancel.Click += (_, _) => dialog.Close();
        dialog.Opened += (_, _) => { box.Focus(); box.SelectAll(); };
        await dialog.ShowDialog(owner);
        return string.IsNullOrWhiteSpace(result) ? null : result;
    }
}

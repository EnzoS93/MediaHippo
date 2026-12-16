using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace MediaHippo.App.Views;

/// <summary>Piccola finestra di conferma (o solo avviso, se non c'è un'azione da confermare).</summary>
public static class ConfirmDialog
{
    /// <summary>Vero se l'utente conferma. Con <paramref name="confirmLabel"/> null mostra solo "OK".</summary>
    public static async Task<bool> ShowAsync(Window owner, string title, string message, string? confirmLabel)
    {
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        var dialog = new Window
        {
            Title = title,
            Width = 440,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel
            {
                Margin = new Thickness(22),
                Spacing = 14,
                Children =
                {
                    new TextBlock { Text = title, FontSize = 17, FontWeight = FontWeight.SemiBold },
                    new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, Classes = { "secondary" } },
                    buttons,
                },
            },
        };
        // Colore di sfondo dal tema attivo (scuro o chiaro), aggiornato se il tema cambia.
        dialog.Bind(Window.BackgroundProperty, dialog.GetResourceObservable("MhBackground"));
        var result = false;
        if (confirmLabel is null)
        {
            var ok = new Button { Content = "OK", IsDefault = true, IsCancel = true, Classes = { "accent" } };
            ok.Click += (_, _) => dialog.Close();
            buttons.Children.Add(ok);
        }
        else
        {
            // "Annulla" è il pulsante predefinito: Invio non elimina nulla per sbaglio.
            var cancel = new Button { Content = "Annulla", IsDefault = true, IsCancel = true, Classes = { "pill" } };
            var confirm = new Button { Content = confirmLabel, Classes = { "accent" } };
            cancel.Click += (_, _) => dialog.Close();
            confirm.Click += (_, _) => { result = true; dialog.Close(); };
            buttons.Children.Add(cancel);
            buttons.Children.Add(confirm);
            dialog.Opened += (_, _) => cancel.Focus();
        }
        await dialog.ShowDialog(owner);
        return result;
    }
}

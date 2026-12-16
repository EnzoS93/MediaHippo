using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Styling;
using MediaHippo.App.Services;
using MediaHippo.App.ViewModels;
using MediaHippo.App.Views;

namespace MediaHippo.App;

public partial class App : Application
{
    private AppServices? _services;

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            _services = AppServices.Create();
            ApplyTheme(_services.Settings.Theme);
            var main = new MainViewModel(_services);
            desktop.MainWindow = new MainWindow { DataContext = main };
            desktop.Exit += (_, _) =>
            {
                main.SaveState();
                _services.Dispose();
            };
            main.Start();
        }
        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>Applica il tema scelto; i colori cambiano subito in tutte le finestre aperte.</summary>
    public static void ApplyTheme(string? theme)
    {
        if (Current is null) return;
        Current.RequestedThemeVariant = theme switch
        {
            "Light" => ThemeVariant.Light,
            "System" => ThemeVariant.Default,
            _ => ThemeVariant.Dark,
        };
    }
}

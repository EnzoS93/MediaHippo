using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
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
            var main = new MainViewModel(_services);
            desktop.MainWindow = new MainWindow { DataContext = main };
            desktop.ShutdownRequested += (_, _) =>
            {
                main.SaveState();
                _services.Dispose();
            };
            main.Start();
        }
        base.OnFrameworkInitializationCompleted();
    }
}

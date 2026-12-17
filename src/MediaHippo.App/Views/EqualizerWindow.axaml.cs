using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using MediaHippo.App.Services;
using MediaHippo.Core.Audio;

namespace MediaHippo.App.Views;

/// <summary>Equalizzatore a 10 bande con preset: ogni modifica va subito al motore audio.</summary>
public partial class EqualizerWindow : Window
{
    private const string Custom = "Personalizzato";

    private readonly AppServices? _services;
    private readonly List<Slider> _sliders = [];
    private readonly List<TextBlock> _values = [];
    private bool _loading;

    public EqualizerWindow() => InitializeComponent();

    public EqualizerWindow(AppServices services) : this()
    {
        _services = services;
        _loading = true;
        var gains = services.Settings.EqualizerGains;
        for (var i = 0; i < Equalizer.Frequencies.Count; i++)
        {
            var slider = new Slider
            {
                Orientation = Orientation.Vertical,
                Minimum = -Equalizer.MaxGain,
                Maximum = Equalizer.MaxGain,
                TickFrequency = 0.5,
                IsSnapToTickEnabled = true,
                Height = 190,
                HorizontalAlignment = HorizontalAlignment.Center,
                Value = i < gains.Count ? gains[i] : 0,
            };
            ToolTip.SetTip(slider, "Doppio clic per azzerare");
            var value = new TextBlock { FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center };
            value.Classes.Add("muted");
            var index = i;
            slider.ValueChanged += (_, _) => OnBandChanged(index);
            slider.DoubleTapped += (_, _) => slider.Value = 0;
            _sliders.Add(slider);
            _values.Add(value);
            BandsPanel.Children.Add(new StackPanel
            {
                Spacing = 6,
                Children =
                {
                    value,
                    slider,
                    new TextBlock { Text = Equalizer.Labels[i], FontSize = 11.5, HorizontalAlignment = HorizontalAlignment.Center },
                },
            });
        }
        foreach (var preset in Equalizer.Presets) PresetBox.Items.Add(preset.Name);
        PresetBox.Items.Add(Custom);
        EnabledSwitch.IsChecked = services.Settings.EqualizerEnabled;
        _loading = false;
        Refresh();
        Closing += (_, _) => services.SaveSettings();
    }

    private double[] Gains => [.. _sliders.Select(s => Math.Round(s.Value * 2) / 2)];

    private void OnBandChanged(int index)
    {
        if (_loading || _services is null) return;
        // Muovere una banda accende l'equalizzatore: è quello che ci si aspetta.
        if (EnabledSwitch.IsChecked != true) { _loading = true; EnabledSwitch.IsChecked = true; _loading = false; }
        Apply();
    }

    private void OnEnabledChanged(object? sender, RoutedEventArgs e)
    {
        if (!_loading) Apply();
    }

    private void OnPresetChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_loading || PresetBox.SelectedItem is not string name || name == Custom) return;
        var preset = Equalizer.Presets.First(p => p.Name == name);
        _loading = true;
        for (var i = 0; i < _sliders.Count; i++) _sliders[i].Value = preset.Gains[i];
        EnabledSwitch.IsChecked = true;
        _loading = false;
        Apply();
    }

    private void OnResetClick(object? sender, RoutedEventArgs e)
    {
        _loading = true;
        foreach (var s in _sliders) s.Value = 0;
        _loading = false;
        Apply();
    }

    private void Apply()
    {
        if (_services is null) return;
        _services.Settings.EqualizerGains = [.. Gains];
        _services.Settings.EqualizerEnabled = EnabledSwitch.IsChecked == true;
        _services.ApplyEqualizer();
        Changed?.Invoke();
        Refresh();
    }

    private void Refresh()
    {
        var gains = Gains;
        for (var i = 0; i < _values.Count; i++)
            _values[i].Text = gains[i] == 0 ? "0" : gains[i].ToString("+0.#;-0.#");
        _loading = true;
        PresetBox.SelectedItem = Equalizer.PresetName(gains) ?? Custom;
        _loading = false;
        var on = EnabledSwitch.IsChecked == true;
        BandsPanel.Opacity = on ? 1 : 0.5;
        var preamp = Equalizer.Preamp(gains);
        PreampText.Text = !on ? "Spento: il suono non viene modificato."
            : preamp < 0 ? $"Il volume viene abbassato di {-preamp:0.#} dB per lasciare spazio alle bande alzate senza distorcere."
            : "Nessuna banda alzata: niente attenuazione.";
    }

    /// <summary>L'equalizzatore è stato acceso, spento o cambiato.</summary>
    public event Action? Changed;

    private void OnCloseClick(object? sender, RoutedEventArgs e) => Close();
}

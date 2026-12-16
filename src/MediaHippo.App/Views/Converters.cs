using Avalonia.Controls;
using Avalonia.Data.Converters;
using Avalonia.Media;

namespace MediaHippo.App.Views;

public static class Converters
{
    private static readonly IBrush PlayingBrush = new SolidColorBrush(Color.Parse("#FFB27A"));
    private static readonly IBrush NormalBrush = Brushes.White;

    public static readonly IValueConverter PlayingTitleBrush =
        new FuncValueConverter<bool, IBrush>(playing => playing ? PlayingBrush : NormalBrush);

    public static readonly IValueConverter GroupsColumnWidth =
        new FuncValueConverter<bool, GridLength>(show => show ? new GridLength(250) : new GridLength(0));
}

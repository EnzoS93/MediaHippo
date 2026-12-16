using Avalonia.Controls;
using Avalonia.Data.Converters;
using Avalonia.Media;

namespace MediaHippo.App.Views;

public static class Converters
{
    public static readonly IValueConverter GroupsColumnWidth =
        new FuncValueConverter<bool, GridLength>(show => show ? new GridLength(250) : new GridLength(0));
}

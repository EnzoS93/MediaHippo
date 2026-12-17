namespace MediaHippo.App.Views;

/// <summary>Un pulsante che si può mettere nella barra strumenti.</summary>
public sealed record ToolbarAction(string Id, string Label, string IconKey);

/// <summary>I pulsanti disponibili per la barra strumenti, nell'ordine in cui compaiono nelle Impostazioni.</summary>
public static class ToolbarActions
{
    public static readonly IReadOnlyList<ToolbarAction> All =
    [
        new("delete-selected", "Elimina il brano selezionato", "IconTrash"),
        new("rate-playing-1", "Una stella al brano in riproduzione", "IconStar"),
        new("rate-playing-5", "Cinque stelle al brano in riproduzione", "IconStar"),
        new("properties-playing", "Proprietà del brano in riproduzione", "IconInfo"),
        new("properties-selected", "Proprietà del brano selezionato", "IconInfo"),
        new("online-tags-selected", "Cerca tag e copertina online per i brani selezionati", "IconGlobe"),
        new("show-playing", "Vai al brano in riproduzione", "IconTarget"),
        new("play-next", "Riproduci dopo i brani selezionati", "IconPlayNext"),
        new("enqueue", "Aggiungi alla coda i brani selezionati", "IconQueue"),
        new("mini-player", "Mini player", "IconMiniPlayer"),
    ];

    public static ToolbarAction? Find(string id) => All.FirstOrDefault(a => a.Id == id);
}

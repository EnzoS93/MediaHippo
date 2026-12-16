namespace MediaHippo.App.Services;

/// <summary>Elimina un file: su Windows lo manda nel Cestino quando l'unità lo supporta.</summary>
public static class FileDeleter
{
    public static void Delete(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            // Su una scheda SD Windows non ha Cestino: il file viene eliminato definitivamente.
            Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(path,
                Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
        }
        else
        {
            File.Delete(path);
        }
    }
}

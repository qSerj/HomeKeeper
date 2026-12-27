namespace HomeKeeper;

internal static class ObjectPhotos
{
    public static bool IsPhoto(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is ".jpg" or ".jpeg" or ".png";

    public static string[] Read(string root, string folder)
    {
        Warehouse.CheckCatalogFolder(root, folder);
        return Directory.EnumerateFiles(folder)
            .Where(path => IsPhoto(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0)
            .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    public static void Import(string root, string folder, string source, Action<string> validate)
    {
        if (!IsPhoto(source))
            throw new InvalidDataException("Выберите фотографию JPEG или PNG.");

        Warehouse.Open(root);
        Warehouse.CheckCatalogFolder(root, folder);
        string temporary = Path.Combine(folder, ".homekeeper-" + Path.GetRandomFileName());
        bool staged = false;
        try
        {
            using (var input = File.OpenRead(source))
            using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write))
            {
                staged = true;
                input.CopyTo(output);
                output.Flush(flushToDisk: true);
            }

            validate(temporary);
            Warehouse.CheckCatalogFolder(root, folder);
            string name = Path.GetFileNameWithoutExtension(source);
            string extension = Path.GetExtension(source);
            string destination = Path.Combine(folder, Path.GetFileName(source));
            for (int copy = 2; ; copy++)
            {
                try
                {
                    File.Move(temporary, destination);
                    staged = false;
                    return;
                }
                catch (IOException error) when (File.Exists(destination) || Directory.Exists(destination) ||
                                               (error.HResult & 0xFFFF) is 80 or 183)
                {
                    destination = Path.Combine(folder, $"{name} ({copy}){extension}");
                }
            }
        }
        finally
        {
            if (staged)
            {
                try
                {
                    File.Delete(temporary);
                }
                catch (Exception error) when (Warehouse.IsStorageError(error))
                {
                    // При отказе файловой системы временная копия остаётся вне списка снимков.
                }
            }
        }
    }
}

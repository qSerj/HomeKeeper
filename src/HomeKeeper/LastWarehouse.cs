namespace HomeKeeper;

internal static class LastWarehouse
{
    private static string SettingsPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "HomeKeeper", "last-warehouse.txt");

    public static string? Read()
    {
        string path;
        try
        {
            path = File.ReadAllText(SettingsPath);
        }
        catch (FileNotFoundException)
        {
            return null;
        }
        catch (DirectoryNotFoundException)
        {
            return null;
        }

        if (!Path.IsPathFullyQualified(path))
            throw new InvalidDataException("Сохранённый путь к складу повреждён.");

        return path;
    }

    public static void Save(string root)
    {
        string settings = SettingsPath;
        string directory = Path.GetDirectoryName(settings)!;
        Directory.CreateDirectory(directory);
        string temporary = Path.Combine(directory, Path.GetRandomFileName());
        try
        {
            Warehouse.WriteNewFile(temporary, root);
            if (File.ReadAllText(temporary) != root)
                throw new IOException("Не удалось проверить сохранённый путь.");

            File.Move(temporary, settings, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }
}

namespace HomeKeeper;

internal sealed class CatalogFolder(string path)
{
    public string Path { get; } = path;
    public string Name => System.IO.Path.GetFileName(Path);
    public IReadOnlyList<CatalogFolder> Children { get; set; } = [];
    public string? ReadError { get; set; }
    public ObjectCard? Card { get; set; }
    public string? CardError { get; set; }
}

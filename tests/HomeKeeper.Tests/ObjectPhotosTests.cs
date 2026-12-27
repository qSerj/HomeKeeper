using Xunit;

namespace HomeKeeper.Tests;

public sealed class ObjectPhotosTests : IDisposable
{
    private readonly DirectoryInfo temporary = Directory.CreateTempSubdirectory("HomeKeeper-");

    [Fact]
    public void SameNamePhotosKeepBothCopiesAndOriginalsAfterReopening()
    {
        var (root, folder) = CreateWarehouse();
        string first = WriteSource("первые", [1, 2]);
        string second = WriteSource("вторые", [3, 4]);

        ObjectPhotos.Import(root, folder, first, _ => { });
        ObjectPhotos.Import(root, folder, second, _ => { });

        Warehouse.Open(root);
        var reopened = Assert.Single(Warehouse.ReadCatalog(root).Children);
        Assert.Equal(2, ObjectPhotos.Read(root, reopened.Path).Length);
        Assert.Equal(new byte[] { 1, 2 }, File.ReadAllBytes(Path.Combine(reopened.Path, "снимок.jpg")));
        Assert.Equal(new byte[] { 3, 4 }, File.ReadAllBytes(Path.Combine(reopened.Path, "снимок (2).jpg")));
        Assert.Equal(new byte[] { 1, 2 }, File.ReadAllBytes(first));
        Assert.Equal(new byte[] { 3, 4 }, File.ReadAllBytes(second));
        Assert.False(File.Exists(Path.Combine(reopened.Path, "README.md")));
    }

    [Fact]
    public void FailureAfterCopyLeavesOriginalAndAllowsRetry()
    {
        var (root, folder) = CreateWarehouse();
        string source = WriteSource("исходники", [1, 2]);

        Assert.Throws<IOException>(() => ObjectPhotos.Import(root, folder, source,
            _ => throw new IOException("Имитированный отказ при проверке копии.")));

        Assert.Empty(Directory.EnumerateFileSystemEntries(folder));
        Assert.Equal(new byte[] { 1, 2 }, File.ReadAllBytes(source));
        ObjectPhotos.Import(root, folder, source, _ => { });
        Assert.Single(ObjectPhotos.Read(root, folder));
    }

    private (string Root, string Folder) CreateWarehouse()
    {
        string root = temporary.CreateSubdirectory("склад").FullName;
        Warehouse.Create(root);
        return (root, Warehouse.ChangeObject(root, Path.Combine(root, "объекты"), "А3", rename: false));
    }

    private string WriteSource(string directory, byte[] content)
    {
        string path = Path.Combine(temporary.CreateSubdirectory(directory).FullName, "снимок.jpg");
        File.WriteAllBytes(path, content);
        return path;
    }

    public void Dispose() => temporary.Delete(recursive: true);
}

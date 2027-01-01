using Xunit;

namespace HomeKeeper.Tests;

public sealed class ObjectMoveTests : IDisposable
{
    private readonly DirectoryInfo temporaryWarehouse = Directory.CreateTempSubdirectory("HomeKeeper-");

    [Fact]
    public void MovingBoxPreservesItsSubtreeAndFilesAfterReopening()
    {
        string root = temporaryWarehouse.FullName;
        Warehouse.Create(root);
        string objects = Warehouse.ReadCatalog(root).Path;
        string box = Directory.CreateDirectory(Path.Combine(objects, "Мастерская", "А3")).FullName;
        string target = Directory.CreateDirectory(Path.Combine(objects, "Гараж")).FullName;
        string child = Directory.CreateDirectory(Path.Combine(box, "Сверло")).FullName;
        const string description = "Диаметр 18 мм";
        byte[] attachment = [1, 2, 3];
        File.WriteAllText(Path.Combine(child, "README.md"), description);
        File.WriteAllBytes(Path.Combine(child, "образец.dat"), attachment);

        string movedPath = Warehouse.MoveObject(root, box, target);

        Assert.Equal(Path.Combine(target, "А3"), movedPath);
        Assert.False(Directory.Exists(box));
        Warehouse.Open(root);
        var reopenedTarget = Assert.Single(Warehouse.ReadCatalog(root).Children, folder => folder.Path == target);
        var reopenedBox = Assert.Single(reopenedTarget.Children);
        var reopenedChild = Assert.Single(reopenedBox.Children);
        Assert.Equal(movedPath, reopenedBox.Path);
        Assert.Equal(Path.Combine(movedPath, "Сверло"), reopenedChild.Path);
        Assert.Equal(description, reopenedChild.Card?.Description);
        Assert.Equal(attachment, File.ReadAllBytes(Path.Combine(reopenedChild.Path, "образец.dat")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RejectedMovePreservesBothTrees(bool destinationOccupied)
    {
        string root = temporaryWarehouse.FullName;
        Warehouse.Create(root);
        string objects = Warehouse.ReadCatalog(root).Path;
        string source = Directory.CreateDirectory(Path.Combine(objects, "А3")).FullName;
        string child = Directory.CreateDirectory(Path.Combine(source, "Сверло")).FullName;
        string target = Directory.CreateDirectory(Path.Combine(objects, "Гараж")).FullName;
        string occupied = Directory.CreateDirectory(Path.Combine(target, "А3")).FullName;
        string original = Path.Combine(child, "README.md");
        string other = Path.Combine(occupied, "README.md");
        File.WriteAllText(original, "Диаметр 18 мм");
        File.WriteAllText(other, "Другая коробка");

        if (destinationOccupied)
            Assert.Throws<IOException>(() => Warehouse.MoveObject(root, source, target));
        else
            Assert.Throws<InvalidDataException>(() => Warehouse.MoveObject(root, source, child));

        Assert.Equal("Диаметр 18 мм", File.ReadAllText(original));
        Assert.Equal("Другая коробка", File.ReadAllText(other));
        Assert.Empty(Directory.GetDirectories(child));
        Assert.Empty(Directory.GetDirectories(occupied));
    }

    public void Dispose() => temporaryWarehouse.Delete(recursive: true);
}

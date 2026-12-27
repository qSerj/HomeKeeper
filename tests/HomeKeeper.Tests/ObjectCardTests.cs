using System.Text;
using HomeKeeper.UI;
using Xunit;

namespace HomeKeeper.Tests;

public sealed class ObjectCardTests : IDisposable
{
    private readonly DirectoryInfo temporaryWarehouse = Directory.CreateTempSubdirectory("HomeKeeper-");

    [Fact]
    public void SavedDescriptionCanBeReadAfterReopeningWarehouse()
    {
        string root = temporaryWarehouse.FullName;
        Warehouse.Create(root);
        string folder = CreateObject("Сверло");
        const string description = "Диаметр 18 мм\nДля дерева.";

        ObjectCard.Read(folder).Save(root, folder, description);

        Assert.Equal(description, File.ReadAllText(Path.Combine(folder, "README.md")));
        Warehouse.Open(root);
        var reopened = Assert.Single(Warehouse.ReadCatalog(root).Children);
        Assert.Equal(description, reopened.Card?.Description);
    }

    [Fact]
    public void EditingDescriptionPreservesYamlBytes()
    {
        string root = temporaryWarehouse.FullName;
        Warehouse.Create(root);
        string folder = CreateObject("Сверло");
        string readme = Path.Combine(folder, "README.md");
        const string prefix = "\uFEFF---\r\n# Метаданные\r\ntags: [мастерская]\r\nextra: \"образец\"\r\n---\r\n";
        const string original = "Диаметр 16 мм";
        const string updated = "Диаметр 18 мм";
        File.WriteAllBytes(readme, Encoding.UTF8.GetBytes(prefix + original));

        var card = ObjectCard.Read(folder);
        Assert.Equal(original, card.Description);
        card.Save(root, folder, updated);

        Assert.Equal(Encoding.UTF8.GetBytes(prefix + updated), File.ReadAllBytes(readme));
        Assert.Equal(updated, ObjectCard.Read(folder).Description);
    }

    [Fact]
    public async Task FailedSaveKeepsDraftOnOriginalObjectAndCanBeRetried()
    {
        string root = temporaryWarehouse.FullName;
        Warehouse.Create(root);
        string folder = CreateObject("Сверло");
        string otherFolder = CreateObject("Запас");
        string readme = Path.Combine(folder, "README.md");
        byte[] original = Encoding.UTF8.GetBytes("Диаметр 16 мм");
        File.WriteAllBytes(readme, original);
        const string draft = "Диаметр 18 мм";

        var viewModel = new MainWindowViewModel(_ => Task.FromResult<string?>(root), _ => { });
        await viewModel.OpenWarehouseCommand.ExecuteAsync(null);
        viewModel.SelectedChild = Assert.Single(viewModel.Children, child => child.Path == folder);
        viewModel.BeginCardEditCommand.Execute(null);
        viewModel.Description = draft;
        viewModel.SelectedChild = Assert.Single(viewModel.Children, child => child.Path == otherFolder);

        // Windows позволяет прочитать README.md, но блокирует его замену до закрытия файла.
        using (File.Open(readme, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            await viewModel.SaveCardCommand.ExecuteAsync(null);

            Assert.StartsWith($"Не удалось сохранить «{readme}».", viewModel.CardError);
            Assert.True(viewModel.CardEditing);
            Assert.False(viewModel.SavingCard);
            Assert.Equal(draft, viewModel.Description);
            Assert.Equal(Path.GetRelativePath(root, folder), viewModel.CardPath);
            Assert.Equal(original, File.ReadAllBytes(readme));
        }

        await viewModel.SaveCardCommand.ExecuteAsync(null);

        Assert.False(viewModel.CardEditing);
        Assert.False(viewModel.SavingCard);
        Assert.Equal(string.Empty, viewModel.CardError);
        Assert.Equal(Path.GetRelativePath(root, otherFolder), viewModel.CardPath);
        Assert.False(File.Exists(Path.Combine(otherFolder, "README.md")));
        Warehouse.Open(root);
        var reopened = Assert.Single(Warehouse.ReadCatalog(root).Children, child => child.Path == folder);
        Assert.Equal(draft, reopened.Card?.Description);
    }

    private string CreateObject(string name) =>
        Directory.CreateDirectory(Path.Combine(temporaryWarehouse.FullName, "объекты", name)).FullName;

    public void Dispose() => temporaryWarehouse.Delete(recursive: true);
}

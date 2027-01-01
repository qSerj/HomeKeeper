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
        viewModel.Browser.SelectedChild = Assert.Single(viewModel.Browser.Children, child => child.Path == folder);
        viewModel.Browser.Card.BeginCardEditCommand.Execute(null);
        viewModel.Browser.Card.Description = draft;
        viewModel.Browser.SelectedChild = Assert.Single(viewModel.Browser.Children, child => child.Path == otherFolder);

        // Windows позволяет прочитать README.md, но блокирует его замену до закрытия файла.
        using (File.Open(readme, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            await viewModel.Browser.Card.SaveCardCommand.ExecuteAsync(null);

            Assert.StartsWith($"Не удалось сохранить «{readme}».", viewModel.Browser.Card.CardError);
            Assert.True(viewModel.Browser.Card.CardEditing);
            Assert.False(viewModel.Browser.Card.SavingCard);
            Assert.Equal(draft, viewModel.Browser.Card.Description);
            Assert.Equal(Path.GetRelativePath(root, folder), viewModel.Browser.Card.CardPath);
            Assert.Equal(original, File.ReadAllBytes(readme));
        }

        await viewModel.Browser.Card.SaveCardCommand.ExecuteAsync(null);

        Assert.False(viewModel.Browser.Card.CardEditing);
        Assert.False(viewModel.Browser.Card.SavingCard);
        Assert.Equal(string.Empty, viewModel.Browser.Card.CardError);
        Assert.Equal(Path.GetRelativePath(root, otherFolder), viewModel.Browser.Card.CardPath);
        Assert.False(File.Exists(Path.Combine(otherFolder, "README.md")));
        Warehouse.Open(root);
        var reopened = Assert.Single(Warehouse.ReadCatalog(root).Children, child => child.Path == folder);
        Assert.Equal(draft, reopened.Card?.Description);
    }

    [Fact]
    public async Task ClearingSelectionHidesCardAndKeepsCreationInsideOpenFolder()
    {
        string root = temporaryWarehouse.FullName;
        Warehouse.Create(root);
        string box = CreateObject("А3");
        Directory.CreateDirectory(Path.Combine(box, "Сверло"));
        var browser = new BrowserViewModel();
        browser.ShowWarehouse(root, Warehouse.ReadCatalog(root), box);
        browser.SelectedChild = Assert.Single(browser.Children);
        browser.ClearSelection();
        Assert.False(browser.BrowserCardVisible);
        Assert.False(browser.BeginRenameObjectCommand.CanExecute(null));
        browser.SelectCurrentFolder();
        Assert.Equal("А3", browser.Card.Name);
        browser.ClearSelection();
        browser.BeginCreateObjectCommand.Execute(null);
        browser.ObjectName = "Ключ";
        await browser.SaveObjectCommand.ExecuteAsync(null);
        Assert.True(Directory.Exists(Path.Combine(box, "Ключ")));
        Assert.Equal("Ключ", browser.Card.Name);
    }

    [Fact]
    public async Task RenameConflictKeepsOriginalObjectUntilRetry()
    {
        string root = temporaryWarehouse.FullName;
        Warehouse.Create(root);
        string first = CreateObject("Сверло");
        string second = CreateObject("Ключ");
        File.WriteAllText(Path.Combine(first, "README.md"), "18 мм");
        var browser = new BrowserViewModel();
        browser.ShowWarehouse(root, Warehouse.ReadCatalog(root));
        browser.SelectedChild = browser.Children.Single(child => child.Path == first);
        browser.BeginRenameObjectCommand.Execute(null);
        browser.ObjectName = "Ключ";
        browser.SelectedChild = browser.Children.Single(child => child.Path == second);
        await browser.SaveObjectCommand.ExecuteAsync(null);
        Assert.True(browser.Renaming);
        Assert.False(browser.WarehouseActionsEnabled);
        Assert.False(string.IsNullOrEmpty(browser.ObjectError));
        Assert.Equal("Ключ", browser.ObjectName);
        Assert.Equal("Сверло", browser.Card.Name);
        Assert.Equal("18 мм", ObjectCard.Read(first).Description);
        browser.ObjectName = "Сверло 18";
        await browser.SaveObjectCommand.ExecuteAsync(null);
        Assert.False(browser.Renaming);
        Assert.Equal("Ключ", browser.Card.Name);
        var reopened = Warehouse.ReadCatalog(root);
        Assert.Equal("18 мм", reopened.Children.Single(child => child.Name == "Сверло 18").Card?.Description);
        Assert.False(File.Exists(Path.Combine(second, "README.md")));
    }

    private string CreateObject(string name) =>
        Directory.CreateDirectory(Path.Combine(temporaryWarehouse.FullName, "объекты", name)).FullName;

    public void Dispose() => temporaryWarehouse.Delete(recursive: true);
}

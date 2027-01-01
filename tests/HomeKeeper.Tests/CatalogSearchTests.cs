using HomeKeeper.UI;
using Xunit;

namespace HomeKeeper.Tests;

public sealed class CatalogSearchTests : IDisposable
{
    private readonly DirectoryInfo temporaryWarehouse = Directory.CreateTempSubdirectory("HomeKeeper-");

    [Fact]
    public async Task SearchAfterOpeningFindsOnlyCatalogObjectsAndOpensTheExactCard()
    {
        string root = temporaryWarehouse.FullName;
        Warehouse.Create(root);
        string objects = Warehouse.ReadCatalog(root).Path;
        string garage = Directory.CreateDirectory(Path.Combine(objects, "Гараж", "А3")).FullName;
        string workshop = Directory.CreateDirectory(Path.Combine(objects, "Мастерская", "А3")).FullName;
        string drill = Directory.CreateDirectory(Path.Combine(workshop, "Сверло")).FullName;
        string incoming = Directory.CreateDirectory(Path.Combine(root, "входящие", "Сверло")).FullName;
        File.WriteAllText(Path.Combine(incoming, "README.md"), "Диаметр 18 мм");
        File.WriteAllText(Path.Combine(drill, "README.md"), "Диаметр 18 мм");

        var viewModel = new MainWindowViewModel(_ => Task.FromResult<string?>(root), _ => { });
        await viewModel.OpenWarehouseCommand.ExecuteAsync(null);

        viewModel.Browser.Search.SearchQuery = "сверло";
        viewModel.Browser.Search.SearchCommand.Execute(null);
        Assert.Equal(drill, Assert.Single(viewModel.Browser.Search.SearchResults).Folder.Path);

        viewModel.Browser.Search.SearchQuery = " 18 ММ ";
        viewModel.Browser.Search.SearchCommand.Execute(null);
        viewModel.Browser.Search.SelectedSearchResult = Assert.Single(viewModel.Browser.Search.SearchResults);
        viewModel.Browser.OpenSearchResultCommand.Execute(null);
        Assert.False(viewModel.Browser.Searching);
        Assert.Equal(Path.GetRelativePath(root, drill), viewModel.Browser.Card.CardPath);
        Assert.Equal("Диаметр 18 мм", viewModel.Browser.Card.CardText);

        viewModel.Browser.Search.SearchQuery = "а3";
        viewModel.Browser.Search.SearchCommand.Execute(null);
        Assert.Equal(new[] { Path.GetRelativePath(root, garage), Path.GetRelativePath(root, workshop) },
            viewModel.Browser.Search.SearchResults.Select(result => result.RelativePath));
        viewModel.Browser.Search.ClearSearchCommand.Execute(null);
        Assert.Equal(Path.GetRelativePath(root, drill), viewModel.Browser.Card.CardPath);
    }

    [Fact]
    public async Task ReturningFromReceptionPreservesResultsAndReopeningSameObjectRequestsCard()
    {
        string root = temporaryWarehouse.FullName;
        Warehouse.Create(root);
        Directory.CreateDirectory(Path.Combine(Warehouse.ReadCatalog(root).Path, "Мастерская"));
        var window = new MainWindowViewModel(_ => Task.FromResult<string?>(root), _ => { });
        await window.OpenWarehouseCommand.ExecuteAsync(null);
        var browser = window.Browser;
        browser.TreeFolder = Assert.Single(browser.Children);
        browser.Search.SearchQuery = "гараж";
        browser.Search.SearchCommand.Execute(null);
        Assert.True(browser.Search.NoSearchResults);
        browser.Search.SearchQuery = "мастерская";
        browser.Search.SearchCommand.Execute(null);
        var result = Assert.Single(browser.Search.SearchResults);
        browser.Search.SelectedSearchResult = result;
        Assert.False(window.Reception.StartReceptionCommand.CanExecute(null));
        window.Reception.ShowReceptionCommand.Execute(null);
        Assert.True(window.Reception.ReceptionVisible);
        Assert.False(window.Reception.Receiving);
        Assert.Null(window.Reception.PairingImage);
        window.Reception.HideReceptionCommand.Execute(null);
        Assert.False(window.Reception.ReceptionVisible);
        Assert.True(browser.Searching);
        Assert.Same(result, browser.Search.SelectedSearchResult);
        Assert.False(browser.BrowserCardVisible);
        bool showCard = false;
        browser.Card.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(CardViewModel.CardVisible))
                showCard = browser.BrowserCardVisible;
        };
        browser.OpenSearchResultCommand.Execute(null);
        Assert.True(showCard);
        Assert.False(browser.Searching);
        Assert.Same(result.Folder, browser.TreeFolder);
    }

    public void Dispose() => temporaryWarehouse.Delete(recursive: true);
}

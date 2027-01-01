using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace HomeKeeper.UI;

internal sealed partial class SearchViewModel(BrowserViewModel browser) : ObservableObject
{
    [ObservableProperty] private string? searchQuery;
    [ObservableProperty] private string? searchSummary;
    [ObservableProperty] private CatalogSearchResult? selectedSearchResult;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NoSearchResults))]
    private IReadOnlyList<CatalogSearchResult> searchResults = [];

    public bool NoSearchResults => SearchResults.Count == 0;

    [ObservableProperty]
    private bool searching;

    partial void OnSearchingChanged(bool value) => browser.RefreshSearchState();

    [RelayCommand]
    private void Search()
    {
        if (!browser.WarehouseActionsEnabled || browser.CatalogRoot is not { } catalog || browser.WarehousePath is not { } root)
            return;

        string query = SearchQuery?.Trim() ?? string.Empty;
        if (query.Length == 0)
        {
            ClearSearch();
            return;
        }

        SelectedSearchResult = null;
        SearchResults = CatalogSearch.Find(root, catalog, query);
        SearchSummary = $"Результаты поиска «{query}»: {SearchResults.Count}";
        Searching = true;
    }

    [RelayCommand]
    internal void ClearSearch()
    {
        Searching = false;
        SearchQuery = null;
        SelectedSearchResult = null;
        SearchResults = [];
        SearchSummary = null;
    }

    partial void OnSelectedSearchResultChanged(CatalogSearchResult? value) =>
        browser.OpenSearchResultCommand.NotifyCanExecuteChanged();
}

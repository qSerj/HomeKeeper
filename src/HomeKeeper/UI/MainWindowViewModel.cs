using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace HomeKeeper.UI;

internal sealed partial class MainWindowViewModel(
    Func<bool, Task<string?>> pickWarehouseFolder,
    Action<string>? rememberWarehouse = null) : ObservableObject
{
    [ObservableProperty] private string warehouseStatus = "Склад не открыт.";
    [ObservableProperty] private string? warehouseMessage;
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NavigationHint))]
    private bool navigationExpanded = true;

    public BrowserViewModel Browser { get; } = new();
    private ReceptionViewModel? reception;
    public ReceptionViewModel Reception => reception ??= new(Browser);
    public CatalogViewModel Catalog { get; } = new();
    public string NavigationHint => NavigationExpanded ? "Свернуть навигацию" : "Развернуть навигацию";

    [RelayCommand]
    private void ToggleNavigation() => NavigationExpanded = !NavigationExpanded;

    public async Task RestoreWarehouse()
    {
        Browser.WarehouseBusy = true;
        try
        {
            string? path = await Task.Run(LastWarehouse.Read);
            if (path is null)
                return;

            var catalog = await Task.Run(() =>
            {
                Warehouse.Open(path);
                return Warehouse.ReadCatalog(path);
            });
            ShowWarehouse(path, catalog);
        }
        catch (Exception error) when (Warehouse.IsStorageError(error))
        {
            WarehouseMessage = $"Не удалось открыть последний склад. Выберите папку склада. {error.Message}";
        }
        finally
        {
            Browser.WarehouseBusy = false;
        }
    }

    [RelayCommand]
    private Task CreateWarehouse() => ChooseWarehouse(create: true);

    [RelayCommand]
    private Task OpenWarehouse() => ChooseWarehouse(create: false);

    private async Task ChooseWarehouse(bool create)
    {
        if (!Browser.WarehouseActionsEnabled)
            return;

        Browser.WarehouseBusy = true;
        Browser.CatalogBusy = true;
        try
        {
            string? path = await pickWarehouseFolder(create);
            if (path is null)
                return;

            WarehouseMessage = string.Empty;
            var catalog = await Task.Run(() =>
            {
                if (create)
                    Warehouse.Create(path);
                else
                    Warehouse.Open(path);
                return Warehouse.ReadCatalog(path);
            });
            await Reception.StopReception();
            ShowWarehouse(path, catalog);

            try
            {
                await Task.Run(() => (rememberWarehouse ?? LastWarehouse.Save)(path));
            }
            catch (Exception error) when (Warehouse.IsStorageError(error))
            {
                WarehouseMessage = $"Склад открыт. Не удалось запомнить путь для следующего запуска. {error.Message}";
            }
        }
        catch (Exception error) when (Warehouse.IsStorageError(error) ||
                                      error is System.Runtime.InteropServices.COMException)
        {
            string action = create ? "создать" : "открыть";
            WarehouseMessage = $"Не удалось {action} склад. {error.Message}";
        }
        finally
        {
            Browser.CatalogBusy = false;
            Browser.WarehouseBusy = false;
        }
    }

    private void ShowWarehouse(string path, CatalogFolder catalog)
    {
        WarehouseStatus = $"Открыт склад\n{path}";
        Browser.ShowWarehouse(path, catalog);
    }
}

using System.ComponentModel;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace HomeKeeper.UI;

internal sealed partial class MainWindowViewModel(
    Func<bool, Task<string?>> pickWarehouseFolder,
    Action<string>? rememberWarehouse = null) : ObservableObject
{
    private string? warehousePath;
    private CatalogFolder? editingCard;
    private bool renamingObject;

    [ObservableProperty] private string warehouseStatus = "Склад не открыт.";
    [ObservableProperty] private string? warehouseMessage;
    [ObservableProperty] private CatalogFolder? catalogRoot;
    [ObservableProperty] private CatalogFolder? treeFolder;
    [ObservableProperty] private CatalogFolder? selectedChild;
    [ObservableProperty] private string? folderMessage;
    [ObservableProperty] private string? cardError;
    [ObservableProperty] private string? description;
    [ObservableProperty] private string? objectName;
    [ObservableProperty] private string? objectError;
    [ObservableProperty] private string? objectEditorLabel;
    [ObservableProperty] private string? objectSaveLabel;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WarehouseActionsEnabled), nameof(FolderActionsEnabled))]
    private bool warehouseBusy;

    [ObservableProperty]
    private bool catalogBusy;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WarehouseActionsEnabled), nameof(FolderActionsEnabled))]
    private bool cardEditing;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WarehouseActionsEnabled))]
    private bool objectEditing;

    [ObservableProperty] private bool savingCard;
    [ObservableProperty] private bool savingObject;

    public bool WarehouseActionsEnabled => !WarehouseBusy && !CardEditing && !ObjectEditing;
    public bool FolderActionsEnabled => !WarehouseBusy && !CardEditing;
    public bool HasCatalog => CatalogRoot is not null;
    public IReadOnlyList<CatalogFolder> Children => TreeFolder?.Children ?? [];
    private CatalogFolder? SelectedFolder =>
        SelectedChild is { } child && Children.Contains(child) ? child : TreeFolder;
    private CatalogFolder? CardFolder => editingCard ?? SelectedFolder;
    public string? FolderPath => RelativePath(SelectedFolder);
    public string? CardPath => RelativePath(CardFolder);
    public bool CardVisible => CardFolder is { } folder && !ReferenceEquals(folder, CatalogRoot);
    internal (string Root, string Folder)? PhotoLocation =>
        CardVisible && warehousePath is { } root && CardFolder is { } folder ? (root, folder.Path) : null;
    public string CardText => CardFolder?.CardError ??
        (CardFolder?.Card?.Description is { Length: > 0 } value
            ? value
            : "Дважды щёлкните, чтобы добавить описание.");

    private string? RelativePath(CatalogFolder? folder) =>
        folder is null || warehousePath is null ? null : Path.GetRelativePath(warehousePath, folder.Path);

    partial void OnCatalogRootChanged(CatalogFolder? value) => OnPropertyChanged(nameof(HasCatalog));

    partial void OnTreeFolderChanged(CatalogFolder? value)
    {
        SelectedChild = null;
        OnPropertyChanged(nameof(Children));
        RefreshSelection();
    }

    partial void OnSelectedChildChanged(CatalogFolder? value) => RefreshSelection();

    private void RefreshSelection()
    {
        FolderMessage = SelectedFolder?.ReadError;
        OnPropertyChanged(nameof(FolderPath));
        BeginRenameObjectCommand.NotifyCanExecuteChanged();
        RefreshCard();
    }

    private void RefreshCard()
    {
        OnPropertyChanged(nameof(CardPath));
        OnPropertyChanged(nameof(CardText));
        OnPropertyChanged(nameof(CardVisible));
    }

    public async Task RestoreWarehouse()
    {
        WarehouseBusy = true;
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
            WarehouseBusy = false;
        }
    }

    [RelayCommand]
    private Task CreateWarehouse() => ChooseWarehouse(create: true);

    [RelayCommand]
    private Task OpenWarehouse() => ChooseWarehouse(create: false);

    private async Task ChooseWarehouse(bool create)
    {
        if (!WarehouseActionsEnabled)
            return;

        WarehouseBusy = true;
        CatalogBusy = true;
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
            CatalogBusy = false;
            WarehouseBusy = false;
        }
    }

    private void ShowWarehouse(string path, CatalogFolder catalog, string? selectedPath = null)
    {
        warehousePath = path;
        WarehouseStatus = $"Открыт склад\n{path}";
        CatalogRoot = catalog;

        var selected = catalog;
        if (selectedPath is not null)
        {
            var pending = new Stack<CatalogFolder>();
            pending.Push(catalog);
            while (pending.TryPop(out var folder))
            {
                if (string.Equals(folder.Path, selectedPath, StringComparison.Ordinal))
                {
                    selected = folder;
                    break;
                }

                foreach (var child in folder.Children)
                    pending.Push(child);
            }
        }

        TreeFolder = selected;
        if (selectedPath is not null && ReferenceEquals(selected, catalog))
            FolderMessage = "Изменение сохранено. Папка недоступна в дереве. Откройте склад заново.";
    }

    [RelayCommand]
    private void OpenChild()
    {
        if (!ObjectEditing && !CatalogBusy && SelectedChild is { } child && Children.Contains(child))
            TreeFolder = child;
    }

    [RelayCommand]
    private void BeginCardEdit()
    {
        if (ObjectEditing || CardEditing || CatalogBusy ||
            !CardVisible || SelectedFolder is not { Card: { } card } folder)
            return;

        editingCard = folder;
        CardError = string.Empty;
        Description = card.Description;
        CardEditing = true;
        RefreshCard();
    }

    private void EndCardEdit()
    {
        editingCard = null;
        CardEditing = false;
        RefreshCard();
    }

    [RelayCommand]
    private void CancelCard()
    {
        if (CardEditing && !SavingCard)
            EndCardEdit();
    }

    [RelayCommand]
    private async Task SaveCard()
    {
        if (SavingCard || editingCard is not { Card: { } card } folder || warehousePath is not { } root)
            return;

        string description = Description ?? string.Empty;
        SavingCard = true;
        CardError = string.Empty;
        try
        {
            folder.Card = await Task.Run(() => card.Save(root, folder.Path, description));
            EndCardEdit();
        }
        catch (Exception error) when (Warehouse.IsStorageError(error))
        {
            CardError = $"Не удалось сохранить «{Path.Combine(folder.Path, "README.md")}». {error.Message}";
        }
        finally
        {
            SavingCard = false;
        }
    }

    [RelayCommand]
    private void BeginCreateObject() => BeginObjectEdit(rename: false);

    private bool CanBeginRenameObject() => SelectedFolder is { } folder && !ReferenceEquals(folder, CatalogRoot);

    [RelayCommand(CanExecute = nameof(CanBeginRenameObject))]
    private void BeginRenameObject() => BeginObjectEdit(rename: true);

    private void BeginObjectEdit(bool rename)
    {
        if (!FolderActionsEnabled || ObjectEditing || SelectedFolder is not { } folder ||
            (rename && !CanBeginRenameObject()))
            return;

        renamingObject = rename;
        ObjectEditorLabel = rename ? "Новое имя объекта" : "Имя дочернего объекта";
        ObjectName = rename ? folder.Name : string.Empty;
        ObjectSaveLabel = rename ? "Переименовать" : "Создать";
        FolderMessage = folder.ReadError;
        ObjectError = string.Empty;
        ObjectEditing = true;
    }

    [RelayCommand]
    private void CancelObject()
    {
        if (!SavingObject)
            ObjectEditing = false;
    }

    [RelayCommand]
    private async Task SaveObject()
    {
        if (!ObjectEditing || SavingObject || warehousePath is not { } root || SelectedFolder is not { } folder)
            return;

        string name = ObjectName ?? string.Empty;
        bool rename = renamingObject;
        SavingObject = true;
        ObjectError = string.Empty;
        try
        {
            var (path, catalog) = await Task.Run(() =>
            {
                string path = Warehouse.ChangeObject(root, folder.Path, name, rename);
                return (path, Warehouse.ReadCatalog(root));
            });
            ShowWarehouse(root, catalog, path);
            ObjectEditing = false;
        }
        catch (Exception error) when (Warehouse.IsStorageError(error))
        {
            string action = rename ? "переименовать" : "создать";
            ObjectError = $"Не удалось {action} объект. {error.Message}";
        }
        finally
        {
            SavingObject = false;
        }
    }

    [RelayCommand]
    private void OpenInExplorer()
    {
        if (!FolderActionsEnabled || warehousePath is null || SelectedFolder is not { } folder)
            return;

        try
        {
            Warehouse.CheckCatalogFolder(warehousePath, folder.Path);
            var startInfo = new ProcessStartInfo("explorer.exe");
            startInfo.ArgumentList.Add(folder.Path);
            using var process = Process.Start(startInfo);
            FolderMessage = folder.ReadError;
        }
        catch (Exception error) when (Warehouse.IsStorageError(error) ||
                                      error is Win32Exception or InvalidOperationException)
        {
            FolderMessage = $"Не удалось открыть папку «{folder.Path}» в проводнике. {error.Message}";
        }
    }
}

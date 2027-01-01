using System.ComponentModel;
using System.Diagnostics;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace HomeKeeper.UI;

internal sealed partial class BrowserViewModel : ObservableObject
{
    private string? warehousePath;
    private CatalogFolder? editingObject;
    private bool selectionCleared;
    public CardViewModel Card { get; }

    public SearchViewModel Search { get; }

    public BrowserViewModel()
    {
        Card = new(this);
        Search = new(this);
    }

    internal void RefreshSearchState()
    {
        OnPropertyChanged(nameof(Searching));
        OnPropertyChanged(nameof(FolderActionsEnabled));
        OnPropertyChanged(nameof(BrowserCardVisible));
    }

    internal void RefreshActions()
    {
        OnPropertyChanged(nameof(WarehouseActionsEnabled));
        OnPropertyChanged(nameof(FolderActionsEnabled));
    }
    private bool renamingObject;

    internal string? WarehousePath => warehousePath;
    private readonly Dictionary<CatalogFolder, CatalogFolder> parents = [];
    internal HashSet<string> ExpandedPaths { get; } = new(StringComparer.Ordinal);

    public IReadOnlyList<CatalogFolder> Breadcrumbs
    {
        get
        {
            var path = new Stack<CatalogFolder>();
            for (var folder = SelectedFolder; folder is not null; folder = parents.GetValueOrDefault(folder))
                path.Push(folder);
            return path.ToArray();
        }
    }

    [RelayCommand]
    private void OpenCatalogRoot()
    {
        if (CatalogRoot is not { } root || CatalogBusy || ObjectEditing)
            return;
        Search.ClearSearch();
        Navigate(root);
    }

    [RelayCommand]
    private void Navigate(CatalogFolder folder)
    {
        if (Creating || CatalogBusy || Searching || !Breadcrumbs.Contains(folder))
            return;

        if (TreeFolder == folder)
            SelectCurrentFolder();
        else
            TreeFolder = folder;
    }

    [ObservableProperty] private CatalogFolder? catalogRoot;
    [ObservableProperty] private CatalogFolder? treeFolder;
    [ObservableProperty] private CatalogFolder? selectedChild;
    [ObservableProperty] private string? folderMessage;
    [ObservableProperty] private string? objectName;
    [ObservableProperty] private string? objectError;
    [ObservableProperty] private string? objectEditorLabel;
    [ObservableProperty] private string? objectSaveLabel;
    public bool Searching => Search.Searching;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WarehouseActionsEnabled), nameof(FolderActionsEnabled))]
    private bool warehouseBusy;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WarehouseActionsEnabled))]
    private bool catalogBusy;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WarehouseActionsEnabled))]
    [NotifyPropertyChangedFor(nameof(Renaming), nameof(Creating))]
    private bool objectEditing;

    public bool Renaming => ObjectEditing && renamingObject;
    public bool Creating => ObjectEditing && !renamingObject;

    [ObservableProperty] private bool savingObject;

    public bool WarehouseActionsEnabled => !WarehouseBusy && !CatalogBusy && !Card.CardEditing && !ObjectEditing;
    public bool FolderActionsEnabled => !WarehouseBusy && !Card.CardEditing && !Searching;
    public bool HasCatalog => CatalogRoot is not null;
    public IReadOnlyList<CatalogFolder> Children => TreeFolder?.Children ?? [];
    public bool IsFolderEmpty => Children.Count == 0 && TreeFolder?.ReadError is null;
    private CatalogFolder? SelectedFolder =>
        SelectedChild is { } child && Children.Contains(child) ? child : TreeFolder;
    internal CatalogFolder? SelectedObject => Renaming ? editingObject :
        selectionCleared || SelectedFolder == CatalogRoot ? null : SelectedFolder;
    public string? FolderPath => RelativePath(SelectedFolder);
    public bool BrowserCardVisible => Card.CardVisible && !Searching;
    internal bool CanMoveObjects => HasCatalog && WarehouseActionsEnabled && !Searching;
    internal string? RelativePath(CatalogFolder? folder) =>
        folder is null || warehousePath is null ? null : Path.GetRelativePath(warehousePath, folder.Path);

    partial void OnCatalogRootChanged(CatalogFolder? value) => OnPropertyChanged(nameof(HasCatalog));

    partial void OnTreeFolderChanged(CatalogFolder? value)
    {
        SelectedChild = null;
        selectionCleared = false;
        OnPropertyChanged(nameof(Children));
        OnPropertyChanged(nameof(IsFolderEmpty));
        RefreshSelection();
    }

    partial void OnSelectedChildChanged(CatalogFolder? value)
    {
        selectionCleared = value is null;
        RefreshSelection();
    }

    internal void ClearSelection()
    {
        SelectedChild = null;
        selectionCleared = true;
        RefreshSelection();
    }

    internal void SelectCurrentFolder()
    {
        SelectedChild = null;
        selectionCleared = false;
        RefreshSelection();
    }

    private void RefreshSelection()
    {
        FolderMessage = SelectedFolder?.ReadError;
        OnPropertyChanged(nameof(FolderPath));
        OnPropertyChanged(nameof(Breadcrumbs));
        BeginRenameObjectCommand.NotifyCanExecuteChanged();
        RefreshCard();
    }

    internal void RefreshCard()
    {
        Card.Refresh();
        OnPropertyChanged(nameof(BrowserCardVisible));
    }

    internal async Task MoveObject(CatalogFolder source, CatalogFolder target)
    {
        if (!CanMoveObjects || warehousePath is not { } root)
            return;

        CatalogBusy = true;
        FolderMessage = null;
        try
        {
            var (path, catalog) = await Task.Run(() =>
            {
                string path = Warehouse.MoveObject(root, source.Path, target.Path);
                return (path, Warehouse.ReadCatalog(root));
            });
            ShowWarehouse(root, catalog, path);
        }
        catch (Exception error) when (Warehouse.IsStorageError(error))
        {
            FolderMessage = $"Не удалось переместить «{RelativePath(source)}» в «{RelativePath(target)}». {error.Message}";
        }
        finally
        {
            CatalogBusy = false;
        }
    }

    internal void ShowWarehouse(string path, CatalogFolder catalog, string? selectedPath = null)
    {
        Search.ClearSearch();
        if (warehousePath != path)
            ExpandedPaths.Clear();
        parents.Clear();
        var pending = new Stack<CatalogFolder>();
        pending.Push(catalog);
        var selected = catalog;
        while (pending.TryPop(out var folder))
        {
            if (folder.Path == selectedPath)
                selected = folder;
            foreach (var child in folder.Children)
            {
                parents.Add(child, folder);
                pending.Push(child);
            }
        }

        warehousePath = path;
        CatalogRoot = catalog;
        TreeFolder = selected;
        if (selectedPath is not null && ReferenceEquals(selected, catalog))
            FolderMessage = "Изменение сохранено. Папка недоступна в дереве. Откройте склад заново.";
    }

    private bool CanOpenSearchResult() => Search.SelectedSearchResult is not null;

    [RelayCommand(CanExecute = nameof(CanOpenSearchResult))]
    private void OpenSearchResult()
    {
        if (!Searching || !WarehouseActionsEnabled || Search.SelectedSearchResult is not { } result ||
            !Search.SearchResults.Contains(result))
            return;

        Search.ClearSearch();
        // Повторный выбор уведомляет окно даже при вручную скрытой карточке той же папки.
        if (TreeFolder == result.Folder)
            SelectCurrentFolder();
        else
            TreeFolder = result.Folder;
    }

    [RelayCommand]
    private void OpenChild()
    {
        if (!Creating && !CatalogBusy && SelectedChild is { } child && Children.Contains(child))
            TreeFolder = child;
    }

    [RelayCommand]
    private void BeginCreateObject()
    {
        if (!WarehouseActionsEnabled)
            return;
        if (Searching)
            Search.ClearSearch();
        BeginObjectEdit(rename: false);
    }

    private bool CanBeginRenameObject() => SelectedObject is not null;

    [RelayCommand(CanExecute = nameof(CanBeginRenameObject))]
    private void BeginRenameObject() => BeginObjectEdit(rename: true);

    private void BeginObjectEdit(bool rename)
    {
        if (!WarehouseActionsEnabled || Searching || SelectedFolder is not { } folder ||
            (rename && !CanBeginRenameObject()))
            return;

        editingObject = folder;
        renamingObject = rename;
        ObjectEditorLabel = rename ? "Новое имя объекта" : $"Создать объект в «{RelativePath(folder)}»";
        ObjectName = rename ? folder.Name : string.Empty;
        ObjectSaveLabel = rename ? "Переименовать" : "Создать";
        FolderMessage = folder.ReadError;
        ObjectError = string.Empty;
        ObjectEditing = true;
        if (rename)
            RefreshCard();
    }

    [RelayCommand]
    private void CancelObject()
    {
        if (!SavingObject)
            EndObjectEdit();
    }

    private void EndObjectEdit()
    {
        ObjectEditing = false;
        editingObject = null;
        RefreshSelection();
    }

    [RelayCommand]
    private async Task SaveObject()
    {
        if (!ObjectEditing || SavingObject || warehousePath is not { } root || editingObject is not { } folder)
            return;

        string name = ObjectName ?? string.Empty;
        bool rename = renamingObject;
        if (rename && name == folder.Name)
        {
            EndObjectEdit();
            return;
        }

        SavingObject = true;
        ObjectError = string.Empty;
        try
        {
            var (path, catalog) = await Task.Run(() =>
            {
                string path = Warehouse.ChangeObject(root, folder.Path, name, rename);
                return (path, Warehouse.ReadCatalog(root));
            });
            var current = SelectedFolder;
            bool cleared = selectionCleared;
            bool followSelection = rename && (current != folder || cleared);
            string? destination = followSelection ? current?.Path : path;
            if (followSelection && destination is not null &&
                (destination == folder.Path || destination.StartsWith(folder.Path + Path.DirectorySeparatorChar, StringComparison.Ordinal)))
                destination = path + destination[folder.Path.Length..];
            ShowWarehouse(root, catalog, destination);
            if (followSelection && cleared)
                ClearSelection();
            EndObjectEdit();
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

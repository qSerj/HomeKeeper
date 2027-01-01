using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace HomeKeeper.UI;

internal sealed partial class CardViewModel(BrowserViewModel browser) : ObservableObject
{
    private CatalogFolder? editingCard;
    private CatalogFolder? Folder => editingCard ?? browser.SelectedObject;

    [ObservableProperty] private string? cardError;
    [ObservableProperty] private string? description;
    [ObservableProperty] private bool cardEditing;
    [ObservableProperty] private bool savingCard;
    [ObservableProperty] private string? selectedPhoto;

    public string? Name => Folder?.Name;
    public string? CardPath => browser.RelativePath(Folder);
    public bool CardVisible => Folder is not null;
    internal (string Root, string Folder)? PhotoLocation =>
        browser.WarehousePath is { } root && Folder is { } folder ? (root, folder.Path) : null;
    public string CardText => Folder?.CardError ??
        (Folder?.Card?.Description is { Length: > 0 } value ? value : "Добавить описание…");

    internal void Refresh()
    {
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(CardPath));
        OnPropertyChanged(nameof(CardText));
        OnPropertyChanged(nameof(CardVisible));
    }

    partial void OnCardEditingChanged(bool value) => browser.RefreshActions();

    [RelayCommand]
    private void BeginCardEdit()
    {
        if (!browser.WarehouseActionsEnabled || browser.Searching ||
            !CardVisible || Folder is not { Card: { } card } folder)
            return;

        editingCard = folder;
        CardError = string.Empty;
        Description = card.Description;
        CardEditing = true;
        browser.RefreshCard();
    }

    private void EndCardEdit()
    {
        editingCard = null;
        CardEditing = false;
        browser.RefreshCard();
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
        if (SavingCard || editingCard is not { Card: { } card } folder || browser.WarehousePath is not { } root)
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
}

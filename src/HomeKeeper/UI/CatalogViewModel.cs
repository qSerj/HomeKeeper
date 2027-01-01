using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace HomeKeeper.UI;

internal sealed partial class CatalogViewModel : ObservableObject
{
    [ObservableProperty] private bool tiles = true;

    [RelayCommand]
    private void ShowTiles() => Tiles = true;

    [RelayCommand]
    private void ShowList() => Tiles = false;
}

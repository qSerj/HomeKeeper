using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Dock.Model.Controls;

namespace HomeKeeper.UI;

public partial class MainWindow : Window
{
    private readonly MainWindowViewModel viewModel;
    private readonly WorkspaceFactory panels = new();
    private readonly Dictionary<CatalogFolder, TreeViewItem> folderItems = [];
    private bool updatingTree;

    public MainWindow()
    {
        viewModel = new MainWindowViewModel(PickWarehouseFolder);
        InitializeComponent();
        // Панели сохраняют свои элементы и привязки при смене окна.
        PanelViews.Children.Clear();
        panels.Tree.Context = new Border { Child = FolderTree };
        panels.Catalog.Context = new Border { Child = CatalogView };
        panels.Card.Context = new Border { Child = CardView };
        CatalogPanel.PropertyChanged += (_, e) =>
        {
            if (e.Property == IsEffectivelyEnabledProperty || e.Property == IsVisibleProperty ||
                e.Property == IsHitTestVisibleProperty)
                UpdatePanelAccess();
        };
        UpdatePanelAccess();
        FolderTree.DataContext = CatalogView.DataContext = CardView.DataContext = viewModel;
        Workspace.Layout = panels.CreateLayout();
        DataContext = viewModel;
        viewModel.PropertyChanged += UpdateView;
        viewModel.Reception.PropertyChanged += UpdateView;
        viewModel.Catalog.PropertyChanged += (_, _) => RevealSelection();
        viewModel.Browser.PropertyChanged += UpdateView;
        viewModel.Browser.Card.PropertyChanged += UpdateView;
        NameEditor.AddHandler(KeyDownEvent, HandleObjectEditorKey, RoutingStrategies.Tunnel);
        FolderTree.AddHandler(TappedEvent, ReselectTreeFolder, RoutingStrategies.Bubble, true);
        foreach (var list in new[] { FolderList, FolderTiles })
            list.AddHandler(TappedEvent, SelectCatalogItem, RoutingStrategies.Bubble, true);
        Opened += async (_, _) => await viewModel.RestoreWarehouse();
        Closing += FinishCardBeforeClosing;
        Closed += (_, _) =>
        {
            if (Workspace.Layout is IRootDock root)
                root.ExitWindows.Execute(null);
            ClearPhotos();
            foreach (var image in covers.Keys.ToArray())
                ReleaseCover(image);
        };
        CardEditor.AddHandler(KeyDownEvent, HandleCardEditorKey, RoutingStrategies.Tunnel);
        InitializeFolderDrag();
    }

    private void UpdatePanelAccess()
    {
        // Плавающие панели не наследуют блокировку главного окна.
        bool enabled = CatalogPanel.IsEffectivelyEnabled && CatalogPanel.IsVisible && !viewModel.Reception.ReceptionVisible &&
            CatalogPanel.IsHitTestVisible && !viewModel.Browser.Searching;
        ((Border)panels.Tree.Context!).IsEnabled = enabled;
        ((Border)panels.Card.Context!).IsEnabled = enabled;
    }

    private void ShowTreePanel(object? sender, RoutedEventArgs args) => panels.ShowPanel(panels.Tree);

    private void ShowCardPanel(object? sender, RoutedEventArgs args) => panels.ShowPanel(panels.Card);

    private async Task<string?> PickWarehouseFolder(bool create)
    {
        var selection = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = create ? "Выберите пустую папку для склада" : "Выберите папку склада",
            AllowMultiple = false
        });
        if (selection.Count == 0)
            return null;

        using var folder = selection[0];
        return folder.TryGetLocalPath()
            ?? throw new InvalidDataException("Выберите папку в файловой системе Windows.");
    }

    private void UpdateView(object? sender, PropertyChangedEventArgs args)
    {
        switch (args.PropertyName)
        {
            case nameof(ReceptionViewModel.ReceptionVisible):
            case nameof(BrowserViewModel.Searching):
                UpdatePanelAccess();
                break;
            case nameof(CardViewModel.CardVisible):
                if (viewModel.Browser.Card.CardVisible)
                    panels.ShowPanel(panels.Card);
                else if (panels.Card.Owner is IToolDock)
                    panels.HideDockable(panels.Card);
                break;
            case nameof(BrowserViewModel.FolderPath) when EditingCard && !SavingCard:
                bool rename = viewModel.Browser.Renaming;
                Dispatcher.UIThread.Post(async () =>
                {
                    if (rename == viewModel.Browser.Renaming)
                        await SaveCardIfNeeded();
                });
                break;
            case nameof(CardViewModel.CardPath) when photoLocation != viewModel.Browser.Card.PhotoLocation:
                ShowPhotos();
                break;
            case nameof(BrowserViewModel.CatalogRoot):
                photoLocation = null;
                ClearPhotos();
                RenderTree();
                break;
            case nameof(BrowserViewModel.Breadcrumbs):
                RenderPath();
                break;
            case nameof(BrowserViewModel.TreeFolder):
                ShowTreeSelection();
                break;
            case nameof(CardViewModel.CardEditing) when viewModel.Browser.Card.CardEditing:
            case nameof(CardViewModel.SavingCard) when viewModel.Browser.Card.CardEditing && !viewModel.Browser.Card.SavingCard:
                Dispatcher.UIThread.Post(() =>
                {
                    if (viewModel.Browser.Card.CardEditing && !viewModel.Browser.Card.SavingCard)
                    {
                        panels.ShowPanel(panels.Card);
                        DescriptionSection.IsExpanded = true;
                        DescriptionInput.Focus();
                        DescriptionInput.BringIntoView();
                    }
                });
                break;
            case nameof(BrowserViewModel.ObjectEditing) when viewModel.Browser.ObjectEditing:
            case nameof(BrowserViewModel.SavingObject) when viewModel.Browser.ObjectEditing && !viewModel.Browser.SavingObject:
                Dispatcher.UIThread.Post(() =>
                {
                    if (viewModel.Browser.ObjectEditing && !viewModel.Browser.SavingObject)
                    {
                        if (viewModel.Browser.Renaming)
                            panels.ShowPanel(panels.Card);
                        var input = viewModel.Browser.Renaming ? InlineName : ObjectName;
                        input.Focus();
                        input.BringIntoView();
                        if (args.PropertyName == nameof(BrowserViewModel.ObjectEditing))
                            input.SelectAll();
                    }
                });
                break;
        }
    }

    private void SelectCatalogItem(object? sender, TappedEventArgs args)
    {
        if (args.Source is not Avalonia.Visual source ||
            source.FindAncestorOfType<Avalonia.Controls.Primitives.ScrollBar>() is not null)
            return;

        if (source is ListBoxItem || source.FindAncestorOfType<ListBoxItem>() is not null)
        {
            if (viewModel.Browser.SelectedChild is not null)
                panels.ShowPanel(panels.Card);
        }
        else
            viewModel.Browser.ClearSelection();
    }

    private void ReselectTreeFolder(object? sender, TappedEventArgs args)
    {
        if (args.Source is Avalonia.Visual source &&
            (source as TreeViewItem ?? source.FindAncestorOfType<TreeViewItem>()) is { Tag: CatalogFolder folder } &&
            folder == viewModel.Browser.TreeFolder)
            viewModel.Browser.SelectCurrentFolder();
    }

    private async void BeginRename(object? sender, TappedEventArgs args)
    {
        await SaveCardIfNeeded();
        viewModel.Browser.BeginRenameObjectCommand.Execute(null);
    }

    private void OpenChild(object? sender, TappedEventArgs args)
    {
        if (args.Source is Avalonia.Visual source &&
            (source is ListBoxItem || source.FindAncestorOfType<ListBoxItem>() is not null))
            viewModel.Browser.OpenChildCommand.Execute(null);
    }

    private void OpenSearchResult(object? sender, TappedEventArgs args)
    {
        if (args.Source is Avalonia.Visual source &&
            (source is ListBoxItem || source.FindAncestorOfType<ListBoxItem>() is not null))
            viewModel.Browser.OpenSearchResultCommand.Execute(null);
    }

    private void HandleSearchKey(object? sender, KeyEventArgs args)
    {
        if (args.Key == Key.Enter)
        {
            args.Handled = true;
            viewModel.Browser.Search.SearchCommand.Execute(null);
        }
        else if (args.Key == Key.Escape && viewModel.Browser.Searching)
        {
            args.Handled = true;
            viewModel.Browser.Search.ClearSearchCommand.Execute(null);
        }
    }

    private void HandleResultsKey(object? sender, KeyEventArgs args)
    {
        if (args.Key == Key.Enter && viewModel.Browser.OpenSearchResultCommand.CanExecute(null))
        {
            args.Handled = true;
            viewModel.Browser.OpenSearchResultCommand.Execute(null);
        }
        else if (args.Key == Key.Escape)
        {
            args.Handled = true;
            viewModel.Browser.Search.ClearSearchCommand.Execute(null);
            SearchInput.Focus();
        }
    }

    private async void BeginCardEdit(object? sender, TappedEventArgs args)
    {
        await SaveCardIfNeeded();
        viewModel.Browser.Card.BeginCardEditCommand.Execute(null);
    }

    private async void HandleCardEditorKey(object? sender, KeyEventArgs args)
    {
        if (viewModel.Browser.Card.SavingCard || !viewModel.Browser.Card.CardEditing)
            return;

        if (args.Key == Key.Escape)
        {
            args.Handled = true;
            viewModel.Browser.Card.CancelCardCommand.Execute(null);
        }
        else if (args.Key == Key.Enter && args.KeyModifiers == KeyModifiers.Control)
        {
            args.Handled = true;
            await viewModel.Browser.Card.SaveCardCommand.ExecuteAsync(null);
        }
    }

    private void CardEditorLostFocus(object? sender, FocusChangedEventArgs args)
    {
        if (!EditingCard || SavingCard)
            return;

        Dispatcher.UIThread.Post(async () =>
        {
            if ((sender == NameEditor) != viewModel.Browser.Renaming)
                return;
            var focus = TopLevel.GetTopLevel(CardView)?.FocusManager?.GetFocusedElement();
            if (focus is Control control && (FolderTree.IsVisualAncestorOf(control) ||
                CatalogView.IsVisualAncestorOf(control) || WarehousePanel.IsVisualAncestorOf(control) ||
                control == FolderTree || control == FolderList || control == FolderTiles ||
                (CardView.IsVisualAncestorOf(control) && !NameEditor.IsVisualAncestorOf(control) &&
                 !CardEditor.IsVisualAncestorOf(control))))
                await SaveCardIfNeeded();
        });
    }

    private bool EditingCard => viewModel.Browser.Card.CardEditing || viewModel.Browser.Renaming;
    private bool SavingCard => viewModel.Browser.Card.SavingCard || viewModel.Browser.SavingObject;

    private async Task SaveCardIfNeeded()
    {
        if (!EditingCard || SavingCard)
            return;
        var command = viewModel.Browser.Renaming
            ? viewModel.Browser.SaveObjectCommand
            : viewModel.Browser.Card.SaveCardCommand;
        if (command.CanExecute(null))
            await command.ExecuteAsync(null);
    }

    private void FinishCardBeforeClosing(object? sender, WindowClosingEventArgs args)
    {
        if (addingPhotos || viewModel.Reception.ReceptionBusy || SavingCard || viewModel.Browser.Creating)
        {
            args.Cancel = true;
            return;
        }

        if (!EditingCard)
        {
            if (viewModel.Reception.Receiving)
            {
                args.Cancel = true;
                Dispatcher.UIThread.Post(async () =>
                {
                    WindowContent.IsEnabled = false;
                    await viewModel.Reception.StopReception();
                    Close();
                });
            }
            return;
        }

        args.Cancel = true;
        Dispatcher.UIThread.Post(async () =>
        {
            await SaveCardIfNeeded();
            if (!EditingCard)
                Close();
        });
    }

    private async void HandleObjectEditorKey(object? sender, KeyEventArgs args)
    {
        if (viewModel.Browser.SavingObject)
            return;

        if (args.Key == Key.Escape)
        {
            args.Handled = true;
            viewModel.Browser.CancelObjectCommand.Execute(null);
        }
        else if (args.Key == Key.Enter && (ObjectName.IsFocused || InlineName.IsFocused))
        {
            args.Handled = true;
            await viewModel.Browser.SaveObjectCommand.ExecuteAsync(null);
        }
    }
}

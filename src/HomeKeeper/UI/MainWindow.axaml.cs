using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace HomeKeeper.UI;

public partial class MainWindow : Window
{
    private readonly MainWindowViewModel viewModel;
    private readonly Dictionary<CatalogFolder, TreeViewItem> folderItems = [];
    private bool updatingTree;

    public MainWindow()
    {
        viewModel = new MainWindowViewModel(PickWarehouseFolder);
        InitializeComponent();
        DataContext = viewModel;
        viewModel.PropertyChanged += UpdateView;
        Opened += async (_, _) => await viewModel.RestoreWarehouse();
        Closing += FinishCardBeforeClosing;
        Closed += (_, _) => ClearPhotos();
        CardEditor.AddHandler(KeyDownEvent, HandleCardEditorKey, RoutingStrategies.Tunnel);
    }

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
            case nameof(MainWindowViewModel.CardPath) when photoLocation != viewModel.PhotoLocation:
                ShowPhotos();
                break;
            case nameof(MainWindowViewModel.CatalogRoot):
                photoLocation = null;
                ClearPhotos();
                RenderTree();
                break;
            case nameof(MainWindowViewModel.TreeFolder):
                ShowTreeSelection();
                break;
            case nameof(MainWindowViewModel.CardEditing) when viewModel.CardEditing:
            case nameof(MainWindowViewModel.SavingCard) when viewModel.CardEditing && !viewModel.SavingCard:
                Dispatcher.UIThread.Post(() =>
                {
                    if (viewModel.CardEditing && !viewModel.SavingCard)
                        DescriptionInput.Focus();
                });
                break;
            case nameof(MainWindowViewModel.ObjectEditing) when viewModel.ObjectEditing:
                Dispatcher.UIThread.Post(() =>
                {
                    if (viewModel.ObjectEditing && !viewModel.SavingObject)
                    {
                        ObjectName.Focus();
                        ObjectName.SelectAll();
                    }
                });
                break;
            case nameof(MainWindowViewModel.SavingObject) when viewModel.ObjectEditing && !viewModel.SavingObject:
                Dispatcher.UIThread.Post(() =>
                {
                    if (viewModel.ObjectEditing && !viewModel.SavingObject)
                        ObjectName.Focus();
                });
                break;
        }
    }

    private void RenderTree()
    {
        updatingTree = true;
        try
        {
            FolderTree.Items.Clear();
            folderItems.Clear();
            if (viewModel.CatalogRoot is not { } root)
                return;

            var rootItem = new TreeViewItem { Header = "Объекты", Tag = root, IsExpanded = true };
            folderItems.Add(root, rootItem);
            var pending = new Stack<CatalogFolder>();
            pending.Push(root);
            while (pending.TryPop(out var folder))
            {
                foreach (var child in folder.Children)
                {
                    var item = new TreeViewItem { Header = child.Name, Tag = child };
                    folderItems[folder].Items.Add(item);
                    folderItems.Add(child, item);
                    pending.Push(child);
                }
            }

            FolderTree.Items.Add(rootItem);
        }
        finally
        {
            updatingTree = false;
        }
    }

    private void ShowTreeSelection()
    {
        if (viewModel.TreeFolder is not { } selected || !folderItems.TryGetValue(selected, out var item))
            return;

        foreach (var (folder, ancestor) in folderItems)
        {
            if (selected.Path.StartsWith(folder.Path + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                ancestor.IsExpanded = true;
        }

        FolderTree.SelectedItem = item;
    }

    private void SelectFolder(object? sender, SelectionChangedEventArgs args)
    {
        if (!updatingTree && FolderTree.SelectedItem is TreeViewItem { Tag: CatalogFolder folder })
            viewModel.TreeFolder = folder;
    }

    private void OpenChild(object? sender, TappedEventArgs args)
    {
        if (args.Source is Avalonia.Visual source &&
            (source is ListBoxItem || source.FindAncestorOfType<ListBoxItem>() is not null))
            viewModel.OpenChildCommand.Execute(null);
    }

    private void BeginCardEdit(object? sender, TappedEventArgs args) =>
        viewModel.BeginCardEditCommand.Execute(null);

    private async void HandleCardEditorKey(object? sender, KeyEventArgs args)
    {
        if (viewModel.SavingCard || !viewModel.CardEditing)
            return;

        if (args.Key == Key.Escape)
        {
            args.Handled = true;
            viewModel.CancelCardCommand.Execute(null);
        }
        else if (args.Key == Key.Enter && args.KeyModifiers == KeyModifiers.Control)
        {
            args.Handled = true;
            await viewModel.SaveCardCommand.ExecuteAsync(null);
        }
    }

    private void CardEditorLostFocus(object? sender, FocusChangedEventArgs args)
    {
        if (viewModel.SavingCard || !viewModel.CardEditing)
            return;

        Dispatcher.UIThread.Post(async () =>
        {
            if (!CardEditor.IsKeyboardFocusWithin && viewModel.SaveCardCommand.CanExecute(null))
                await viewModel.SaveCardCommand.ExecuteAsync(null);
        });
    }

    private void FinishCardBeforeClosing(object? sender, WindowClosingEventArgs args)
    {
        if (addingPhotos)
        {
            args.Cancel = true;
            return;
        }

        if (!viewModel.CardEditing)
            return;

        args.Cancel = true;
        if (viewModel.SavingCard)
            return;

        Dispatcher.UIThread.Post(async () =>
        {
            if (viewModel.SaveCardCommand.CanExecute(null))
                await viewModel.SaveCardCommand.ExecuteAsync(null);
            if (!viewModel.CardEditing)
                Close();
        });
    }

    private async void HandleObjectEditorKey(object? sender, KeyEventArgs args)
    {
        if (viewModel.SavingObject)
            return;

        if (args.Key == Key.Escape)
        {
            args.Handled = true;
            viewModel.CancelObjectCommand.Execute(null);
        }
        else if (args.Key == Key.Enter && ObjectName.IsFocused)
        {
            args.Handled = true;
            await viewModel.SaveObjectCommand.ExecuteAsync(null);
        }
    }
}

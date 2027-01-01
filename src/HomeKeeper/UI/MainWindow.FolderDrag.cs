using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace HomeKeeper.UI;

public partial class MainWindow
{
    private static readonly DataFormat<string> FolderDragFormat =
        DataFormat.CreateStringApplicationFormat("homekeeper-folder");
    private (CatalogFolder Folder, PointerPressedEventArgs Press, Point Position)? pendingFolderDrag;
    private CatalogFolder? draggedFolder;

    private void InitializeFolderDrag()
    {
        foreach (var source in new Control[] { FolderTree, FolderList, FolderTiles })
        {
            source.AddHandler(PointerPressedEvent, PickDragSource, RoutingStrategies.Tunnel);
            source.AddHandler(PointerMovedEvent, StartFolderDrag, RoutingStrategies.Tunnel);
            source.AddHandler(PointerReleasedEvent, (_, _) => pendingFolderDrag = null, RoutingStrategies.Tunnel);
        }
        DragDrop.SetAllowDrop(FolderTree, true);
        DragDrop.AddDragOverHandler(FolderTree, PreviewFolderDrop);
        DragDrop.AddDropHandler(FolderTree, DropFolder);
    }

    private static TreeViewItem CreateFolderItem(CatalogFolder folder, string title) => new()
    {
        Header = new StackPanel
        {
            Orientation = Avalonia.Layout.Orientation.Horizontal,
            Children =
            {
                new PathIcon { Classes = { "folder" } },
                new TextBlock { Text = title, Tag = folder }
            }
        },
        Tag = folder
    };

    private void PickDragSource(object? sender, PointerPressedEventArgs args)
    {
        pendingFolderDrag = null;
        if (draggedFolder is not null || !viewModel.Browser.CanMoveObjects || addingPhotos ||
            args.Pointer.Type != PointerType.Mouse || args.ClickCount != 1 ||
            args.GetCurrentPoint((Control)sender!).Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed)
        {
            return;
        }

        CatalogFolder? folder = (args.Source as TextBlock)?.Tag as CatalogFolder;
        if (folder is null && args.Source is Visual visual)
        {
            var row = visual as ListBoxItem ?? visual.FindAncestorOfType<ListBoxItem>();
            if (row is { Content: CatalogFolder child } && sender is ListBox list && list.IsVisualAncestorOf(row))
                folder = child;
        }

        if (folder is not null && !ReferenceEquals(folder, viewModel.Browser.CatalogRoot))
            pendingFolderDrag = (folder, args, args.GetPosition((Control)sender!));
    }

    private async void StartFolderDrag(object? sender, PointerEventArgs args)
    {
        if (pendingFolderDrag is not { } pending || args.Pointer != pending.Press.Pointer)
            return;

        if (!args.GetCurrentPoint((Control)sender!).Properties.IsLeftButtonPressed ||
            !viewModel.Browser.CanMoveObjects || addingPhotos || !folderItems.ContainsKey(pending.Folder))
        {
            pendingFolderDrag = null;
            return;
        }

        Vector distance = args.GetPosition((Control)sender!) - pending.Position;
        if (Math.Abs(distance.X) < 4 && Math.Abs(distance.Y) < 4)
            return;

        pendingFolderDrag = null;
        draggedFolder = pending.Folder;
        args.Handled = true;
        try
        {
            var data = new DataTransfer();
            data.Add(DataTransferItem.Create(FolderDragFormat, "folder"));
            await DragDrop.DoDragDropAsync(pending.Press, data, DragDropEffects.Move);
        }
        finally
        {
            draggedFolder = null;
        }
    }

    private CatalogFolder? GetDropTarget(DragEventArgs args) =>
        viewModel.Browser.CanMoveObjects && !addingPhotos && draggedFolder is { } source &&
        folderItems.ContainsKey(source) && args.DataTransfer.Formats.Contains(FolderDragFormat) &&
        args.Source is TextBlock { Tag: CatalogFolder target } && folderItems.ContainsKey(target)
            ? target
            : null;

    private void PreviewFolderDrop(object? sender, DragEventArgs args)
    {
        args.DragEffects = GetDropTarget(args) is null ? DragDropEffects.None : DragDropEffects.Move;
        args.Handled = true;
    }

    private async void DropFolder(object? sender, DragEventArgs args)
    {
        var target = GetDropTarget(args);
        args.Handled = true;
        args.DragEffects = target is null ? DragDropEffects.None : DragDropEffects.Move;
        if (target is not null && draggedFolder is { } source)
            await viewModel.Browser.MoveObject(source, target);
    }
}

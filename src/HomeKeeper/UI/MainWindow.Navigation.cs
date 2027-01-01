using Avalonia.Controls;
using Avalonia.Threading;

namespace HomeKeeper.UI;

public partial class MainWindow
{
    private void RenderPath()
    {
        PathButtons.Children.Clear();
        foreach (var folder in viewModel.Browser.Breadcrumbs)
        {
            if (PathButtons.Children.Count > 0)
                PathButtons.Children.Add(new TextBlock
                {
                    Text = "›", Classes = { "muted" }, VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center
                });

            var name = folder == viewModel.Browser.CatalogRoot ? "Объекты" : folder.Name;
            var button = new Button
            {
                Classes = { "icon" }, Command = viewModel.Browser.NavigateCommand, CommandParameter = folder,
                Content = new TextBlock { Text = name, MaxWidth = 210, TextTrimming = Avalonia.Media.TextTrimming.CharacterEllipsis }
            };
            Avalonia.Automation.AutomationProperties.SetName(button, name);
            ToolTip.SetTip(button, name);
            button.GotFocus += (_, _) => button.BringIntoView();
            PathButtons.Children.Add(button);
        }
        Dispatcher.UIThread.Post(() => PathButtons.Children.LastOrDefault()?.BringIntoView(), DispatcherPriority.Loaded);
    }

    private void RenderTree()
    {
        updatingTree = true;
        try
        {
            var expanded = viewModel.Browser.ExpandedPaths;
            FolderTree.Items.Clear();
            folderItems.Clear();
            if (viewModel.Browser.CatalogRoot is not { } root)
                return;

            var rootItem = CreateFolderItem(root, "Объекты");
            rootItem.IsExpanded = true;
            folderItems.Add(root, rootItem);
            var pending = new Stack<CatalogFolder>();
            pending.Push(root);
            while (pending.TryPop(out var folder))
            {
                foreach (var child in folder.Children)
                {
                    var item = CreateFolderItem(child, child.Name);
                    item.IsExpanded = expanded.Contains(child.Path);
                    item.PropertyChanged += (_, change) =>
                    {
                        if (change.Property != TreeViewItem.IsExpandedProperty || updatingTree)
                            return;
                        if (item.IsExpanded)
                            expanded.Add(child.Path);
                        else
                            expanded.Remove(child.Path);
                    };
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
        if (viewModel.Browser.TreeFolder is not { } selected || !folderItems.TryGetValue(selected, out var item))
            return;

        foreach (var (folder, ancestor) in folderItems)
        {
            if (selected.Path.StartsWith(folder.Path + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                ancestor.IsExpanded = true;
        }

        FolderTree.SelectedItem = item;
        Dispatcher.UIThread.Post(() => item.BringIntoView(), DispatcherPriority.Loaded);
    }

    private void SelectFolder(object? sender, SelectionChangedEventArgs args)
    {
        if (!updatingTree && FolderTree.SelectedItem is TreeViewItem { Tag: CatalogFolder folder })
            viewModel.Browser.TreeFolder = folder;
    }
}

using HomeKeeper.UI;
using Xunit;

namespace HomeKeeper.Tests;

public sealed class NavigationTests
{
    [Fact]
    public void CatalogModesKeepSelectionInEachBranch()
    {
        var temporary = Directory.CreateTempSubdirectory("HomeKeeper-");
        try
        {
            string root = temporary.FullName;
            Warehouse.Create(root);
            string objects = Warehouse.ReadCatalog(root).Path;
            foreach (string branch in new[] { "Гараж", "Мастерская" })
                Directory.CreateDirectory(Path.Combine(objects, branch, "А3"));
            var shell = new MainWindowViewModel(_ => Task.FromResult<string?>(null));
            var browser = shell.Browser;
            browser.ShowWarehouse(root, Warehouse.ReadCatalog(root));
            Assert.True(shell.Catalog.Tiles);
            foreach (var branch in browser.Children)
            {
                browser.TreeFolder = branch;
                var box = Assert.Single(browser.Children);
                browser.SelectedChild = box;
                shell.Catalog.ShowListCommand.Execute(null);
                Assert.False(shell.Catalog.Tiles);
                Assert.Same(branch, browser.TreeFolder);
                Assert.Same(box, browser.SelectedChild);
                shell.Catalog.ShowTilesCommand.Execute(null);
                Assert.True(shell.Catalog.Tiles);
                Assert.Same(box, browser.SelectedChild);
                Assert.Equal(Path.GetRelativePath(root, box.Path), browser.FolderPath);
                browser.OpenChildCommand.Execute(null);
                Assert.Same(box, browser.TreeFolder);
                Assert.True(browser.IsFolderEmpty);
            }
        }
        finally
        {
            temporary.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task BreadcrumbsFollowSelectionAndMovesBetweenNamesakes()
    {
        var temporary = Directory.CreateTempSubdirectory("HomeKeeper-");
        try
        {
            string root = temporary.FullName;
            Warehouse.Create(root);
            string objects = Warehouse.ReadCatalog(root).Path;
            string garage = Directory.CreateDirectory(Path.Combine(objects, "Гараж", "А3")).FullName;
            string workshop = Directory.CreateDirectory(Path.Combine(objects, "Мастерская", "А3")).FullName;
            string drill = Directory.CreateDirectory(Path.Combine(workshop, "Сверло")).FullName;
            var shell = new MainWindowViewModel(_ => Task.FromResult<string?>(root), _ => { });
            await shell.OpenWarehouseCommand.ExecuteAsync(null);
            var browser = shell.Browser;

            browser.TreeFolder = browser.Children.Single(folder => folder.Name == "Мастерская").Children.Single();
            browser.SelectedChild = Assert.Single(browser.Children);
            shell.ToggleNavigationCommand.Execute(null);
            Assert.False(shell.NavigationExpanded);
            Assert.Equal(new[] { objects, Path.GetDirectoryName(workshop)!, workshop, drill },
                browser.Breadcrumbs.Select(folder => folder.Path));
            browser.NavigateCommand.Execute(browser.Breadcrumbs[^1]);
            Assert.Equal(drill, browser.TreeFolder!.Path);
            browser.NavigateCommand.Execute(browser.Breadcrumbs[^2]);
            Assert.Equal(workshop, browser.TreeFolder.Path);
            browser.SelectedChild = Assert.Single(browser.Children);
            browser.NavigateCommand.Execute(browser.TreeFolder);
            Assert.Null(browser.SelectedChild);
            browser.NavigateCommand.Execute(browser.Breadcrumbs[0]);
            browser.TreeFolder = browser.Children.Single(folder => folder.Name == "Гараж").Children.Single();
            var oldBox = browser.TreeFolder;
            browser.BeginCreateObjectCommand.Execute(null);
            browser.NavigateCommand.Execute(browser.CatalogRoot);
            Assert.Same(oldBox, browser.TreeFolder);
            browser.ObjectName = "Запас";
            await browser.SaveObjectCommand.ExecuteAsync(null);
            Assert.Equal(Path.Combine(garage, "Запас"), browser.TreeFolder.Path);
            browser.BeginRenameObjectCommand.Execute(null);
            browser.ObjectName = "Запчасти";
            await browser.SaveObjectCommand.ExecuteAsync(null);
            browser.NavigateCommand.Execute(oldBox);
            Assert.Equal(Path.Combine(garage, "Запчасти"), browser.TreeFolder.Path);

            var destination = browser.CatalogRoot!.Children.Single(folder => folder.Name == "Мастерская").Children.Single();
            await browser.MoveObject(browser.TreeFolder, destination);
            Assert.Equal(Path.Combine(workshop, "Запчасти"), browser.Breadcrumbs[^1].Path);
            Assert.Equal(workshop, browser.Breadcrumbs[^2].Path);
            browser.OpenCatalogRootCommand.Execute(null);
            Assert.Same(browser.CatalogRoot, Assert.Single(browser.Breadcrumbs));
            Assert.Empty(Warehouse.ReadCatalog(root).Children.Single(folder => folder.Name == "Гараж").Children.Single().Children);
            Assert.True(Directory.Exists(drill));
        }
        finally
        {
            temporary.Delete(recursive: true);
        }
    }
}

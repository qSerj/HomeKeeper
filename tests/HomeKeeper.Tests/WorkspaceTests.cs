using Dock.Model.Controls;
using Dock.Model.Mvvm.Controls;
using HomeKeeper.UI;
using Xunit;

namespace HomeKeeper.Tests;

public sealed class WorkspaceTests
{
    [Fact]
    public void PanelTemplatesAcceptMissingModelDuringSelectionChange()
    {
        Assert.Null(WorkspaceFactory.CreatePanelTemplate<Tool>().Build(null));
        Assert.Null(WorkspaceFactory.CreatePanelTemplate<Document>().Build(null));
    }

    [Fact]
    public void CatalogStaysInPlaceWhenBothToolsAreHidden()
    {
        var factory = new WorkspaceFactory();
        var root = factory.CreateLayout();
        var center = Assert.IsAssignableFrom<IDocumentDock>(factory.Catalog.Owner);
        Assert.False(factory.Catalog.CanClose);
        Assert.False(factory.Catalog.CanFloat);
        Assert.False(factory.Catalog.CanDrag);

        factory.CloseDockable(factory.Tree);

        Assert.Contains(factory.Tree, root.HiddenDockables!);
        Assert.Contains(factory.Card, root.HiddenDockables!);
        Assert.Same(center, factory.Catalog.Owner);
        Assert.Same(factory.Catalog, center.ActiveDockable);
        Assert.Same(root, factory.FindRoot(center));
    }

    [Fact]
    public void RestoringToolReusesItsViewAndGroupWithoutDuplicatingTabs()
    {
        var factory = new WorkspaceFactory();
        var view = new object();
        factory.Card.Context = view;
        var root = factory.CreateLayout();
        factory.ShowPanel(factory.Card);
        var group = Assert.IsAssignableFrom<IToolDock>(factory.Card.Owner);

        factory.CloseDockable(factory.Card);
        Assert.True(group.IsEmpty);
        factory.ShowPanel(factory.Card);
        factory.ShowPanel(factory.Card);

        Assert.Same(factory.Card, Assert.Single(group.VisibleDockables!));
        Assert.Same(factory.Card, group.ActiveDockable);
        Assert.Same(view, factory.Card.Context);
        Assert.DoesNotContain(factory.Card, root.HiddenDockables!);
    }
}

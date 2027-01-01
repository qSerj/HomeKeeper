using Avalonia.Controls.Templates;
using Dock.Avalonia.Controls;
using Dock.Model.Controls;
using Dock.Model.Core;
using Dock.Model.Mvvm;
using Dock.Model.Mvvm.Controls;

namespace HomeKeeper.UI;

internal sealed class WorkspaceFactory : Factory
{
    // При смене активной панели Dock может вызвать шаблон без модели.
    internal static IDataTemplate CreatePanelTemplate<T>() where T : class, IDockable =>
        new FuncDataTemplate<T>((panel, _) => panel?.Context as Avalonia.Controls.Control);

    internal Tool Tree { get; } = new() { Id = "Tree", Title = "Дерево объектов", CanDockAsDocument = false, CanPin = false };
    internal Tool Card { get; } = new() { Id = "Card", Title = "Карточка", CanDockAsDocument = false, CanPin = false };
    internal Document Catalog { get; } = new()
    {
        Id = "Catalog", Title = "Содержимое папки", CanClose = false, CanFloat = false, CanDrag = false
    };

    private readonly DocumentDock center = new()
    {
        Id = "Center", IsCollapsable = false, CanCloseLastDockable = false,
        CanClose = false, CanDrag = false, CanFloat = false, CanCreateDocument = false
    };

    public WorkspaceFactory()
    {
        HideToolsOnClose = true;
        HostWindowLocator = new Dictionary<string, Func<IHostWindow?>>
        {
            [nameof(IDockWindow)] = () => new HostWindow()
        };
    }

    private ToolDock Side(Tool tool, Alignment alignment, double proportion) => new()
    {
        Id = tool.Id + "Dock", Alignment = alignment, Proportion = proportion,
        ActiveDockable = tool, VisibleDockables = CreateList<IDockable>(tool)
    };

    public override IRootDock CreateLayout()
    {
        center.VisibleDockables = CreateList<IDockable>(Catalog);
        center.ActiveDockable = Catalog;
        var row = new ProportionalDock
        {
            Id = "Workspace", Orientation = Orientation.Horizontal,
            VisibleDockables = CreateList<IDockable>(
                Side(Tree, Alignment.Left, 0.24), new ProportionalDockSplitter(),
                center, new ProportionalDockSplitter(), Side(Card, Alignment.Right, 0.26))
        };
        var root = CreateRootDock();
        root.IsCollapsable = false;
        root.VisibleDockables = CreateList<IDockable>(row);
        root.ActiveDockable = root.DefaultDockable = row;
        InitLayout(root);
        HideDockable(Card);
        return root;
    }

    public override void HideDockable(IDockable dockable)
    {
        var owner = dockable.Owner as IToolDock;
        base.HideDockable(dockable);
        if (owner?.ActiveDockable == dockable)
            owner.ActiveDockable = owner.VisibleDockables?.FirstOrDefault();
    }

    internal void ShowPanel(Tool tool)
    {
        var root = FindRoot(tool);
        var main = FindRoot(center);
        // Закрытое плавающее окно уже не входит в компоновку главного окна.
        if (root is null || (root != main && root.Window?.Layout != root) ||
            (tool.OriginalOwner is IDock owner && FindRoot(owner) != root))
        {
            root?.HiddenDockables?.Remove(tool);
            tool.OriginalOwner = null;
            tool.Owner = null;
            var left = tool == Tree;
            var side = Side(tool, left ? Alignment.Left : Alignment.Right, left ? 0.24 : 0.26);
            SplitToDock(center, side, left ? DockOperation.Left : DockOperation.Right);
        }
        else
        {
            RestoreDockable(tool);
        }
        SetActiveDockable(tool);
    }
}

using Dependinator.Core.Parsing;
using Dependinator.UI.Diagrams;
using Dependinator.UI.Diagrams.Dependencies;
using Dependinator.UI.Diagrams.Interaction;
using Dependinator.UI.Diagrams.Tooltips;
using Dependinator.UI.Modeling.Models;
using Dependinator.UI.Shared;
using Dependinator.UI.Shared.Types;
using Node = Dependinator.UI.Modeling.Models.Node;

namespace Dependinator.UI.Tests.Diagrams.Tooltips;

// A click on a chip of a hover card: a node's "uses" and "used by" select the node and open its
// dependencies and references, "contains" goes to its children; a line's "source" and "target"
// and a stub's places go to that node, "show lines" selects the stub; the long press menu closes.
public class TooltipActionServiceTests
{
    readonly ModelMgr modelMgr = new(new StateMgr());
    readonly Mock<ISelectionService> selection = new();
    readonly Mock<IDependenciesService> dependencies = new();
    readonly Mock<INavigationService> navigation = new();
    readonly Mock<IContextMenuService> contextMenu = new();
    readonly Mock<IScreenService> screen = new();
    readonly Mock<IViewOptions> viewOptions = new();
    readonly Node node;

    public TooltipActionServiceTests()
    {
        using var model = modelMgr.UseModel();
        node = new Node("App", model.Root) { Boundary = new Rect(0, 0, 100, 100), Type = NodeType.Namespace };
        model.Root.AddChild(node);
        model.TryAddNode(node);

        // Selecting works: the node is the selection afterwards
        selection.Setup(s => s.SelectedId).Returns(PointerId.Empty);
        selection
            .Setup(s => s.Select(node.Id))
            .Callback(() => selection.Setup(s => s.SelectedId).Returns(PointerId.FromNode(node.Id)))
            .Returns(Task.CompletedTask);
    }

    Node AddChild(Node parent, string name, NodeType type)
    {
        using var model = modelMgr.UseModel();
        var child = new Node(name, parent) { Boundary = new Rect(0, 0, 100, 100), Type = type };
        parent.AddChild(child);
        model.TryAddNode(child);
        return child;
    }

    TooltipActionService NewService() =>
        new(
            selection.Object,
            dependencies.Object,
            navigation.Object,
            contextMenu.Object,
            screen.Object,
            viewOptions.Object,
            modelMgr
        );

    string ElementId => PointerId.FromNode(node.Id).ElementId;

    [Fact]
    public async Task RunAsync_ShouldSelectTheNodeAndShowItsDependencies_ForUses()
    {
        await NewService().RunAsync(TooltipAction.Uses, ElementId);

        contextMenu.Verify(c => c.Close());
        selection.Verify(s => s.Select(node.Id), Times.Once);
        dependencies.Verify(d => d.ShowDependencies(), Times.Once);
        dependencies.Verify(d => d.ShowReferences(), Times.Never);
    }

    [Fact]
    public async Task RunAsync_ShouldShowTheReferences_ForUsedBy_WithoutSelectingASelectedNodeAgain()
    {
        selection.Setup(s => s.SelectedId).Returns(PointerId.FromNode(node.Id));
        selection.Setup(s => s.SelectedNodeCount).Returns(1);

        await NewService().RunAsync(TooltipAction.UsedBy, ElementId);

        selection.Verify(s => s.Select(It.IsAny<NodeId>()), Times.Never);
        dependencies.Verify(d => d.ShowReferences(), Times.Once);
    }

    // An open container that fills the view cannot be selected: the view goes to it first.
    [Fact]
    public async Task RunAsync_ShouldGoToANodeThatCannotBeSelected_ThenSelectIt()
    {
        var isShown = false;
        navigation.Setup(n => n.ShowNodeAsync(node.Id)).Callback(() => isShown = true).Returns(Task.CompletedTask);
        selection
            .Setup(s => s.Select(node.Id))
            .Callback(() =>
            {
                if (isShown)
                    selection.Setup(s => s.SelectedId).Returns(PointerId.FromNode(node.Id));
            })
            .Returns(Task.CompletedTask);

        await NewService().RunAsync(TooltipAction.Uses, ElementId);

        selection.Verify(s => s.Select(node.Id), Times.Exactly(2));
        dependencies.Verify(d => d.ShowDependencies(), Times.Once);
    }

    [Fact]
    public async Task RunAsync_ShouldGoToTheChildren_ForContains()
    {
        Node child = AddChild(node, "App.Service", NodeType.ClassType);
        // Not a member row (a file's function), nor a hidden child (it would reveal all hidden nodes)
        AddChild(node, "App.Run", NodeType.FunctionMember);
        AddChild(node, "App.Hidden", NodeType.ClassType).UserVisibility = NodeVisibility.Hidden;

        await NewService().RunAsync(TooltipAction.Contains, ElementId);

        navigation.Verify(n => n.ShowNodesAsync(new[] { child.Id }), Times.Once);
        selection.Verify(s => s.Select(It.IsAny<NodeId>()), Times.Never);
    }

    // A type's members are rows of its card, with no place of their own to go to.
    [Fact]
    public async Task RunAsync_ShouldGoToTheTypeItself_ForItsMembers()
    {
        Node type = AddChild(node, "App.Service", NodeType.ClassType);
        AddChild(type, "App.Service.Run", NodeType.MethodMember);

        await NewService().RunAsync(TooltipAction.Contains, PointerId.FromNode(type.Id).ElementId);

        navigation.Verify(n => n.ShowNodeAsync(type.Id), Times.Once);
        navigation.Verify(n => n.ShowNodesAsync(It.IsAny<IReadOnlyList<NodeId>>()), Times.Never);
    }

    [Fact]
    public async Task RunAsync_ShouldGoToTheNode_ForGoTo()
    {
        await NewService().RunAsync(TooltipAction.GoTo, ElementId);

        contextMenu.Verify(c => c.Close());
        navigation.Verify(n => n.ShowNodeAsync(node.Id), Times.Once);
        selection.Verify(s => s.Select(It.IsAny<NodeId>()), Times.Never);
    }

    // A node hidden since its card was made is not gone to: that would reveal all hidden nodes.
    [Fact]
    public async Task RunAsync_ShouldNotGoToAHiddenNode_UnlessHiddenNodesAreRevealed()
    {
        using (var model = modelMgr.UseModel())
            node.SetUserVisibility(NodeVisibility.Hidden);

        await NewService().RunAsync(TooltipAction.GoTo, ElementId);
        navigation.Verify(n => n.ShowNodeAsync(It.IsAny<NodeId>()), Times.Never);

        viewOptions.SetupGet(o => o.RevealHiddenNodes).Returns(true);
        await NewService().RunAsync(TooltipAction.GoTo, ElementId);
        navigation.Verify(n => n.ShowNodeAsync(node.Id), Times.Once);
    }

    // As a click on the stub, in the middle of it (the line's toolbar is placed by the click).
    [Fact]
    public async Task RunAsync_ShouldSelectTheLineAtItsMiddle_ForShowLines()
    {
        var lineId = PointerId.FromLine(LineId.From("A", "B"));
        screen
            .Setup(s => s.GetBoundingRectangle(lineId.ElementId))
            .ReturnsAsync(
                new ElementBoundingRectangle
                {
                    X = 100,
                    Y = 200,
                    Width = 40,
                    Height = 10,
                }
            );

        await NewService().RunAsync(TooltipAction.ShowLines, lineId.ElementId);

        contextMenu.Verify(c => c.Close());
        dependencies.Verify(d => d.Clicked(lineId), Times.Once); // As a click does first
        selection.Verify(
            s => s.Select(lineId, It.Is<PointerEvent>(e => e.ClientX == 120 && e.ClientY == 205)),
            Times.Once
        );
    }

    [Fact]
    public async Task RunAsync_ShouldDoNothing_ForShowLinesOfALineNotOnScreen()
    {
        var lineId = PointerId.FromLine(LineId.From("A", "B"));
        screen.Setup(s => s.GetBoundingRectangle(lineId.ElementId)).ReturnsAsync(new Error("gone"));

        await NewService().RunAsync(TooltipAction.ShowLines, lineId.ElementId);
        await NewService().RunAsync(TooltipAction.ShowLines, ElementId); // A node is no line

        selection.Verify(s => s.Select(It.IsAny<PointerId>(), It.IsAny<PointerEvent>()), Times.Never);
    }

    [Fact]
    public async Task RunAsync_ShouldDoNothing_ForANodeThatIsGone()
    {
        var goneId = PointerId.FromNode(NodeId.FromName("Gone")).ElementId;

        await NewService().RunAsync(TooltipAction.Uses, goneId);
        await NewService().RunAsync(TooltipAction.Contains, goneId);
        await NewService().RunAsync(TooltipAction.GoTo, goneId);

        selection.Verify(s => s.Select(It.IsAny<NodeId>()), Times.Never);
        dependencies.Verify(d => d.ShowDependencies(), Times.Never);
        navigation.Verify(n => n.ShowNodeAsync(It.IsAny<NodeId>()), Times.Never);
    }
}

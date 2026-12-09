using Dependinator.UI.Diagrams.Dependencies;
using Dependinator.UI.Diagrams.Interaction;
using Dependinator.UI.Modeling.Models;

namespace Dependinator.UI.Diagrams.Tooltips;

// What the chips and names of a hover card do when clicked (TooltipService.LinkChip).
static class TooltipAction
{
    public const string Uses = "uses";
    public const string UsedBy = "usedby";
    public const string Contains = "contains";
    public const string GoTo = "goto";
    public const string ShowLines = "showlines";
}

// A click on a chip of a hover card, or of the card a long press shows with the context
// menu. A node's chips lead to what they count: "uses" and "used by" select the node and open
// its dependencies and references, as the node toolbar's buttons do, and "contains" (a type's
// "members") goes to the node's children, which opens it. A line's "source" and "target" and a
// stub's places go to that node, and a stub's "show lines" selects the stub, as a click on it
// does. Apart from TooltipService, which the context menu takes for its card: this one closes
// that menu.
interface ITooltipActionService
{
    // action: a TooltipAction; elementId: the hover group of the action's node ("<id>.n"), for
    // "show lines" of its line ("<id>.l").
    Task RunAsync(string action, string elementId);
}

[Scoped]
class TooltipActionService(
    ISelectionService selectionService,
    IDependenciesService dependenciesService,
    INavigationService navigationService,
    IContextMenuService contextMenuService,
    IScreenService screenService,
    IViewOptions viewOptions,
    IModelMgr modelMgr
) : ITooltipActionService
{
    public async Task RunAsync(string action, string elementId)
    {
        contextMenuService.Close();
        var pointerId = PointerId.Parse(elementId);
        if (action == TooltipAction.ShowLines)
        {
            if (pointerId.IsLine)
                await SelectLineAsync(pointerId);
            return;
        }
        if (!pointerId.IsNode)
            return;
        // The node can be gone since its card was made (a refresh)
        var found = modelMgr.WithModel(model =>
            model.Nodes.TryGetValue(pointerId.NodeId, out var node)
                ? (Children: ChildrenToShow(node), IsHidden: node.Visibility == NodeVisibility.Hidden)
                : ((IReadOnlyList<NodeId> Children, bool IsHidden)?)null
        );
        if (found is not var (children, isHidden))
            return;

        switch (action)
        {
            case TooltipAction.Uses:
                if (await SelectAsync(pointerId))
                    dependenciesService.ShowDependencies();
                break;
            case TooltipAction.UsedBy:
                if (await SelectAsync(pointerId))
                    dependenciesService.ShowReferences();
                break;
            case TooltipAction.Contains:
                if (children.Count > 0)
                    await navigationService.ShowNodesAsync(children);
                else
                    await navigationService.ShowNodeAsync(pointerId.NodeId);
                break;
            case TooltipAction.GoTo:
                // A node hidden since its card was made: going to it would reveal all hidden nodes
                if (!isHidden || viewOptions.RevealHiddenNodes)
                    await navigationService.ShowNodeAsync(pointerId.NodeId);
                break;
        }
    }

    // As a click in the middle of the line (the selection places the line's toolbar by where
    // the line was clicked; the chip is beside it), with what a click does first
    // (InteractionService.OnClick): the lines a closed explorer left go, and on a narrow screen
    // the explorer folds. A line no longer on screen is not selected. One that is no stub any
    // more since its card was made (a long press's card stays with its menu) is just selected.
    async Task SelectLineAsync(PointerId pointerId)
    {
        if (await screenService.GetBoundingRectangle(pointerId.ElementId) is not ElementBoundingRectangle bound)
            return;
        dependenciesService.Clicked(pointerId);
        var middle = new PointerEvent { ClientX = bound.X + bound.Width / 2, ClientY = bound.Y + bound.Height / 2 };
        await selectionService.Select(pointerId, middle);
    }

    // What "contains" goes to: the node's children, which opens the node with all of them in
    // view (going to the node itself frames it as an icon). Members are rows of their type's or
    // file's card, with no place of their own to go to, and going to a hidden child would turn
    // Reveal Hidden Nodes on: with no other children it is the node itself.
    static IReadOnlyList<NodeId> ChildrenToShow(Node node) =>
        node.Type.IsType
            ? []
            :
            [
                .. node
                    .Children.Where(child => !child.Type.IsMember && child.Visibility != NodeVisibility.Hidden)
                    .Select(child => child.Id),
            ];

    // The explorer shows the selected node, so the card's node is selected first. An open
    // container that fills most of the view cannot be selected (its card comes from its name
    // or header): the view goes to it first, which frames it small enough.
    async Task<bool> SelectAsync(PointerId pointerId)
    {
        if (IsSelected(pointerId) && selectionService.SelectedNodeCount <= 1)
            return true;
        await selectionService.Select(pointerId.NodeId);
        if (IsSelected(pointerId))
            return true;
        await navigationService.ShowNodeAsync(pointerId.NodeId);
        await selectionService.Select(pointerId.NodeId);
        return IsSelected(pointerId);
    }

    bool IsSelected(PointerId pointerId) => selectionService.SelectedId.Id == pointerId.Id;
}

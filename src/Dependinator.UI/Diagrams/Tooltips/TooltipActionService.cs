using Dependinator.UI.Diagrams.Dependencies;
using Dependinator.UI.Diagrams.Interaction;
using Dependinator.UI.Modeling.Models;

namespace Dependinator.UI.Diagrams.Tooltips;

// What the chips of a node's hover card do when clicked (TooltipService.LinkChip).
static class TooltipAction
{
    public const string Uses = "uses";
    public const string UsedBy = "usedby";
    public const string Contains = "contains";
}

// A click on a chip of a node's hover card, or of the card a long press shows with the context
// menu, leads to what the chip counts: "uses" and "used by" select the node and open its
// dependencies and references, as the node toolbar's buttons do, and "contains" (a type's
// "members") goes to the node's children, which opens it. Apart from TooltipService, which the context
// menu takes for its card: this one closes that menu.
interface ITooltipActionService
{
    // action: a TooltipAction; elementId: the node's hover group ("<id>.n").
    Task RunAsync(string action, string elementId);
}

[Scoped]
class TooltipActionService(
    ISelectionService selectionService,
    IDependenciesService dependenciesService,
    INavigationService navigationService,
    IContextMenuService contextMenuService,
    IModelMgr modelMgr
) : ITooltipActionService
{
    public async Task RunAsync(string action, string elementId)
    {
        contextMenuService.Close();
        var pointerId = PointerId.Parse(elementId);
        if (!pointerId.IsNode)
            return;
        // The node can be gone since its card was made (a refresh)
        var children = modelMgr.WithModel(model =>
            model.Nodes.TryGetValue(pointerId.NodeId, out var node) ? ChildrenToShow(node) : null
        );
        if (children is null)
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
        }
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

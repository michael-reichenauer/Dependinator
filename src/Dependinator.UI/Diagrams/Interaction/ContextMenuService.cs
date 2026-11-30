using Dependinator.Core;
using Dependinator.UI.Diagrams.Annotations;
using Dependinator.UI.Diagrams.Dependencies;
using Dependinator.UI.Diagrams.Editing;
using Dependinator.UI.Diagrams.NodeHelp;
using Dependinator.UI.Modeling.Models;
using Dependinator.UI.Shared.Types;

namespace Dependinator.UI.Diagrams.Interaction;

// What the user right-clicked, which decides the menu's items.
enum ContextMenuTarget
{
    Canvas,
    Node,
    Line,
}

// Backs the right-click context menu: remembers where the user right-clicked (the pointer event,
// used to place a new note/node at that spot and into whatever container is under the cursor, or
// the node/line to act on) and dispatches the chosen action. The Canvas renders the menu while
// IsOpen is true.
interface IContextMenuService
{
    bool IsOpen { get; }
    Pos ScreenPos { get; }
    ContextMenuTarget Target { get; }
    string TargetName { get; }
    bool IsTargetManualNode { get; }
    bool IsTargetContainer { get; }
    bool CanShowTargetSource { get; }

    // The hover card (TooltipService) of what a finger was held on, shown beside the menu since
    // a finger cannot hover; null for a right-click, where the mouse has shown it already.
    string? CardHtml { get; }
    event Action? StateChanged;

    // Opens the menu at the right-clicked position (remembering the event for the actions below).
    void Open(PointerEvent e);
    void Close();

    // Canvas: adds a note / a manual node / a zone at the remembered right-click position.
    void AddNoteHere();
    void AddNodeHere();
    void AddZoneHere();

    // Node and line: analysis and navigation on the right-clicked item.
    Task ShowAboutAsync();

    // Whether an AI can be asked about the target node (not in the standalone browser app).
    bool CanAsk { get; }
    Task AskAboutAsync();
    Task ShowReferencesAsync();
    Task ShowDependenciesAsync();
    Task ZoomToAsync();
    Task CopyNodeLinkAsync();
    Task CopyViewLinkAsync();
    Task ShowSourceAsync();

    // Manual node: editing.
    Task RenameNodeAsync();
    Task DeleteNodeAsync();

    // Line: the user's label on it.
    Task EditLineLabelAsync();

    // Node: the user's display name for it.
    Task EditAliasAsync();

    // Node (a container) or canvas: an AI's labels for the unlabeled lines inside it, or in the
    // whole model.
    Task SuggestLineLabelsAsync();
}

[Scoped]
class ContextMenuService(
    INoteService noteService,
    IZoneService zoneService,
    ILineLabelService lineLabelService,
    ILineLabelsService lineLabelsService,
    INodeAliasService nodeAliasService,
    IManualEditService manualEditService,
    ISelectionService selectionService,
    IDependenciesService dependenciesService,
    INavigationService navigationService,
    IShareLinkService shareLinkService,
    IAboutNodeService aboutNodeService,
    Ask.IAskModelService askModelService,
    IModelMgr modelMgr,
    IApplicationEvents applicationEvents,
    Tooltips.ITooltipService tooltipService
) : IContextMenuService
{
    // The right-click event, kept so the placement uses the same position/target the menu opened at.
    PointerEvent pendingEvent = new();
    PointerId targetId = PointerId.Empty;

    public bool IsOpen { get; private set; }
    public Pos ScreenPos { get; private set; } = Pos.None;
    public ContextMenuTarget Target { get; private set; } = ContextMenuTarget.Canvas;
    public string TargetName { get; private set; } = "";
    public bool IsTargetManualNode { get; private set; }
    public bool IsTargetContainer { get; private set; }
    public bool CanShowTargetSource { get; private set; }
    public string? CardHtml { get; private set; }
    public event Action? StateChanged;

    public void Open(PointerEvent e)
    {
        pendingEvent = e;
        targetId = PointerId.Parse(e.TargetId);
        ScreenPos = new Pos(e.ClientX, e.ClientY);
        ResolveTarget();
        CardHtml = GetCardHtml(e);
        IsOpen = true;
        StateChanged?.Invoke();
    }

    string? GetCardHtml(PointerEvent e)
    {
        if (!e.IsLongPress || e.TipId == "")
            return null;
        try
        {
            return tooltipService.GetHtml(e.TipId);
        }
        catch (Exception ex)
        {
            // A card is never worth an error in the UI; the menu opens without it.
            Log.Warn($"No card for {e.TipId}: {ex.Message}");
            return null;
        }
    }

    // A right-click on a node's own box (an icon, or an open container's chrome) targets that
    // node; a right-click inside a container's content area, on a note or a zone (background:
    // the user is adding next to it, into its parent) or on the canvas targets the canvas (add
    // here). A line targets the line.
    void ResolveTarget()
    {
        Target = ContextMenuTarget.Canvas;
        TargetName = "";
        IsTargetManualNode = false;
        IsTargetContainer = false;
        CanShowTargetSource = false;

        using var model = modelMgr.UseModel();
        if (targetId.IsNode && model.Nodes.TryGetValue(targetId.NodeId, out var node))
        {
            if (node.IsRoot || NodeViewPolicy.IsAnnotation(node) || NodeViewPolicy.IsContainerView(node, model.Zoom))
                return;
            Target = ContextMenuTarget.Node;
            TargetName = node.DisplayName;
            IsTargetManualNode = node.IsManual;
            IsTargetContainer = node.Children.Any(c => !c.Type.IsMember && !NodeViewPolicy.IsAnnotation(c));
            CanShowTargetSource = Build.IsVsCodeExtWasm && node.FileSpanOrParentSpan is not null;
            return;
        }

        if (targetId.IsLine && model.Lines.TryGetValue(LineId.FromId(targetId.Id), out var line))
        {
            Target = ContextMenuTarget.Line;
            TargetName = $"{line.Source.DisplayName}→{line.Target.DisplayName}";
            CanShowTargetSource = Build.IsVsCodeExtWasm && line.Source.FileSpanOrParentSpan is not null;
        }
    }

    public void Close()
    {
        if (!IsOpen)
            return;
        IsOpen = false;
        StateChanged?.Invoke();
    }

    public void AddNoteHere()
    {
        Close();
        _ = noteService.PlaceNoteAtAsync(pendingEvent);
    }

    public void AddNodeHere()
    {
        Close();
        _ = manualEditService.AddNodeAtAsync(pendingEvent);
    }

    public void AddZoneHere()
    {
        Close();
        _ = zoneService.PlaceZoneAtAsync(pendingEvent);
    }

    public bool CanAsk => askModelService.IsAvailable && Target == ContextMenuTarget.Node;

    public async Task AskAboutAsync()
    {
        Close();
        if (Target != ContextMenuTarget.Node)
            return;
        await askModelService.AskAboutAsync(targetId.NodeId);
    }

    public async Task ShowAboutAsync()
    {
        Close();
        if (Target != ContextMenuTarget.Node)
            return;
        await aboutNodeService.ShowAsync(targetId.NodeId);
    }

    public async Task ShowReferencesAsync()
    {
        Close();
        if (!await SelectTargetAsync())
            return;
        dependenciesService.ShowReferences();
    }

    public async Task ShowDependenciesAsync()
    {
        Close();
        if (!await SelectTargetAsync())
            return;
        dependenciesService.ShowDependencies();
    }

    public async Task ZoomToAsync()
    {
        Close();
        if (Target != ContextMenuTarget.Node)
            return;
        await navigationService.ShowNodeAsync(targetId.NodeId);
    }

    public async Task CopyNodeLinkAsync()
    {
        Close();
        if (Target != ContextMenuTarget.Node)
            return;
        await shareLinkService.CopyNodeLinkAsync(targetId.NodeId);
    }

    public async Task CopyViewLinkAsync()
    {
        Close();
        await shareLinkService.CopyViewLinkAsync();
    }

    public async Task ShowSourceAsync()
    {
        Close();
        if (!CanShowTargetSource)
            return;
        NodeId nodeId;
        using (var model = modelMgr.UseModel())
        {
            if (Target == ContextMenuTarget.Node)
                nodeId = targetId.NodeId;
            else if (model.Lines.TryGetValue(LineId.FromId(targetId.Id), out var line))
                nodeId = line.Source.Id;
            else
                return;
        }
        await navigationService.ShowEditor(nodeId);
    }

    // The inline name field anchors at the selected node's toolbar position, so select first.
    public async Task RenameNodeAsync()
    {
        Close();
        if (Target != ContextMenuTarget.Node || !IsTargetManualNode)
            return;
        if (!await SelectTargetAsync())
            return;
        manualEditService.BeginRenameNode(targetId.NodeId, selectionService.SelectedNodePosition);
    }

    // The alias dialog acts on the selected node, so select first (as the toolbar would have).
    public async Task EditAliasAsync()
    {
        Close();
        if (Target != ContextMenuTarget.Node)
            return;
        if (!await SelectTargetAsync())
            return;
        await nodeAliasService.EditAliasAsync(targetId.NodeId);
    }

    public async Task SuggestLineLabelsAsync()
    {
        Close();
        await lineLabelsService.SuggestLabelsAsync(Target == ContextMenuTarget.Node ? targetId.NodeId : null);
    }

    // The label dialog acts on the selected line, so select first (as the toolbar would have).
    public async Task EditLineLabelAsync()
    {
        Close();
        if (Target != ContextMenuTarget.Line)
            return;
        if (!await SelectTargetAsync())
            return;
        await lineLabelService.EditLabelAsync(LineId.FromId(targetId.Id));
    }

    // The same path as the toolbar's Delete: asks first when children would go too.
    public async Task DeleteNodeAsync()
    {
        Close();
        if (Target != ContextMenuTarget.Node || !IsTargetManualNode)
            return;
        await manualEditService.DeleteManualNodesAsync([targetId.NodeId]);
        applicationEvents.TriggerUIStateChanged();
    }

    // The explorer and the toolbars act on the current selection, so select the item first.
    async Task<bool> SelectTargetAsync()
    {
        if (Target == ContextMenuTarget.Canvas)
            return false;
        if (selectionService.SelectedId != targetId)
            await selectionService.Select(targetId, pendingEvent);
        return selectionService.SelectedId == targetId;
    }
}

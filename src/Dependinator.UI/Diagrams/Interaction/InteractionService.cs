using Dependinator.Core;
using Dependinator.UI.Diagrams.Annotations;
using Dependinator.UI.Diagrams.Dependencies;
using Dependinator.UI.Diagrams.Editing;
using Dependinator.UI.Modeling;
using Dependinator.UI.Modeling.Models;
using Dependinator.UI.Shared.Types;

namespace Dependinator.UI.Diagrams.Interaction;

interface IInteractionService
{
    string Cursor { get; }
    bool IsContainer { get; }

    // The selected node is an open UML card: its rows are not panned or zoomed inside it.
    bool IsCard { get; }
    bool CanShowSource { get; }
    bool IsEditNodeMode { get; set; }
    Task InitAsync();
    void NodePanZoomToFit();

    // Zooms the view out one container level (to the parent of the container under the view
    // center), or fits the whole diagram when already at the top level.
    void ZoomOutOneLevel();
    void IncreaseNodeSize();
    void DecreaseNodeSize();
}

// Routes raw pointer events (from IPointerEventService) to the matching gesture: selection,
// canvas pan/zoom, area selection, and — in editing mode — node move/resize/content-pan and
// line-point drags.
[Scoped]
class InteractionService(
    IPointerEventService mouseEventService,
    IPanZoomService panZoomService,
    INodeEditService nodeEditService,
    ILineEditService lineEditService,
    IApplicationEvents applicationEvents,
    ISelectionService selectionService,
    IHighlightService highlightService,
    IModelMgr modelMgr,
    IDependenciesService dependenciesService,
    IManualEditService manualEditService,
    INoteService noteService,
    IZoneService zoneService,
    ILineLabelService lineLabelService,
    IContextMenuService contextMenuService,
    IScreenService screenService,
    IAreaSelectionService areaSelectionService,
    IViewOptions viewOptions,
    IKeyboardService keyboardService,
    INavigationService navigationService,
    IViewContextService viewContext,
    IViewHistoryService viewHistory
) : IInteractionService
{
    // Keyboard pan step in screen pixels (Shift multiplies it) and zoom factor per key press.
    const double KeyPanStep = 40;
    const double KeyPanStepShift = 200;
    const double KeyZoomFactor = 1.25;

    // Delay before a held-down button switches the cursor to "move" (see OnMoveTimer).
    const int MoveDelay = 300;

    // The gesture state machine: mouseDownId identifies what the press started on (node,
    // resize handle, line, line point or empty canvas). OnMouseMove then activates at most one
    // drag kind, remembered in the isDragging*/isResizing* flags so OnMouseUp knows what to
    // finish (grid snap + toolbar refresh). All state is reset on mouse-up.
    Timer? moveTimer;
    bool moveTimerRunning = false;
    bool isMoving = false;
    bool isDraggingSelectedNode = false;

    // While a zone is dragged alone: the zone and the sibling nodes inside it, moved together.
    IReadOnlyCollection<NodeId>? zoneDragIds;
    bool isResizingSelectedNode = false;
    bool isDraggingSelectedLinePoint = false;
    bool isDraggingLineLabel = false;
    Pos labelDragClient = Pos.None;
    Pos pointDragClient = Pos.None;
    bool isDraggingLink = false;
    bool isAreaSelecting = false;

    // Swallows the click that follows a completed area-selection drag, so the drag does not
    // also select whatever node the pointer was released on.
    bool suppressNextClick = false;

    // A long press opened the context menu and its finger is still down: the finger resting
    // moves nothing, and dragging it away closes the menu and goes on as the drag it is (moving
    // the node, panning), as on the iPad's home screen. Where the finger was when the menu opened.
    bool isLongPressHeld = false;
    Pos longPressClient = Pos.None;
    Pos pointerClient = Pos.None;

    // How far (px) a finger must move from where its long press opened the menu to be a drag.
    const double LongPressDragThreshold = 10;

    // Press position in viewport (client) coords, the coordinate space of the link-drag
    // preview overlay. Client coords are used because pointer capture retargets events to the
    // pressed element, which makes e.OffsetX/Y unreliable during a drag (existing drags only
    // use MovementX/Y).
    Pos mouseDownClient = Pos.None;
    PointerId mouseDownId = PointerId.Empty;
    double Zoom => modelMgr.WithModel(m => m.Zoom);
    readonly Debouncer zoomToolbarDebouncer = new();

    string cursor = "default";
    public string Cursor
    {
        get => IsPlacementMode ? "crosshair" : cursor;
        private set => cursor = value;
    }

    // A mode where the next click/drag places something rather than selects: the cursor says so.
    bool IsPlacementMode =>
        areaSelectionService.IsArmed
        || areaSelectionService.IsSelecting
        || noteService.IsPlacingNote
        || zoneService.IsPlacingZone
        || manualEditService.IsPlacingNode;
    public bool IsContainer
    {
        get
        {
            if (!selectionService.IsSelected)
                return false;

            using var model = modelMgr.UseModel();
            if (!model.Nodes.TryGetValue(NodeId.FromId(selectionService.SelectedId.Id), out var node))
                return false;
            return NodeViewPolicy.IsContainerView(node, Zoom);
        }
    }

    public bool IsCard
    {
        get
        {
            if (!selectionService.IsSelected)
                return false;
            using var model = modelMgr.UseModel();
            return model.Nodes.TryGetValue(NodeId.FromId(selectionService.SelectedId.Id), out var node)
                && NodeViewPolicy.IsMemberCardNode(node);
        }
    }

    // Source navigation opens an editor, which only the VS Code host has.
    public bool CanShowSource
    {
        get
        {
            if (!Build.IsVsCodeExtWasm || !selectionService.IsSelected)
                return false;
            using var model = modelMgr.UseModel();
            if (!model.Nodes.TryGetValue(NodeId.FromId(selectionService.SelectedId.Id), out var node))
                return false;
            return node.FileSpanOrParentSpan is not null;
        }
    }

    public bool IsEditNodeMode
    {
        get
        {
            if (!selectionService.IsEditMode)
                return false;

            using var model = modelMgr.UseModel();
            if (!model.Nodes.TryGetValue(NodeId.FromId(selectionService.SelectedId.Id), out var node))
                return false;
            if (NodeViewPolicy.IsContainerView(node, Zoom))
                return true;

            // No longer in edit mode if the node is too large to be seen or shown as an icon.
            selectionService.SetEditMode(false);
            return false;
        }
        set => selectionService.SetEditMode(value);
    }

    public void NodePanZoomToFit()
    {
        if (!selectionService.IsSelected)
            return;
        nodeEditService.PanZoomToFit(selectionService.SelectedId);
    }

    public void IncreaseNodeSize()
    {
        if (!viewOptions.IsEditingEnabled || !selectionService.SelectedId.IsNode)
            return;
        nodeEditService.IncreaseNodeSize(selectionService.SelectedNodeIds);
    }

    public void DecreaseNodeSize()
    {
        if (!viewOptions.IsEditingEnabled || !selectionService.SelectedId.IsNode)
            return;
        nodeEditService.DecreaseNodeSize(selectionService.SelectedNodeIds);
    }

    public async Task InitAsync()
    {
        moveTimer = new Timer(OnMoveTimer, null, Timeout.Infinite, Timeout.Infinite);
        applicationEvents.UndoneRedone += UpdateToolbar;
        applicationEvents.ViewChanged += OnViewChanged;

        mouseEventService.Click += OnClick;
        mouseEventService.DblClick += OnDblClick;
        mouseEventService.PointerMove += OnMouseMove;
        mouseEventService.PointerDown += OnMouseDown;
        mouseEventService.PointerUp += OnMouseUp;
        mouseEventService.Wheel += OnMouseWheel;
        mouseEventService.ContextMenu += OnContextMenu;
        keyboardService.KeyDown += OnKeyDown;
        await Task.CompletedTask;
    }

    // The canvas keyboard gestures: Escape backs out of whatever is in progress, arrows pan,
    // plus/minus zoom. (Search, undo/redo and fit live in the app bar; Delete in the toolbars.)
    void OnKeyDown(KeyPress key)
    {
        highlightService.Clear(); // A go to's highlight lasts until the user's next action
        if (key.Is("Escape") && key.IsPlain)
        {
            CancelOrDeselect();
            return;
        }

        if (key.IsAlt && key.Is("ArrowUp"))
        {
            ZoomOutOneLevel();
            return;
        }

        if (key.IsPlain || (key.Shift && !key.Ctrl && !key.Alt))
        {
            var step = key.Shift ? KeyPanStepShift : KeyPanStep;
            switch (key.Key)
            {
                case "ArrowLeft":
                    panZoomService.PanBy(-step, 0);
                    break;
                case "ArrowRight":
                    panZoomService.PanBy(step, 0);
                    break;
                case "ArrowUp":
                    panZoomService.PanBy(0, -step);
                    break;
                case "ArrowDown":
                    panZoomService.PanBy(0, step);
                    break;
                case "+":
                case "=":
                    panZoomService.ZoomBy(KeyZoomFactor);
                    break;
                case "-":
                    panZoomService.ZoomBy(1 / KeyZoomFactor);
                    break;
                default:
                    return;
            }
            selectionService.HideSelectedPosition();
            UpdateToolbar();
            applicationEvents.TriggerUIStateChanged();
            return;
        }

        if (key.Ctrl && !key.Alt && key.Key is "+" or "=" or "-")
        {
            panZoomService.ZoomBy(key.Key == "-" ? 1 / KeyZoomFactor : KeyZoomFactor);
            selectionService.HideSelectedPosition();
            UpdateToolbar();
            applicationEvents.TriggerUIStateChanged();
        }
    }

    // Escape backs out one step at a time: an in-progress placement or drag first, then the
    // per-node arrange mode, then the selection. With nothing to cancel it does nothing, so a
    // reflexive Escape never moves the view (zooming out is Alt+Up).
    void CancelOrDeselect()
    {
        if (contextMenuService.IsOpen)
            contextMenuService.Close();
        else if (areaSelectionService.IsArmed || areaSelectionService.IsSelecting)
        {
            isAreaSelecting = false;
            areaSelectionService.Cancel();
        }
        else if (noteService.IsPlacingNote)
            noteService.CancelPlaceNote();
        else if (zoneService.IsPlacingZone)
            zoneService.CancelPlaceZone();
        else if (manualEditService.IsPlacingNode)
            manualEditService.CancelPlaceNode();
        else if (manualEditService.IsLinkDragActive)
            manualEditService.CancelLinkDrag();
        else if (manualEditService.IsNameEntryOpen)
            manualEditService.CancelNameEntry();
        else if (selectionService.IsEditMode)
            selectionService.SetEditMode(false);
        else if (selectionService.TrySelectExploredStub())
            return; // Back from one of a stub's lines to the stub, its lines still drawn
        else if (selectionService.IsSelected)
            selectionService.Unselect();
        else
            return;

        applicationEvents.TriggerUIStateChanged();
    }

    // Framing the innermost open container as a node in its parent is exactly one level out:
    // the user sees where that container sits among its siblings.
    public void ZoomOutOneLevel()
    {
        var chain = viewContext.GetViewCenterChain();
        if (chain.Count >= 1)
        {
            navigationService.ShowNodeAsync(chain[^1].Id).RunInBackground();
            return;
        }

        var bounds = modelMgr.WithModel(m => m.Root.GetTotalBounds());
        if (bounds == Rect.None)
            return;
        viewHistory.RecordJump();
        panZoomService.PanZoomToFit(bounds, Math.Min(1, Zoom));
        applicationEvents.TriggerUIStateChanged();
    }

    void OnContextMenu(PointerEvent e)
    {
        if (e.IsLongPress)
        {
            if (!CanLongPressOpenMenu(e))
                return;
            isLongPressHeld = true;
            longPressClient = pointerClient;
            contextMenuService.Open(e);
            return;
        }

        // A right-click cancels any in-progress placement gesture instead of opening the menu.
        if (areaSelectionService.IsArmed || areaSelectionService.IsSelecting)
        {
            isAreaSelecting = false;
            areaSelectionService.Cancel();
            return;
        }
        if (noteService.IsPlacingNote)
        {
            noteService.CancelPlaceNote();
            return;
        }
        if (zoneService.IsPlacingZone)
        {
            zoneService.CancelPlaceZone();
            return;
        }
        if (manualEditService.IsLinkDragActive)
        {
            manualEditService.CancelLinkDrag();
            return;
        }
        if (manualEditService.IsPlacingNode)
        {
            manualEditService.CancelPlaceNode();
            return;
        }

        contextMenuService.Open(e);
    }

    // A finger held still opens the menu, but not in the middle of something else: while
    // placing or selecting an area a hold is a slow tap (a right-click cancels those, a hold
    // must not), and a handle is pressed to be dragged.
    bool CanLongPressOpenMenu(PointerEvent e)
    {
        if (IsPlacementMode || isAreaSelecting || manualEditService.IsLinkDragActive)
            return false;
        if (isResizingSelectedNode || isDraggingSelectedLinePoint || isDraggingLineLabel || isDraggingLink)
            return false;
        var pressedId = PointerId.Parse(e.TargetId);
        return !pressedId.IsLinkHandle && !pressedId.IsResize && !pressedId.IsLinePoint && !pressedId.IsLineMidPoint;
    }

    void OnMouseWheel(PointerEvent e)
    {
        if (IsEditNodeMode)
        {
            // In edit mode, a wheel gesture on the selected node (or anything inside it) zooms
            // the node's content instead of the canvas.
            var targetId = PointerId.Parse(e.TargetId);
            if (!IsCard && (targetId.Id == selectionService.SelectedId.Id || IsInsideSelectedNode(targetId)))
            {
                nodeEditService.ZoomSelectedNode(e, selectionService.SelectedId);
                return;
            }
        }

        panZoomService.Zoom(e);
        selectionService.HideSelectedPosition();
        UpdateToolbar();
    }

    // True if the pointer target is a descendant of the currently selected node. In edit mode,
    // gestures on any descendant are treated as gestures on the selected node itself.
    bool IsInsideSelectedNode(PointerId targetId)
    {
        var selectId = NodeId.FromId(selectionService.SelectedId.Id);
        using var model = modelMgr.UseModel();
        if (!model.Nodes.TryGetValue(NodeId.FromId(targetId.Id), out var node))
            return false;
        return node.Ancestors().Any(n => n.Id == selectId && !n.IsRoot);
    }

    void UpdateToolbar()
    {
        if (selectionService.IsSelected)
        {
            zoomToolbarDebouncer.Debounce(300, () => selectionService.UpdateSelectedPositionAsync());
        }
    }

    // The toolbar hides while the view moves and re-anchors once it settles.
    void OnViewChanged()
    {
        selectionService.HideSelectedPosition();
        UpdateToolbar();
    }

    void OnClick(PointerEvent e)
    {
        // Ignore clicks while armed for area selection (only a drag is meaningful) and the
        // click that follows a completed selection drag.
        if (areaSelectionService.IsArmed || suppressNextClick)
        {
            suppressNextClick = false;
            return;
        }

        var pointerId = PointerId.Parse(e.TargetId);

        // While placing a note, a click drops it at that position (opens the note dialog).
        if (noteService.IsPlacingNote)
        {
            _ = noteService.PlaceNoteAtAsync(e);
            return;
        }

        // While placing a zone, a click puts its top-left corner there (opens the zone dialog).
        if (zoneService.IsPlacingZone)
        {
            _ = zoneService.PlaceZoneAtAsync(e);
            return;
        }

        // While placing a node, a click begins adding it there (opens the icon selector dialog).
        if (manualEditService.IsPlacingNode)
        {
            _ = manualEditService.AddNodeAtAsync(e);
            return;
        }

        if (pointerId.IsPrivateToggle)
        {
            if (nodeEditService.TogglePrivateMembers(pointerId.NodeId) is { } move)
            {
                // The card's rows get a new scale (more or fewer rows in the same box): keep the
                // toggle under the pointer at the same size, so the rows stay readable and a second
                // click folds them back.
                panZoomService.FollowPoint(move.From, move.To, move.Scale);
                applicationEvents.TriggerModelChanged();
                applicationEvents.TriggerUIStateChanged();
                applicationEvents.TriggerSaveNeeded();
            }
            return;
        }

        dependenciesService.Clicked(pointerId);

        // On a narrow screen a click in the diagram folds the cycles panel down to its title bar,
        // as it does the explorer, so the diagram it covers can be worked with; its lines stay.
        if (viewOptions.IsCyclesShown && !viewOptions.IsCyclesMinimized && screenService.IsNarrow)
        {
            viewOptions.SetCyclesMinimized(true);
            applicationEvents.TriggerUIStateChanged();
        }

        // Shift/Ctrl+click builds a group selection; a plain click selects just that item.
        if (pointerId.IsNode && (e.ShiftKey || e.CtrlKey))
            selectionService.ToggleInSelectionAsync(pointerId, e).RunInBackground();
        else
            selectionService.Select(pointerId, e).RunInBackground();
    }

    void OnDblClick(PointerEvent e)
    {
        var pointerId = PointerId.Parse(e.TargetId);

        // Double-click on a note opens its edit dialog (allowed regardless of edit mode).
        if (pointerId.IsNode && noteService.IsNoteNode(pointerId.NodeId))
        {
            _ = noteService.EditNoteAsync(pointerId.NodeId);
            return;
        }

        // Double-click on a zone edits its label and subtitle in edit mode (a zone is never a
        // container, so in view mode it falls through to zooming to it like any leaf).
        if (viewOptions.IsEditingEnabled && pointerId.IsNode && zoneService.IsZoneNode(pointerId.NodeId))
        {
            _ = zoneService.EditZoneAsync(pointerId.NodeId);
            return;
        }

        // Double-click on a bend point of the selected line in edit mode removes it (a segment
        // handle is the line, below).
        if (viewOptions.IsEditingEnabled && pointerId.IsLinePoint)
        {
            lineEditService.RemoveSegmentPoint(pointerId);
            selectionService.UpdateSelectedPositionAsync().RunInBackground();
            return;
        }
        // Double-click on a line in edit mode edits its label.
        if (viewOptions.IsEditingEnabled && pointerId.IsLine)
        {
            _ = lineLabelService.EditLabelAsync(LineId.FromId(pointerId.Id));
            return;
        }

        // In edit mode a double-click on empty canvas (or inside an open container) adds a
        // manual node there; otherwise a double-click zooms the view to the node.
        if (viewOptions.IsEditingEnabled && (pointerId.IsCanvas || IsContainerNode(pointerId)))
        {
            _ = manualEditService.AddNodeAtAsync(e);
            return;
        }

        if (pointerId.IsNode)
            navigationService.ShowNodeAsync(pointerId.NodeId).RunInBackground();
    }

    // The nodes a zone drag moves: the zone and the siblings drawn inside it; null when the
    // pressed node is not a zone.
    IReadOnlyCollection<NodeId>? ZoneDragSet(NodeId nodeId)
    {
        using var model = modelMgr.UseModel();
        if (!model.Nodes.TryGetValue(nodeId, out var node) || !node.IsZone)
            return null;
        return [node.Id, .. ZoneContents.NodesInside(node).Select(n => n.Id)];
    }

    bool IsContainerNode(PointerId pointerId)
    {
        if (!pointerId.IsNode)
            return false;
        using var model = modelMgr.UseModel();
        if (!model.Nodes.TryGetValue(pointerId.NodeId, out var node))
            return false;
        return node.IsRoot || NodeViewPolicy.IsContainerView(node, Zoom);
    }

    void OnMouseDown(PointerEvent e)
    {
        // A suppressed click (if any) would have fired before this next press; clear a stale flag
        // from a selection drag that was too long to produce a click event at all.
        suppressNextClick = false;
        if (isDraggingSelectedNode)
            nodeEditService.EndMove(); // The release was missed (outside the window): the lines still follow
        isDraggingSelectedNode = false;
        isResizingSelectedNode = false;
        isDraggingSelectedLinePoint = false;
        isDraggingLineLabel = false;
        lineEditService.EndLabelMove();
        isDraggingLink = false;
        isLongPressHeld = false;
        pointerClient = new Pos(e.ClientX, e.ClientY);

        // Shift+press starts a rubber band that selects the nodes inside it (a Shift+click
        // without a real drag is too small to count and still toggles the clicked node).
        var pressedId = PointerId.Parse(e.TargetId);
        if (e.ShiftKey && e.IsLeftButton && !areaSelectionService.IsArmed && CanStartRubberBand(pressedId))
        {
            CompleteRubberBandAsync(areaSelectionService.SelectAreaAsync(AreaSelectionPurpose.SelectNodes))
                .RunInBackground();
            isAreaSelecting = true;
            areaSelectionService.PointerDown(e);
            return;
        }

        // An armed area selection captures the press; no move timer or edit-mode remapping.
        if (areaSelectionService.IsArmed)
        {
            isAreaSelecting = true;
            areaSelectionService.PointerDown(e);
            return;
        }

        moveTimerRunning = true;
        moveTimer?.Change(MoveDelay, Timeout.Infinite);
        mouseDownId = PointerId.Parse(e.TargetId);
        mouseDownClient = new Pos(e.ClientX, e.ClientY);

        // A link-handle press must stay a link-handle press; the edit-mode remap below would
        // otherwise turn a handle press inside an edit-mode container into a content-pan press.
        if (mouseDownId.IsLinkHandle)
            return;

        if (mouseDownId.Id == selectionService.SelectedId.Id)
            return;
        if (!IsEditNodeMode)
            return;

        // In edit mode, a press inside the selected node acts on the selected node itself.
        if (!IsInsideSelectedNode(mouseDownId))
            return;
        mouseDownId = selectionService.SelectedId;
    }

    // Routes a left-button drag to exactly one gesture. The branch order is the gesture
    // priority: link-handle drag → segment-handle drag (adds a line point) → line-point drag → line-label drag → selected-node content pan (edit mode) →
    // resize-handle drag → selected-node move → canvas pan (the fallback for everything else).
    // Each editing branch marks its flag for OnMouseUp and hides the toolbar while dragging.
    void OnMouseMove(PointerEvent e)
    {
        if (!e.IsLeftButton)
            return;

        pointerClient = new Pos(e.ClientX, e.ClientY);
        if (isLongPressHeld)
        {
            if (
                Math.Abs(e.ClientX - longPressClient.X) <= LongPressDragThreshold
                && Math.Abs(e.ClientY - longPressClient.Y) <= LongPressDragThreshold
            )
                return;
            isLongPressHeld = false;
            contextMenuService.Close();
        }

        if (isAreaSelecting)
        {
            areaSelectionService.PointerMove(e);
            return;
        }

        if (viewOptions.IsEditingEnabled && mouseDownId.IsLinkHandle)
        {
            if (!isDraggingLink)
            {
                isDraggingLink = true;
                manualEditService.BeginLinkDrag(mouseDownId.NodeId, mouseDownClient);
                moveTimerRunning = false;
                moveTimer?.Change(Timeout.Infinite, Timeout.Infinite);
                Cursor = "crosshair";
                isMoving = true; // Makes OnMouseUp restore the default cursor
            }
            manualEditService.UpdateLinkDrag(new Pos(e.ClientX, e.ClientY));
            selectionService.HideSelectedPosition();
            return;
        }

        // Dragging a selected line's segment handle bends the line there: once the pointer has
        // moved a few pixels (a click or double-click on it is a click on the line) it becomes a
        // new bend point under the pointer, and the rest of the drag moves that point.
        if (
            viewOptions.IsEditingEnabled
            && mouseDownId.IsLineMidPoint
            && selectionService.SelectedId.IsLine
            && mouseDownId.Id == selectionService.SelectedId.Id
        )
        {
            if (!IsBeyondDragThreshold(e))
                return;
            var pointId = lineEditService.InsertSegmentPoint(
                mouseDownId,
                e.ClientX - mouseDownClient.X,
                e.ClientY - mouseDownClient.Y,
                Zoom
            );
            // A segment that is gone (the line changed under the press) leaves a pan.
            mouseDownId = pointId ?? PointerId.Empty;
            if (pointId is null)
                return;
            pointDragClient = new Pos(e.ClientX, e.ClientY);
            isDraggingSelectedLinePoint = true;
            selectionService.HideSelectedPosition();
            return;
        }

        // A bend point moves once the pointer has moved a few pixels, so a click or double-click
        // on it does not nudge it (a nudge back onto the straight line would remove it). Steps
        // are taken between client positions, as for a label.
        if (
            viewOptions.IsEditingEnabled
            && mouseDownId.IsLinePoint
            && selectionService.SelectedId.IsLine
            && mouseDownId.Id == selectionService.SelectedId.Id
        )
        {
            if (!isDraggingSelectedLinePoint && !IsBeyondDragThreshold(e))
                return;
            var from = isDraggingSelectedLinePoint ? pointDragClient : mouseDownClient;
            pointDragClient = new Pos(e.ClientX, e.ClientY);
            isDraggingSelectedLinePoint = true;
            lineEditService.MoveSegmentPoint(e.ClientX - from.X, e.ClientY - from.Y, Zoom, mouseDownId);
            selectionService.HideSelectedPosition();
            return;
        }

        // A line's label slides along its line (any labelled line, selected or not), once the
        // pointer has moved a few pixels: a click or double-click on the label must not move it.
        if (viewOptions.IsEditingEnabled && mouseDownId.IsLineLabel)
        {
            if (!isDraggingLineLabel && !IsBeyondDragThreshold(e))
                return;
            // Steps are taken between client positions, the first from the press, so the label
            // keeps up with the pointer (movementX can be in device pixels on some browsers).
            var from = isDraggingLineLabel ? labelDragClient : mouseDownClient;
            labelDragClient = new Pos(e.ClientX, e.ClientY);
            isDraggingLineLabel = true;
            lineEditService.MoveLabel(e.ClientX - from.X, e.ClientY - from.Y, Zoom, mouseDownId);
            selectionService.HideSelectedPosition();
            return;
        }

        if (IsEditNodeMode && mouseDownId.Id == selectionService.SelectedId.Id)
        {
            nodeEditService.PanSelectedNode(e, Zoom, mouseDownId);
            return;
        }

        if (viewOptions.IsEditingEnabled && mouseDownId != PointerId.Empty && mouseDownId.IsResize)
        {
            isResizingSelectedNode = true;
            nodeEditService.ResizeSelectedNode(e, Zoom, mouseDownId);
            selectionService.HideSelectedPosition();
            return;
        }

        // Dragging the selected node (or any node of a group selection) moves the whole selection.
        if (
            viewOptions.IsEditingEnabled
            && mouseDownId.IsNode
            && selectionService.IsSelectedNodeMovable(Zoom)
            && selectionService.SelectedNodeIds.Contains(mouseDownId.NodeId)
        )
        {
            // A zone dragged on its own carries the nodes drawn inside it (the set is fixed when
            // the drag starts, so a node leaving the zone mid-drag still follows).
            if (!isDraggingSelectedNode)
            {
                zoneDragIds = ZoneDragSet(mouseDownId.NodeId);
                nodeEditService.BeginMove();
            }
            isDraggingSelectedNode = true;
            if (selectionService.SelectedNodeCount > 1)
                nodeEditService.MoveSelectedNodes(e, Zoom, selectionService.SelectedNodeIds, mouseDownId.NodeId);
            else if (zoneDragIds is { } zoneIds)
                nodeEditService.MoveSelectedNodes(e, Zoom, zoneIds, mouseDownId.NodeId);
            else
                nodeEditService.MoveSelectedNode(e, Zoom, mouseDownId);
            selectionService.HideSelectedPosition();
            return;
        }

        panZoomService.Pan(e);
        selectionService.HideSelectedPosition();
    }

    // Finishes the active drag (if any): snaps the dragged item to the grid, refreshes the
    // toolbar position, and resets all gesture state.
    void OnMouseUp(PointerEvent e)
    {
        // A go to's highlight lasts until the user's next action: a click, a tap, a pan (a wheel
        // zoom keeps it, so the user can zoom out around the node). Cleared on the release, not
        // the press: it lights its node's lines, and an inner member line can be hit only while
        // lit, so a repaint between press and release took the click away from such a line. The
        // click's target is already in this event, so the repaint now comes too late to matter.
        highlightService.Clear();
        isLongPressHeld = false;
        if (isAreaSelecting)
        {
            isAreaSelecting = false;
            // A rubber band that never grew into a rectangle is a Shift+click: let it through.
            suppressNextClick =
                areaSelectionService.Purpose == AreaSelectionPurpose.Export || areaSelectionService.IsDragLargeEnough;
            areaSelectionService.PointerUpAsync(e).RunInBackground();
            return;
        }

        if (isDraggingLink)
        {
            isDraggingLink = false;
            CompleteLinkDragAsync(e).RunInBackground();
        }

        if (isDraggingSelectedLinePoint && mouseDownId.IsLinePoint)
        {
            lineEditService.EndSegmentPointMove(mouseDownId, Zoom);
            selectionService.UpdateSelectedPositionAsync().RunInBackground();
            isDraggingSelectedLinePoint = false;
        }

        if (isDraggingLineLabel)
        {
            lineEditService.EndLabelMove();
            selectionService.UpdateSelectedPositionAsync().RunInBackground();
            isDraggingLineLabel = false;
        }

        if (isResizingSelectedNode && mouseDownId.IsResize)
        {
            nodeEditService.SnapResizedSelectedNodeToGrid(mouseDownId);
            selectionService.UpdateSelectedPositionAsync().RunInBackground();
            isResizingSelectedNode = false;
        }

        if (isDraggingSelectedNode && mouseDownId.IsNode)
        {
            if (selectionService.SelectedNodeCount > 1)
                nodeEditService.SnapSelectedNodesToGrid(selectionService.SelectedNodeIds);
            else if (zoneDragIds is { } zoneIds)
                nodeEditService.SnapSelectedNodesToGrid(zoneIds);
            else
                nodeEditService.SnapSelectedNodeToGrid(mouseDownId);
            nodeEditService.EndMove();
            selectionService.UpdateSelectedPositionAsync().RunInBackground();
            isDraggingSelectedNode = false;
        }

        mouseDownId = PointerId.Empty;
        zoneDragIds = null;

        if (moveTimerRunning)
        {
            moveTimerRunning = false;
            moveTimer?.Change(Timeout.Infinite, Timeout.Infinite);
        }

        if (isMoving)
        {
            Cursor = "default";
            isMoving = false;
            applicationEvents.TriggerUIStateChanged(); // Restore the cursor without waiting for the next event
        }
    }

    const double LabelDragThreshold = 4;

    bool IsBeyondDragThreshold(PointerEvent e) =>
        Math.Abs(e.ClientX - mouseDownClient.X) > LabelDragThreshold
        || Math.Abs(e.ClientY - mouseDownClient.Y) > LabelDragThreshold;

    // A band can start anywhere except on the edit handles, which have their own drags.
    static bool CanStartRubberBand(PointerId pressedId) =>
        !pressedId.IsLinkHandle && !pressedId.IsResize && !pressedId.IsLinePoint && !pressedId.IsLineMidPoint;

    // Selects the nodes inside the finished rubber band (null when it was canceled or too small).
    async Task CompleteRubberBandAsync(Task<Rect?> selection)
    {
        if (await selection is not { } band)
            return;

        List<NodeId> nodeIds;
        using (var model = modelMgr.UseModel())
        {
            var zoom = model.Zoom;
            nodeIds = RubberBandSelection
                .FindNodes(
                    model.Root,
                    band,
                    node => NodeViewPolicy.IsChildrenShown(node, zoom),
                    node => node.Visibility != NodeVisibility.Hidden || viewOptions.RevealHiddenNodes
                )
                .Select(node => node.Id)
                .ToList();
        }
        if (nodeIds.Count == 0)
            return;

        await selectionService.AddToSelectionAsync(nodeIds);
        await selectionService.UpdateSelectedPositionAsync();
    }

    // Finds the drop target under the cursor and completes (or cancels) the link drag. Pointer
    // capture keeps e.TargetId at the pressed handle for the whole drag, so the drop target must
    // be hit-tested at the release position instead.
    async Task CompleteLinkDragAsync(PointerEvent e)
    {
        if (e.Type == "pointercancel")
        {
            manualEditService.CancelLinkDrag();
            applicationEvents.TriggerUIStateChanged();
            return;
        }

        var elementId = await screenService.GetElementIdAtPointAsync(e.ClientX, e.ClientY);
        var canvasPos = await GetCanvasPosAsync(e);

        // Canvas/container drops open the icon selector dialog before completing; the drag
        // state itself is reset synchronously, so refresh the UI right away to hide the
        // preview line while the dialog is open.
        var completion = manualEditService.CompleteLinkDragAsync(PointerId.Parse(elementId), canvasPos);
        applicationEvents.TriggerUIStateChanged();
        await completion;
        applicationEvents.TriggerUIStateChanged();
    }

    // The pointer-up position in canvas (svg-local) pixels; null if the canvas bounds are
    // unknown. e.OffsetX/Y cannot be used: pointer capture makes them relative to the pressed
    // link handle.
    async Task<Pos?> GetCanvasPosAsync(PointerEvent e)
    {
        if (
            await screenService.GetBoundingRectangle(PointerId.CanvasElementId) is not ElementBoundingRectangle svgBound
        )
            return null;
        return new Pos(e.ClientX - svgBound.X, e.ClientY - svgBound.Y);
    }

    // Fires when a button has been held for MoveDelay without release: switches to the "move"
    // cursor to signal that the drag gesture is active.
    void OnMoveTimer(object? state)
    {
        moveTimerRunning = false;
        Cursor = "move";
        isMoving = true;
        applicationEvents.TriggerUIStateChanged();
    }
}

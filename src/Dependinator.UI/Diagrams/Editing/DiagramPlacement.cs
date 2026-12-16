using Dependinator.UI.Diagrams.Interaction;
using Dependinator.UI.Modeling.Models;
using Dependinator.UI.Shared.Types;

namespace Dependinator.UI.Diagrams.Editing;

// Shared placement logic for adding manual nodes and notes at a clicked canvas position
// (used by ManualEditService and NoteService, which mirror each other's add flows).
static class DiagramPlacement
{
    // The container a new item is added into: the clicked container node when it is shown as an
    // expanded box, else the clicked node's parent, else the root.
    public static Node ResolveContainer(IModel model, PointerId pointerId)
    {
        if (pointerId.IsNode && model.Nodes.TryGetValue(pointerId.NodeId, out var node) && !node.IsRoot)
        {
            if (NodeViewPolicy.IsContainerView(node, model.Zoom))
                return node;
            if (node.Parent is { } parent)
                return parent;
        }
        return model.Root;
    }

    // Maps a pointer event's screen position to canvas (root) coordinates, then into the
    // container's inner child space, where the new item's boundary is expressed.
    public static Pos ToContainerLocal(IModel model, Node container, PointerEvent e) =>
        ToContainerLocal(model, container, new Pos(e.OffsetX, e.OffsetY));

    // Same mapping for an explicit canvas-local (svg element) position, used when the pointer
    // event's offset is unusable (pointer capture retargets offsets to the pressed element).
    public static Pos ToContainerLocal(IModel model, Node container, Pos canvasPos)
    {
        var svgX = canvasPos.X * model.Zoom + model.Offset.X;
        var svgY = canvasPos.Y * model.Zoom + model.Offset.Y;

        var (parentPos, parentZoom) = container.GetPosAndZoom();
        var zoom = container.ContainerZoom * parentZoom;
        var localX = (svgX - parentPos.X - container.ContainerOffset.X * parentZoom) / zoom;
        var localY = (svgY - parentPos.Y - container.ContainerOffset.Y * parentZoom) / zoom;
        return new Pos(localX, localY);
    }

    // The identity name of a manual node or note: the parent's full name and the typed short
    // name joined by a dot (mirroring parsed node names). Top-level items (empty parent name)
    // keep just the short name.
    public static string ComposeFullName(string parentName, string shortName) =>
        string.IsNullOrEmpty(parentName) ? shortName : $"{parentName}.{shortName}";

    // The first of "Name", "Name 2", "Name 3", … not already used under the parent (full name is
    // the node identity, so the same short name can still be used under other parents).
    public static string UniqueShortName(IModel model, string parentName, string baseName)
    {
        for (var i = 1; ; i++)
        {
            var candidate = i == 1 ? baseName : $"{baseName} {i}";
            var fullName = ComposeFullName(parentName, candidate);
            if (!model.Nodes.ContainsKey(NodeId.FromName(fullName)))
                return candidate;
        }
    }

    // "Name 3f9a2c": a name that no other branch of the repo makes for a node of its own (the
    // first free name is the same one on every branch). For a drawn node whose name is not
    // shown, in a model that is shared through its repo.
    public static string RandomShortName(IModel model, string parentName, string baseName)
    {
        while (true)
        {
            var bytes = new byte[3];
            Random.Shared.NextBytes(bytes);
            var candidate = $"{baseName} {Convert.ToHexString(bytes).ToLowerInvariant()}";
            if (!model.Nodes.ContainsKey(NodeId.FromName(ComposeFullName(parentName, candidate))))
                return candidate;
        }
    }
}

using Dependinator.UI.Modeling.Models;
using Dependinator.UI.Shared.Types;

namespace Dependinator.UI.Modeling;

// A node's name is its identity, so code that is moved or whose namespace is renamed comes
// from a parse as a new node, and the old one goes with what the user set on it. This guesses
// which new node is the old one, at the one moment both are known: a refresh has added the
// new nodes and is about to remove the ones it did not get (StructureService.ClearNotUpdated).
// A new node is taken as an old one when it has the same short name and type, and no other
// node of either group has: "App.Core.Parser" moved to "App.Parsing.Parser". A container whose
// own name changed is taken as the old one when all of its children that were matched came
// from that one ("App.Core" renamed to "App.Kernel").
// What is carried over: the alias, the colors, the icon, hidden or dimmed, and a container's
// own arrangement. A node's place is carried when its container is the same or the match of
// the old one. Lines (bends, labels) are not carried.
static class RenameGuess
{
    // Returns how many nodes got the user's part of a node that is about to be removed.
    public static int CarryOver(IModel model)
    {
        var stamp = model.UpdateStamp;
        var stale = model.Nodes.Values.Where(n => !n.IsManual && !n.IsRoot && n.UpdateStamp != stamp).ToList();
        if (stale.Count == 0)
            return 0;
        var added = model.Nodes.Values.Where(n => !n.IsManual && !n.IsRoot && n.AddedStamp == stamp).ToList();
        if (added.Count == 0)
            return 0;

        // Same short name and type, one of each
        Dictionary<Node, Node> matches = [];
        var addedByKey = added.ToLookup(Key);
        foreach (var group in stale.GroupBy(Key))
        {
            if (group.Count() == 1 && addedByKey[group.Key].ToList() is [var newNode])
                matches[group.Single()] = newNode;
        }

        // A container with a new name: its matched children are all in one new container, and
        // that one has no matched children from elsewhere. Found level by level, since a
        // renamed namespace renames everything in it.
        for (bool isFound = true; isFound; )
        {
            isFound = false;
            var claimed = matches.Values.ToHashSet();
            foreach (var oldParent in stale.Where(n => !matches.ContainsKey(n) && n.Children.Count > 0))
            {
                var newParents = oldParent
                    .Children.Select(c => matches.GetValueOrDefault(c)?.Parent)
                    .OfType<Node>()
                    .Distinct()
                    .ToList();
                if (newParents is not [var newParent] || claimed.Contains(newParent))
                    continue;
                if (newParent.AddedStamp != stamp || newParent.Type != oldParent.Type || newParent.IsRoot)
                    continue;
                // Every matched child of the new container came from the old one
                if (matches.Any(m => m.Value.Parent == newParent && m.Key.Parent != oldParent))
                    continue;
                matches[oldParent] = newParent;
                claimed.Add(newParent);
                isFound = true;
            }
        }

        int count = 0;
        foreach (var (oldNode, newNode) in matches)
        {
            bool isSameContainer =
                oldNode.Parent == newNode.Parent || matches.GetValueOrDefault(oldNode.Parent) == newNode.Parent;
            if (Carry(oldNode, newNode, isSameContainer))
                count++;
        }
        return count;
    }

    static (string, Dependinator.Core.Parsing.NodeType) Key(Node node) => (node.ShortName, node.Type);

    static bool Carry(Node from, Node to, bool isSameContainer)
    {
        bool isCarried = false;
        if (from.Alias is not null)
        {
            to.SetAlias(from.Alias);
            isCarried = true;
        }
        if (from.CustomColor is not null)
        {
            to.CustomColor = from.CustomColor;
            isCarried = true;
        }
        if (from.CustomIconName is not null || from.CustomIconColor is not null)
        {
            (to.CustomIconName, to.CustomIconColor) = (from.CustomIconName, from.CustomIconColor);
            isCarried = true;
        }
        if (from.UserVisibility != NodeVisibility.Visible)
        {
            to.SetUserVisibility(from.UserVisibility);
            isCarried = true;
        }
        if (from.IsChildrenLayoutCustomized)
        {
            to.IsChildrenLayoutCustomized = true;
            (to.ContainerZoom, to.ContainerOffset) = (from.ContainerZoom, from.ContainerOffset);
            isCarried = true;
        }
        if (isSameContainer && from.Boundary != Rect.None)
        {
            to.Boundary = from.Boundary;
            // Only a place someone chose is the user's: the rest the layout makes again
            isCarried |= from.Parent.IsChildrenLayoutCustomized;
        }
        return isCarried;
    }
}

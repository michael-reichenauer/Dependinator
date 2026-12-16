using Dependinator.Core.Shared;
using Dependinator.UI.Modeling.Models;
using Dependinator.UI.Shared.Types;

namespace Dependinator.UI.Modeling;

// A node's name is its identity, so code that is moved or whose namespace is renamed comes
// from a parse as a new node, and the old one goes with what the user set on it. This guesses
// which new node is the old one, at the one moment both are known: a refresh has added the
// new nodes and is about to remove the ones it did not get (StructureService.ClearNotUpdated).
// A new node is taken as an old one when it has the same short name and type in the same source
// (the node at the top), and no other node of either group has: "App.Core.Parser" moved to
// "App.Parsing.Parser". A container whose own name changed is taken as the old one when all of
// its children that were matched came from that one ("App.Core" renamed to "App.Kernel"), and
// then everything in it is taken by its name in there, also names that several nodes have.
// What is carried over: the alias, the colors, the icon, hidden or dimmed, and a container's
// own arrangement. A node's place is carried when the user arranged its container, and that
// is the same or the match of the old one; elsewhere the layout places it. What names the old
// node follows it: rules, allowed dependencies, accepted cycles, and the labels and bends of
// its lines (RenamedRefs). The notes, zones and nodes the user drew in a renamed container
// are moved to the new one (a refresh keeps a container for what is drawn in it, so without
// a match it stays, with them).
static class RenameGuess
{
    // What a refresh carried over: the names of the nodes that got the user's part of a node
    // that is about to be removed, the ids of the lines that got a label or bends, and
    // whether rules (or what goes with them) name other nodes now.
    public record Carried(IReadOnlyList<string> Nodes, IReadOnlyList<string> Lines, bool IsRules)
    {
        // The drawn nodes (notes, zones) that were moved to another container: the shared
        // files name their old container, which is going, so here the model says where they are
        public IReadOnlyList<string> Drawn { get; init; } = [];

        // Rules that came into the model beside the ones it had (a source's own, brought into
        // a workspace model): added to what the shared files say, where IsRules replaces it
        public bool IsRulesAdded { get; init; }

        public static readonly Carried None = new([], [], false);
        public bool IsEmpty => Nodes.Count == 0 && Lines.Count == 0 && !IsRules && Drawn.Count == 0 && !IsRulesAdded;

        public Carried With(Carried other) =>
            new([.. Nodes, .. other.Nodes], [.. Lines, .. other.Lines], IsRules || other.IsRules)
            {
                Drawn = [.. Drawn, .. other.Drawn],
                IsRulesAdded = IsRulesAdded || other.IsRulesAdded,
            };
    }

    // names: each node that is going by its name, with the name of the node it is now. The
    // rules follow by those once the old nodes are removed (RenamedRefs.Renames).
    public static Carried CarryOver(
        IModel model,
        IStructureService structure,
        out IReadOnlyDictionary<string, string> names
    )
    {
        names = new Dictionary<string, string>();
        var stamp = model.UpdateStamp;
        // What the user drew in a container follows it only after a parse without errors:
        // code that is gone from a parse with errors may only not compile, and a note that
        // was moved does not go back when its container is there again. Until then the
        // container stays for what is drawn in it, as before.
        var isDrawnFollowing = model.ParseProblems.Count == 0;
        var gone = Gone(model, isDrawnFollowing);
        if (gone.Count == 0)
            return Carried.None;
        var added = model.Nodes.Values.Where(n => !n.IsManual && !n.IsRoot && n.AddedStamp == stamp).ToList();
        if (added.Count == 0)
            return Carried.None;
        var sourceRoots = ModelPaths.IsWorkspace(model.Path)
            ? model.WorkspaceSources.Select(s => s.RootName).OfType<string>().ToHashSet(StringComparer.Ordinal)
            : [];
        (string, Dependinator.Core.Parsing.NodeType, Node) Key(Node node) =>
            (node.ShortName, node.Type, Source(node, sourceRoots));

        // Same short name and type in the same source, one of each
        Dictionary<Node, Node> matches = [];
        var addedByKey = added.ToLookup(Key);
        foreach (var group in gone.GroupBy(Key))
        {
            if (group.ToList() is [var oldNode] && addedByKey[group.Key].ToList() is [var newNode])
                matches[oldNode] = newNode;
        }

        // The containers the matched children of a new container came from
        Dictionary<Node, HashSet<Node>> origins = [];
        void AddOrigin(Node oldNode, Node newNode)
        {
            if (!origins.TryGetValue(newNode.Parent, out var parents))
                origins[newNode.Parent] = parents = [];
            parents.Add(oldNode.Parent);
        }
        foreach (var (oldNode, newNode) in matches)
            AddOrigin(oldNode, newNode);

        // A container with a new name: its matched children are all in one new container, and
        // that one has no matched children from elsewhere. Found level by level, since a
        // renamed namespace renames everything in it.
        var claimed = matches.Values.ToHashSet();
        var containers = gone.Where(n => !matches.ContainsKey(n) && n.Children.Count > 0).ToList();
        for (bool isFound = true; isFound; )
        {
            isFound = false;
            foreach (var oldParent in containers)
            {
                if (matches.ContainsKey(oldParent))
                    continue;
                Node? newParent = null;
                bool isOne = true;
                foreach (var child in oldParent.Children)
                {
                    if (!matches.TryGetValue(child, out var newChild))
                        continue;
                    isOne &= newParent is null || newParent == newChild.Parent;
                    newParent = newChild.Parent;
                }
                if (!isOne || newParent is null || claimed.Contains(newParent))
                    continue;
                if (newParent.AddedStamp != stamp || newParent.Type != oldParent.Type || newParent.IsRoot)
                    continue;
                if (origins[newParent].Count != 1 || Source(newParent, sourceRoots) != Source(oldParent, sourceRoots))
                    continue;
                matches[oldParent] = newParent;
                claimed.Add(newParent);
                AddOrigin(oldParent, newParent);
                isFound = true;
            }
        }

        // Everything else in a renamed container is the node of that name in the new one
        var isGone = gone.ToHashSet();
        Queue<Node> renamed = new(matches.Keys.Where(n => n.Children.Count > 0));
        while (renamed.TryDequeue(out var oldParent))
        {
            var newParent = matches[oldParent];
            foreach (var group in oldParent.Children.Where(c => isGone.Contains(c)).GroupBy(c => (c.ShortName, c.Type)))
            {
                if (group.ToList() is not [var oldChild] || matches.ContainsKey(oldChild))
                    continue;
                var sameNamed = newParent
                    .Children.Where(c => (c.ShortName, c.Type) == group.Key && !c.IsManual)
                    .ToList();
                if (sameNamed is not [var newChild] || newChild.AddedStamp != stamp || !claimed.Add(newChild))
                    continue;
                matches[oldChild] = newChild;
                if (oldChild.Children.Count > 0)
                    renamed.Enqueue(oldChild);
            }
        }

        // A container stays for what the user drew in it when it has no match to move that
        // to, and so does every container around it: those are not renamed, whatever was
        // matched to them (the old node would stay beside the new one, both with its look)
        for (bool isDropped = true; isDropped; )
        {
            isDropped = false;
            foreach (var oldNode in matches.Keys.ToList())
            {
                if (!Stays(oldNode))
                    continue;
                matches.Remove(oldNode);
                isDropped = true;
            }
        }
        bool Stays(Node node) =>
            node.Children.Any(c => c.IsManual ? !matches.ContainsKey(node) : !isGone.Contains(c) || Stays(c));
        if (matches.Count == 0)
            return Carried.None;

        // What the user set on a new node while the parse was drawn stays: a container
        // arranged by then keeps its arrangement and the places in it
        var arrangedByNow = matches.Values.Where(n => n.IsChildrenLayoutCustomized).ToHashSet();
        List<string> carried = [];
        HashSet<Node> placed = [];
        foreach (var (oldNode, newNode) in matches)
        {
            // A place is the user's only in a container the user arranged, and it is one in
            // that container. A node that was shown as all of its container (pass-through)
            // has no place of its own.
            bool isPlaceCarried =
                oldNode.Parent.IsChildrenLayoutCustomized
                && !oldNode.IsPassThrough
                && oldNode.Boundary != Rect.None
                && !arrangedByNow.Contains(newNode.Parent)
                && (oldNode.Parent == newNode.Parent || matches.GetValueOrDefault(oldNode.Parent) == newNode.Parent);
            if (isPlaceCarried)
            {
                newNode.Boundary = oldNode.Boundary;
                placed.Add(newNode);
            }
            if (Carry(oldNode, newNode) || isPlaceCarried)
                carried.Add(newNode.Name);
        }

        // A container that got its arrangement back places only children without a place
        // (NodeLayout), so the ones that got no place back must not keep the place the layout
        // gave them while the parse was drawn: it can be under a child that got its place back.
        foreach (var container in matches.Values.Where(n => n.IsChildrenLayoutCustomized && !arrangedByNow.Contains(n)))
        {
            foreach (var child in container.Children.Where(c => !placed.Contains(c) && !c.IsManual))
            {
                child.Boundary = Rect.None;
                container.IsChildrenLayoutRequired = true;
            }
        }
        names = matches.ToDictionary(m => m.Key.Name, m => m.Value.Name);
        var lines = RenamedRefs.CarryLines(model, matches, placed);

        // What the user drew in a container goes with it; the old one is then empty and removed
        List<string> drawn = [];
        foreach (var (oldNode, newNode) in matches)
        {
            foreach (var child in oldNode.Children.Where(c => c.IsManual).ToList())
            {
                if (structure.MoveNode(model, child.Name, newNode.Name))
                    drawn.Add(child.Name);
            }
        }
        return new(carried, lines, false) { Drawn = drawn };
    }

    // The nodes the refresh is about to remove, as StructureService.ClearNotUpdated decides:
    // not got from this parse, at no end of a link that was, and with nothing left in it. A
    // container the parser never names itself (an external namespace) is old by its stamp at
    // every refresh, and stays for as long as something is in it.
    // isDrawnFollowing: what the user drew in a container does not keep it (see CarryOver).
    static List<Node> Gone(IModel model, bool isDrawnFollowing)
    {
        var stamp = model.UpdateStamp;
        Dictionary<Node, bool> isGone = [];
        bool IsGone(Node node)
        {
            if (isGone.TryGetValue(node, out var known))
                return known;
            bool isLinked =
                node.SourceLinks.Any(l => !l.IsManual && l.UpdateStamp == stamp)
                || node.TargetLinks.Any(l => !l.IsManual && l.UpdateStamp == stamp);
            // Every child is asked (no short cut), so each node is decided once. What the user
            // drew in it does not count: it keeps the container only while that has no match
            // to move it to (CarryOver).
            bool result = !node.IsManual && !node.IsRoot && node.UpdateStamp != stamp && !isLinked;
            foreach (var child in node.Children.Where(c => !(c.IsManual && isDrawnFollowing)))
                result &= IsGone(child);
            return isGone[node] = result;
        }
        return model.Nodes.Values.Where(IsGone).ToList();
    }

    // The source a node is in: the root of a workspace model's source (which can be shown
    // inside another source), else the node at the top. A node is only taken as one of the
    // same source, since two sources often have files of the same name ("index.ts"), and one
    // can be taken out as another is put in.
    static Node Source(Node node, HashSet<string> sourceRoots)
    {
        while (!node.IsRoot && !node.Parent.IsRoot && !sourceRoots.Contains(node.Name))
            node = node.Parent;
        return node;
    }

    static bool Carry(Node from, Node to)
    {
        bool isCarried = false;
        if (from.Alias is not null && to.Alias is null)
        {
            to.SetAlias(from.Alias);
            isCarried = true;
        }
        if (from.CustomColor is not null && to.CustomColor is null)
        {
            to.CustomColor = from.CustomColor;
            isCarried = true;
        }
        if (
            (from.CustomIconName is not null || from.CustomIconColor is not null)
            && to.CustomIconName is null
            && to.CustomIconColor is null
        )
        {
            (to.CustomIconName, to.CustomIconColor) = (from.CustomIconName, from.CustomIconColor);
            isCarried = true;
        }
        if (from.UserVisibility != NodeVisibility.Visible && to.UserVisibility == NodeVisibility.Visible)
        {
            to.SetUserVisibility(from.UserVisibility);
            isCarried = true;
        }
        if (from.IsChildrenLayoutCustomized && !to.IsChildrenLayoutCustomized)
        {
            to.IsChildrenLayoutCustomized = true;
            (to.ContainerZoom, to.ContainerOffset) = (from.ContainerZoom, from.ContainerOffset);
            isCarried = true;
        }
        return isCarried;
    }
}

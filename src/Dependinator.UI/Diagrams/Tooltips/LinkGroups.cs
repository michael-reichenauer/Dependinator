using Dependinator.UI.Modeling.Models;

namespace Dependinator.UI.Diagrams.Tooltips;

// A line's links summed up for its hover card. A line often stands for hundreds of links, so
// the card does not list links: it groups them by where they start and end, at the first level
// where they differ. All ends of one side lie inside some deepest node (often a namespace a few
// levels below the line's own end); the groups of that side are that node's children. A child
// with nearly all the links is opened in turn, so a stray link elsewhere does not leave one
// group with everything in it. So the line Demo.UI → Demo.Core reads "Diagrams → Utils 412,
// Modeling → Parsing 230", a line between two types lists their members, and a line of one link
// is that link.
static class LinkGroups
{
    // A group with more than this share of a side's links is split into the nodes inside it.
    const double Dominance = 0.9;

    public readonly record struct Pair(Node Source, Node Target, int Count);

    public readonly record struct Place(Node Node, int Count);

    // The links grouped by both ends, the largest group first.
    public static IReadOnlyList<Pair> Pairs(IReadOnlyCollection<Link> links)
    {
        var sourceGroup = Grouper([.. links.Select(link => link.Source)], Dominance);
        var targetGroup = Grouper([.. links.Select(link => link.Target)], Dominance);
        return links
            .GroupBy(link => (Source: sourceGroup(link.Source), Target: targetGroup(link.Target)))
            .Select(group => new Pair(group.Key.Source, group.Key.Target, group.Count()))
            .OrderByDescending(pair => pair.Count)
            .ThenBy(pair => pair.Source.LongName, StringComparer.Ordinal)
            .ThenBy(pair => pair.Target.LongName, StringComparer.Ordinal)
            .ToList();
    }

    // The far ends of a stub's links (the ends outside the container that the stub's node, from,
    // is in) grouped into places, the largest first. Ends that are all in one other part of the
    // model are grouped like a line's, inside that part (Area): "Uses in Shared", then its types.
    // Ends spread around the stub's own part are grouped by where they branch off from it: the
    // other projects of its solution, the other namespaces of its project, each external library.
    public static (Node? Area, IReadOnlyList<Place> Places) Places(IReadOnlyCollection<Node> ends, Node from)
    {
        if (CommonAncestor(ends) is not { } common)
            return (null, []);

        HashSet<Node> fromChain = [from];
        for (var node = from; !node.IsRoot; node = node.Parent)
            fromChain.Add(node.Parent);

        var isAround = fromChain.Contains(common);
        // Not opened further: the heading names the area, so every place must be in it
        var group = isAround ? end => Branch(end, fromChain) : Grouper(ends, dominance: 1);
        // An end that is the common ancestor itself is a group of its own, beside its children
        var area = ends.Contains(common) && !common.IsRoot ? common.Parent : common;
        var places = ends.GroupBy(group)
            .Select(g => new Place(g.Key, g.Count()))
            .OrderByDescending(place => place.Count)
            .ThenBy(place => place.Node.LongName, StringComparer.Ordinal)
            .ToList();
        // "Externals" is no part of the model to name: its libraries are the places
        var hasArea = !isAround && !fromChain.Contains(area) && area.Type != Parsing.NodeType.Externals;
        return (hasArea ? area : null, places);
    }

    // The node with the end in it that hangs off the chain of the stub's ancestors. All external
    // libraries hang off the root as one node, which says little: there it is the library.
    static Node Branch(Node end, HashSet<Node> fromChain)
    {
        var node = end;
        var below = end;
        while (!node.IsRoot && !fromChain.Contains(node.Parent))
        {
            below = node;
            node = node.Parent;
        }
        return node.Type == Parsing.NodeType.Externals ? below : node;
    }

    // Maps an end to its group: the child of the ends' common ancestor that the end is in, or
    // the common ancestor itself for an end that is that node (all ends the same node, or a link
    // to a type beside links to its members). A child with more than the dominance share of all
    // the ends is opened the same way, and so on down.
    static Func<Node, Node> Grouper(IReadOnlyCollection<Node> ends, double dominance)
    {
        var counts = ends.GroupBy(end => end).ToDictionary(group => group.Key, group => group.Count());
        Dictionary<Node, Node> groups = [];
        var top = CommonAncestor(counts.Keys);
        List<Node> inside = [.. counts.Keys];
        while (top is not null)
        {
            var byChild = inside.ToLookup(end => ChildToward(top, end));
            var dominant = byChild.FirstOrDefault(group =>
                group.Key != top
                && group.Any(end => end != group.Key)
                && group.Sum(end => counts[end]) > dominance * ends.Count
            );
            foreach (var group in byChild.Where(group => group != dominant))
            foreach (var end in group)
                groups[end] = group.Key;
            top = dominant?.Key;
            inside = dominant?.ToList() ?? [];
        }
        return end => groups[end];
    }

    // The child of top that the node is in; top for top itself.
    static Node ChildToward(Node top, Node node)
    {
        while (node != top && node.Parent != top)
            node = node.Parent;
        return node;
    }

    static Node? CommonAncestor(IEnumerable<Node> nodes)
    {
        Node? common = null;
        foreach (var node in nodes)
            common = common is null ? node : CommonAncestor(common, node);
        return common;
    }

    static Node CommonAncestor(Node a, Node b)
    {
        if (a == b)
            return a;
        var depthA = Depth(a);
        var depthB = Depth(b);
        for (; depthA > depthB; depthA--)
            a = a.Parent;
        for (; depthB > depthA; depthB--)
            b = b.Parent;
        while (a != b && !a.IsRoot)
        {
            a = a.Parent;
            b = b.Parent;
        }
        return a;
    }

    static int Depth(Node node)
    {
        var depth = 0;
        for (var n = node; !n.IsRoot; n = n.Parent)
            depth++;
        return depth;
    }
}

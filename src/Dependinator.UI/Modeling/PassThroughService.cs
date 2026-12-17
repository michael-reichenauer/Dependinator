using Dependinator.Core.Parsing;
using Dependinator.UI.Modeling.Models;
using Dependinator.UI.Shared.Types;

namespace Dependinator.UI.Modeling;

// Marks namespace nodes that mirror their assembly's name (e.g. the "Dependinator" -> "Core"
// chain inside "Dependinator.Core.dll") as pass-through: invisible containers that exactly fill
// their parent, so their contents appear to be shown directly in the assembly node. A namespace
// only qualifies while it is the sole child at its level; when e.g. a second base namespace
// appears, the flag is cleared and the node renders normally again. The same goes for the folders
// that only lead to a project's source files (the "src" of a TypeScript project): a folder that
// is the sole child of the project, and of such a folder.
static class PassThroughService
{
    // isCodeChanged: the nodes are as a parse of changed code left them (the end of a refresh),
    // so a node that is pass-through now and was not before became one by a change of the code.
    // In every other call (a model was loaded, a source's diagram was brought in) the flags are
    // only worked out again, since they are not saved.
    public static void UpdatePassThroughFlags(IModel model, bool isCodeChanged = false)
    {
        var previous = model.Nodes.Values.Where(n => n.IsPassThrough).ToHashSet();

        foreach (var node in model.Nodes.Values)
            node.IsPassThrough = false;

        foreach (var moduleNode in model.Nodes.Values.Where(IsModuleNode))
        {
            var chain = MarkPassThroughChain(moduleNode);
            if (chain.Count > 0 && !chain.All(previous.Contains))
                NormalizeChainTransforms(moduleNode, chain, isCodeChanged);
        }

        foreach (var projectNode in model.Nodes.Values.Where(IsFolderProjectNode))
        {
            var chain = MarkFolderChain(projectNode);
            if (!chain.All(previous.Contains))
                NormalizeChainTransforms(projectNode, chain, isCodeChanged);
        }

        // Nodes that reverted to normal rendering have a container transform fitted to the large
        // pass-through boundary; re-fit it to their own (small) stored boundary.
        foreach (var node in previous.Where(n => !n.IsPassThrough))
            NodeLayout.FitContainerTransform(node);

        // A pass-through node has no stored boundary, so adding it flagged its parent for a
        // layout (Node.AddChild), on every load of a saved model too. There is nothing to lay
        // out there, and the flag stayed until the parent was opened on screen: the saved model
        // (and so the cloud sync's content hash) changed with what the user had looked at.
        foreach (var node in model.Nodes.Values.Where(n => n.IsPassThrough))
        {
            if (NodeLayout.IsFilledByPassThrough(node.Parent))
                node.Parent.IsChildrenLayoutRequired = false;
        }
    }

    // Solution assemblies are parsed with NodeType.Assembly; external assemblies under the
    // $Externals node are only synthesized from link targets and get NodeType.Parent.
    static bool IsModuleNode(Models.Node node) =>
        node.Type == NodeType.Assembly || node.Parent is { Type: NodeType.Externals };

    // A project whose source is all in one folder: the node above a sole folder.
    static bool IsFolderProjectNode(Models.Node node) =>
        !node.IsRoot && node.Type != NodeType.Folder && node.Children is [{ Type: NodeType.Folder }];

    static List<Models.Node> MarkFolderChain(Models.Node projectNode)
    {
        List<Models.Node> chain = [];
        var current = projectNode;
        while (current.Children is [{ Type: NodeType.Folder } child])
        {
            child.IsPassThrough = true;
            chain.Add(child);
            current = child;
        }

        return chain;
    }

    static List<Models.Node> MarkPassThroughChain(Models.Node moduleNode)
    {
        List<Models.Node> chain = [];
        var baseNameSegments = GetModuleBaseNameSegments(moduleNode);
        var namePrefix = $"{moduleNode.Name}.";

        var current = moduleNode;
        while (current.Children.Count == 1)
        {
            var child = current.Children[0];
            if (child.Type is not (NodeType.Namespace or NodeType.Parent))
                break;
            if (!child.Name.StartsWith(namePrefix, StringComparison.Ordinal))
                break;

            var relativeSegments = child.Name[namePrefix.Length..].Split('.');
            if (relativeSegments.Length > baseNameSegments.Length)
                break;
            if (!relativeSegments.SequenceEqual(baseNameSegments.Take(relativeSegments.Length)))
                break;

            child.IsPassThrough = true;
            chain.Add(child);
            current = child;
        }

        return chain;
    }

    // The transforms of the module node and intermediate pass-through nodes are compensated by
    // the derived pass-through boundaries, so reset them to identity to keep the effective
    // boundary at the module's own size; then fit the deepest node's transform, which is what
    // actually positions the visible content.
    static void NormalizeChainTransforms(Models.Node moduleNode, IReadOnlyList<Models.Node> chain, bool isCodeChanged)
    {
        foreach (var node in new[] { moduleNode }.Concat(chain.SkipLast(1)))
        {
            node.ContainerZoom = 1;
            node.ContainerOffset = Pos.None;
        }

        // A container the user arranged keeps the transform it has, also when that is the one a
        // new container starts with: it is part of what the user set (shared in the repo's files
        // and synced between devices), and this runs at every load of a model, since the flags
        // are not saved. A fit depends on the device's layout density, so two devices with
        // different densities each wrote their own zoom into the user's part after every load,
        // and sent it to the other for ever. Only when the code changed is the transform one made
        // for the small box the node had before, and fitted once (the later edit wins between
        // devices). A zoom that no container can have (a hand-edited file) is fitted as well.
        var deepest = chain[^1];
        var isKept = deepest.IsChildrenLayoutCustomized && !isCodeChanged && deepest.ContainerZoom > 0;
        if (!isKept)
            NodeLayout.FitContainerTransform(deepest);
    }

    // E.g. "Dependinator.Core (dll)" => ["Dependinator", "Core"]
    static string[] GetModuleBaseNameSegments(Models.Node moduleNode)
    {
        var baseName = moduleNode.LongName;
        if (baseName.EndsWith(" (dll)", StringComparison.OrdinalIgnoreCase))
            baseName = baseName[..^6];
        else if (baseName.EndsWith(" (exe)", StringComparison.OrdinalIgnoreCase))
            baseName = baseName[..^6];
        else if (
            baseName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)
            || baseName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
        )
        {
            baseName = baseName[..^4];
        }

        return baseName.Split('.');
    }
}

using Dependinator.UI.Modeling.Dtos;
using Dependinator.UI.Modeling.Models;
using Dependinator.UI.Shared.Types;

namespace Dependinator.UI.Modeling;

// Brings the user's work on a source's own model into a workspace model that gets that source:
// where the nodes are and how they are drawn (aliases, colors, icons, hidden or dimmed), the notes,
// zones and other nodes the user drew in it, the lines the user routed or labelled, and the
// rules, allowed dependencies and accepted cycles that are about its nodes only.
// Only what is inside the source's root is taken: the root's place among the workspace's sources,
// the shared Externals and a project another source shows are the workspace model's own.
static class SourceLayout
{
    // sourceModel: the source's own saved model; rootName: the source's root in the workspace
    // model. A node is named as in its own model, but for the names under a root that the
    // workspace renamed on a name clash (WorkspaceItems.Renamed); a C# project's nodes are not
    // named by their solution, so what is in the root goes by the tree, never by the name.
    // Returns whether the workspace model got a rule (or what goes with them) it did not have.
    public static bool Apply(IModel model, IStructureService structure, ModelDto sourceModel, string rootName)
    {
        if (SourceRootName(sourceModel, rootName) is not { } sourceRootName)
            return false;
        if (!model.Nodes.TryGetValue(NodeId.FromName(rootName), out var root))
            return false;

        var names = new NameMap(sourceRootName, rootName);
        var inRoot = Own(model, root).Select(n => n.Name).ToHashSet(StringComparer.Ordinal);
        var sourceNodes = InRoot(sourceModel.Nodes, sourceRootName);

        foreach (var dto in sourceNodes)
        {
            var name = names.ToWorkspace(dto.Name);
            if (model.Nodes.TryGetValue(NodeId.FromName(name), out var node))
            {
                if (inRoot.Contains(name))
                    node.SetFromDto(WithLayout(node.ToDto(), dto, isRoot: node == root));
            }
            else if (dto.IsManual && names.ToWorkspace(dto.ParentName) is var parentName && inRoot.Contains(parentName))
            {
                structure.SetNodeDto(model, dto with { Name = name, ParentName = parentName });
                inRoot.Add(name);
            }
        }

        var sourceNames = sourceNodes.Select(n => n.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var dto in sourceModel.Links.Where(l => l.IsManual))
        {
            if (!sourceNames.Contains(dto.SourceName) || !sourceNames.Contains(dto.TargetName))
                continue;
            var source = names.ToWorkspace(dto.SourceName);
            var target = names.ToWorkspace(dto.TargetName);
            if (inRoot.Contains(source) && inRoot.Contains(target))
                structure.SetLinkDto(model, dto with { SourceName = source, TargetName = target });
        }

        ApplyLines(model, structure, sourceModel, names, inRoot);
        var isRules = ApplyRules(model, sourceModel, names, sourceNames, inRoot);

        var nodes = Own(model, root);
        foreach (var node in nodes)
        {
            MemberCard.RestoreLayoutState(node);
            // A node that is new since the source's model was saved has no place yet
            if (node.Children.Any(child => child.Boundary == Rect.None))
                node.IsChildrenLayoutRequired = true;
        }
        ModelService.RequireChildrenLayoutIfOlder(nodes, sourceModel.LayoutVersion);
        model.BumpVisibilityVersion();
        model.BumpStructureVersion();
        return isRules;
    }

    // A source as the workspace model has it right after a parse, in the form of the source's
    // own model: what the source's shared files are applied to when they say what its diagram
    // looks like (ModelFiles.ApplyTo), for Apply to bring into the workspace model. Null when
    // the model has no such root.
    public static ModelDto? Parsed(IModel model, string rootName)
    {
        if (!model.Nodes.TryGetValue(NodeId.FromName(rootName), out var root))
            return null;
        return model.SerializeToDto() with
        {
            Nodes = [.. Own(model, root).Select(n => n == root ? n.ToDto() with { ParentName = "" } : n.ToDto())],
        };
    }

    // Whether the workspace model names the source's root another way than the source's own
    // saved model does (a name clash with another source): the source's files then name its
    // root, and for some languages all in it, by names the workspace model does not have.
    public static bool IsRootRenamed(ModelDto savedModel, string rootName) =>
        SourceRootName(savedModel, rootName) is { } ownName && ownName != rootName;

    // Whether the files say something about a node of the source as parsed. They name nodes
    // as the source's own model does, so they say nothing about a source whose root the
    // workspace renamed on a name clash (the saved model's names are mapped, see Apply).
    public static bool IsAbout(Sharing.ModelFiles files, ModelDto parsed)
    {
        var said = Sharing.LayoutFile.NodesIn(files.Layout);
        return said.Count == 0 || parsed.Nodes.Any(n => said.Contains(n.Name));
    }

    // The source's root, the nodes in it and the lines between them that the user routed or
    // labelled: what Apply can have brought in. (The root's place among the sources is said
    // on its container's line, which stays the workspace model's own.)
    public static RenameGuess.Carried Brought(IModel model, string rootName)
    {
        if (!model.Nodes.TryGetValue(NodeId.FromName(rootName), out var root))
            return RenameGuess.Carried.None;
        var nodes = Own(model, root).ToHashSet();
        return new(
            [.. nodes.Select(n => n.Name)],
            [
                .. model
                    .Lines.Values.Where(l =>
                        (l.HasLabel || l.IsSegmentsUserSet) && nodes.Contains(l.Source) && nodes.Contains(l.Target)
                    )
                    .Select(l => l.Id.Value),
            ],
            false
        );
    }

    // The source's root and what is in it, parents before children, without the other
    // sources that are shown inside it (SourceNesting): those are diagrams of their own.
    static IReadOnlyList<Node> Own(IModel model, Node root)
    {
        var otherRoots = model
            .WorkspaceSources.Select(s => s.RootName)
            .Where(name => name is not null && name != root.Name)
            .ToHashSet(StringComparer.Ordinal);
        List<Node> own = [];
        var pending = new Stack<Node>([root]);
        while (pending.TryPop(out var node))
        {
            own.Add(node);
            foreach (var child in node.Children.Where(c => !otherRoots.Contains(c.Name)).Reverse())
                pending.Push(child);
        }
        return own;
    }

    // The root of the source in its own model: a node of the top level, named as in the
    // workspace model, or the only one of the source's kind there when the workspace renamed it.
    static string? SourceRootName(ModelDto sourceModel, string rootName)
    {
        var roots = sourceModel
            .Nodes.Where(n => n.ParentName == "" && n.Type == nameof(Parsing.NodeType.Solution))
            .Select(n => n.Name)
            .ToList();
        return roots.Contains(rootName) ? rootName
            : roots.Count == 1 ? roots[0]
            : null;
    }

    // The nodes of the source's own model that are in its root, parents before children.
    static IReadOnlyList<NodeDto> InRoot(IReadOnlyList<NodeDto> nodes, string rootName)
    {
        var children = nodes.ToLookup(n => n.ParentName, StringComparer.Ordinal);
        List<NodeDto> inRoot = [];
        var pending = new Queue<NodeDto>(nodes.Where(n => n.Name == rootName));
        var seen = new HashSet<string>(StringComparer.Ordinal);
        while (pending.TryDequeue(out var node))
        {
            if (!seen.Add(node.Name))
                continue;
            inRoot.Add(node);
            foreach (var child in children[node.Name])
                pending.Enqueue(child);
        }
        return inRoot;
    }

    // The workspace node as parsed, with what the user set on it in the source's own model. The
    // root keeps its place among the sources and the visibility it inherits there.
    static NodeDto WithLayout(NodeDto node, NodeDto source, bool isRoot) =>
        node with
        {
            Boundary = isRoot ? node.Boundary : source.Boundary,
            Offset = source.Offset,
            Zoom = source.Zoom,
            Color = source.Color ?? node.Color,
            CustomColor = source.CustomColor,
            Alias = source.Alias,
            IconName = source.IconName,
            IconColor = source.IconColor,
            Visibility = source.Visibility,
            IsUserSetHidden = source.IsUserSetHidden,
            ParentVisibility = isRoot ? node.ParentVisibility : source.ParentVisibility,
            IsParentSetHidden = isRoot ? node.IsParentSetHidden : source.IsParentSetHidden,
            IsChildrenLayoutCustomized = source.IsChildrenLayoutCustomized,
            IsPrivateMembersShown = source.IsPrivateMembersShown,
            IsChildrenLayoutRequired = source.IsChildrenLayoutRequired,
        };

    // The lines inside the source's root that the user routed, described or labelled. Line ids
    // are hashes of the end names, so each line of the workspace model is looked up by the names
    // its ends have in the source's own model. A label that waits for its line (a split line,
    // shown only once rendered) is kept by its id, which holds only when no name was changed.
    static void ApplyLines(
        IModel model,
        IStructureService structure,
        ModelDto sourceModel,
        NameMap names,
        IReadOnlySet<string> inRoot
    )
    {
        var lines = sourceModel.Lines.DistinctBy(l => l.LineId).ToDictionary(l => l.LineId);
        var applied = new HashSet<string>();
        foreach (var line in model.Lines.Values.ToList())
        {
            if (!inRoot.Contains(line.Source.Name) || !inRoot.Contains(line.Target.Name))
                continue;

            var source = names.ToSource(line.Source.Name);
            var target = names.ToSource(line.Target.Name);
            var sourceId =
                line.IsDirect ? LineId.FromDirect(source, target)
                : line.IsInheritance ? LineId.FromInheritance(source, target)
                : LineId.From(source, target);
            if (!lines.TryGetValue(sourceId.Value, out var dto))
                continue;

            applied.Add(dto.LineId);
            structure.SetLineLayoutDto(
                model,
                dto with
                {
                    LineId = line.Id.Value,
                    Description = null, // Parsed, so taken from this parse only
                    Source = dto.Source is null ? null : line.Source.Name,
                    Target = dto.Target is null ? null : line.Target.Name,
                }
            );
        }

        if (!names.IsSame)
            return;
        foreach (var dto in sourceModel.Lines.Where(l => !applied.Contains(l.LineId)))
        {
            if (dto.Label is null && dto.LabelDescription is null)
                continue;
            if (model.Lines.ContainsKey(LineId.FromId(dto.LineId)))
                continue; // A line of the workspace model that is not in the root
            if (inRoot.Contains(dto.Source ?? "") && inRoot.Contains(dto.Target ?? ""))
                structure.SetLineLayoutDto(
                    model,
                    dto with
                    {
                        SegmentPoints = [],
                        IsSegmentsUserSet = false,
                        Description = null,
                    }
                );
        }
    }

    // The rules, the rules not to suggest again, the allowed dependencies and the accepted
    // cycles of the source's own model whose nodes are all inside the source's root (a rule
    // about an external is not taken: Externals is the workspace model's own). What the
    // workspace model already says about the same nodes stays as it is (a rule it has, or
    // has dismissed, an allowed dependency, a decision about the same cycle).
    static bool ApplyRules(
        IModel model,
        ModelDto sourceModel,
        NameMap names,
        IReadOnlySet<string> sourceNames,
        IReadOnlySet<string> inRoot
    )
    {
        // A name of the source's own model as the workspace model has it, if it is in the root
        bool IsInRoot(IEnumerable<string> used) =>
            used.All(name => sourceNames.Contains(name) && inRoot.Contains(names.ToWorkspace(name)));
        ArchitectureRule Rule(ArchitectureRule rule) =>
            rule with
            {
                FromName = names.ToWorkspace(rule.FromName),
                ToName = names.ToWorkspace(rule.ToName),
                LayerNames = rule.LayerNames is { } layers ? [.. layers.Select(names.ToWorkspace)] : null,
            };
        IEnumerable<string> NamesOf(ArchitectureRule rule) => [rule.FromName, rule.ToName, .. rule.NodeNames];

        var (rulesVersion, cyclesVersion) = (model.RulesVersion, model.AcceptedCyclesVersion);
        foreach (var rule in Model.RulesOf(sourceModel).Where(r => IsInRoot(NamesOf(r))))
        {
            if (!model.DismissedRules.Any(d => d.IsFor(Rule(rule))))
                model.AddRule(Rule(rule));
        }
        foreach (var dismissed in Model.DismissedRulesOf(sourceModel).Where(d => IsInRoot(NamesOf(d.Rule))))
        {
            var workspace = dismissed with { Rule = Rule(dismissed.Rule) };
            if (!model.DismissedRules.Contains(workspace) && !model.Rules.Contains(workspace.Rule))
                model.AddDismissedRule(workspace);
        }
        foreach (
            var allowed in Model
                .AllowedViolationsOf(sourceModel)
                .Where(a => IsInRoot([a.FromName, a.ToName, a.SourceName, a.TargetName, .. LayersOf(a)]))
        )
        {
            var workspace = allowed with
            {
                FromName = names.ToWorkspace(allowed.FromName),
                ToName = names.ToWorkspace(allowed.ToName),
                SourceName = names.ToWorkspace(allowed.SourceName),
                TargetName = names.ToWorkspace(allowed.TargetName),
                LayersKey = string.Join('\n', LayersOf(allowed).Select(names.ToWorkspace)),
            };
            if (!model.AllowedViolations.Any(a => a.IsSameDependency(workspace)))
                model.AddAllowedViolation(workspace);
        }
        foreach (
            var cycle in Model.AcceptedCyclesOf(sourceModel).Where(c => IsInRoot([c.ContainerName, .. c.MemberNames]))
        )
        {
            var workspace = new AcceptedCycle(
                names.ToWorkspace(cycle.ContainerName),
                [.. cycle.MemberNames.Select(names.ToWorkspace)],
                cycle.Reason,
                cycle.IsToFix
            );
            if (!model.AcceptedCycles.Any(c => c.IsSameCycle(workspace)))
                model.AddAcceptedCycle(workspace);
        }
        return model.RulesVersion != rulesVersion || model.AcceptedCyclesVersion != cyclesVersion;
    }

    static IEnumerable<string> LayersOf(AllowedViolation allowed) =>
        allowed.LayersKey == "" ? [] : allowed.LayersKey.Split('\n');

    // The names under a root that the workspace renamed: the root and the names it prefixes.
    sealed record NameMap(string SourceRootName, string RootName)
    {
        public bool IsSame => SourceRootName == RootName;

        public string ToWorkspace(string name) => Renamed(name, SourceRootName, RootName);

        public string ToSource(string name) => Renamed(name, RootName, SourceRootName);

        static string Renamed(string name, string from, string to) =>
            name == from ? to
            : name.StartsWith(from + ".", StringComparison.Ordinal) ? to + name[from.Length..]
            : name;
    }
}

using Dependinator.Core.Parsing;
using Dependinator.Core.Shared;
using Dependinator.UI.Modeling.Dtos;
using Dependinator.UI.Shared.Types;

// The core in-memory model types — Node, Link, Line and their strongly-typed ids — together with
// the Model container and ModelMgr that owns the currently loaded model.
namespace Dependinator.UI.Modeling.Models;

interface IModel : IDisposable
{
    DateTime UpdateStamp { get; set; }
    string Path { get; set; }
    Node Root { get; }
    Rect ViewRect { get; set; }
    double Zoom { get; set; }
    Pos Offset { get; set; }

    // Whether test projects are included when this model's solution is parsed.
    bool IncludeTestProjects { get; set; }

    // What the model and its cloud copy had in common at their last sync (CloudSyncMark); null
    // for a model that was never synced, such as one just made by a parse.
    CloudSyncMark? CloudSync { get; set; }

    // For a workspace model: the user's choice of the sources it is made of (empty until chosen).
    IReadOnlyList<WorkspaceSource> WorkspaceSources { get; set; }

    // Monotonic counter of structural changes (nodes/links added or removed, or view state that
    // changes how links resolve to lines, see BumpStructureVersion); lets consumers detect that
    // cached, structure-derived state (e.g. representative lines) is still valid. Line changes
    // do not count: lines are derived state themselves.
    int StructureVersion { get; }

    // Invalidates structure-derived state without a node/link change, e.g. after the explorer's
    // line focus changed (RepLineService resolves lines from it).
    void BumpStructureVersion();

    // A counter of the user's dim, hide and show changes (SetNodeVisibilityCommand), so the
    // list of dimmed and hidden nodes can be cached like structure-derived state.
    int VisibilityVersion { get; }
    void BumpVisibilityVersion();

    // The dependency explorer's subject while its lines are shown (see DependenciesService and
    // RepLineService); null when no explorer lines are shown. Transient; changes must bump
    // StructureVersion.
    LineFocus? LineFocus { get; set; }

    IReadOnlyDictionary<NodeId, Node> Nodes { get; }
    IReadOnlyDictionary<LinkId, Link> Links { get; }
    IReadOnlyDictionary<LineId, Line> Lines { get; }

    // The user's architecture rules (persisted with the model) and a counter of changes to
    // them, so rule evaluations can be cached like structure-derived state.
    IReadOnlyList<ArchitectureRule> Rules { get; }
    int RulesVersion { get; }
    void AddRule(ArchitectureRule rule);
    void RemoveRule(ArchitectureRule rule);

    // Replaces the rule (the same nodes) with one that has another reason, in its place.
    void ReplaceRule(ArchitectureRule rule);

    // The rules the user does not want suggested again; a change bumps RulesVersion.
    IReadOnlyList<DismissedRule> DismissedRules { get; }
    void AddDismissedRule(DismissedRule dismissed);
    void RemoveDismissedRule(DismissedRule dismissed);

    // Dependencies that break a rule but are allowed, with why; a change bumps RulesVersion.
    IReadOnlyList<AllowedViolation> AllowedViolations { get; }
    void AddAllowedViolation(AllowedViolation allowed);
    void RemoveAllowedViolation(AllowedViolation allowed);

    // The circular dependencies the user accepted as intended (persisted with the model), with a
    // change counter like the rules'.
    IReadOnlyList<AcceptedCycle> AcceptedCycles { get; }
    int AcceptedCyclesVersion { get; }
    void AddAcceptedCycle(AcceptedCycle accepted);
    void RemoveAcceptedCycle(AcceptedCycle accepted);

    // The problems the last parse found (persisted with the model), replaced by each parse, with
    // a change counter like the rules'.
    IReadOnlyList<ParseProblem> ParseProblems { get; }
    int ParseProblemsVersion { get; }
    void SetParseProblems(IReadOnlyList<ParseProblem> problems);

    void TryAddNode(Node node);
    void TryAddLink(Link link);
    void TryAddLine(Line line);

    // Line labels whose line does not exist right now (a split line before its next render, a
    // line recreated after its node moved): applied by TryAddLine when the line comes back.
    IReadOnlyDictionary<LineId, PendingLineLabel> PendingLineLabels { get; }
    void SetPendingLineLabel(LineId lineId, PendingLineLabel label);

    void RemoveNode(Node node);
    void RemoveLink(Link link);
    void RemoveLine(Line line);

    void Clear();

    ModelDto SerializeToDto();
    void SetFromDto(string path, ModelDto modelDto);
}

// A line label waiting for its line; the endpoint names say whether it can still come back.
record PendingLineLabel(
    string? Label,
    string? Description,
    string? SourceName,
    string? TargetName,
    double? Position = null
)
{
    public static PendingLineLabel From(Line line, string? sourceName, string? targetName) =>
        new(line.Label, line.LabelDescription, sourceName, targetName, line.IsLabelMoved ? line.LabelPosition : null);

    public void ApplyTo(Line line)
    {
        line.SetLabel(Label, Description);
        line.SetLabelPosition(Position);
    }
}

class Model : IModel
{
    readonly Action disposeAction;
    readonly Dictionary<LineId, PendingLineLabel> pendingLineLabels = [];

    public Model(Action disposeAction)
    {
        this.disposeAction = disposeAction;
        InitModel();
    }

    public void Dispose() => disposeAction();

    public string Path { get; set; } = "";
    public DateTime UpdateStamp { get; set; }
    public Rect ViewRect { get; set; } = Rect.None;
    public double Zoom { get; set; } = 0;
    public Pos Offset { get; set; } = Pos.None;
    public bool IncludeTestProjects { get; set; }
    public CloudSyncMark? CloudSync { get; set; }
    public IReadOnlyList<WorkspaceSource> WorkspaceSources { get; set; } = [];

    public Node Root { get; private set; } = null!;

    public int StructureVersion { get; private set; }

    public void BumpStructureVersion() => StructureVersion++;

    public int VisibilityVersion { get; private set; }

    public void BumpVisibilityVersion() => VisibilityVersion++;

    public LineFocus? LineFocus { get; set; }

    Dictionary<NodeId, Node> nodes { get; } = [];
    Dictionary<LinkId, Link> links { get; } = [];
    Dictionary<LineId, Line> lines { get; } = [];

    public IReadOnlyDictionary<NodeId, Node> Nodes => nodes;
    public IReadOnlyDictionary<LinkId, Link> Links => links;
    public IReadOnlyDictionary<LineId, Line> Lines => lines;

    readonly List<ArchitectureRule> rules = [];
    public IReadOnlyList<ArchitectureRule> Rules => rules;
    public int RulesVersion { get; private set; }

    public void AddRule(ArchitectureRule rule)
    {
        if (rules.Contains(rule))
            return;
        rules.Add(rule);
        RulesVersion++;
    }

    public void RemoveRule(ArchitectureRule rule)
    {
        if (rules.Remove(rule))
            RulesVersion++;
    }

    public void ReplaceRule(ArchitectureRule rule)
    {
        var index = rules.IndexOf(rule);
        if (index < 0 || rules[index].Reason == rule.Reason)
            return;
        rules[index] = rule;
        RulesVersion++;
    }

    readonly List<DismissedRule> dismissedRules = [];
    public IReadOnlyList<DismissedRule> DismissedRules => dismissedRules;

    // One entry per rule: a new reason replaces the old one.
    public void AddDismissedRule(DismissedRule dismissed)
    {
        dismissedRules.Remove(dismissed);
        dismissedRules.Add(dismissed);
        RulesVersion++;
    }

    public void RemoveDismissedRule(DismissedRule dismissed)
    {
        if (dismissedRules.Remove(dismissed))
            RulesVersion++;
    }

    readonly List<AllowedViolation> allowedViolations = [];
    public IReadOnlyList<AllowedViolation> AllowedViolations => allowedViolations;

    // One entry per dependency: a new reason replaces the old one.
    public void AddAllowedViolation(AllowedViolation allowed)
    {
        if (allowedViolations.Contains(allowed))
            return;
        allowedViolations.RemoveAll(a => a.IsSameDependency(allowed));
        allowedViolations.Add(allowed);
        RulesVersion++;
    }

    public void RemoveAllowedViolation(AllowedViolation allowed)
    {
        if (allowedViolations.Remove(allowed))
            RulesVersion++;
    }

    readonly List<AcceptedCycle> acceptedCycles = [];
    public IReadOnlyList<AcceptedCycle> AcceptedCycles => acceptedCycles;
    public int AcceptedCyclesVersion { get; private set; }

    public void AddAcceptedCycle(AcceptedCycle accepted)
    {
        if (acceptedCycles.Contains(accepted))
            return;
        acceptedCycles.Add(accepted);
        AcceptedCyclesVersion++;
    }

    public void RemoveAcceptedCycle(AcceptedCycle accepted)
    {
        if (acceptedCycles.Remove(accepted))
            AcceptedCyclesVersion++;
    }

    IReadOnlyList<ParseProblem> parseProblems = [];
    public IReadOnlyList<ParseProblem> ParseProblems => parseProblems;
    public int ParseProblemsVersion { get; private set; }

    public void SetParseProblems(IReadOnlyList<ParseProblem> problems)
    {
        parseProblems = problems;
        ParseProblemsVersion++;
    }

    public ModelDto SerializeToDto() =>
        new()
        {
            Name = Path,
            Zoom = Zoom,
            Offset = Offset,
            ViewRect = ViewRect,
            IncludeTestProjects = IncludeTestProjects,
            CloudSync = CloudSync,
            WorkspaceSources =
            [
                .. WorkspaceSources.Select(s => new WorkspaceSourceDto
                {
                    Path = s.Path,
                    IsIncluded = s.IsIncluded,
                    RootName = s.RootName,
                    IsInModel = s.IsInModel,
                    ShownIn = s.ShownIn,
                }),
            ],
            LayoutVersion = NodeLayout.CurrentLayoutVersion,
            Rules = [.. rules.Where(r => r.Kind == RuleKind.MustNotUse).Select(ToDto)],
            KindRules = [.. rules.Where(r => r.Kind != RuleKind.MustNotUse).Select(ToDto)],
            DismissedRules =
            [
                .. dismissedRules
                    .Where(d => d.Rule.Kind == RuleKind.MustNotUse)
                    .Select(d => ToDto(d.Rule) with { Reason = d.Reason }),
            ],
            KindDismissedRules =
            [
                .. dismissedRules
                    .Where(d => d.Rule.Kind != RuleKind.MustNotUse)
                    .Select(d => ToDto(d.Rule) with { Reason = d.Reason }),
            ],
            AllowedViolations = [.. allowedViolations.Where(a => a.RuleKind == RuleKind.MustNotUse).Select(ToDto)],
            KindAllowedViolations = [.. allowedViolations.Where(a => a.RuleKind != RuleKind.MustNotUse).Select(ToDto)],
            AcceptedCycles =
            [
                .. acceptedCycles.Select(a => new AcceptedCycleDto
                {
                    Container = a.ContainerName,
                    Members = a.MemberNames,
                    Reason = a.Reason,
                    IsToFix = a.IsToFix,
                }),
            ],
            ParseProblems =
            [
                .. parseProblems.Select(p => new ParseProblemDto
                {
                    Message = p.Message,
                    ErrorCount = p.ErrorCount,
                    NodeName = p.NodeName,
                    Source = p.Source,
                }),
            ],
            Nodes = [.. nodes.Values.Select(n => FileSpanPaths.ToRelative(ToSaved(n.ToDto()), Path))],
            Links = [.. links.Values.Select(l => l.ToDto())],
            Lines =
            [
                .. lines
                    .Values.Where(l =>
                        !l.IsDirect && (l.SegmentPoints.Count > 0 || l.Description is not null || l.HasLabel)
                    )
                    .Select(l => new LineDto()
                    {
                        LineId = l.Id.Value,
                        SegmentPoints = [.. l.SegmentPoints],
                        IsSegmentsUserSet = l.IsSegmentsUserSet,
                        Description = l.Description,
                        Label = l.Label,
                        LabelDescription = l.LabelDescription,
                        LabelPosition = l.HasLabel && l.IsLabelMoved ? l.LabelPosition : null,
                        Source = l.HasLabel ? l.Source.Name : null,
                        Target = l.HasLabel ? l.Target.Name : null,
                        Ends = new(l.Source.Name, l.Target.Name, l.IsInheritance),
                    }),
                // A pending label is kept while both its nodes exist (the line may come back);
                // one whose node is gone is dropped here.
                .. pendingLineLabels
                    .Where(p => HasNode(p.Value.SourceName) && HasNode(p.Value.TargetName))
                    .Select(p => new LineDto()
                    {
                        LineId = p.Key.Value,
                        SegmentPoints = [],
                        Label = p.Value.Label,
                        LabelDescription = p.Value.Description,
                        LabelPosition = p.Value.Position,
                        Source = p.Value.SourceName,
                        Target = p.Value.TargetName,
                    }),
            ],
        };

    // An unknown name (an older file without endpoint names) counts as present.
    bool HasNode(string? name) => name is null || nodes.ContainsKey(NodeId.FromName(name));

    public IReadOnlyDictionary<LineId, PendingLineLabel> PendingLineLabels => pendingLineLabels;

    public void SetPendingLineLabel(LineId lineId, PendingLineLabel label) => pendingLineLabels[lineId] = label;

    public void SetFromDto(string path, ModelDto modelDto)
    {
        Path = path;
        Zoom = modelDto.Zoom;
        Offset = modelDto.Offset;
        ViewRect = modelDto.ViewRect;
        IncludeTestProjects = modelDto.IncludeTestProjects;
        CloudSync = modelDto.CloudSync;
        WorkspaceSources =
        [
            .. modelDto.WorkspaceSources.Select(s => new WorkspaceSource(
                s.Path,
                s.IsIncluded,
                s.RootName,
                s.IsInModel,
                s.ShownIn
            )),
        ];
        rules.Clear();
        rules.AddRange(RulesOf(modelDto));
        dismissedRules.Clear();
        dismissedRules.AddRange(DismissedRulesOf(modelDto));
        allowedViolations.Clear();
        allowedViolations.AddRange(AllowedViolationsOf(modelDto));
        RulesVersion++;
        acceptedCycles.Clear();
        acceptedCycles.AddRange(AcceptedCyclesOf(modelDto));
        AcceptedCyclesVersion++;
        SetParseProblems([
            .. modelDto.ParseProblems.Select(p => new ParseProblem(p.Message, p.ErrorCount, p.NodeName, p.Source)),
        ]);
        // Nodes and links will be set by model service in separate worker thread
    }

    // The rules and what goes with them as a saved model has them (also read by SourceLayout)
    internal static IReadOnlyList<ArchitectureRule> RulesOf(ModelDto modelDto) =>
        [
            .. modelDto
                .Rules.Select(r => new ArchitectureRule(r.From, r.To, r.Reason ?? ""))
                .Concat(modelDto.KindRules.Select(ToRule).OfType<ArchitectureRule>())
                .Distinct(),
        ];

    internal static IReadOnlyList<DismissedRule> DismissedRulesOf(ModelDto modelDto) =>
        [
            .. modelDto
                .DismissedRules.Select(r => DismissedRule.Of(new ArchitectureRule(r.From, r.To), r.Reason ?? ""))
                .Concat(
                    modelDto
                        .KindDismissedRules.Select(r =>
                            ToRule(r) is { } rule ? DismissedRule.Of(rule, r.Reason ?? "") : null
                        )
                        .OfType<DismissedRule>()
                )
                .Distinct(),
        ];

    internal static IReadOnlyList<AllowedViolation> AllowedViolationsOf(ModelDto modelDto) =>
        [
            .. modelDto
                .AllowedViolations.Select(a => new AllowedViolation(
                    a.From,
                    a.To,
                    a.Source,
                    a.Target,
                    a.Reason ?? "",
                    a.IsToFix
                ))
                .Concat(modelDto.KindAllowedViolations.Select(ToAllowed).OfType<AllowedViolation>())
                .DistinctBy(a => (a.RuleKind, a.FromName, a.ToName, a.LayersKey, a.SourceName, a.TargetName)),
        ];

    internal static IReadOnlyList<AcceptedCycle> AcceptedCyclesOf(ModelDto modelDto) =>
        [
            .. modelDto
                .AcceptedCycles.Select(a => new AcceptedCycle(a.Container, a.Members, a.Reason ?? "", a.IsToFix))
                .Distinct(),
        ];

    // A rule of another kind than "must not use" (ModelDto.KindRules); null for a kind this version
    // does not know (skipped, like an older version skips them all). Layers without their list are
    // the top and bottom layer.
    internal static ArchitectureRule? ToRule(RuleDto r)
    {
        var kind = (RuleKind)r.Kind;
        if (kind == RuleKind.MustNotUse || !Enum.IsDefined(kind))
            return null;
        if (kind == RuleKind.Layers)
            return ArchitectureRule.ForLayers(
                r.Layers is { Count: >= 2 } layers ? [.. layers] : [r.From, r.To],
                r.Reason ?? ""
            );
        if (ArchitectureRule.IsOneNodeKind(kind))
            return ArchitectureRule.ForNode(kind, r.From, r.Reason ?? "");
        return new ArchitectureRule(r.From, r.To, r.Reason ?? "", kind);
    }

    internal static AllowedViolation? ToAllowed(AllowedViolationDto a)
    {
        var kind = (RuleKind)a.RuleKind;
        if (kind == RuleKind.MustNotUse || !Enum.IsDefined(kind))
            return null;
        var layersKey =
            kind != RuleKind.Layers ? ""
            : a.Layers is { Count: >= 2 } layers ? string.Join('\n', layers)
            : $"{a.From}\n{a.To}";
        return new AllowedViolation(a.From, a.To, a.Source, a.Target, a.Reason ?? "", a.IsToFix, kind, layersKey);
    }

    // A project's folder is saved only in a workspace model, the one that nests sources by it
    // (SourceNesting): elsewhere it would be a path of this machine that nothing reads
    NodeDto ToSaved(NodeDto dto) =>
        dto.Properties.ProjectFolder is null || ModelPaths.IsWorkspace(Path)
            ? dto
            : dto with
            {
                Properties = dto.Properties with { ProjectFolder = null },
            };

    internal static RuleDto ToDto(ArchitectureRule r) =>
        new()
        {
            From = r.FromName,
            To = r.ToName,
            Reason = r.Reason,
            Kind = (int)r.Kind,
            Layers = r.Kind == RuleKind.Layers ? r.NodeNames : null,
        };

    internal static AllowedViolationDto ToDto(AllowedViolation a) =>
        new()
        {
            From = a.FromName,
            To = a.ToName,
            Source = a.SourceName,
            Target = a.TargetName,
            Reason = a.Reason,
            IsToFix = a.IsToFix,
            RuleKind = (int)a.RuleKind,
            Layers = a.LayersKey == "" ? null : a.LayersKey.Split('\n'),
        };

    public void TryAddNode(Node node)
    {
        if (nodes.ContainsKey(node.Id))
            return;
        nodes[node.Id] = node;
        StructureVersion++;
    }

    public void TryAddLink(Link link)
    {
        if (links.ContainsKey(link.Id))
            return;
        links[link.Id] = link;
        StructureVersion++;
    }

    public void TryAddLine(Line line)
    {
        if (lines.ContainsKey(line.Id))
            return;
        lines[line.Id] = line;
        if (pendingLineLabels.Remove(line.Id, out var pending))
            pending.ApplyTo(line);
    }

    public void Clear()
    {
        StructureVersion++;
        nodes.Clear();
        links.Clear();
        lines.Clear();
        pendingLineLabels.Clear();
        LineFocus = null;
        Path = "";
        ViewRect = Rect.None;
        Zoom = 0;
        Offset = Pos.None;
        // Must reset: Clear runs before a model is loaded, and on the uncached path the parse
        // happens before SetFromDto, so a stale value would leak into the next model's parse.
        IncludeTestProjects = false;
        CloudSync = null; // A model made by a parse has none
        WorkspaceSources = [];
        rules.Clear();
        dismissedRules.Clear();
        allowedViolations.Clear();
        RulesVersion++;
        acceptedCycles.Clear();
        AcceptedCyclesVersion++;
        SetParseProblems([]);

        InitModel();
    }

    public void RemoveNode(Node node)
    {
        StructureVersion++;
        var parent = node.Parent;
        nodes.Remove(node.Id);
        parent?.RemoveChild(node);
    }

    public void RemoveLink(Link link)
    {
        StructureVersion++;
        links.Remove(link.Id);

        foreach (var line in link.Lines)
        {
            line.Remove(link);
            if (line.IsEmpty)
                RemoveLine(line);
        }

        // Clear the removed lines so a re-added link (e.g. when its node moves to another
        // parent) gets fresh lines instead of stale references to lines no longer in the model.
        link.Lines.Clear();
        link.Target.Remove(link);
        link.Source.Remove(link);
    }

    public void RemoveLine(Line line)
    {
        // The label waits for the line to come back (its node moved, a link changed kind, a
        // delete was undone); it is dropped at save time once one of its nodes is gone.
        if (line.HasLabel)
            pendingLineLabels[line.Id] = PendingLineLabel.From(line, line.Source.Name, line.Target.Name);
        lines.Remove(line.Id);
        line.RenderAncestor?.RemoveDirectLine(line);
        line.Target.Remove(line);
        line.Source.Remove(line);
    }

    void InitModel()
    {
        Root = new("", null!)
        {
            Type = NodeType.Root,
            Boundary = new Rect(0, 0, 1000, 1000),
            ContainerZoom = 1,
        };

        nodes[Root.Id] = Root;
    }
}

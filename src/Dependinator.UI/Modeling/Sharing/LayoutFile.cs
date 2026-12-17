using System.Text.Json.Nodes;
using Dependinator.UI.Modeling.Dtos;
using Dependinator.UI.Modeling.Models;
using Dependinator.UI.Shared.Types;

namespace Dependinator.UI.Modeling.Sharing;

// How the user made a model look, as text (see LineFile), one subject per line:
//
//   {"option":"includeTestProjects"}
//   {"source":"src/App.slnx","included":true,"shownIn":"Web"}
//   {"in":"App.Core","zoom":0.25,"offset":[10,20],"nodes":{"App.Core.Parsing":[120,40,200,90]}}
//   {"node":"App.Core.Utils","alias":"Utilities","color":"teal","visibility":"Hidden"}
//   {"node":"App.Note 1","drawn":"note","parent":"App","type":"None","text":"Start here"}
//   {"line":["App.UI","App.Core"],"bends":[[410,220]],"label":"reads the model"}
//   {"link":["App.Web","App.Queue"],"type":"None"}
//
// A container whose children the user arranged is one line with the places of all of them
// ([x, y, width, height] in the container): the arrangement is what the user made, and of two
// branches that both changed it a merge keeps one whole, not a mix of the two. A container that
// nobody arranged is not in the file: the layout makes it. Nodes are named as the parser names
// them and a line by its two ends, never by an id.
static class LayoutFile
{
    public const string FileKind = "layout";

    const string Option = "option";
    const string Source = "source";
    const string In = "in";
    const string Node = "node";
    const string Line = "line";
    const string Link = "link";

    const int OptionOrder = 0;
    const int SourceOrder = 1;
    const int InOrder = 2;
    const int NodeOrder = 3;
    const int LineOrder = 4;
    const int LinkOrder = 5;

    const string IncludeTestProjects = "includeTestProjects";
    const string DrawnNote = "note";
    const string DrawnZone = "zone";
    const string DrawnNode = "node";

    // The look of the model as text. previous: the text it replaces. What that text says about
    // nodes the model does not have is kept while keepMissing: the code may be gone only for
    // now (a compile error, a half-done change, a parse that is still running), and removing
    // the line would lose the user's work for good. Without it, what is left of such nodes is
    // dropped. The lines of a kind this version does not know are always kept.
    public static string Write(ModelDto model, string? previous = null, bool keepMissing = true)
    {
        var old = LineFile.Read(previous, SubjectOf);
        var oldEnds = EndsById(old);
        AddEndsOfReadLines(model, oldEnds);
        var names = model.Nodes.Select(n => n.Name).ToHashSet(StringComparer.Ordinal);
        var childrenOf = ChildrenOf(model.Nodes);

        Dictionary<LineSubject, JsonObject> lines = [];
        void Add(int order, string key, JsonObject json) => lines[new(order, key)] = json;

        if (model.IncludeTestProjects)
            Add(OptionOrder, IncludeTestProjects, new JsonObject { [Option] = IncludeTestProjects });

        foreach (var source in model.WorkspaceSources)
        {
            var json = new JsonObject { [Source] = source.Path, ["included"] = source.IsIncluded };
            if (source.ShownIn is not null)
                json["shownIn"] = source.ShownIn;
            Add(SourceOrder, source.Path, json);
        }

        // A line the user bent is bent around the nodes where they are: the container it is
        // drawn in is written like one the user arranged, or a teammate whose layout places
        // the nodes another way (another density, a newer layout) gets the bends beside them.
        Dictionary<string, string> parentOf = new(StringComparer.Ordinal);
        foreach (var node in model.Nodes)
            parentOf[node.Name] = node.ParentName;
        var bentIn = model
            .Lines.Where(IsUserRouted)
            .Select(l => Ends(l, oldEnds) is { } ends ? DrawnIn(ends.Source, ends.Target, parentOf) : null)
            .OfType<string>()
            .ToHashSet(StringComparer.Ordinal);

        foreach (var node in model.Nodes.Where(n => n.IsChildrenLayoutCustomized || bentIn.Contains(n.Name)))
        {
            var places = new SortedDictionary<string, JsonNode>(StringComparer.Ordinal);
            var oldPlaces = old.Lines.GetValueOrDefault(new(InOrder, node.Name))?["nodes"] as JsonObject;
            if (keepMissing && oldPlaces is not null)
            {
                foreach (var (name, place) in oldPlaces.Where(p => !names.Contains(p.Key) && p.Value is not null))
                    places[name] = place!.DeepClone();
            }
            foreach (var child in childrenOf[node.Name].Where(c => c.Boundary is not null && !IsMemberRow(c)))
                places[child.Name] = ToJson(child.Boundary!);
            if (places.Count == 0)
                continue;

            var json = new JsonObject { [In] = node.Name };
            if (node.Zoom is double zoom)
                json["zoom"] = Math.Round(zoom, 6);
            if (node.Offset is { } offset)
                json["offset"] = new JsonArray(Tenths(offset.X), Tenths(offset.Y));
            json["nodes"] = new JsonObject(places.Select(p => KeyValuePair.Create(p.Key, (JsonNode?)p.Value)));
            Add(InOrder, node.Name, json);
        }

        foreach (var node in model.Nodes)
        {
            var json = new JsonObject { [Node] = node.Name };
            if (node.IsManual)
            {
                json["drawn"] =
                    node.IsNote ? DrawnNote
                    : node.IsZone ? DrawnZone
                    : DrawnNode;
                json["parent"] = node.ParentName;
                json["type"] = node.Type;
                json.SetText("text", node.Properties.Description);
                json.SetText("baseColor", node.Color);
            }
            json.SetText("alias", node.Alias);
            json.SetText("color", node.CustomColor);
            json.SetText("icon", node.IconName);
            json.SetText("iconColor", node.IconColor);
            json.SetText("visibility", UserVisibility(node));
            if (json.Count > 1)
                Add(NodeOrder, node.Name, json);
        }

        foreach (var line in model.Lines)
        {
            if (Ends(line, oldEnds) is not { } ends)
                continue; // Read from a saved model and not in the old text: only its hashed id is known
            var json = new JsonObject { [Line] = new JsonArray(ends.Source, ends.Target) };
            json.SetFlag("inherits", ends.IsInheritance);
            if (IsUserRouted(line))
                json["bends"] = new JsonArray([
                    .. line.SegmentPoints.Select(p => (JsonNode)new JsonArray(Whole(p.X), Whole(p.Y))),
                ]);
            json.SetText("label", line.Label);
            json.SetText("about", line.LabelDescription);
            if (line.LabelPosition is double position && (line.Label ?? line.LabelDescription) is not null)
                json["at"] = Math.Round(position, 3);
            if (json.Count > (ends.IsInheritance ? 2 : 1))
                Add(LineOrder, LineKey(ends.Source, ends.Target, ends.IsInheritance), json);
        }

        foreach (var link in model.Links.Where(l => l.IsManual))
        {
            var json = new JsonObject { [Link] = new JsonArray(link.SourceName, link.TargetName) };
            json.SetText("type", link.TargetType);
            json.SetFlag("inherits", link.IsInheritance);
            json.SetFlag("config", link.IsConfiguration);
            Add(LinkOrder, LineSubject.KeyOf([link.SourceName, link.TargetName]), json);
        }

        if (keepMissing)
        {
            foreach (var (subject, json) in old.Lines)
            {
                if (!lines.ContainsKey(subject) && IsOfMissingNode(subject, json, names))
                    lines[subject] = json;
            }
        }

        // A line with nothing of this version's to say is still written for what a newer
        // version said on it, while its nodes are there
        foreach (var (subject, json) in old.Lines)
        {
            if (lines.ContainsKey(subject) || IsOfMissingNode(subject, json, names))
                continue;
            if (subject.Order is not (InOrder or NodeOrder or LineOrder) || json.ContainsKey("drawn"))
                continue;
            if (json.Any(p => !KnownProperties.Contains(p.Key)))
                lines[subject] = new JsonObject(
                    json.Where(p => IdentityProperties.Contains(p.Key) || !KnownProperties.Contains(p.Key))
                        .Select(p => KeyValuePair.Create(p.Key, p.Value?.DeepClone()))
                );
        }

        return LineFile.Write(FileKind, lines, old, KnownProperties);
    }

    // See LineFile.Merge
    public static string Merge(string? origin, string ours, string theirs) =>
        LineFile.Merge(FileKind, origin, ours, theirs, SubjectOf);

    // The model with the look of the text in place of its own: what the text does not say is
    // not set, so a model made from the code alone and this text give the diagram the text was
    // written from. A line about a node the model does not have is left out (see Write).
    // The nodes that the text says something about and the model does not have: code that
    // was removed, renamed past a guess, is on another branch, or did not compile. Their
    // lines are kept in the file (see Write) until the user's next edit after a parse without
    // errors, or until the user removes them (WithoutMissing).
    public static IReadOnlyList<string> MissingIn(string? text, ModelDto model)
    {
        var names = model.Nodes.Select(n => n.Name).ToHashSet(StringComparer.Ordinal);
        SortedSet<string> missing = new(StringComparer.Ordinal);
        foreach (var (subject, json) in LineFile.Read(text, SubjectOf).Lines)
        {
            if (subject.Order == InOrder && json["nodes"] is JsonObject places)
                missing.UnionWith(places.Select(p => p.Key).Where(name => !names.Contains(name)));
            if (!IsOfMissingNode(subject, json, names))
                continue;
            if (subject.Order is InOrder or NodeOrder)
                missing.Add(subject.Key);
            else
                missing.UnionWith(
                    TwoEnds(json, subject.Order == LineOrder ? Line : Link).Where(e => !names.Contains(e))
                );
        }
        return [.. missing];
    }

    // The nodes the text says something of their own about: a line of theirs, an arrangement
    // in them, a place in their container.
    public static IReadOnlySet<string> NodesIn(string? text)
    {
        HashSet<string> nodes = new(StringComparer.Ordinal);
        foreach (var (subject, json) in LineFile.Read(text, SubjectOf).Lines)
        {
            if (subject.Order is InOrder or NodeOrder)
                nodes.Add(subject.Key);
            if (subject.Order == InOrder && json["nodes"] is JsonObject places)
                nodes.UnionWith(places.Select(p => p.Key));
        }
        return nodes;
    }

    // The text without what it says about nodes the model does not have (MissingIn). With
    // only: just the ones named there, the ones the user was shown. Nodes that went missing
    // since (a parse with errors, another branch) keep their lines.
    public static string WithoutMissing(string? text, ModelDto model, IReadOnlyCollection<string>? only = null)
    {
        var names = model.Nodes.Select(n => n.Name).ToHashSet(StringComparer.Ordinal);
        if (only is not null)
        {
            // Every name that is not to go counts as there
            var toGo = only.ToHashSet(StringComparer.Ordinal);
            foreach (var name in MissingIn(text, model).Where(name => !toGo.Contains(name)))
                names.Add(name);
        }
        var old = LineFile.Read(text, SubjectOf);
        Dictionary<LineSubject, JsonObject> lines = [];
        foreach (var (subject, json) in old.Lines)
        {
            if (IsOfMissingNode(subject, json, names))
                continue;
            if (subject.Order == InOrder && json["nodes"] is JsonObject places)
            {
                foreach (var name in places.Select(p => p.Key).Where(name => !names.Contains(name)).ToList())
                    places.Remove(name);
                if (places.Count == 0)
                    continue; // As Write: a container with no place to say is not written
            }
            lines[subject] = json;
        }
        return LineFile.Write(FileKind, lines, old, KnownProperties);
    }

    public static ModelDto Apply(ModelDto model, string? text)
    {
        var file = LineFile.Read(text, SubjectOf).Lines;
        var nodes = new NodeList(model.Nodes);

        ApplyDrawnNodes(nodes, file);
        foreach (var name in nodes.Names)
        {
            var json = file.GetValueOrDefault(new(NodeOrder, name));
            var visibility = ToVisibility(json?.Text("visibility"));
            nodes[name] = nodes[name] with
            {
                Alias = json?.Text("alias"),
                CustomColor = json?.Text("color"),
                IconName = json?.Text("icon"),
                IconColor = json?.Text("iconColor"),
                Visibility = visibility == NodeVisibility.Visible ? null : visibility.ToString(),
                IsUserSetHidden = visibility != NodeVisibility.Visible,
            };
        }
        var arrangedAnew = ApplyPlaces(nodes, file);
        ApplyInheritedVisibility(nodes);

        var sources = file.Where(l => l.Key.Order == SourceOrder).ToDictionary(l => l.Key.Key, l => l.Value);
        return model with
        {
            IncludeTestProjects = file.ContainsKey(new(OptionOrder, IncludeTestProjects)),
            WorkspaceSources =
            [
                .. model.WorkspaceSources.Select(s =>
                    sources.Remove(s.Path, out var json)
                        ? s with
                        {
                            IsIncluded = json.Flag("included"),
                            ShownIn = json.Text("shownIn"),
                        }
                        : s
                ),
                .. sources
                    .OrderBy(s => s.Key, StringComparer.Ordinal)
                    .Select(s => new WorkspaceSourceDto
                    {
                        Path = s.Key,
                        IsIncluded = s.Value.Flag("included"),
                        ShownIn = s.Value.Text("shownIn"),
                    }),
            ],
            Nodes = nodes.ToList(),
            Links = Links(model, file, nodes),
            Lines = Lines(model, file, nodes, arrangedAnew),
        };
    }

    // The nodes the user drew are the text's: one the text does not have is removed, with what
    // is in it, and one the model does not have is added once its parent is there.
    static void ApplyDrawnNodes(NodeList nodes, Dictionary<LineSubject, JsonObject> file)
    {
        var drawn = file.Where(l => l.Key.Order == NodeOrder && l.Value.Text("drawn") is not null)
            .ToDictionary(l => l.Key.Key, l => l.Value);

        var removed = nodes.Names.Where(n => nodes[n].IsManual && !drawn.ContainsKey(n)).ToList();
        removed.ForEach(nodes.Remove);

        var pending = drawn.OrderBy(d => d.Key, StringComparer.Ordinal).ToList();
        while (pending.RemoveAll(d => TrySet(d.Key, d.Value)) > 0) { }
        if (removed.Count > 0)
            nodes.RemoveWithoutParent();

        bool TrySet(string name, JsonObject json)
        {
            var parentName = json.Text("parent") ?? "";
            if (name == "" || !nodes.HasNode(parentName))
                return false;
            var kind = json.Text("drawn");
            var node = nodes.Contains(name)
                ? nodes[name]
                : new NodeDto
                {
                    Name = name,
                    ParentName = parentName,
                    Type = "",
                };
            nodes[name] = node with
            {
                ParentName = parentName,
                Type = json.Text("type") ?? nameof(Parsing.NodeType.None),
                Properties = node.Properties with { Description = json.Text("text") },
                Color = json.Text("baseColor") ?? node.Color,
                IsManual = true,
                IsNote = kind == DrawnNote,
                IsZone = kind == DrawnZone,
            };
            return true;
        }
    }

    // A container of the text has its children where the text says. A child the text does not
    // place keeps its place when the model had the container arranged too (the place was made
    // among these siblings), else it is placed anew. A container the text does not have is
    // the layout's again. Returns the containers whose children the text moved or handed back
    // to the layout.
    static HashSet<string> ApplyPlaces(NodeList nodes, Dictionary<LineSubject, JsonObject> file)
    {
        HashSet<string> arrangedAnew = new(StringComparer.Ordinal);
        var childrenOf = ChildrenOf(nodes.ToList());
        foreach (var name in nodes.Names)
        {
            var node = nodes[name];
            // A line without places is no arrangement (Write keeps one for what a newer version
            // said on it, after the user handed the container back to the layout)
            if (file.GetValueOrDefault(new(InOrder, name)) is not { } json || json["nodes"] is not JsonObject)
            {
                if (node.IsChildrenLayoutCustomized)
                {
                    nodes[name] = node with { IsChildrenLayoutCustomized = false, IsChildrenLayoutRequired = true };
                    arrangedAnew.Add(name);
                }
                continue;
            }

            var places = json["nodes"] as JsonObject;
            var isPlaceLost = false;
            foreach (var child in childrenOf[name])
            {
                if (places?[child.Name].Numbers() is { Count: 4 } place)
                {
                    var boundary = new Rect(place[0], place[1], place[2], place[3]);
                    // The text has whole numbers: a place the layout made to a fraction is the same place
                    if (child.Boundary is not { } was || ToJson(was).Numbers()!.SequenceEqual(place) is false)
                        arrangedAnew.Add(name);
                    nodes[child.Name] = nodes[child.Name] with { Boundary = boundary };
                }
                else if (!node.IsChildrenLayoutCustomized && child.Boundary is not null)
                {
                    nodes[child.Name] = nodes[child.Name] with { Boundary = null };
                    isPlaceLost = true;
                    arrangedAnew.Add(name);
                }
            }

            nodes[name] = nodes[name] with
            {
                IsChildrenLayoutCustomized = true,
                IsChildrenLayoutRequired = node.IsChildrenLayoutRequired || isPlaceLost,
                // A zoom that is none (a hand-edited or badly merged line) is left out: the
                // container then has the zoom a new one starts with
                Zoom = json.Number("zoom") is > 0 and var zoom ? zoom : null,
                Offset = json["offset"].Numbers() is { Count: 2 } offset ? new Pos(offset[0], offset[1]) : null,
            };
        }
        return arrangedAnew;
    }

    // What a node inherits follows from what the user set on its ancestors (Node.Visibility):
    // the outermost dimmed or hidden one decides for all that is in it.
    static void ApplyInheritedVisibility(NodeList nodes)
    {
        var childrenOf = ChildrenOf(nodes.ToList());
        var pending = new Stack<(string Name, NodeVisibility Inherited)>();
        foreach (var top in nodes.Names.Where(n => n == "" || !nodes.Contains(nodes[n].ParentName)))
            pending.Push((top, NodeVisibility.Visible));

        while (pending.TryPop(out var item))
        {
            var (name, inherited) = item;
            var node = nodes[name];
            nodes[name] = node with
            {
                ParentVisibility = inherited == NodeVisibility.Visible ? null : inherited.ToString(),
                IsParentSetHidden = inherited != NodeVisibility.Visible,
            };
            var visibility = inherited != NodeVisibility.Visible ? inherited : ToVisibility(node.Visibility);
            foreach (var child in childrenOf[name])
                pending.Push((child.Name, visibility));
        }
    }

    // The links the user drew are the text's, between nodes the model has.
    static IReadOnlyList<LinkDto> Links(ModelDto model, Dictionary<LineSubject, JsonObject> file, NodeList nodes) =>
        [
            .. model.Links.Where(l => !l.IsManual),
            .. file.Where(l => l.Key.Order == LinkOrder)
                .OrderBy(l => l.Key)
                .Select(l => (Json: l.Value, Ends: l.Value.Texts(Link)!))
                .Where(l => nodes.Contains(l.Ends[0]) && nodes.Contains(l.Ends[1]))
                .Select(l => new LinkDto(l.Ends[0], l.Ends[1], l.Json.Text("type") ?? "")
                {
                    IsManual = true,
                    IsInheritance = l.Json.Flag("inherits"),
                    IsConfiguration = l.Json.Flag("config"),
                }),
        ];

    // The model's lines keep what the layout and the parse made (automatic bends, the parsed
    // description); the user's bends and labels are the text's. An automatic bend was made for
    // where the nodes were: it goes with a line drawn in a container that is arranged anew, and
    // with every line whose ends are not known when any container is.
    static IReadOnlyList<LineDto> Lines(
        ModelDto model,
        Dictionary<LineSubject, JsonObject> file,
        NodeList nodes,
        IReadOnlySet<string> arrangedAnew
    )
    {
        var parentOf = nodes.Names.ToDictionary(n => n, n => nodes[n].ParentName, StringComparer.Ordinal);

        bool IsMoved(LineDto line)
        {
            if (arrangedAnew.Count == 0)
                return false;
            return line.Ends is not { } ends
                || DrawnIn(ends.Source, ends.Target, parentOf) is not { } drawnIn
                || arrangedAnew.Contains(drawnIn);
        }

        List<string> ids = [];
        Dictionary<string, LineDto> lines = [];
        foreach (var line in model.Lines)
        {
            var isUserRouted = IsUserRouted(line);
            var made = line with
            {
                SegmentPoints = isUserRouted || IsMoved(line) ? [] : line.SegmentPoints,
                IsSegmentsUserSet = isUserRouted ? false : line.IsSegmentsUserSet,
                Label = null,
                LabelDescription = null,
                LabelPosition = null,
                Source = null,
                Target = null,
            };
            if (made.SegmentPoints.Count == 0 && made.Description is null)
                continue;
            ids.Add(made.LineId);
            lines[made.LineId] = made;
        }

        foreach (var (_, json) in file.Where(l => l.Key.Order == LineOrder).OrderBy(l => l.Key))
        {
            var ends = json.Texts(Line)!;
            if (!nodes.Contains(ends[0]) || !nodes.Contains(ends[1]))
                continue;
            var isInheritance = json.Flag("inherits");
            var id = (isInheritance ? LineId.FromInheritance(ends[0], ends[1]) : LineId.From(ends[0], ends[1])).Value;
            if (!lines.TryGetValue(id, out var line))
            {
                ids.Add(id);
                line = new LineDto
                {
                    LineId = id,
                    SegmentPoints = [],
                    IsSegmentsUserSet = false,
                };
            }

            var bends = json["bends"] is JsonArray array
                ? array.Select(p => p.Numbers()).OfType<IReadOnlyList<double>>().Where(p => p.Count == 2).ToList()
                : [];
            var label = json.Text("label");
            var about = json.Text("about");
            var hasLabel = label is not null || about is not null;
            lines[id] = line with
            {
                SegmentPoints = bends.Count > 0 ? [.. bends.Select(p => new Pos(p[0], p[1]))] : line.SegmentPoints,
                IsSegmentsUserSet = bends.Count > 0 ? true : line.IsSegmentsUserSet,
                Label = label,
                LabelDescription = about,
                LabelPosition = hasLabel ? json.Number("at") : null,
                Source = hasLabel ? ends[0] : null,
                Target = hasLabel ? ends[1] : null,
                Ends = new(ends[0], ends[1], isInheritance),
            };
        }
        return [.. ids.Select(id => lines[id])];
    }

    // The container a line is drawn in: the nearest one that holds both its ends (they need
    // not be its children: a line can run between nodes of two containers), or the end that
    // holds the other. Null when an end is not in the model.
    static string? DrawnIn(string source, string target, IReadOnlyDictionary<string, string> parentOf)
    {
        if (!parentOf.ContainsKey(source) || !parentOf.ContainsKey(target))
            return null;

        HashSet<string> aboveSource = new(StringComparer.Ordinal);
        for (var n = source; parentOf.ContainsKey(n) && aboveSource.Add(n); n = parentOf[n]) { }
        HashSet<string> seen = new(StringComparer.Ordinal);
        for (var n = target; parentOf.ContainsKey(n) && seen.Add(n); n = parentOf[n])
        {
            if (aboveSource.Contains(n))
                return n;
        }
        return parentOf[source];
    }

    // What a line is about; null for a kind of line this version does not know.
    static LineSubject? SubjectOf(JsonObject json)
    {
        if (json.ContainsKey(Option))
            return json.Text(Option) == IncludeTestProjects ? new(OptionOrder, IncludeTestProjects) : null;
        if (json.ContainsKey(Source))
            return new(SourceOrder, Name(json, Source));
        if (json.ContainsKey(In))
            return new(InOrder, Name(json, In));
        if (json.ContainsKey(Node))
            return new(NodeOrder, Name(json, Node));
        if (json.ContainsKey(Line))
            return new(LineOrder, LineKey(TwoEnds(json, Line)[0], TwoEnds(json, Line)[1], json.Flag("inherits")));
        if (json.ContainsKey(Link))
            return new(LinkOrder, LineSubject.KeyOf(TwoEnds(json, Link)));
        return null;
    }

    static readonly HashSet<string> KnownProperties =
    [
        Option,
        Source,
        "included",
        "shownIn",
        In,
        "zoom",
        "offset",
        "nodes",
        Node,
        "drawn",
        "parent",
        "type",
        "text",
        "baseColor",
        "alias",
        "color",
        "icon",
        "iconColor",
        "visibility",
        Line,
        "inherits",
        "bends",
        "label",
        "about",
        "at",
        Link,
        "config",
    ];

    // The properties that say what a line is about.
    static readonly HashSet<string> IdentityProperties = [In, Node, Line, "inherits"];

    static string Name(JsonObject json, string property) =>
        json.Text(property) ?? throw new FormatException($"'{property}' needs a name");

    static IReadOnlyList<string> TwoEnds(JsonObject json, string property) =>
        json.Texts(property) is { Count: 2 } ends ? ends : throw new FormatException($"'{property}' needs two ends");

    static string LineKey(string source, string target, bool isInheritance) =>
        LineSubject.KeyOf([source, target, isInheritance ? "inherits" : ""]);

    // Whether a line of the old text is about a node the model does not have (now), so that
    // the model cannot say whether the user still wants it.
    static bool IsOfMissingNode(LineSubject subject, JsonObject json, IReadOnlySet<string> names) =>
        subject.Order switch
        {
            InOrder => !names.Contains(subject.Key),
            // A drawn node is no code: when it is gone the user removed it, unless the code
            // it was drawn in is gone
            NodeOrder => !names.Contains(subject.Key)
                && (json.Text("drawn") is null || !names.Contains(json.Text("parent") ?? "")),
            LineOrder => !TwoEnds(json, Line).All(names.Contains),
            LinkOrder => !TwoEnds(json, Link).All(names.Contains),
            _ => false,
        };

    // The ends of a line: as the model that made the DTO knows them, as the old text names the
    // line with this id, or as the label names them.
    static (string Source, string Target, bool IsInheritance)? Ends(
        LineDto line,
        IReadOnlyDictionary<string, (string Source, string Target, bool IsInheritance)> oldEnds
    )
    {
        if (line.Ends is { } ends)
            return (ends.Source, ends.Target, ends.IsInheritance);
        if (oldEnds.TryGetValue(line.LineId, out var named))
            return named;
        if (line.Source is not { } source || line.Target is not { } target)
            return null;
        // A label waiting for its line has its ends; the id tells which line of the two
        return line.LineId == LineId.From(source, target).Value ? (source, target, false)
            : line.LineId == LineId.FromInheritance(source, target).Value ? (source, target, true)
            : null;
    }

    // The ends of the lines the user bent in a model that was read (a saved model, a cloud
    // copy from before the user's part was kept apart): such a line has only its id, a hash
    // of its ends. A line runs between ancestors of a link's ends: two children of the
    // container that holds both, or a node and its parent on the way there, so the ids of
    // those pairs are made until every such line is found.
    static void AddEndsOfReadLines(
        ModelDto model,
        Dictionary<string, (string Source, string Target, bool IsInheritance)> ends
    )
    {
        var unknown = model
            .Lines.Where(l => IsUserRouted(l) && l.Ends is null && l.Source is null && !ends.ContainsKey(l.LineId))
            .Select(l => l.LineId)
            .ToHashSet(StringComparer.Ordinal);
        if (unknown.Count == 0)
            return;

        Dictionary<string, string> parentOf = new(StringComparer.Ordinal);
        foreach (var node in model.Nodes)
            parentOf[node.Name] = node.ParentName;

        List<string> Path(string name)
        {
            List<string> path = [];
            for (var n = name; n != "" && parentOf.ContainsKey(n) && path.Count < 100; n = parentOf[n])
                path.Add(n);
            path.Reverse(); // From the root down
            return path;
        }

        // A line whose ends no link gives any more (the code changed since it was bent) is
        // never found: the search of every pair (the second pass only) stops at a number of
        // them, or each text made of a large read model took seconds.
        const int MaxEveryPairs = 300_000;
        int everyPairs = 0;
        HashSet<(string, string)> tried = [];
        void Try(string source, string target)
        {
            if (unknown.Count == 0 || !tried.Add((source, target)))
                return;
            var (id, inheritId) = (LineId.From(source, target).Value, LineId.FromInheritance(source, target).Value);
            if (unknown.Remove(id))
                ends[id] = (source, target, false);
            if (unknown.Remove(inheritId))
                ends[inheritId] = (source, target, true);
        }

        // First the lines of the default view, then (for what is left, at a cost of the depth
        // squared per link) the lines between any two of them that a view can draw
        foreach (bool isEveryPair in new[] { false, true })
        {
            foreach (var link in model.Links)
            {
                if (unknown.Count == 0 || everyPairs >= MaxEveryPairs)
                    return;
                var (source, target) = (Path(link.SourceName), Path(link.TargetName));
                int common = 0;
                while (common < source.Count && common < target.Count && source[common] == target[common])
                    common++;
                if (isEveryPair)
                {
                    for (int i = common; i < source.Count; i++)
                    for (int j = common; j < target.Count; j++)
                    {
                        everyPairs++;
                        Try(source[i], target[j]);
                    }
                    continue;
                }
                if (common < source.Count && common < target.Count)
                    Try(source[common], target[common]);
                // From the source up to the container of both, and from there down to the target
                for (int i = source.Count - 1; i >= Math.Max(common, 1); i--)
                    Try(source[i], source[i - 1]);
                for (int i = Math.Max(common, 1); i < target.Count; i++)
                    Try(target[i - 1], target[i]);
            }
        }
    }

    static Dictionary<string, (string Source, string Target, bool IsInheritance)> EndsById(FileLines old)
    {
        Dictionary<string, (string, string, bool)> ends = [];
        foreach (var (_, json) in old.Lines.Where(l => l.Key.Order == LineOrder))
        {
            var (source, target) = (TwoEnds(json, Line)[0], TwoEnds(json, Line)[1]);
            var isInheritance = json.Flag("inherits");
            var id = isInheritance ? LineId.FromInheritance(source, target) : LineId.From(source, target);
            ends[id.Value] = (source, target, isInheritance);
        }
        return ends;
    }

    // A member row is placed by its card (MemberCard), by how the card is folded on this device.
    static bool IsMemberRow(NodeDto node) => Enums.To(node.Type, Parsing.NodeType.None).IsMember;

    static bool IsUserRouted(LineDto line) => line.SegmentPoints.Count > 0 && (line.IsSegmentsUserSet ?? true);

    static string? UserVisibility(NodeDto node) =>
        ToVisibility(node.Visibility ?? (node.IsUserSetHidden ? Models.Node.LegacyHiddenVisibility.ToString() : null))
            is var visibility
        && visibility != NodeVisibility.Visible
            ? visibility.ToString()
            : null;

    static NodeVisibility ToVisibility(string? text) =>
        text == nameof(NodeVisibility.Dimmed) ? NodeVisibility.Dimmed
        : text == nameof(NodeVisibility.Hidden) ? NodeVisibility.Hidden
        : NodeVisibility.Visible;

    // The root is named "" and is its own parent by name: it is nobody's child.
    static ILookup<string, NodeDto> ChildrenOf(IEnumerable<NodeDto> nodes) =>
        nodes.Where(n => n.Name != "").ToLookup(n => n.ParentName, StringComparer.Ordinal);

    // Places are whole numbers: nodes are moved and sized on a grid, and a place the layout
    // made to a fraction must not show as a change when it is written again.
    static JsonArray ToJson(Rect rect) => new(Whole(rect.X), Whole(rect.Y), Whole(rect.Width), Whole(rect.Height));

    static JsonNode Whole(double value) => JsonValue.Create(Math.Round(value) + 0.0);

    static JsonNode Tenths(double value) => JsonValue.Create(Math.Round(value, 1) + 0.0);

    // The model's nodes by name, in the model's order with new ones last.
    sealed class NodeList(IEnumerable<NodeDto> nodes)
    {
        readonly List<string> names = [.. nodes.Select(n => n.Name)];
        readonly Dictionary<string, NodeDto> byName = nodes.ToDictionary(n => n.Name, StringComparer.Ordinal);

        public IReadOnlyList<string> Names => [.. names];

        public bool Contains(string name) => byName.ContainsKey(name);

        // The root, named "", is there also when the model did not save it.
        public bool HasNode(string name) => name == "" || byName.ContainsKey(name);

        public NodeDto this[string name]
        {
            get => byName[name];
            set
            {
                if (!byName.ContainsKey(name))
                    names.Add(name);
                byName[name] = value;
            }
        }

        public void Remove(string name)
        {
            if (byName.Remove(name))
                names.Remove(name);
        }

        // Removes the nodes left without their parent, with what is in them.
        public void RemoveWithoutParent()
        {
            while (names.Where(n => n != "" && !HasNode(byName[n].ParentName)).ToList() is { Count: > 0 } lost)
                lost.ForEach(Remove);
        }

        public IReadOnlyList<NodeDto> ToList() => [.. names.Select(n => byName[n])];
    }
}

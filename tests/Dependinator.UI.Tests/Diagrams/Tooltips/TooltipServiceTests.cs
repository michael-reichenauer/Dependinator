using System.Net;
using Dependinator.Core.Parsing;
using Dependinator.UI.Diagrams;
using Dependinator.UI.Diagrams.Cycles;
using Dependinator.UI.Diagrams.Interaction;
using Dependinator.UI.Diagrams.Navigation;
using Dependinator.UI.Diagrams.Rules;
using Dependinator.UI.Diagrams.Tooltips;
using Dependinator.UI.Modeling;
using Dependinator.UI.Modeling.Commands;
using Dependinator.UI.Modeling.Models;
using Dependinator.UI.Shared;
using Dependinator.UI.Shared.Types;
using Link = Dependinator.UI.Modeling.Models.Link;
using Node = Dependinator.UI.Modeling.Models.Node;
using ParsedNode = Dependinator.Core.Parsing.Node;

namespace Dependinator.UI.Tests.Diagrams.Tooltips;

// The hover card of a node or line, built on demand from the model: a node's kind and container,
// description, what it uses and is used by outside itself (a member counting as its type), its
// members and its problems; a line's ends, link count, what its links are (grouped) and whether it
// is in a cycle; a stub's places outside its container and what a click on it does.
public class TooltipServiceTests
{
    readonly ModelMgr modelMgr = new(new StateMgr());
    readonly Mock<IViewOptions> viewOptions = new();

    TooltipService NewService()
    {
        var commands = Mock.Of<ICommandService>();
        var cycles = new CycleService(modelMgr, commands);
        var rules = new RuleService(modelMgr, commands);
        return new TooltipService(modelMgr, cycles, rules, Mock.Of<IPathFinderService>(), viewOptions.Object);
    }

    static Node AddNode(IModel model, string name, Node parent, NodeType type = NodeType.ClassType)
    {
        var node = new Node(name, parent) { Boundary = new Rect(0, 0, 100, 100), Type = type };
        parent.AddChild(node);
        model.TryAddNode(node);
        return node;
    }

    static void AddLink(IModel model, Node source, Node target)
    {
        var link = new Link(source, target);
        model.TryAddLink(link);
        source.AddSourceLink(link);
        target.AddTargetLink(link);
        new LineService().AddLinesFromSourceToTarget(model, link);
    }

    static string NodeElement(Node node) => PointerId.FromNode(node.Id).ElementId;

    // The card's text as the browser shows it (HtmlEncode writes "·" as an entity).
    static string? Html(TooltipService service, string elementId) =>
        service.GetHtml(elementId) is string html ? WebUtility.HtmlDecode(html) : null;

    [Fact]
    public void GetHtml_ShouldDescribeANode_WithItsDependenciesCountedPerType()
    {
        Node service;
        using (var model = modelMgr.UseModel())
        {
            var ns = AddNode(model, "App", model.Root, NodeType.Namespace);
            service = AddNode(model, "App.Service", ns);
            service.SetDescription("Runs <the> app.");
            var run = AddNode(model, "App.Service.Run", service, NodeType.MethodMember);
            var stop = AddNode(model, "App.Service.Stop", service, NodeType.MethodMember);
            var repo = AddNode(model, "App.Repo", ns);
            var save = AddNode(model, "App.Repo.Save", repo, NodeType.MethodMember);
            var load = AddNode(model, "App.Repo.Load", repo, NodeType.MethodMember);
            var main = AddNode(model, "App.Main", ns);
            AddLink(model, run, save);
            AddLink(model, stop, load); // The same type again: still one use
            AddLink(model, run, stop); // Inside the service: not a use
            AddLink(model, main, run);
        }

        var html = Html(NewService(), NodeElement(service));

        Assert.NotNull(html);
        Assert.Contains(">Service</div>", html);
        Assert.Contains("Class in App", html);
        Assert.Contains("Runs <the> app.", html);
        Assert.DoesNotContain("<the>", NewService().GetHtml(NodeElement(service))); // Encoded
        Assert.Contains("uses <b>1</b>", html);
        Assert.Contains("used by <b>1</b>", html);
        // "Used by" comes first, as its lines come in from the left.
        Assert.True(
            html.IndexOf("used by <b>", StringComparison.Ordinal) < html.IndexOf(">uses <b>", StringComparison.Ordinal)
        );
        Assert.Contains("<b>2</b> members", html);
        Assert.DoesNotContain("cycle", html);
    }

    // The chips that count something to look at can be clicked: each names its action and node.
    [Fact]
    public void GetHtml_ShouldMakeTheDependencyAndChildrenChipsClickable()
    {
        Node service;
        using (var model = modelMgr.UseModel())
        {
            var ns = AddNode(model, "App", model.Root, NodeType.Namespace);
            service = AddNode(model, "App.Service", ns);
            var run = AddNode(model, "App.Service.Run", service, NodeType.MethodMember);
            var repo = AddNode(model, "App.Repo", ns);
            var main = AddNode(model, "App.Main", ns);
            AddLink(model, run, repo);
            AddLink(model, main, run);
        }

        var html = Html(NewService(), NodeElement(service))!;

        var id = $"data-tip-id=\"{NodeElement(service)}\"";
        Assert.Contains($"data-tip-action=\"uses\" {id}>uses <b>1</b>", html);
        Assert.Contains($"data-tip-action=\"usedby\" {id}>used by <b>1</b>", html);
        Assert.Contains($"data-tip-action=\"contains\" {id}><b>1</b> member<", html);
    }

    [Fact]
    public void GetHtml_ShouldNotCountAMembersOwnType_AsAUse()
    {
        Node run;
        using (var model = modelMgr.UseModel())
        {
            var ns = AddNode(model, "App", model.Root, NodeType.Namespace);
            var service = AddNode(model, "App.Service", ns);
            run = AddNode(model, "App.Service.Run", service, NodeType.MethodMember);
            var stop = AddNode(model, "App.Service.Stop", service, NodeType.MethodMember);
            var repo = AddNode(model, "App.Repo", ns);
            AddLink(model, run, stop);
            AddLink(model, stop, run);
            AddLink(model, run, AddNode(model, "App.Repo.Save", repo, NodeType.MethodMember));
        }

        var html = Html(NewService(), NodeElement(run));

        Assert.Contains("Method in Service", html);
        Assert.Contains("uses <b>1</b>", html); // Repo, not Service
        Assert.DoesNotContain("used by", html);
    }

    // A member reads as it is declared in code, not as its row shows it (UML style).
    [Theory]
    [InlineData(
        nameof(NodeType.MethodMember),
        "(Purpose purpose): Task<Rect?>",
        "Task<Rect?> <b>Run</b>(Purpose purpose)"
    )]
    [InlineData(nameof(NodeType.MethodMember), "(int count)", "void <b>Run</b>(int count)")]
    [InlineData(
        nameof(NodeType.MethodMember),
        "((int X, int Y) pos, int[] ids): (int, int)",
        "(int, int) <b>Run</b>((int X, int Y) pos, int[] ids)"
    )]
    [InlineData(nameof(NodeType.ConstructorMember), "(int count)", "<b>Run</b>(int count)")]
    [InlineData(nameof(NodeType.PropertyMember), ": int", "int <b>Run</b>")]
    [InlineData(nameof(NodeType.PropertyMember), "[int index]: string", "string this[int index]")]
    [InlineData(nameof(NodeType.FieldMember), ": List<string>", "List<string> <b>Run</b>")]
    [InlineData(nameof(NodeType.EventMember), ": Action?", "event Action? <b>Run</b>")]
    [InlineData(nameof(NodeType.ParameterMember), ": string", "param <b>Run</b> string")]
    [InlineData(nameof(NodeType.OutputMember), ": string", "output <b>Run</b> string")]
    [InlineData(nameof(NodeType.MethodMember), "(int count", "(int count")]
    public void DeclarationHtml_ShouldReadLikeCode(string type, string signature, string expected)
    {
        Node member;
        using (var model = modelMgr.UseModel())
        {
            var service = AddNode(model, "App.Service", model.Root);
            member = AddNode(model, "App.Service.Run", service, Enum.Parse<NodeType>(type));
            member.Signature = signature;
        }

        // Without where it may wrap: after "(", not at the non-breaking spaces
        var html = TooltipService.DeclarationHtml(member).Replace("<wbr>", "").Replace("&nbsp;", " ");
        Assert.Equal(expected, WebUtility.HtmlDecode(html));
    }

    // TypeScript and JavaScript declare the type last, as the member's row shows it.
    [Theory]
    [InlineData(
        nameof(NodeType.FunctionMember),
        "(port?: number): Promise<void>",
        "<b>start</b>(port?: number): Promise<void>"
    )]
    [InlineData(nameof(NodeType.MethodMember), "(...ids: string[])", "<b>start</b>(...ids: string[])")]
    [InlineData(nameof(NodeType.VariableMember), ": number", "<b>start</b>: number")]
    [InlineData(nameof(NodeType.PropertyMember), "?: string", "<b>start</b>?: string")]
    [InlineData(nameof(NodeType.FunctionMember), "", "<b>start</b>")]
    public void DeclarationHtml_ShouldReadLikeTypeScript_ForAMemberOfAScriptFile(
        string type,
        string signature,
        string expected
    )
    {
        Node member;
        using (var model = modelMgr.UseModel())
        {
            var file = AddNode(model, "app.src.main*ts", model.Root, NodeType.SourceFile);
            member = AddNode(model, "app.src.main*ts.start", file, Enum.Parse<NodeType>(type));
            member.Update(
                new ParsedNode(
                    member.Name,
                    new() { Signature = signature, FileSpan = new FileSpan("/repo/app/src/main.ts", 3, 9) }
                )
            );
        }

        var html = TooltipService.DeclarationHtml(member).Replace("<wbr>", "").Replace("&nbsp;", " ");
        Assert.Equal(expected, WebUtility.HtmlDecode(html));
    }

    [Fact]
    public void GetHtml_ShouldNameAScriptProjectItsFilesAndFunctions()
    {
        Node project,
            file,
            start;
        using (var model = modelMgr.UseModel())
        {
            project = AddNode(model, "app", model.Root, NodeType.Solution);
            project.Update(new ParsedNode("app", new() { FileSpan = new FileSpan("/repo/app/tsconfig.json", 0, 0) }));
            var src = AddNode(model, "app.src", project, NodeType.Folder);
            file = AddNode(model, "app.src.main*ts", src, NodeType.SourceFile);
            start = AddNode(model, "app.src.main*ts.start", file, NodeType.FunctionMember);
        }

        var service = NewService();

        Assert.Contains("TypeScript project", Html(service, NodeElement(project)));
        Assert.Contains("Folder in app", Html(service, NodeElement(file.Parent)));
        Assert.Contains("File in src", Html(service, NodeElement(file)));
        Assert.Contains("Function in src.main.ts", Html(service, NodeElement(start))?.Replace("<wbr>", ""));
    }

    [Fact]
    public void DeclarationHtml_ShouldWrapOnlyBetweenParameters()
    {
        Node member;
        using (var model = modelMgr.UseModel())
        {
            var service = AddNode(model, "App.Service", model.Root);
            member = AddNode(model, "App.Service.Run", service, NodeType.MethodMember);
            member.Signature = "(Dictionary<string, int> map, (int X, int Y) pos): Task<int>";
        }

        Assert.Equal(
            "Task&lt;int&gt;&nbsp;<b>Run</b>(<wbr>Dictionary&lt;string,&nbsp;int&gt;&nbsp;map, (int&nbsp;X,&nbsp;int&nbsp;Y)&nbsp;pos)",
            TooltipService.DeclarationHtml(member)
        );
    }

    [Fact]
    public void DeclarationHtml_ShouldNameAnEnumMember_AndGiveAFinalizerNoReturnType()
    {
        Node value,
            finalizer;
        using (var model = modelMgr.UseModel())
        {
            var kind = AddNode(model, "App.Kind", model.Root, NodeType.EnumType);
            value = AddNode(model, "App.Kind.First", kind, NodeType.FieldMember);
            value.Signature = ": Kind";
            var service = AddNode(model, "App.Service", model.Root);
            finalizer = AddNode(model, "App.Service.~Service", service, NodeType.MethodMember);
            finalizer.Signature = "()";
        }

        Assert.Equal("<b>First</b>", TooltipService.DeclarationHtml(value));
        Assert.Equal("<b>~Service</b>()", TooltipService.DeclarationHtml(finalizer));
    }

    [Fact]
    public void Flow_ShouldKeepListItemsOnTheirOwnLines()
    {
        Assert.Equal(
            "Steps:\n- parse the\u0020files\n- build",
            TooltipService.Flow("Steps:\n- parse the\n  files\n- build")
        );
    }

    [Fact]
    public void GetHtml_ShouldFlowADescriptionsSourceLines_AndKeepItsParagraphs()
    {
        Node node;
        using (var model = modelMgr.UseModel())
        {
            node = AddNode(model, "App", model.Root, NodeType.Namespace);
            node.SetDescription("First line\n  second line.\n\nNext paragraph.");
        }

        Assert.Contains("First line second line.\n\nNext paragraph.", Html(NewService(), NodeElement(node)));
    }

    [Fact]
    public void GetHtml_ShouldShowCycles_OnTheMembersAndTheirContainer()
    {
        Node container,
            a;
        using (var model = modelMgr.UseModel())
        {
            container = AddNode(model, "C", model.Root, NodeType.Assembly);
            a = AddNode(model, "C.A", container);
            var b = AddNode(model, "C.B", container);
            AddLink(model, a, b);
            AddLink(model, b, a);
        }
        var service = NewService();

        Assert.Contains("in 1 cycle", Html(service, NodeElement(a)));
        var containerHtml = Html(service, NodeElement(container));
        Assert.Contains("1 cycle inside", containerHtml);
        Assert.Contains("contains <b>2</b>", containerHtml);
    }

    // The card's rows, tags and line breaks left out: "A.Alpha → B".
    static string Text(string? html) =>
        System.Text.RegularExpressions.Regex.Replace(html ?? "", "<[^>]+>", "").Replace("\u00a0", " ");

    [Fact]
    public void GetHtml_ShouldDescribeALine_WithItsLinksAndCycle()
    {
        Line line;
        using (var model = modelMgr.UseModel())
        {
            var ns = AddNode(model, "N", model.Root, NodeType.Namespace);
            var a = AddNode(model, "N.A", ns);
            var b = AddNode(model, "N.B", ns);
            foreach (var name in new[] { "Delta", "Alpha", "Charlie", "Bravo", "Echo" })
                AddLink(model, AddNode(model, $"N.A.{name}", a, NodeType.MethodMember), b);
            AddLink(model, b, a);
            line = model.Lines.Values.Single(l => l.Source == a && l.Target == b);
        }

        var html = Html(NewService(), PointerId.FromLine(line.Id).ElementId);

        Assert.NotNull(html);
        Assert.Contains("A<span class=\"dep-tt-arrow\">→</span><wbr>B", html);
        Assert.Contains("5 links in N", html);
        // Five links of one each: all listed, sorted, and no counts that would all read 1
        var text = Text(html);
        Assert.Contains("A.Alpha → B", text);
        Assert.Contains("A.Echo → B", text);
        Assert.True(text.IndexOf("A.Alpha") < text.IndexOf("A.Delta"));
        Assert.DoesNotContain("dep-tt-count", html);
        Assert.DoesNotContain("more", html);
        Assert.Contains("part of a cycle", html);
        Assert.DoesNotContain("showlines", html); // No stub
    }

    // A line of many links says what they are, not which three come first: the links grouped
    // one level inside each end, the largest group first.
    [Fact]
    public void GetHtml_ShouldGroupALinesLinks_ByWhereTheyDiffer_LargestFirst()
    {
        Line line;
        using (var model = modelMgr.UseModel())
        {
            // Both projects hold one namespace, so the groups are the namespaces inside those
            var ui = AddNode(model, "Ui", AddNode(model, "UiDll", model.Root, NodeType.Assembly), NodeType.Namespace);
            var core = AddNode(
                model,
                "Core",
                AddNode(model, "CoreDll", model.Root, NodeType.Assembly),
                NodeType.Namespace
            );
            var utils = AddNode(model, "Core.Utils", core, NodeType.Namespace);
            var parsing = AddNode(model, "Core.Parsing", core, NodeType.Namespace);
            var diagrams = AddNode(model, "Ui.Diagrams", ui, NodeType.Namespace);
            var app = AddNode(model, "Ui.App", ui, NodeType.Namespace);
            var result = AddNode(model, "Core.Utils.Result", utils);
            var parser = AddNode(model, "Core.Parsing.Parser", parsing);
            foreach (var i in Enumerable.Range(0, 4))
                AddLink(model, AddNode(model, $"Ui.Diagrams.D{i}", diagrams), result);
            foreach (var i in Enumerable.Range(0, 2))
                AddLink(model, AddNode(model, $"Ui.App.A{i}", app), parser);
            AddLink(model, AddNode(model, "Ui.App.Main", app), result);
            line = model.Lines.Values.Single(l => l.Source.Name == "UiDll" && l.Target.Name == "CoreDll");
        }

        var text = Text(Html(NewService(), PointerId.FromLine(line.Id).ElementId));

        Assert.Contains("7 links", text);
        Assert.Contains("Diagrams → Utils4App → Parsing2App → Utils1", text);
    }

    // One stray link beside the namespace with all the others must not leave that namespace as
    // one group of everything: it is opened, and the stray link is a group of its own.
    [Fact]
    public void GetHtml_ShouldOpenAGroupWithNearlyAllTheLinks()
    {
        Line line;
        using (var model = modelMgr.UseModel())
        {
            var ui = AddNode(model, "Ui", model.Root, NodeType.Namespace);
            var coreDll = AddNode(model, "CoreDll", model.Root, NodeType.Assembly);
            var core = AddNode(model, "Core", coreDll, NodeType.Namespace);
            var polyfill = AddNode(model, "System.Polyfill", AddNode(model, "System", coreDll, NodeType.Namespace));
            var result = AddNode(model, "Core.Result", core);
            var log = AddNode(model, "Core.Log", core);
            var views = AddNode(model, "Ui.Views", ui, NodeType.Namespace);
            var app = AddNode(model, "Ui.App", ui, NodeType.Namespace);
            foreach (var i in Enumerable.Range(0, 8))
                AddLink(model, AddNode(model, $"Ui.Views.V{i}", views), result);
            foreach (var i in Enumerable.Range(0, 4))
                AddLink(model, AddNode(model, $"Ui.App.A{i}", app), log);
            AddLink(model, views.Children.First(), polyfill);
            line = model.Lines.Values.Single(l => l.Source == ui && l.Target == coreDll);
        }

        var text = Text(Html(NewService(), PointerId.FromLine(line.Id).ElementId));

        // 12 of the 13 links end in Core: grouped by its types, not as "Views → Core 8"
        Assert.Contains("Views → Result8App → Log4Views → System1", text);
    }

    [Fact]
    public void GetHtml_ShouldShowTheLargestGroups_AndSumUpTheRest()
    {
        Line line;
        using (var model = modelMgr.UseModel())
        {
            var a = AddNode(model, "A", model.Root, NodeType.Namespace);
            var b = AddNode(model, "B", model.Root, NodeType.Namespace);
            var target = AddNode(model, "B.T", b);
            var other = AddNode(model, "B.O", b);
            // Eight source types, type i with i + 1 members that each use T, and one that uses O
            foreach (var i in Enumerable.Range(0, 8))
            {
                var type = AddNode(model, $"A.S{i}", a);
                foreach (var m in Enumerable.Range(0, i + 1))
                    AddLink(model, AddNode(model, $"A.S{i}.M{m}", type, NodeType.MethodMember), target);
            }
            AddLink(model, a.Children.First(), other);
            line = model.Lines.Values.Single(l => l.Source == a && l.Target == b);
        }

        var text = Text(Html(NewService(), PointerId.FromLine(line.Id).ElementId));

        Assert.Contains("S7 → T8S6 → T7S5 → T6S4 → T5S3 → T4", text);
        Assert.DoesNotContain("S2 → T", text);
        // Four groups left: S2, S1 and S0 to T (3 + 2 + 1 links) and S0 to O
        Assert.Contains("+ 4 more (7 links)", text);
    }

    [Fact]
    public void GetHtml_ShouldCallAContainersEndOfAStub_OutsideIt()
    {
        Line incoming;
        Line outgoing;
        using (var model = modelMgr.UseModel())
        {
            var m = AddNode(model, "M", model.Root, NodeType.Namespace);
            var n = AddNode(model, "N", model.Root, NodeType.Namespace);
            var user = AddNode(model, "M.User", m);
            var used = AddNode(model, "N.Used", n);
            AddLink(model, user, used);
            incoming = model.Lines.Values.Single(l => l.Source == n && l.Target == used);
            outgoing = model.Lines.Values.Single(l => l.Source == user && l.Target == m);
        }

        var service = NewService();
        var incomingHtml = Html(service, PointerId.FromLine(incoming.Id).ElementId);
        var outgoingHtml = Html(service, PointerId.FromLine(outgoing.Id).ElementId);

        // The line between a container's edge and its child stands for links that cross the
        // container's border; the rows below name the real ends.
        Assert.Contains(
            "<span class=\"dep-tt-outside\">outside</span> N<span class=\"dep-tt-arrow\">→</span><wbr>Used",
            incomingHtml
        );
        Assert.Contains("Used in MUser1", Text(incomingHtml));
        Assert.Contains(
            "User<span class=\"dep-tt-arrow\">→</span><wbr><span class=\"dep-tt-outside\">outside</span> M",
            outgoingHtml
        );
        Assert.Contains("Uses in NUsed1", Text(outgoingHtml));
    }

    // A line's ends are often out of view: its card has a chip for each that goes there.
    [Fact]
    public void GetHtml_ShouldGiveALineChipsThatGoToItsSourceAndTarget()
    {
        Line line;
        Node source,
            target;
        using (var model = modelMgr.UseModel())
        {
            source = AddNode(model, "Ui", model.Root, NodeType.Namespace);
            target = AddNode(model, "Core", model.Root, NodeType.Namespace);
            AddLink(model, AddNode(model, "Ui.View", source), AddNode(model, "Core.Model", target));
            line = model.Lines.Values.Single(l => l.Source == source && l.Target == target);
        }

        var html = Html(NewService(), PointerId.FromLine(line.Id).ElementId);

        Assert.Contains(
            $"data-tip-action=\"goto\" data-tip-id=\"{NodeElement(source)}\">source <b>Ui</b></span>",
            html
        );
        Assert.Contains(
            $"data-tip-action=\"goto\" data-tip-id=\"{NodeElement(target)}\">target <b>Core</b></span>",
            html
        );
        Assert.DoesNotContain("showlines", html);
    }

    // A stub lists the places outside its container that its links come from, each a name to
    // click that goes there: what a click on the stub draws lines to, which a chip does too.
    [Fact]
    public void GetHtml_ShouldListAStubsPlacesOutsideAsLinks_WithAChipThatShowsTheLines()
    {
        Line stub;
        Node ui,
            web;
        using (var model = modelMgr.UseModel())
        {
            var core = AddNode(model, "Core", model.Root, NodeType.Namespace);
            var used = AddNode(model, "Core.Used", core);
            ui = AddNode(model, "Ui", model.Root, NodeType.Namespace);
            web = AddNode(model, "Web", model.Root, NodeType.Namespace);
            foreach (var i in Enumerable.Range(0, 3))
                AddLink(model, AddNode(model, $"Ui.U{i}", ui), used);
            AddLink(model, AddNode(model, "Web.Host", web), used);
            stub = model.Lines.Values.Single(l => l.Source == core && l.Target == used);
        }
        var elementId = PointerId.FromLine(stub.Id).ElementId;

        var html = Html(NewService(), elementId);

        Assert.Contains("4 links", html);
        Assert.Contains("Used byUi3Web1", Text(html));
        var showLines = $"data-tip-action=\"showlines\" data-tip-id=\"{elementId}\"";
        Assert.Contains(showLines, html);
        Assert.Contains("show lines", Text(html));
        Assert.Contains(
            $"<span class=\"dep-tt-link dep-tt-place\" data-tip-action=\"goto\" data-tip-id=\"{NodeElement(ui)}\">Ui</span>",
            html
        );
        // Its ends are the node and the node's own container: no chips for those
        Assert.DoesNotContain("source", Text(html));

        // A hidden place is no link: going to it would reveal all hidden nodes
        using (var model = modelMgr.UseModel())
            web.SetUserVisibility(NodeVisibility.Hidden);
        var hiddenHtml = Html(NewService(), elementId);
        Assert.DoesNotContain($"data-tip-id=\"{NodeElement(web)}\"", hiddenHtml);
        Assert.Contains("Used byUi3Web1", Text(hiddenHtml));
        // Revealed, it is on the diagram to go to
        viewOptions.SetupGet(o => o.RevealHiddenNodes).Returns(true);
        Assert.Contains($"data-tip-id=\"{NodeElement(web)}\"", Html(NewService(), elementId));
        viewOptions.SetupGet(o => o.RevealHiddenNodes).Returns(false);

        // Not when the click would show nothing new: the stub is selected (its lines are shown),
        // or cycles are shown (no lines are revealed then)
        using (var model = modelMgr.UseModel())
            stub.IsSelected = true;
        Assert.DoesNotContain(showLines, Html(NewService(), elementId));

        using (var model = modelMgr.UseModel())
            stub.IsSelected = false;
        viewOptions.SetupGet(o => o.IsCyclesShown).Returns(true);
        Assert.DoesNotContain(showLines, Html(NewService(), elementId));
    }

    // What a node uses all around it is grouped by where it branches off from the node's own
    // place: a sibling namespace of its project, another project, each external library (not
    // "Externals" for all of them, nor the solution the node itself is in).
    [Fact]
    public void GetHtml_ShouldGroupAStubsPlaces_ByWhereTheyBranchOffFromItsOwnPlace()
    {
        Line stub;
        using (var model = modelMgr.UseModel())
        {
            var sln = AddNode(model, "Sln", model.Root, NodeType.Solution);
            var app = AddNode(model, "App", AddNode(model, "AppDll", sln, NodeType.Assembly), NodeType.Namespace);
            var views = AddNode(model, "App.Views", app, NodeType.Namespace);
            var main = AddNode(model, "App.Views.Main", views);
            var services = AddNode(model, "App.Services", app, NodeType.Namespace);
            var core = AddNode(model, "Core", AddNode(model, "CoreDll", sln, NodeType.Assembly), NodeType.Namespace);
            var externals = AddNode(model, "Externals", model.Root, NodeType.Externals);
            var mud = AddNode(model, "Mud", externals, NodeType.Assembly);
            var json = AddNode(model, "Json", externals, NodeType.Assembly);
            foreach (var i in Enumerable.Range(0, 3))
                AddLink(model, main, AddNode(model, $"Mud.M{i}", mud));
            AddLink(model, main, AddNode(model, "Json.J", json));
            foreach (var i in Enumerable.Range(0, 2))
                AddLink(model, main, AddNode(model, $"Core.C{i}", core));
            AddLink(model, main, AddNode(model, "App.Services.S", services));
            stub = model.Lines.Values.Single(l => l.Source == main && l.Target == views);
        }

        var text = Text(Html(NewService(), PointerId.FromLine(stub.Id).ElementId));

        Assert.Contains("UsesMud (dll)3CoreDll (dll)2Json (dll)1Services1", text);
    }

    // Places that are all in one other part of the model are named inside it, with the part.
    [Fact]
    public void GetHtml_ShouldNameTheAreaOfAStubsPlaces_WhenTheyAreAllInOneOtherPart()
    {
        Line stub;
        using (var model = modelMgr.UseModel())
        {
            var app = AddNode(model, "App", model.Root, NodeType.Namespace);
            var main = AddNode(model, "App.Main", app);
            var shared = AddNode(
                model,
                "Lib.Shared",
                AddNode(model, "Lib", model.Root, NodeType.Namespace),
                NodeType.Namespace
            );
            var theme = AddNode(model, "Lib.Shared.Theme", shared);
            AddLink(model, main, theme);
            AddLink(model, main, AddNode(model, "Lib.Shared.Theme.Dark", theme, NodeType.PropertyMember));
            AddLink(model, main, AddNode(model, "Lib.Shared.Colors", shared));
            stub = model.Lines.Values.Single(l => l.Source == main && l.Target == app);
        }

        var text = Text(Html(NewService(), PointerId.FromLine(stub.Id).ElementId));

        Assert.Contains("Uses in SharedTheme2Colors1", text);
    }

    // Only external libraries are used: each is a place, and "Externals" is not named as where
    // they are.
    [Fact]
    public void GetHtml_ShouldListExternalLibrariesAsAStubsPlaces_WithoutNamingExternals()
    {
        Line stub;
        using (var model = modelMgr.UseModel())
        {
            var app = AddNode(model, "App", model.Root, NodeType.Namespace);
            var main = AddNode(model, "App.Main", app);
            var externals = AddNode(model, "Externals", model.Root, NodeType.Externals);
            var mud = AddNode(model, "Mud", externals, NodeType.Assembly);
            var json = AddNode(model, "Json", externals, NodeType.Assembly);
            AddLink(model, main, AddNode(model, "Mud.Button", mud));
            AddLink(model, main, AddNode(model, "Mud.Theme", mud));
            AddLink(model, main, AddNode(model, "Json.Reader", json));
            stub = model.Lines.Values.Single(l => l.Source == main && l.Target == app);
        }

        var text = Text(Html(NewService(), PointerId.FromLine(stub.Id).ElementId));

        Assert.Contains("UsesMud (dll)2Json (dll)1", text);
        Assert.DoesNotContain("Externals", text);
    }

    // A method that uses its own type beside types elsewhere: the type is a place too, but it
    // is not in the area of the others, so no area is named.
    [Fact]
    public void GetHtml_ShouldNotNameAnArea_WhenAStubsContainerIsAPlaceItself()
    {
        Line stub;
        using (var model = modelMgr.UseModel())
        {
            var app = AddNode(model, "App", model.Root, NodeType.Namespace);
            var type = AddNode(model, "App.Main", app);
            var run = AddNode(model, "App.Main.Run", type, NodeType.MethodMember);
            var shared = AddNode(model, "Shared", model.Root, NodeType.Namespace);
            AddLink(model, run, type);
            AddLink(model, run, AddNode(model, "Shared.Theme", shared));
            AddLink(model, run, AddNode(model, "Shared.Colors", shared));
            stub = model.Lines.Values.Single(l => l.Source == run && l.Target == type);
        }

        var text = Text(Html(NewService(), PointerId.FromLine(stub.Id).ElementId));

        Assert.Contains("UsesColors1Main1Theme1", text);
        Assert.DoesNotContain("Uses in", text);
    }

    // Several links between the same two nodes are one group that is the line itself: the count
    // says it all, and no row repeats the title.
    [Fact]
    public void GetHtml_ShouldShowNoRows_WhenTheOnlyGroupIsTheLinesOwnEnds()
    {
        Line line;
        using (var model = modelMgr.UseModel())
        {
            var a = AddNode(model, "A", model.Root);
            var b = AddNode(model, "B", model.Root);
            AddLink(model, a, b);
            line = model.Lines.Values.Single(l => l.Source == a && l.Target == b);
        }

        var html = Html(NewService(), PointerId.FromLine(line.Id).ElementId);

        Assert.Contains("1 link", html);
        Assert.DoesNotContain("dep-tt-group", html);
    }

    [Fact]
    public void GetHtml_ShouldShowAZonesLabel_WithoutItsGeneratedName()
    {
        Node zone;
        using (var model = modelMgr.UseModel())
        {
            zone = new Node("Zone 2", model.Root) { Boundary = new Rect(0, 0, 100, 100), IsZone = true };
            model.Root.AddChild(zone);
            model.TryAddNode(zone);
            zone.SetAlias("Edge");
            zone.SetDescription("Front Door\nand API Management");
        }

        var html = Html(NewService(), NodeElement(zone));

        Assert.Contains(">Edge</div>", html);
        Assert.Contains(">Zone</div>", html);
        Assert.DoesNotContain("Zone 2", html);
        Assert.Contains("Front Door\nand API Management", html);
    }

    [Fact]
    public void GetHtml_ShouldCallAManualLine_DrawnByHand()
    {
        Line line;
        using (var model = modelMgr.UseModel())
        {
            var a = AddNode(model, "A", model.Root);
            var b = AddNode(model, "B", model.Root);
            var link = new Link(a, b) { IsManual = true };
            model.TryAddLink(link);
            a.AddSourceLink(link);
            b.AddTargetLink(link);
            new LineService().AddLinesFromSourceToTarget(model, link);
            line = model.Lines.Values.Single();
        }

        var html = Html(NewService(), PointerId.FromLine(line.Id).ElementId);

        Assert.Contains("drawn by hand", html);
        Assert.DoesNotContain("1 link", html);
    }

    [Fact]
    public void GetHtml_ShouldRecount_WhenTheModelChanges()
    {
        Node a,
            b;
        using (var model = modelMgr.UseModel())
        {
            a = AddNode(model, "A", model.Root);
            b = AddNode(model, "B", model.Root);
            AddLink(model, a, b);
        }
        var service = NewService();
        Assert.Contains("uses <b>1</b>", Html(service, NodeElement(a)));

        using (var model = modelMgr.UseModel())
            AddLink(model, a, AddNode(model, "C", model.Root));

        Assert.Contains("uses <b>2</b>", Html(service, NodeElement(a)));
    }

    [Fact]
    public void GetHtml_ShouldBeNull_ForAnUnknownOrOtherElement()
    {
        var service = NewService();

        Assert.Null(service.GetHtml("missing.n"));
        Assert.Null(service.GetHtml("missing.l"));
        Assert.Null(service.GetHtml("svgcanvas"));
    }
}

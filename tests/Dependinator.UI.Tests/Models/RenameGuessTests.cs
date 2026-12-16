using Dependinator.UI.Modeling;
using Dependinator.UI.Modeling.Models;
using Dependinator.UI.Shared;
using Dependinator.UI.Shared.Types;
using ParsedNode = Dependinator.Core.Parsing.Node;
using ParsedType = Dependinator.Core.Parsing.NodeType;

namespace Dependinator.UI.Tests.Models;

public class RenameGuessTests
{
    readonly StructureService structure = new(new LineService());
    DateTime stamp = new(2024, 1, 1);

    // A parse: the nodes it gives, then what a refresh does with the ones it did not give
    int Parse(IModel model, params (string Name, ParsedType Type)[] nodes) => ParseNames(model, nodes).Count;

    IReadOnlyList<string> ParseNames(IModel model, params (string Name, ParsedType Type)[] nodes)
    {
        stamp = stamp.AddDays(1);
        model.UpdateStamp = stamp;
        foreach (var (name, type) in nodes)
            structure.AddOrUpdateNode(model, new ParsedNode(name, new() { Type = type, Parent = ParentOf(name) }));
        foreach (var (source, target) in links)
            structure.AddOrUpdateLink(model, new Dependinator.Core.Parsing.Link(source, target, new()));
        links = [];
        beforeCarry?.Invoke();
        beforeCarry = null;
        last = RenameGuess.CarryOver(model, structure, out var names);
        var carried = last.Nodes;
        structure.ClearNotUpdated(model);
        last = last with { IsRules = renames.Apply(model, "/repo/App.sln", names) };
        return carried;
    }

    // Run when the next parse has added its nodes: what drawing the parse while it runs does
    Action? beforeCarry;
    readonly RenamedRefs.Renames renames = new();

    // The links the next parse gives
    (string Source, string Target)[] links = [];
    RenameGuess.Carried last = RenameGuess.Carried.None;

    static string ParentOf(string name) => name.Contains('.') ? name[..name.LastIndexOf('.')] : "";

    static Node NodeOf(IModel model, string name) => model.Nodes[NodeId.FromName(name)];

    static (string, ParsedType) Namespace(string name) => (name, ParsedType.Namespace);

    static (string, ParsedType) Type(string name) => (name, ParsedType.Type);

    [Fact]
    public void CarryOver_ShouldGiveAMovedNodeWhatTheUserSet()
    {
        using var model = new ModelMgr(new StateMgr()).UseModel();
        Parse(model, Namespace("App"), Namespace("App.Core"), Namespace("App.Parsing"), Type("App.Core.Parser"));
        var old = NodeOf(model, "App.Core.Parser");
        old.SetAlias("The parser");
        old.CustomColor = "teal";
        old.SetUserVisibility(NodeVisibility.Dimmed);

        int carried = Parse(
            model,
            Namespace("App"),
            Namespace("App.Core"),
            Namespace("App.Parsing"),
            Type("App.Parsing.Parser")
        );

        Assert.Equal(1, carried);
        Assert.False(model.Nodes.ContainsKey(NodeId.FromName("App.Core.Parser")));
        var moved = NodeOf(model, "App.Parsing.Parser");
        Assert.Equal(
            ("The parser", "teal", NodeVisibility.Dimmed),
            (moved.Alias, moved.CustomColor, moved.UserVisibility)
        );
    }

    // A renamed namespace renames everything in it: the container is the old one when its
    // matched children all came from there, and the arrangement in it stays.
    [Fact]
    public void CarryOver_ShouldKeepTheArrangement_OfARenamedContainer()
    {
        using var model = new ModelMgr(new StateMgr()).UseModel();
        Parse(model, Namespace("App"), Namespace("App.Core"), Type("App.Core.Parser"), Type("App.Core.Model"));
        var core = NodeOf(model, "App.Core");
        NodeOf(model, "App").IsChildrenLayoutCustomized = true;
        core.IsChildrenLayoutCustomized = true;
        core.ContainerZoom = 0.5;
        core.Boundary = new Rect(10, 20, 300, 200);
        NodeOf(model, "App.Core.Parser").Boundary = new Rect(40, 50, 100, 60);
        NodeOf(model, "App.Core.Model").Boundary = new Rect(200, 50, 100, 60);

        int carried = Parse(
            model,
            Namespace("App"),
            Namespace("App.Kernel"),
            Type("App.Kernel.Parser"),
            Type("App.Kernel.Model")
        );

        Assert.Equal(3, carried);
        var kernel = NodeOf(model, "App.Kernel");
        Assert.True(kernel.IsChildrenLayoutCustomized);
        Assert.Equal(0.5, kernel.ContainerZoom);
        Assert.Equal(new Rect(10, 20, 300, 200), kernel.Boundary);
        Assert.Equal(new Rect(40, 50, 100, 60), NodeOf(model, "App.Kernel.Parser").Boundary);
        Assert.Equal(new Rect(200, 50, 100, 60), NodeOf(model, "App.Kernel.Model").Boundary);
    }

    // A container the parser never names (an external namespace) is old by its stamp at every
    // refresh and stays while something is in it: it is not gone, so nothing takes its look
    [Fact]
    public void CarryOver_ShouldNotGuess_ForAContainerThatStays()
    {
        using var model = new ModelMgr(new StateMgr()).UseModel();
        Parse(model, Type("Ext.Microsoft.Logging.ILogger"));
        NodeOf(model, "Ext.Microsoft.Logging").SetUserVisibility(NodeVisibility.Hidden);

        int carried = Parse(model, Type("Ext.Microsoft.Logging.ILogger"), Type("Ext.Serilog.Logging.Sink"));

        Assert.Equal(0, carried);
        Assert.Equal(NodeVisibility.Hidden, NodeOf(model, "Ext.Microsoft.Logging").UserVisibility);
        Assert.Equal(NodeVisibility.Visible, NodeOf(model, "Ext.Serilog.Logging").UserVisibility);
    }

    // Two sources of a workspace model often have files of the same name: one taken out as
    // another is put in is no rename
    [Fact]
    public void CarryOver_ShouldNotGuess_AcrossSources()
    {
        using var model = new ModelMgr(new StateMgr()).UseModel();
        Parse(model, Namespace("A"), Type("A.Index"), Type("A.Utils"));
        NodeOf(model, "A").SetAlias("First");
        NodeOf(model, "A.Index").SetUserVisibility(NodeVisibility.Hidden);

        int carried = Parse(model, Namespace("B"), Type("B.Index"), Type("B.Utils"));

        Assert.Equal(0, carried);
        Assert.Null(NodeOf(model, "B").Alias);
        Assert.Equal(NodeVisibility.Visible, NodeOf(model, "B.Index").UserVisibility);
    }

    // A source shown inside another source of a workspace model is still a source of its own
    [Fact]
    public void CarryOver_ShouldNotGuess_AcrossSourcesShownInsideAnother()
    {
        using var model = new ModelMgr(new StateMgr()).UseModel();
        model.Path = "/repo/.workspace";
        model.WorkspaceSources =
        [
            new("/repo/App.sln", true, "App"),
            new("/repo/web", true, "App.Web"),
            new("/repo/admin", true, "App.Admin"),
        ];
        Parse(model, Namespace("App"), Namespace("App.Web"), Type("App.Web.Routes"));
        NodeOf(model, "App.Web.Routes").SetUserVisibility(NodeVisibility.Hidden);

        int carried = Parse(model, Namespace("App"), Namespace("App.Admin"), Type("App.Admin.Routes"));

        Assert.Equal(0, carried);
        Assert.Equal(NodeVisibility.Visible, NodeOf(model, "App.Admin.Routes").UserVisibility);
    }

    // Places in a container nobody arranged are the layout's: it places all of them again
    [Fact]
    public void CarryOver_ShouldNotKeepPlaces_InAContainerTheUserDidNotArrange()
    {
        using var model = new ModelMgr(new StateMgr()).UseModel();
        Parse(model, Namespace("App"), Namespace("App.Core"), Type("App.Core.Parser"), Type("App.Core.Model"));
        NodeOf(model, "App.Core.Parser").Boundary = new Rect(40, 50, 100, 60);
        NodeOf(model, "App.Core.Model").SetAlias("The model");

        var carried = ParseNames(
            model,
            Namespace("App"),
            Namespace("App.Kernel"),
            Type("App.Kernel.Parser"),
            Type("App.Kernel.Model")
        );

        Assert.Equal(["App.Kernel.Model"], carried);
        Assert.Equal(Rect.None, NodeOf(model, "App.Kernel.Parser").Boundary);
        Assert.False(NodeOf(model, "App.Kernel").IsChildrenLayoutCustomized);
    }

    // A child that got no place back must not keep the one the layout gave it while the
    // parse was drawn: the container places it anew, beside the ones that got theirs back
    [Fact]
    public void CarryOver_ShouldPlaceAnew_TheChildrenOfACarriedArrangementThatGotNoPlace()
    {
        using var model = new ModelMgr(new StateMgr()).UseModel();
        Parse(
            model,
            Namespace("App"),
            Namespace("App.Core"),
            Namespace("App.Data"),
            Type("App.Core.Parser"),
            Type("App.Core.Extensions"),
            Type("App.Data.Extensions")
        );
        NodeOf(model, "App.Core").IsChildrenLayoutCustomized = true;
        NodeOf(model, "App.Core.Parser").Boundary = new Rect(40, 50, 100, 60);

        beforeCarry = () =>
        {
            NodeOf(model, "App.Kernel.Extensions").Boundary = new Rect(40, 50, 100, 60);
            NodeOf(model, "App.Kernel").IsChildrenLayoutRequired = false;
        };
        Parse(
            model,
            Namespace("App"),
            Namespace("App.Kernel"),
            Namespace("App.Store"),
            Type("App.Kernel.Parser"),
            Type("App.Kernel.Extensions"),
            Type("App.Store.Extensions")
        );

        var kernel = NodeOf(model, "App.Kernel");
        Assert.True(kernel.IsChildrenLayoutCustomized);
        Assert.True(kernel.IsChildrenLayoutRequired);
        Assert.Equal(new Rect(40, 50, 100, 60), NodeOf(model, "App.Kernel.Parser").Boundary);
        Assert.Equal(Rect.None, NodeOf(model, "App.Kernel.Extensions").Boundary);
    }

    // In a renamed container a node is the one of its name there, also when other nodes
    // elsewhere have that name
    [Fact]
    public void CarryOver_ShouldTakeEverythingInARenamedContainerByItsName()
    {
        using var model = new ModelMgr(new StateMgr()).UseModel();
        Parse(
            model,
            Namespace("App"),
            Namespace("App.Core"),
            Namespace("App.Data"),
            Type("App.Core.Parser"),
            Type("App.Core.Extensions"),
            Type("App.Data.Extensions")
        );
        NodeOf(model, "App.Core.Extensions").SetAlias("Core helpers");

        var carried = ParseNames(
            model,
            Namespace("App"),
            Namespace("App.Kernel"),
            Namespace("App.Data"),
            Type("App.Kernel.Parser"),
            Type("App.Kernel.Extensions"),
            Type("App.Data.Extensions")
        );

        Assert.Equal(["App.Kernel.Extensions"], carried);
        Assert.Equal("Core helpers", NodeOf(model, "App.Kernel.Extensions").Alias);
        Assert.Null(NodeOf(model, "App.Data.Extensions").Alias);
    }

    // Rules, allowed dependencies and accepted cycles name nodes: they follow the rename
    [Fact]
    public void CarryOver_ShouldRenameTheNodesInRulesAndWhatGoesWithThem()
    {
        using var model = new ModelMgr(new StateMgr()).UseModel();
        Parse(model, Namespace("App"), Namespace("App.Core"), Namespace("App.UI"), Type("App.Core.Parser"));
        model.AddRule(new ArchitectureRule("App.Core", "App.UI", "Core knows no screens"));
        model.AddRule(ArchitectureRule.ForLayers(["App.UI", "App.Core"]));
        model.AddRule(new ArchitectureRule("App.UI", "App"));
        model.AddDismissedRule(DismissedRule.Of(ArchitectureRule.ForNode(RuleKind.Independent, "App.Core")));
        model.AddAllowedViolation(new("App.Core", "App.UI", "App.Core.Parser", "App.UI", "For now"));
        model.AddAcceptedCycle(new("App", ["App.Core", "App.UI"], "Known"));

        Parse(model, Namespace("App"), Namespace("App.Kernel"), Namespace("App.UI"), Type("App.Kernel.Parser"));

        Assert.True(last.IsRules);
        Assert.Contains(new ArchitectureRule("App.Kernel", "App.UI"), model.Rules);
        Assert.Equal("Core knows no screens", model.Rules.Single(r => r.FromName == "App.Kernel").Reason);
        Assert.Contains(ArchitectureRule.ForLayers(["App.UI", "App.Kernel"]), model.Rules);
        Assert.Contains(new ArchitectureRule("App.UI", "App"), model.Rules);
        Assert.Equal(3, model.Rules.Count);
        Assert.Equal("App.Kernel", Assert.Single(model.DismissedRules).Rule.FromName);
        var allowed = Assert.Single(model.AllowedViolations);
        Assert.Equal(
            ("App.Kernel", "App.Kernel.Parser", "For now"),
            (allowed.FromName, allowed.SourceName, allowed.Reason)
        );
        Assert.Equal(["App.Kernel", "App.UI"], Assert.Single(model.AcceptedCycles).MemberNames);
    }

    // The label of a line follows its node; the bends only where the node got its place back
    [Fact]
    public void CarryOver_ShouldGiveTheLinesOfARenamedNodeTheirLabelsAndBends()
    {
        using var model = new ModelMgr(new StateMgr()).UseModel();
        links = [("App.Core.Parser", "App.Core.Model"), ("App.UI", "App.Core")];
        Parse(
            model,
            Namespace("App"),
            Namespace("App.Core"),
            Namespace("App.UI"),
            Type("App.Core.Parser"),
            Type("App.Core.Model")
        );
        NodeOf(model, "App.Core").IsChildrenLayoutCustomized = true;
        NodeOf(model, "App.Core.Parser").Boundary = new Rect(40, 50, 100, 60);
        NodeOf(model, "App.Core.Model").Boundary = new Rect(240, 50, 100, 60);
        var inner = model.Lines[LineId.From("App.Core.Parser", "App.Core.Model")];
        inner.SetLabel("builds");
        inner.SetSegmentPoints([new Pos(180, 20)]);
        inner.IsSegmentsUserSet = true;
        var outer = model.Lines[LineId.From("App.UI", "App.Core")];
        outer.SetLabel("shows", "The screens show the model");
        outer.SetSegmentPoints([new Pos(5, 5)]);
        outer.IsSegmentsUserSet = true;

        links = [("App.Kernel.Parser", "App.Kernel.Model"), ("App.UI", "App.Kernel")];
        Parse(
            model,
            Namespace("App"),
            Namespace("App.Kernel"),
            Namespace("App.UI"),
            Type("App.Kernel.Parser"),
            Type("App.Kernel.Model")
        );

        var newInner = model.Lines[LineId.From("App.Kernel.Parser", "App.Kernel.Model")];
        Assert.Equal("builds", newInner.Label);
        Assert.True(newInner.IsSegmentsUserSet);
        Assert.Equal([new Pos(180, 20)], newInner.SegmentPoints);
        // App was not arranged by the user, so App.Kernel has no place of its own to bend around
        var newOuter = model.Lines[LineId.From("App.UI", "App.Kernel")];
        Assert.Equal(("shows", "The screens show the model"), (newOuter.Label, newOuter.LabelDescription));
        Assert.False(newOuter.IsSegmentsUserSet);
        Assert.Equal([newInner.Id.Value, newOuter.Id.Value], last.Lines.Order());
        Assert.DoesNotContain(LineId.From("App.UI", "App.Core"), model.Lines.Keys);
        // The old lines went without their labels: none waits to come back on a rename back
        Assert.DoesNotContain(LineId.From("App.UI", "App.Core"), model.PendingLineLabels.Keys);
    }

    // Rules are decisions: after a parse with errors, code that is gone may only not compile.
    // They follow at the next parse without errors, also a rename made again meanwhile
    [Fact]
    public void CarryOver_ShouldLetTheRulesFollow_AtTheNextParseWithoutErrors()
    {
        using var model = new ModelMgr(new StateMgr()).UseModel();
        Parse(model, Namespace("App"), Namespace("App.Core"), Namespace("App.UI"), Type("App.Core.Parser"));
        model.AddRule(new ArchitectureRule("App.Core", "App.UI"));
        NodeOf(model, "App.Core").SetAlias("Core");

        model.SetParseProblems([new("1 error", 1)]);
        Parse(model, Namespace("App"), Namespace("App.Kernel"), Namespace("App.UI"), Type("App.Kernel.Parser"));

        Assert.False(last.IsRules);
        Assert.Equal("App.Core", Assert.Single(model.Rules).FromName);
        Assert.Equal("Core", NodeOf(model, "App.Kernel").Alias);

        Parse(model, Namespace("App"), Namespace("App.Base"), Namespace("App.UI"), Type("App.Base.Parser"));
        Assert.Equal("App.Core", Assert.Single(model.Rules).FromName);

        model.SetParseProblems([]);
        Parse(model, Namespace("App"), Namespace("App.Base"), Namespace("App.UI"), Type("App.Base.Parser"));

        Assert.True(last.IsRules);
        Assert.Equal("App.Base", Assert.Single(model.Rules).FromName);
    }

    // The old node is there again at the parse without errors: it only did not compile
    [Fact]
    public void CarryOver_ShouldLeaveTheRules_WhenTheOldNodeIsBack()
    {
        using var model = new ModelMgr(new StateMgr()).UseModel();
        Parse(model, Namespace("App"), Namespace("App.Core"), Type("App.Core.Parser"));
        model.AddRule(new ArchitectureRule("App.Core.Parser", "App"));

        model.SetParseProblems([new("1 error", 1)]);
        Parse(model, Namespace("App"), Namespace("App.Tools"), Type("App.Tools.Parser"));
        model.SetParseProblems([]);
        Parse(
            model,
            Namespace("App"),
            Namespace("App.Core"),
            Namespace("App.Tools"),
            Type("App.Core.Parser"),
            Type("App.Tools.Parser")
        );

        Assert.False(last.IsRules);
        Assert.Equal("App.Core.Parser", Assert.Single(model.Rules).FromName);
    }

    // A note the user drew in a namespace goes with it when the namespace is renamed
    [Fact]
    public void CarryOver_ShouldMoveWhatTheUserDrewInARenamedContainer()
    {
        using var model = new ModelMgr(new StateMgr()).UseModel();
        Parse(model, Namespace("App"), Namespace("App.Core"), Type("App.Core.Parser"));
        NodeOf(model, "App.Core").SetAlias("Core");
        AddNote(model, "note-1", "App.Core");

        Parse(model, Namespace("App"), Namespace("App.Kernel"), Type("App.Kernel.Parser"));

        Assert.Equal(["note-1"], last.Drawn);
        Assert.Equal("App.Kernel", NodeOf(model, "note-1").Parent.Name);
        Assert.Equal(new Rect(5, 5, 80, 40), NodeOf(model, "note-1").Boundary);
        Assert.Equal("Core", NodeOf(model, "App.Kernel").Alias);
        Assert.DoesNotContain(NodeId.FromName("App.Core"), model.Nodes.Keys);
    }

    // Code that is gone from a parse with errors may only not compile: the note stays where
    // it is, with its container, which is then no renamed one
    [Fact]
    public void CarryOver_ShouldNotMoveWhatTheUserDrew_AfterAParseWithErrors()
    {
        using var model = new ModelMgr(new StateMgr()).UseModel();
        Parse(model, Namespace("App"), Namespace("App.Core"), Type("App.Core.Parser"));
        NodeOf(model, "App.Core").SetAlias("Core");
        AddNote(model, "note-1", "App.Core");

        model.SetParseProblems([new("1 error", 1)]);
        Parse(model, Namespace("App"), Namespace("App.Kernel"), Type("App.Kernel.Parser"));

        Assert.Empty(last.Drawn);
        Assert.Equal("App.Core", NodeOf(model, "note-1").Parent.Name);
        Assert.Null(NodeOf(model, "App.Kernel").Alias);
    }

    // A container that stays for a note deeper in it (in a container with no match to move
    // the note to) is not renamed: it would be there twice, both with its look
    [Fact]
    public void CarryOver_ShouldNotRenameAContainer_ThatStaysForADrawnNodeDeeperInIt()
    {
        using var model = new ModelMgr(new StateMgr()).UseModel();
        Parse(
            model,
            Namespace("App"),
            Namespace("App.Core"),
            Type("App.Core.Parser"),
            Namespace("App.Core.Old"),
            Type("App.Core.Old.Thing")
        );
        NodeOf(model, "App.Core").SetAlias("Core");
        AddNote(model, "note-1", "App.Core.Old");

        Parse(model, Namespace("App"), Namespace("App.Kernel"), Type("App.Kernel.Parser"));

        Assert.Contains(NodeId.FromName("App.Core"), model.Nodes.Keys);
        Assert.Equal("App.Core.Old", NodeOf(model, "note-1").Parent.Name);
        Assert.Null(NodeOf(model, "App.Kernel").Alias);
        Assert.DoesNotContain("App.Kernel", last.Nodes);
    }

    void AddNote(IModel model, string name, string parentName) =>
        structure.SetNodeDto(
            model,
            new()
            {
                Name = name,
                ParentName = parentName,
                Type = "None",
                IsManual = true,
                IsNote = true,
                Boundary = new Rect(5, 5, 80, 40),
            }
        );

    // What the user set on the new node while the parse was drawn is not replaced
    [Fact]
    public void CarryOver_ShouldKeepWhatTheUserSetOnTheNewNode()
    {
        using var model = new ModelMgr(new StateMgr()).UseModel();
        Parse(model, Namespace("App"), Namespace("App.Core"), Type("App.Core.Parser"));
        NodeOf(model, "App.Core").IsChildrenLayoutCustomized = true;
        NodeOf(model, "App.Core").ContainerZoom = 0.5;
        NodeOf(model, "App.Core.Parser").Boundary = new Rect(40, 50, 100, 60);
        NodeOf(model, "App.Core.Parser").SetAlias("Old");

        beforeCarry = () =>
        {
            NodeOf(model, "App.Kernel").IsChildrenLayoutCustomized = true;
            NodeOf(model, "App.Kernel").ContainerZoom = 0.25;
            NodeOf(model, "App.Kernel.Parser").Boundary = new Rect(1, 2, 100, 60);
            NodeOf(model, "App.Kernel.Parser").SetAlias("New");
        };
        Parse(model, Namespace("App"), Namespace("App.Kernel"), Type("App.Kernel.Parser"));

        Assert.Equal(0.25, NodeOf(model, "App.Kernel").ContainerZoom);
        Assert.Equal(new Rect(1, 2, 100, 60), NodeOf(model, "App.Kernel.Parser").Boundary);
        Assert.Equal("New", NodeOf(model, "App.Kernel.Parser").Alias);
    }

    // A place is one in a container: moved to another container, the node is placed anew
    [Fact]
    public void CarryOver_ShouldNotKeepThePlace_OfANodeMovedToAnotherContainer()
    {
        using var model = new ModelMgr(new StateMgr()).UseModel();
        Parse(model, Namespace("App"), Namespace("App.Core"), Namespace("App.Parsing"), Type("App.Core.Parser"));
        NodeOf(model, "App.Core").IsChildrenLayoutCustomized = true;
        var old = NodeOf(model, "App.Core.Parser");
        old.Boundary = new Rect(40, 50, 100, 60);
        old.SetAlias("The parser");

        Parse(model, Namespace("App"), Namespace("App.Core"), Namespace("App.Parsing"), Type("App.Parsing.Parser"));

        var moved = NodeOf(model, "App.Parsing.Parser");
        Assert.Equal("The parser", moved.Alias);
        Assert.NotEqual(new Rect(40, 50, 100, 60), moved.Boundary);
    }

    // Two that could be the old one, or two old ones for one new: no guess
    [Fact]
    public void CarryOver_ShouldNotGuess_WhenMoreThanOneNodeHasTheName()
    {
        using var model = new ModelMgr(new StateMgr()).UseModel();
        Parse(model, Namespace("App"), Namespace("App.A"), Namespace("App.B"), Type("App.A.Utils"));
        NodeOf(model, "App.A.Utils").SetAlias("Helpers");

        int carried = Parse(
            model,
            Namespace("App"),
            Namespace("App.A"),
            Namespace("App.B"),
            Type("App.B.Utils"),
            Type("App.Utils")
        );

        Assert.Equal(0, carried);
        Assert.Null(NodeOf(model, "App.B.Utils").Alias);
        Assert.Null(NodeOf(model, "App.Utils").Alias);
    }

    // A node that was there before is no new name of a node that is gone, and one of another
    // kind is not the same thing
    [Fact]
    public void CarryOver_ShouldNotGuess_ForANodeThatWasThereOrIsOfAnotherType()
    {
        using var model = new ModelMgr(new StateMgr()).UseModel();
        Parse(
            model,
            Namespace("App"),
            Namespace("App.A"),
            Namespace("App.B"),
            Type("App.A.Utils"),
            Type("App.B.Utils"),
            Type("App.A.Parser")
        );
        NodeOf(model, "App.A.Utils").SetAlias("Helpers");
        NodeOf(model, "App.A.Parser").SetAlias("The parser");

        int carried = Parse(
            model,
            Namespace("App"),
            Namespace("App.A"),
            Namespace("App.B"),
            Type("App.B.Utils"),
            Namespace("App.B.Parser")
        );

        Assert.Equal(0, carried);
        Assert.Null(NodeOf(model, "App.B.Utils").Alias);
        Assert.Null(NodeOf(model, "App.B.Parser").Alias);
    }

    [Fact]
    public void CarryOver_ShouldDoNothing_WhenNothingIsGoneOrNothingIsNew()
    {
        using var model = new ModelMgr(new StateMgr()).UseModel();
        Parse(model, Namespace("App"), Type("App.Parser"));
        NodeOf(model, "App.Parser").SetAlias("The parser");

        Assert.Equal(0, Parse(model, Namespace("App"), Type("App.Parser"), Type("App.Model")));
        Assert.Equal(0, Parse(model, Namespace("App"), Type("App.Parser")));
        Assert.Equal("The parser", NodeOf(model, "App.Parser").Alias);
    }
}

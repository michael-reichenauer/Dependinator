using Dependinator.UI.Modeling;
using Dependinator.UI.Modeling.Models;
using Dependinator.UI.Shared;
using Dependinator.UI.Shared.Types;
using ParsedNode = Dependinator.Core.Parsing.Node;
using ParsedType = Dependinator.Core.Parsing.NodeType;

namespace Dependinator.UI.Tests.Models;

public class RenameGuessTests
{
    readonly StructureService structure = new(new Mock<ILineService>().Object);
    DateTime stamp = new(2024, 1, 1);

    // A parse: the nodes it gives, then what a refresh does with the ones it did not give
    int Parse(IModel model, params (string Name, ParsedType Type)[] nodes) => ParseNames(model, nodes).Count;

    IReadOnlyList<string> ParseNames(IModel model, params (string Name, ParsedType Type)[] nodes)
    {
        stamp = stamp.AddDays(1);
        model.UpdateStamp = stamp;
        foreach (var (name, type) in nodes)
            structure.AddOrUpdateNode(model, new ParsedNode(name, new() { Type = type, Parent = ParentOf(name) }));
        beforeCarry?.Invoke();
        beforeCarry = null;
        var carried = RenameGuess.CarryOver(model);
        structure.ClearNotUpdated(model);
        return carried;
    }

    // Run when the next parse has added its nodes: what drawing the parse while it runs does
    Action? beforeCarry;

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

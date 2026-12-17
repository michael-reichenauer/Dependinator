using Dependinator.Core.Parsing;
using Dependinator.UI.Modeling;
using Dependinator.UI.Modeling.Models;
using Dependinator.UI.Shared;
using ModelNode = Dependinator.UI.Modeling.Models.Node;
using ParsingLink = Dependinator.Core.Parsing.Link;
using ParsingNode = Dependinator.Core.Parsing.Node;

namespace Dependinator.UI.Tests.Models;

public class PassThroughServiceTests
{
    const string Assembly = "Dependinator*Core*dll";

    [Fact]
    public void UpdatePassThroughFlags_ShouldMarkSingleMatchingNamespaceChain()
    {
        using var model = NewModel();
        AddNode(model, Assembly, NodeType.Assembly);
        AddNode(model, $"{Assembly}.Dependinator.Core.Foo", NodeType.Type);

        PassThroughService.UpdatePassThroughFlags(model);

        Assert.True(GetNode(model, $"{Assembly}.Dependinator").IsPassThrough);
        Assert.True(GetNode(model, $"{Assembly}.Dependinator.Core").IsPassThrough);
        Assert.False(GetNode(model, $"{Assembly}.Dependinator.Core.Foo").IsPassThrough);
        Assert.False(GetNode(model, Assembly).IsPassThrough);
    }

    [Fact]
    public void UpdatePassThroughFlags_ShouldStopAtLevelWithMultipleNamespaces()
    {
        using var model = NewModel();
        AddNode(model, Assembly, NodeType.Assembly);
        AddNode(model, $"{Assembly}.Dependinator.Core.Foo", NodeType.Type);
        AddNode(model, $"{Assembly}.Dependinator.Other.Bar", NodeType.Type);

        PassThroughService.UpdatePassThroughFlags(model);

        Assert.True(GetNode(model, $"{Assembly}.Dependinator").IsPassThrough);
        Assert.False(GetNode(model, $"{Assembly}.Dependinator.Core").IsPassThrough);
        Assert.False(GetNode(model, $"{Assembly}.Dependinator.Other").IsPassThrough);
    }

    [Fact]
    public void UpdatePassThroughFlags_ShouldNotMarkNamespaceNotMatchingAssemblyName()
    {
        using var model = NewModel();
        AddNode(model, Assembly, NodeType.Assembly);
        AddNode(model, $"{Assembly}.Foo.Bar.Baz", NodeType.Type);

        PassThroughService.UpdatePassThroughFlags(model);

        Assert.False(GetNode(model, $"{Assembly}.Foo").IsPassThrough);
        Assert.False(GetNode(model, $"{Assembly}.Foo.Bar").IsPassThrough);
    }

    [Fact]
    public void UpdatePassThroughFlags_ShouldNotMarkWhenGlobalTypeIsSibling()
    {
        using var model = NewModel();
        AddNode(model, Assembly, NodeType.Assembly);
        AddNode(model, $"{Assembly}.Dependinator.Core.Foo", NodeType.Type);
        AddNode(model, $"{Assembly}.GlobalType", NodeType.Type);

        PassThroughService.UpdatePassThroughFlags(model);

        Assert.False(GetNode(model, $"{Assembly}.Dependinator").IsPassThrough);
        Assert.False(GetNode(model, $"{Assembly}.Dependinator.Core").IsPassThrough);
    }

    [Fact]
    public void UpdatePassThroughFlags_ShouldMarkExternalAssemblyNamespace()
    {
        using var model = NewModel();
        AddNode(model, Assembly, NodeType.Assembly);
        AddNode(model, $"{Assembly}.Dependinator.Core.Foo", NodeType.Type);

        // External nodes are synthesized from link targets and end up under $Externals
        var lineService = new Mock<ILineService>();
        var service = new StructureService(lineService.Object);
        var link = new ParsingLink(
            $"{Assembly}.Dependinator.Core.Foo",
            "MudBlazor*dll.MudBlazor.MudButton",
            new LinkProperties()
        );
        service.AddOrUpdateLink(model, link);

        PassThroughService.UpdatePassThroughFlags(model);

        Assert.Equal(NodeType.Externals, GetNode(model, "MudBlazor*dll").Parent.Type);
        Assert.True(GetNode(model, "MudBlazor*dll.MudBlazor").IsPassThrough);
        Assert.False(GetNode(model, "MudBlazor*dll.MudBlazor.MudButton").IsPassThrough);
    }

    [Fact]
    public void UpdatePassThroughFlags_ShouldMarkExeAssemblyNamespace()
    {
        using var model = NewModel();
        AddNode(model, "MyApp*exe", NodeType.Assembly);
        AddNode(model, "MyApp*exe.MyApp.Program", NodeType.Type);

        PassThroughService.UpdatePassThroughFlags(model);

        Assert.True(GetNode(model, "MyApp*exe.MyApp").IsPassThrough);
    }

    [Fact]
    public void UpdatePassThroughFlags_ShouldClearFlagWhenSiblingNamespaceAppears()
    {
        using var model = NewModel();
        AddNode(model, Assembly, NodeType.Assembly);
        AddNode(model, $"{Assembly}.Dependinator.Core.Foo", NodeType.Type);

        PassThroughService.UpdatePassThroughFlags(model);
        Assert.True(GetNode(model, $"{Assembly}.Dependinator.Core").IsPassThrough);

        AddNode(model, $"{Assembly}.Dependinator.Other.Bar", NodeType.Type);
        PassThroughService.UpdatePassThroughFlags(model);

        Assert.True(GetNode(model, $"{Assembly}.Dependinator").IsPassThrough);
        Assert.False(GetNode(model, $"{Assembly}.Dependinator.Core").IsPassThrough);
    }

    // A TypeScript project whose source is all below "src/app": the folders that only lead
    // there are passed through, the folders of the source itself are not.
    [Fact]
    public void UpdatePassThroughFlags_ShouldMarkTheFoldersThatOnlyLeadToAProjectsSource()
    {
        using var model = NewModel();
        AddNode(model, "shop", NodeType.Solution);
        AddNode(model, "shop.src", NodeType.Folder);
        AddNode(model, "shop.src.app", NodeType.Folder);
        AddNode(model, "shop.src.app.main*ts", NodeType.SourceFile);
        AddNode(model, "shop.src.app.lib", NodeType.Folder);
        AddNode(model, "shop.src.app.lib.util", NodeType.Folder);
        AddNode(model, "shop.src.app.lib.util.text*ts", NodeType.SourceFile);

        PassThroughService.UpdatePassThroughFlags(model);

        Assert.True(GetNode(model, "shop.src").IsPassThrough);
        Assert.True(GetNode(model, "shop.src.app").IsPassThrough);
        Assert.False(GetNode(model, "shop.src.app.lib").IsPassThrough);
        Assert.False(GetNode(model, "shop.src.app.lib.util").IsPassThrough); // A sole folder, but of a shown folder
        Assert.False(GetNode(model, "shop.src.app.main*ts").IsPassThrough);
    }

    [Fact]
    public void UpdatePassThroughFlags_ShouldShowAProjectsFolder_WhenItHasAFileBesideIt()
    {
        using var model = NewModel();
        AddNode(model, "shop", NodeType.Solution);
        AddNode(model, "shop.src", NodeType.Folder);
        AddNode(model, "shop.src.main*ts", NodeType.SourceFile);

        PassThroughService.UpdatePassThroughFlags(model);
        Assert.True(GetNode(model, "shop.src").IsPassThrough);

        AddNode(model, "shop.index*ts", NodeType.SourceFile);
        PassThroughService.UpdatePassThroughFlags(model);

        Assert.False(GetNode(model, "shop.src").IsPassThrough);
    }

    // Adding a node without a boundary flags its parent for a layout, and a pass-through node
    // never has one: the node it fills has nothing to lay out and must not stay flagged.
    [Fact]
    public void UpdatePassThroughFlags_ShouldClearTheLayoutFlag_OfANodeFilledByAPassThroughNode()
    {
        using var model = NewModel();
        AddNode(model, Assembly, NodeType.Assembly);
        AddNode(model, $"{Assembly}.Dependinator.Core.Foo", NodeType.Type);
        Assert.True(GetNode(model, Assembly).IsChildrenLayoutRequired);

        PassThroughService.UpdatePassThroughFlags(model);

        Assert.False(GetNode(model, Assembly).IsChildrenLayoutRequired);
        Assert.False(GetNode(model, $"{Assembly}.Dependinator").IsChildrenLayoutRequired);
        Assert.True(GetNode(model, $"{Assembly}.Dependinator.Core").IsChildrenLayoutRequired); // Foo has no place yet
    }

    // The flags are not saved, so every load marks the chain anew. The zoom of a container the
    // user arranged is part of what the user set, and a fit goes by the device's layout
    // density: fitted at each load, two devices with different densities sent each other
    // their own zoom for ever.
    [Fact]
    public void UpdatePassThroughFlags_ShouldKeepTheZoom_OfAContainerTheUserArranged()
    {
        using var model = NewModel();
        AddNode(model, Assembly, NodeType.Assembly);
        AddNode(model, $"{Assembly}.Dependinator.Core.Foo", NodeType.Type);
        AddNode(model, $"{Assembly}.Dependinator.Core.Bar", NodeType.Type);
        GetNode(model, Assembly).Boundary = new(0, 0, 180, 180);
        GetNode(model, $"{Assembly}.Dependinator.Core.Foo").Boundary = new(80, 80, 100, 100);
        GetNode(model, $"{Assembly}.Dependinator.Core.Bar").Boundary = new(400, 300, 100, 100);
        var core = GetNode(model, $"{Assembly}.Dependinator.Core");
        core.IsChildrenLayoutCustomized = true;
        core.ContainerZoom = 0.2;
        core.ContainerOffset = new(12, 34);

        PassThroughService.UpdatePassThroughFlags(model);

        Assert.True(core.IsPassThrough);
        Assert.Equal((0.2, new Dependinator.UI.Shared.Types.Pos(12, 34)), (core.ContainerZoom, core.ContainerOffset));
        Assert.Equal(1, GetNode(model, Assembly).ContainerZoom);
    }

    // The zoom a new container starts with is no sign that there is nothing to keep: a line of
    // the layout file without a zoom says that the container has that one.
    [Fact]
    public void UpdatePassThroughFlags_ShouldKeepTheZoomANewContainerHas_OfAContainerTheUserArranged()
    {
        using var model = NewModel();
        var core = ArrangedCore(model, ModelNode.DefaultContainerZoom);

        PassThroughService.UpdatePassThroughFlags(model);

        Assert.True(core.IsPassThrough);
        Assert.Equal(ModelNode.DefaultContainerZoom, core.ContainerZoom);
        Assert.Equal(Dependinator.UI.Shared.Types.Pos.None, core.ContainerOffset);
    }

    // A namespace that became the only one of its assembly by a change of the code has the zoom
    // of the small box it had: it is fitted to the assembly's box, arranged by the user or not.
    [Fact]
    public void UpdatePassThroughFlags_ShouldFitTheZoom_OfAnArrangedContainerTheCodeMadePassThrough()
    {
        using var model = NewModel();
        var core = ArrangedCore(model, 0.2);

        PassThroughService.UpdatePassThroughFlags(model, isCodeChanged: true);

        Assert.True(core.IsPassThrough);
        Assert.NotEqual(0.2, core.ContainerZoom);
    }

    // Only a change of the code fits: the same call for nodes that were pass-through before
    // leaves the zoom.
    [Fact]
    public void UpdatePassThroughFlags_ShouldKeepTheZoom_WhenTheCodeChangedElsewhere()
    {
        using var model = NewModel();
        var core = ArrangedCore(model, 0.2);
        PassThroughService.UpdatePassThroughFlags(model);

        PassThroughService.UpdatePassThroughFlags(model, isCodeChanged: true);

        Assert.Equal(0.2, core.ContainerZoom);
    }

    // A zoom of 0 (a hand-edited file) would divide by zero where the nodes are placed.
    [Theory]
    [InlineData(0)]
    [InlineData(-0.5)]
    [InlineData(double.NaN)]
    public void UpdatePassThroughFlags_ShouldFitAZoomNoContainerCanHave(double zoom)
    {
        using var model = NewModel();
        var core = ArrangedCore(model, zoom);

        PassThroughService.UpdatePassThroughFlags(model);

        Assert.True(core.ContainerZoom > 0);
    }

    static ModelNode ArrangedCore(IModel model, double zoom)
    {
        AddNode(model, Assembly, NodeType.Assembly);
        AddNode(model, $"{Assembly}.Dependinator.Core.Foo", NodeType.Type);
        AddNode(model, $"{Assembly}.Dependinator.Core.Bar", NodeType.Type);
        GetNode(model, Assembly).Boundary = new(0, 0, 180, 180);
        GetNode(model, $"{Assembly}.Dependinator.Core.Foo").Boundary = new(80, 80, 100, 100);
        GetNode(model, $"{Assembly}.Dependinator.Core.Bar").Boundary = new(400, 300, 100, 100);
        var core = GetNode(model, $"{Assembly}.Dependinator.Core");
        core.IsChildrenLayoutCustomized = true;
        core.ContainerZoom = zoom;
        return core;
    }

    [Fact]
    public void UpdatePassThroughFlags_ShouldFitTheZoom_OfAContainerTheLayoutArranged()
    {
        using var model = NewModel();
        AddNode(model, Assembly, NodeType.Assembly);
        AddNode(model, $"{Assembly}.Dependinator.Core.Foo", NodeType.Type);
        GetNode(model, Assembly).Boundary = new(0, 0, 180, 180);
        GetNode(model, $"{Assembly}.Dependinator.Core.Foo").Boundary = new(80, 80, 100, 100);
        var core = GetNode(model, $"{Assembly}.Dependinator.Core");
        core.ContainerZoom = 0.2;

        PassThroughService.UpdatePassThroughFlags(model);

        Assert.NotEqual(0.2, core.ContainerZoom);
    }

    static IModel NewModel()
    {
        var model = new ModelMgr(new StateMgr()).UseModel();
        model.UpdateStamp = new DateTime(2024, 1, 1);
        return model;
    }

    static void AddNode(IModel model, string name, NodeType type)
    {
        var lineService = new Mock<ILineService>();
        var service = new StructureService(lineService.Object);
        service.AddOrUpdateNode(model, new ParsingNode(name, new NodeProperties { Type = type }));
    }

    static ModelNode GetNode(IModel model, string name)
    {
        Assert.True(model.Nodes.TryGetValue(NodeId.FromName(name), out var node), $"Node '{name}' not found");
        return node;
    }
}

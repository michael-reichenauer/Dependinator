using Dependinator.Core.Parsing;
using Dependinator.UI.Modeling;
using Dependinator.UI.Modeling.Dtos;
using Dependinator.UI.Modeling.Models;
using Dependinator.UI.Shared;
using Dependinator.UI.Shared.CloudSync;
using Dependinator.UI.Shared.Types;
using Dependinator.UI.Shared.VsCode;
using Item = Dependinator.Core.Parsing.Item;
using ParsedNode = Dependinator.Core.Parsing.Node;

namespace Dependinator.UI.Tests.Models;

// Opening a saved model: it is the model that was saved (a load that changes it is a change
// nobody made), and what the cloud sync changes in the open model waits for a parse of it.
public class ModelServiceSavedModelTests
{
    const string Path = "/repo/App.sln";
    const string Assembly = "App*dll";
    static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    // The namespace "App" of the assembly "App" is passed through: it fills the assembly
    static readonly IReadOnlyList<Item> Items =
    [
        new(new ParsedNode("App*sln", new() { Type = NodeType.Solution }), null),
        new(new ParsedNode(Assembly, new() { Type = NodeType.Assembly, Parent = "App*sln" }), null),
        new(new ParsedNode($"{Assembly}.App.Service", new() { Type = NodeType.ClassType }), null),
        new(new ParsedNode($"{Assembly}.App.Store", new() { Type = NodeType.ClassType }), null),
    ];

    readonly Mock<IModelListService> modelListService = new();
    readonly Mock<IParserService> parserService = new();
    readonly Mock<IPersistenceService> persistenceService = new();
    readonly TaskCompletionSource parsed = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public ModelServiceSavedModelTests()
    {
        modelListService.Setup(m => m.IsLocalPath(It.IsAny<string>())).Returns(true);
        persistenceService.Setup(p => p.ReadAsync(Path)).ReturnsAsync(new Error("no saved model"));
        persistenceService.Setup(p => p.ReadViewAsync(It.IsAny<string>())).ReturnsAsync(new Error("no view"));
        parserService
            .Setup(p => p.ParseAsync(Path, It.IsAny<SolutionParseOptions>()))
            .ReturnsAsync(() => Items)
            .Callback(() => parsed.TrySetResult());
    }

    ModelService CreateModelService(IModelMgr modelMgr, IApplicationEvents? applicationEvents = null) =>
        new(
            modelMgr,
            modelListService.Object,
            parserService.Object,
            new StructureService(new LineService()),
            persistenceService.Object,
            applicationEvents ?? Mock.Of<IApplicationEvents>(),
            Mock.Of<IProgressService>(),
            Mock.Of<IVsCodeSendService>(),
            Mock.Of<ISaveStatusService>(),
            Mock.Of<Dependinator.UI.Modeling.Sharing.IModelSharing>()
        );

    // A passed-through node has no saved boundary, so each load flagged the node it fills for a
    // layout until that node was opened on screen: the saved model changed with what the user
    // had looked at.
    [Fact]
    public async Task LoadAsync_ShouldGiveTheSavedModel_WithAPassedThroughNode()
    {
        ModelDto saved = await ParseAndLayOutAsync();
        Assert.DoesNotContain(saved.Nodes, n => n.IsChildrenLayoutRequired);
        string savedContent = Content(saved);
        persistenceService.Setup(p => p.ReadAsync(Path)).ReturnsAsync(saved);
        IModelMgr modelMgr = new ModelMgr(new StateMgr());
        using var modelService = CreateModelService(modelMgr);

        AssertOk(await modelService.LoadAsync(Path));

        Assert.True(modelMgr.WithModel(m => m.Nodes[NodeId.FromName($"{Assembly}.App")].IsPassThrough));
        Assert.Equal(savedContent, Content(modelService));

        // ... and the parse of the unchanged source that follows leaves it too
        await parsed.Task.WaitAsync(Timeout);
        AssertOk(await modelService.RefreshAsync());
        Assert.Equal(savedContent, Content(modelService));
    }

    // A saved model is parsed right after it opened: nothing of the cloud is waited for
    [Fact]
    public async Task LoadAsync_ShouldParseTheSavedModel()
    {
        ModelDto saved = await ParseAndLayOutAsync();
        persistenceService.Setup(p => p.ReadAsync(Path)).ReturnsAsync(saved);
        using var modelService = CreateModelService(new ModelMgr(new StateMgr()));

        AssertOk(await modelService.LoadAsync(Path));

        await parsed.Task.WaitAsync(Timeout);
    }

    // Changed in the middle of a parse, the nodes the parse had passed would be the changed
    // model's and look removed from the source at the parse's end, with their layout.
    [Fact]
    public async Task ChangeCurrentModelAsync_ShouldWaitForARunningParse()
    {
        ModelDto saved = await ParseAndLayOutAsync();
        persistenceService.Setup(p => p.ReadAsync(Path)).ReturnsAsync(saved);
        using var modelService = CreateModelService(new ModelMgr(new StateMgr()));
        AssertOk(await modelService.LoadAsync(Path));
        await parsed.Task.WaitAsync(Timeout);
        AssertOk(await modelService.RefreshAsync()); // The parse that followed the load is done
        TaskCompletionSource<Result<IReadOnlyList<Item>>> parse = new(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        TaskCompletionSource parsing = new(TaskCreationOptions.RunContinuationsAsynchronously);
        parserService
            .Setup(p => p.ParseAsync(Path, It.IsAny<SolutionParseOptions>()))
            .Callback(() => parsing.TrySetResult())
            .Returns(parse.Task);
        Task<Result> refresh = modelService.RefreshAsync();
        await parsing.Task.WaitAsync(Timeout);

        Task<Result<bool>> change = modelService.ChangeCurrentModelAsync(Path, _ => saved);
        await Task.Delay(50);
        Assert.False(change.IsCompleted);

        parse.SetResult(new Error("stopped"));
        AssertError(await refresh.WaitAsync(Timeout));
        Assert.True(AssertOk(await change.WaitAsync(Timeout)));
    }

    // A model with no saved copy is filled by its first parse, outside the refresh gate. What
    // the cloud has of it (a new device: the model is in the cloud) waits for that parse too,
    // or the rest of the parse was added to the changed model.
    [Fact]
    public async Task ChangeCurrentModelAsync_ShouldWaitForTheFirstParse()
    {
        ModelDto cloudCopy = await ParseAndLayOutAsync();
        IModelMgr modelMgr = new ModelMgr(new StateMgr());
        Mock<IApplicationEvents> applicationEvents = new();
        using var modelService = CreateModelService(modelMgr, applicationEvents.Object);
        Task<Result<bool>>? change = null;
        int? nodesWhenChanged = null;
        // The parse tells of the model once it is the open one, before its items are added
        applicationEvents
            .Setup(e => e.TriggerModelChanged())
            .Callback(() =>
            {
                if (modelMgr.ModelPath == Path)
                    change ??= modelService.ChangeCurrentModelAsync(Path, current =>
                    {
                        nodesWhenChanged = current.Nodes.Count;
                        return cloudCopy;
                    });
            });

        AssertOk(await modelService.LoadAsync(Path));
        AssertOk(await change!.WaitAsync(Timeout));

        // All of the parse, as the copy made of the same one (the model itself is being
        // filled with the change by now, so its nodes are not counted here)
        Assert.Equal(cloudCopy.Nodes.Count, nodesWhenChanged);
    }

    // The first parse of a model the user left goes on for as long as it takes: a change of
    // the model that is open now does not wait for it (the sync holds its locks meanwhile).
    [Fact]
    public async Task ChangeCurrentModelAsync_ShouldNotWaitForTheFirstParseOfAnotherModel()
    {
        const string OtherPath = "/repo/Other.sln";
        ModelDto saved = await ParseAndLayOutAsync();
        persistenceService.Setup(p => p.ReadAsync(Path)).ReturnsAsync(saved);
        persistenceService.Setup(p => p.ReadAsync(OtherPath)).ReturnsAsync(new Error("no saved model"));
        TaskCompletionSource<Result<IReadOnlyList<Item>>> otherParse = new(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        TaskCompletionSource otherParsing = new(TaskCreationOptions.RunContinuationsAsynchronously);
        parserService
            .Setup(p => p.ParseAsync(OtherPath, It.IsAny<SolutionParseOptions>()))
            .Callback(() => otherParsing.TrySetResult())
            .Returns(otherParse.Task);
        using var modelService = CreateModelService(new ModelMgr(new StateMgr()));
        Task<Result<ModelInfo>> otherLoad = modelService.LoadAsync(OtherPath);
        await otherParsing.Task.WaitAsync(Timeout);
        AssertOk(await modelService.LoadAsync(Path));

        AssertOk(await modelService.ChangeCurrentModelAsync(Path, _ => saved).WaitAsync(Timeout));

        otherParse.SetResult(new Error("stopped"));
        AssertError(await otherLoad.WaitAsync(Timeout));
    }

    // A version before Nov 23 2026 saved the layout flag each load set on a node filled by a
    // pass-through node. A load now clears it, so the loaded model is not the saved one: it is
    // saved as it is now.
    [Fact]
    public async Task LoadAsync_ShouldSaveTheModel_WhenTheLoadChangedTheSavedModel()
    {
        ModelDto saved = await ParseAndLayOutAsync();
        saved.Nodes.Single(n => n.Name == Assembly).IsChildrenLayoutRequired = true;
        persistenceService.Setup(p => p.ReadAsync(Path)).ReturnsAsync(saved);
        IModelMgr modelMgr = new ModelMgr(new StateMgr());
        using var modelService = CreateModelService(modelMgr);
        ModelContentStamp before = modelService.ContentStamp;

        AssertOk(await modelService.LoadAsync(Path));

        Assert.False(modelMgr.WithModel(m => m.Nodes[NodeId.FromName(Assembly)].IsChildrenLayoutRequired));
        Assert.True(modelService.ContentStamp.Saves >= before.Saves + 2, "A load and a save request");
    }

    // What the cloud has of a model was on its way when the user opened another model: loaded
    // into that one, it would replace it, and after the next sync its cloud copy.
    [Fact]
    public async Task ChangeCurrentModelAsync_ShouldChangeNothing_WhenAnotherModelIsOpen()
    {
        ModelDto saved = await ParseAndLayOutAsync();
        persistenceService.Setup(p => p.ReadAsync(Path)).ReturnsAsync(saved);
        using var modelService = CreateModelService(new ModelMgr(new StateMgr()));
        AssertOk(await modelService.LoadAsync(Path));
        bool isAsked = false;

        AssertError(await modelService.ChangeCurrentModelAsync("/repo/Other.sln", _ =>
            {
                isAsked = true;
                return saved;
            }));

        Assert.False(isAsked);
    }

    // A snapshot has the view of the device that sent it; this device keeps its own
    [Fact]
    public async Task ChangeCurrentModelAsync_ShouldKeepTheView()
    {
        ModelDto saved = await ParseAndLayOutAsync() with { Zoom = 2, Offset = new Pos(10, 20) };
        persistenceService.Setup(p => p.ReadAsync(Path)).ReturnsAsync(saved);
        IModelMgr modelMgr = new ModelMgr(new StateMgr());
        using var modelService = CreateModelService(modelMgr);
        AssertOk(await modelService.LoadAsync(Path));

        ModelDto cloudCopy = saved with { Zoom = 7, Offset = new Pos(500, 600) };
        Assert.True(AssertOk(await modelService.ChangeCurrentModelAsync(Path, _ => cloudCopy)));

        Assert.Equal((2, new Pos(10, 20)), modelMgr.WithModel(m => (m.Zoom, m.Offset)));
    }

    // The change is made of the model as it is when no parse runs: it can find that the model
    // is no longer what it was made for (edited meanwhile) and leave it.
    [Fact]
    public async Task ChangeCurrentModelAsync_ShouldLeaveTheModel_WhenTheChangeGivesNone()
    {
        ModelDto saved = await ParseAndLayOutAsync();
        persistenceService.Setup(p => p.ReadAsync(Path)).ReturnsAsync(saved);
        using var modelService = CreateModelService(new ModelMgr(new StateMgr()));
        AssertOk(await modelService.LoadAsync(Path));
        await parsed.Task.WaitAsync(Timeout);
        AssertOk(await modelService.RefreshAsync());
        ModelContentStamp before = modelService.ContentStamp;

        Assert.False(AssertOk(await modelService.ChangeCurrentModelAsync(Path, _ => null)));

        Assert.Equal(before, modelService.ContentStamp);
    }

    // What the model and its cloud copy had in common at their last sync (CloudSyncMark) is
    // saved with the model: a model made by a parse has none, a saved model has its own.
    [Fact]
    public async Task CloudSync_ShouldBeSavedWithTheModel_AndNotBeOfAModelParsedAnew()
    {
        CloudSyncMark mark = new("account", "snapshot", "version 1", "rules", "layout");
        using var modelService = CreateModelService(new ModelMgr(new StateMgr()));
        AssertOk(await modelService.LoadAsync(Path));
        Assert.Null(AssertOk(modelService.GetCurrentModelDto()).CloudSync);
        ModelContentStamp before = modelService.ContentStamp;

        modelService.SetCloudSync(Path, mark);
        ModelDto saved = AssertOk(modelService.GetCurrentModelDto());
        Assert.Equal(mark, saved.CloudSync);
        Assert.True(modelService.ContentStamp.Saves > before.Saves, "Setting the mark saves the model");

        // Not the mark of another model that was opened since
        modelService.SetCloudSync("/repo/Other.sln", mark with { UserPartVersion = "version 2" });
        Assert.Equal(mark, AssertOk(modelService.GetCurrentModelDto()).CloudSync);

        // A parse of the model keeps it
        AssertOk(await modelService.RefreshAsync());
        Assert.Equal(mark, AssertOk(modelService.GetCurrentModelDto()).CloudSync);

        persistenceService.Setup(p => p.ReadAsync(Path)).ReturnsAsync(saved);
        AssertOk(await modelService.LoadAsync(Path));
        Assert.Equal(mark, AssertOk(modelService.GetCurrentModelDto()).CloudSync);

        // Nothing saved (deleted here), or a saved model that cannot be read: parsed anew
        persistenceService.Setup(p => p.ReadAsync(Path)).ReturnsAsync(new Error("no saved model"));
        AssertOk(await modelService.LoadAsync(Path));
        Assert.Null(AssertOk(modelService.GetCurrentModelDto()).CloudSync);
    }

    // The structure hash of the cloud sync is made again when this stamp moves: not for the
    // layouts the app makes as the model is looked at, which are most of the saves.
    [Fact]
    public async Task StructureStamp_ShouldMoveWithAParseAndAnEdit_NotWithALayoutOfTheApp()
    {
        Mock<IApplicationEvents> applicationEvents = new();
        using var modelService = CreateModelService(new ModelMgr(new StateMgr()), applicationEvents.Object);
        AssertOk(await modelService.LoadAsync(Path));
        ModelContentStamp structure = modelService.StructureStamp;
        ModelContentStamp content = modelService.ContentStamp;

        applicationEvents.Raise(e => e.DerivedSaveNeeded += null);
        modelService.ClearCache();
        Assert.Equal(structure, modelService.StructureStamp);
        Assert.NotEqual(content, modelService.ContentStamp);

        modelService.TriggerSave();
        Assert.NotEqual(structure, modelService.StructureStamp);

        structure = modelService.StructureStamp;
        modelService.SetCloudSync(Path, new CloudSyncMark("account", "snapshot", "version", "", ""));
        Assert.Equal(structure, modelService.StructureStamp);

        AssertOk(await modelService.RefreshAsync());
        Assert.NotEqual(structure, modelService.StructureStamp);
    }

    void VerifyParses(Times times) =>
        parserService.Verify(p => p.ParseAsync(Path, It.IsAny<SolutionParseOptions>()), times);

    // The model as it is saved once it is parsed and every container was shown (laid out). The
    // parse it took is forgotten, so a test sees only its own.
    async Task<ModelDto> ParseAndLayOutAsync()
    {
        IModelMgr modelMgr = new ModelMgr(new StateMgr());
        using var modelService = CreateModelService(modelMgr);
        AssertOk(await modelService.LoadAsync(Path));
        using (var model = modelMgr.UseModel())
        {
            foreach (var node in model.Root.DescendantsAndSelfPreOrder().ToList())
            {
                if (node.IsChildrenLayoutRequired)
                    NodeLayout.AdjustChildren(node);
            }
        }

        parserService.Invocations.Clear();
        return AssertOk(modelService.GetCurrentModelDto());
    }

    // The model's saved form but for the view, which is each device's own
    static string Content(ModelDto model) =>
        System.Text.Json.JsonSerializer.Serialize(model with { Zoom = 0, Offset = Pos.None, ViewRect = Rect.None });

    static string Content(ModelService modelService) => Content(AssertOk(modelService.GetCurrentModelDto()));
}

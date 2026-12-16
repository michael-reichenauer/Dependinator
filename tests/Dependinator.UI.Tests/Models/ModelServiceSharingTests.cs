using Dependinator.Core.Parsing;
using Dependinator.Core.Shared;
using Dependinator.UI.Modeling;
using Dependinator.UI.Modeling.Models;
using Dependinator.UI.Modeling.Sharing;
using Dependinator.UI.Shared;
using Dependinator.UI.Shared.VsCode;
using Item = Dependinator.Core.Parsing.Item;
using ParsedNode = Dependinator.Core.Parsing.Node;

namespace Dependinator.UI.Tests.Models;

// A model that is shared through its repo, in the model service: when the files are read (after
// a parse, when they change) and when they are written (the user's edits).
public class ModelServiceSharingTests
{
    const string Path = "/repo/App.sln";
    const string Service = "App*dll.App.Service";
    const string LayoutHeader = """{"dependinator":"layout","version":1}""";
    const string RulesHeader = """{"dependinator":"rules","version":1}""";
    static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    IReadOnlyList<Item> items =
    [
        new(new ParsedNode("App*sln", new() { Type = NodeType.Solution }), null),
        new(new ParsedNode("App*dll", new() { Type = NodeType.Assembly, Parent = "App*sln" }), null),
        new(new ParsedNode(Service, new() { Type = NodeType.ClassType }), null),
        new(new ParsedNode("App*dll.App.Store", new() { Type = NodeType.ClassType }), null),
    ];

    readonly Mock<IModelListService> modelListService = new();
    readonly Mock<IParserService> parserService = new();
    readonly Mock<IPersistenceService> persistenceService = new();
    readonly Mock<IModelFilesService> modelFilesService = new();
    readonly IApplicationEvents applicationEvents = Mock.Of<IApplicationEvents>();
    readonly Config config = new();
    readonly IModelMgr modelMgr = new ModelMgr(new StateMgr());
    (string Rules, string Layout)? repoFiles;
    int writeCount;

    public ModelServiceSharingTests()
    {
        modelListService.SetupGet(m => m.HasWorkspace).Returns(true);
        modelListService.Setup(m => m.IsLocalPath(It.IsAny<string>())).Returns(true);
        persistenceService.Setup(p => p.ReadAsync(Path)).ReturnsAsync(new Error("no saved model"));
        persistenceService.Setup(p => p.ReadViewAsync(It.IsAny<string>())).ReturnsAsync(new Error("no view"));
        parserService.Setup(p => p.ParseAsync(Path, It.IsAny<SolutionParseOptions>())).ReturnsAsync(() => items);
        modelFilesService
            .Setup(f => f.ReadAsync(Path))
            .ReturnsAsync(() =>
                (Result<SharedModelFiles>)
                    new SharedModelFiles(
                        true,
                        ".dependinator/App.rules",
                        ".dependinator/App.layout",
                        repoFiles?.Rules,
                        repoFiles?.Layout
                    )
            );
        modelFilesService
            .Setup(f => f.WriteAsync(Path, It.IsAny<string>(), It.IsAny<string>()))
            .ReturnsAsync(
                (string _, string rules, string layout) =>
                {
                    repoFiles = (rules, layout);
                    writeCount++;
                    return Result.Ok;
                }
            );
    }

    ModelService CreateModelService()
    {
        var configService = new Mock<IConfigService>();
        configService.Setup(c => c.GetAsync()).ReturnsAsync(config);
        configService
            .Setup(c => c.SetAsync(It.IsAny<Action<Config>>()))
            .Returns(
                (Action<Config> update) =>
                {
                    update(config);
                    return Task.CompletedTask;
                }
            );
        var sharing = new ModelSharing(
            modelFilesService.Object,
            modelMgr,
            modelListService.Object,
            configService.Object,
            applicationEvents
        );
        return new(
            modelMgr,
            modelListService.Object,
            parserService.Object,
            new StructureService(new LineService()),
            persistenceService.Object,
            applicationEvents,
            Mock.Of<IProgressService>(),
            Mock.Of<IVsCodeSendService>(),
            Mock.Of<ISaveStatusService>(),
            Mock.Of<ICloudCopyCheck>(),
            sharing
        );
    }

    string? AliasOf(string nodeName) =>
        modelMgr.WithModel(m => m.Nodes.TryGetValue(NodeId.FromName(nodeName), out var node) ? node.Alias : null);

    // What the user does: an edit of the model, saved as one
    void SetAlias(ModelService modelService, string nodeName, string alias)
    {
        modelMgr.WithModel(m => m.Nodes[NodeId.FromName(nodeName)].SetAlias(alias));
        modelService.TriggerSave();
    }

    async Task WaitForAsync(Func<bool> condition)
    {
        var end = DateTime.UtcNow + Timeout;
        while (!condition() && DateTime.UtcNow < end)
            await Task.Delay(20);
        Assert.True(condition());
    }

    static string Layout(params string[] lines) =>
        string.Join("", new[] { LayoutHeader }.Concat(lines).Select(l => l + "\n"));

    // A fresh clone: the repo has the team's files, and the model is parsed for the first time
    [Fact]
    public async Task LoadAsync_ShouldGiveANewlyParsedModelTheTeamsDiagram()
    {
        repoFiles = (RulesHeader + "\n", Layout($$"""{"node":"{{Service}}","alias":"The service"}"""));
        using var modelService = CreateModelService();

        AssertOk(await modelService.LoadAsync(Path));

        Assert.Equal("The service", AliasOf(Service));
        Assert.Equal(SharingStatus.Shared, modelService.Sharing.Status);
        Assert.Equal(0, writeCount);
    }

    [Fact]
    public async Task TriggerSave_ShouldWriteTheUsersEditToTheFiles_OfASharedModel()
    {
        using var modelService = CreateModelService();
        AssertOk(await modelService.LoadAsync(Path));
        Assert.Equal(SharingStatus.NotShared, modelService.Sharing.Status);

        // Not shared: an edit stays here
        SetAlias(modelService, Service, "The service");
        await Task.Delay(700);
        Assert.Null(repoFiles);
        Assert.True(modelService.Sharing.HasOwnContent);

        AssertOk(await modelService.ShareInRepoAsync());
        Assert.Contains("\"alias\":\"The service\"", repoFiles!.Value.Layout);

        SetAlias(modelService, Service, "Renamed");
        await WaitForAsync(() => repoFiles.Value.Layout.Contains("\"alias\":\"Renamed\""));
    }

    // A pull changed the files: VS Code's file watcher (or the web host's look) says so
    [Fact]
    public async Task SyncSharedFilesAsync_ShouldGiveTheModelWhatTheFilesSayNow()
    {
        using var modelService = CreateModelService();
        AssertOk(await modelService.LoadAsync(Path));
        AssertOk(await modelService.ShareInRepoAsync());

        repoFiles = (repoFiles!.Value.Rules, Layout($$"""{"node":"{{Service}}","alias":"From a teammate"}"""));
        await modelService.SyncSharedFilesIfChangedAsync();

        Assert.Equal("From a teammate", AliasOf(Service));
        Assert.Equal(true, modelService.HasUserEdits); // For the cloud copy
        Assert.Equal(1, writeCount); // Only the share
    }

    // A branch switch changes the code and the files: the parse brings the nodes the files are about
    [Fact]
    public async Task RefreshAsync_ShouldApplyTheFilesToTheNodesAParseBrings()
    {
        using var modelService = CreateModelService();
        AssertOk(await modelService.LoadAsync(Path));
        AssertOk(await modelService.ShareInRepoAsync());
        const string Added = "App*dll.App.Added";
        repoFiles = (repoFiles!.Value.Rules, Layout($$"""{"node":"{{Added}}","alias":"New on this branch"}"""));
        await modelService.SyncSharedFilesAsync();
        Assert.Null(AliasOf(Added));

        items = [.. items, new(new ParsedNode(Added, new() { Type = NodeType.ClassType }), null)];
        AssertOk(await modelService.RefreshAsync());

        Assert.Equal("New on this branch", AliasOf(Added));
    }

    // What the files say about code that is gone stays until the model is all of a parse
    // without errors and the user edits it
    [Fact]
    public async Task TriggerSave_ShouldDropWhatTheFilesSayAboutMissingCode_AfterAParseWithoutErrors()
    {
        repoFiles = (
            RulesHeader + "\n",
            Layout(
                """{"node":"App*dll.App.Gone","alias":"Was here"}""",
                $$"""{"node":"{{Service}}","alias":"The service"}"""
            )
        );
        using var modelService = CreateModelService();
        AssertOk(await modelService.LoadAsync(Path));
        Assert.Equal("The service", AliasOf(Service));

        // A parse with an error: the code may only be missing for now
        var parsedItems = items;
        items = [.. parsedItems, new Item(null, null, Problem: new ParseProblem("A compile error", 1))];
        AssertOk(await modelService.RefreshAsync());
        SetAlias(modelService, Service, "Edit 1");
        await WaitForAsync(() => repoFiles.Value.Layout.Contains("Edit 1"));
        Assert.Contains("Was here", repoFiles.Value.Layout);

        items = parsedItems;
        AssertOk(await modelService.RefreshAsync());
        SetAlias(modelService, Service, "Edit 2");
        await WaitForAsync(() => repoFiles.Value.Layout.Contains("Edit 2"));
        Assert.DoesNotContain("Was here", repoFiles.Value.Layout);
    }
}

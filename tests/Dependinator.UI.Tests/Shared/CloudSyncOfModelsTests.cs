using Dependinator.Core.Parsing;
using Dependinator.UI.Diagrams;
using Dependinator.UI.Modeling;
using Dependinator.UI.Modeling.Dtos;
using Dependinator.UI.Modeling.Models;
using Dependinator.UI.Shared;
using Dependinator.UI.Shared.CloudSync;
using Dependinator.UI.Shared.Types;
using Dependinator.UI.Shared.VsCode;
using Item = Dependinator.Core.Parsing.Item;
using Node = Dependinator.UI.Modeling.Models.Node;
using ParsedNode = Dependinator.Core.Parsing.Node;

namespace Dependinator.UI.Tests.Shared;

// The cloud sync with the model service and models as the app has them (AppCloudSyncServiceTests
// tries its rules with a model that is only its saved form): what the user sets on one device
// gets to the other, and then the two and the cloud come to rest.
public class CloudSyncOfModelsTests
{
    const string Path = "/repo/App.sln";
    const string Assembly = "App*dll";
    const string Core = $"{Assembly}.Core";
    const string Service = $"{Assembly}.Core.Service";
    const string Store = $"{Assembly}.Core.Store";
    const string Api = $"{Assembly}.Api";
    const string Lib = "Lib*dll";
    const string LibNamespace = $"{Lib}.Lib";
    const string Parser = $"{LibNamespace}.Parser";

    static readonly IReadOnlyList<Item> Items =
    [
        new(new ParsedNode("App*sln", new() { Type = NodeType.Solution }), null),
        new(new ParsedNode(Assembly, new() { Type = NodeType.Assembly, Parent = "App*sln" }), null),
        new(new ParsedNode(Core, new() { Type = NodeType.Namespace, Parent = Assembly }), null),
        new(new ParsedNode(Api, new() { Type = NodeType.Namespace, Parent = Assembly }), null),
        new(new ParsedNode(Service, new() { Type = NodeType.ClassType, Parent = Core }), null),
        new(new ParsedNode(Store, new() { Type = NodeType.ClassType, Parent = Core }), null),
        new(new ParsedNode($"{Api}.Controller", new() { Type = NodeType.ClassType, Parent = Api }), null),
        // A namespace named as its assembly is shown as the assembly itself (PassThroughService)
        new(new ParsedNode(Lib, new() { Type = NodeType.Assembly, Parent = "App*sln" }), null),
        new(new ParsedNode(LibNamespace, new() { Type = NodeType.Namespace, Parent = Lib }), null),
        new(new ParsedNode(Parser, new() { Type = NodeType.ClassType, Parent = LibNamespace }), null),
        new(new ParsedNode($"{LibNamespace}.Reader", new() { Type = NodeType.ClassType, Parent = LibNamespace }), null),
    ];

    [Fact]
    public async Task Sync_ShouldBringWhatTheUserSetToAnotherDeviceThatParsesTheModel_AndComeToRest()
    {
        FakeCloud cloud = new(Path);
        Device first = await Device.ParsedAsync(cloud);
        Device second = await Device.ParsedAsync(cloud);
        AssertOk(await first.Sync.SyncNowAsync());
        AssertOk(await second.Sync.SyncNowAsync());

        first.SetAlias(Service, "The service");
        first.Move(Store, new Rect(400, 300, 120, 80));
        second.SetAlias(Api, "The API");
        AssertOk(await first.Sync.SyncNowAsync());
        AssertOk(await second.Sync.SyncNowAsync());
        AssertOk(await first.Sync.SyncNowAsync());

        Assert.Equal(("The service", "The API"), (second.AliasOf(Service), second.AliasOf(Api)));
        Assert.Equal(("The service", "The API"), (first.AliasOf(Service), first.AliasOf(Api)));
        Assert.Equal(new Rect(400, 300, 120, 80), second.BoundaryOf(Store));
        Assert.Equal(first.BoundaryOf(Service), second.BoundaryOf(Service));

        await AssertAtRestAsync(cloud, first, second);
    }

    // The model is loaded anew only for what another device changed: an edit made here is sent
    // from the model as it is
    [Fact]
    public async Task Sync_ShouldNotLoadTheModelAnew_ForAnEditMadeHere()
    {
        FakeCloud cloud = new(Path);
        Device device = await Device.ParsedAsync(cloud);
        AssertOk(await device.Sync.SyncNowAsync());
        Node service = device.NodeOf(Service);

        device.SetAlias(Service, "The service");
        device.Move(Store, new Rect(400, 300, 120, 80));
        AssertOk(await device.Sync.SyncNowAsync());

        Assert.Contains("The service", cloud.UserPart!.Layout);
        Assert.Same(service, device.NodeOf(Service));
        await AssertAtRestAsync(cloud, device);
    }

    // The browser app: the model comes from the cloud, and what is set there gets to the
    // device that parses it
    [Fact]
    public async Task Sync_ShouldBringEditsToAndFromADeviceThatOnlyShowsTheModel()
    {
        FakeCloud cloud = new(Path);
        Device vsCode = await Device.ParsedAsync(cloud);
        vsCode.SetAlias(Service, "The service");
        vsCode.Move(Store, new Rect(400, 300, 120, 80));
        AssertOk(await vsCode.Sync.SyncNowAsync());

        Device browser = await Device.OpenedFromCloudAsync(cloud);
        Assert.Equal("The service", browser.AliasOf(Service));
        Assert.Equal(new Rect(400, 300, 120, 80), browser.BoundaryOf(Store));

        browser.SetAlias(Api, "The API");
        browser.Move(Service, new Rect(100, 500, 120, 80));
        AssertOk(await browser.Sync.SyncNowAsync());
        AssertOk(await vsCode.Sync.SyncNowAsync());

        Assert.Equal("The API", vsCode.AliasOf(Api));
        Assert.Equal(new Rect(100, 500, 120, 80), vsCode.BoundaryOf(Service));
        Assert.Equal(new Rect(400, 300, 120, 80), vsCode.BoundaryOf(Store));
        Assert.Equal(1, cloud.SnapshotPushes);

        await AssertAtRestAsync(cloud, vsCode, browser);
    }

    // The demo model in the browser app on two devices: neither parses it for the cloud, each
    // makes it itself, and the first one's snapshot is the cloud's
    [Fact]
    public async Task Sync_ShouldBringEditsBetweenTwoDevicesThatOnlyShowTheModel()
    {
        FakeCloud cloud = new(Path);
        Device first = await Device.ShownAsync(cloud);
        AssertOk(await first.Sync.SyncNowAsync());

        Device second = await Device.ShownAsync(cloud);
        second.SetAlias(Service, "The service");
        AssertOk(await second.Sync.SyncNowAsync());
        Assert.Contains("The service", cloud.UserPart!.Layout);

        first.SetAlias(Api, "The API");
        AssertOk(await first.Sync.SyncNowAsync());
        AssertOk(await second.Sync.SyncNowAsync());

        Assert.Equal(("The service", "The API"), (first.AliasOf(Service), first.AliasOf(Api)));
        Assert.Equal(("The service", "The API"), (second.AliasOf(Service), second.AliasOf(Api)));
        Assert.Equal(1, cloud.SnapshotPushes);
        await AssertAtRestAsync(cloud, first, second);
    }

    // The zoom inside a container the user arranged is part of what the user set. A load fitted
    // it anew for a namespace that is shown as its assembly, by the device's own layout
    // density (Settings): a compact and a balanced device each sent the other its own zoom
    // after every sync, and both loaded the model again and again. (The density is a static of
    // the whole test run, so here the zoom is one no fit gives.)
    [Fact]
    public async Task Sync_ShouldKeepTheZoomTheUserSet_InANamespaceShownAsItsAssembly()
    {
        FakeCloud cloud = new(Path);
        Device vsCode = await Device.ParsedAsync(cloud);
        vsCode.Move(Parser, new Rect(400, 300, 120, 80));
        vsCode.ZoomInside(LibNamespace, 0.3);
        AssertOk(await vsCode.Sync.SyncNowAsync());

        Device browser = await Device.OpenedFromCloudAsync(cloud);
        AssertOk(await browser.Sync.SyncNowAsync());
        AssertOk(await vsCode.Sync.SyncNowAsync());

        Assert.Equal(0.3, browser.NodeOf(LibNamespace).ContainerZoom, 5);
        Assert.Equal(0.3, vsCode.NodeOf(LibNamespace).ContainerZoom, 5);
        Assert.Equal(1, cloud.UserPartPushes);
        await AssertAtRestAsync(cloud, vsCode, browser);
    }

    // Nothing more is sent, taken or changed once every device has synced: a model whose texts
    // came back another way from a load would be sent again by each device in turn, for ever
    static async Task AssertAtRestAsync(FakeCloud cloud, params Device[] devices)
    {
        foreach (Device device in devices)
            AssertOk(await device.Sync.SyncNowAsync());
        foreach (Device device in devices)
            AssertOk(await device.Sync.SyncNowAsync());

        var counts = (cloud.SnapshotPushes, cloud.SnapshotPulls, cloud.UserPartPushes, cloud.UserPartPulls);
        var stamps = devices.Select(d => d.ModelService.ContentStamp).ToList();
        for (int i = 0; i < 2; i++)
        {
            foreach (Device device in devices)
            {
                AssertOk(await device.Sync.SyncNowAsync());
                Assert.Equal(CloudSyncState.IsSynced, device.Sync.GetCloudSyncState());
            }
        }

        Assert.Equal(counts, (cloud.SnapshotPushes, cloud.SnapshotPulls, cloud.UserPartPushes, cloud.UserPartPulls));
        Assert.Equal(stamps, devices.Select(d => d.ModelService.ContentStamp).ToList());
    }

    sealed class Device
    {
        readonly IModelMgr modelMgr = new ModelMgr(new StateMgr());
        ModelDto? saved;

        Device(FakeCloud cloud, bool isParsedHere)
        {
            Mock<IModelListService> modelListService = new();
            Mock<IParserService> parserService = new();
            Mock<IPersistenceService> persistenceService = new();
            Mock<ICanvasService> canvasService = new();
            modelListService.Setup(m => m.IsLocalPath(It.IsAny<string>())).Returns(isParsedHere);
            parserService.Setup(p => p.ParseAsync(Path, It.IsAny<SolutionParseOptions>())).ReturnsAsync(() => Items);
            persistenceService
                .Setup(p => p.ReadAsync(Path))
                .ReturnsAsync(() => saved is null ? new Error("no saved model") : saved);
            persistenceService.Setup(p => p.ReadViewAsync(It.IsAny<string>())).ReturnsAsync(new Error("no view"));
            persistenceService
                .Setup(p => p.WriteAsync(Path, It.IsAny<ModelDto>()))
                .Callback((string _, ModelDto model) => saved = model)
                .ReturnsAsync(Result.Ok);

            ModelService = new ModelService(
                modelMgr,
                modelListService.Object,
                parserService.Object,
                new StructureService(new LineService()),
                persistenceService.Object,
                Mock.Of<IApplicationEvents>(),
                Mock.Of<IProgressService>(),
                Mock.Of<IVsCodeSendService>(),
                Mock.Of<ISaveStatusService>(),
                Mock.Of<Dependinator.UI.Modeling.Sharing.IModelSharing>(s =>
                    s.State == Dependinator.UI.Modeling.Sharing.SharingState.Unavailable
                    && s.GetHeadAsync(It.IsAny<string>())
                        == Task.FromResult<Result<Dependinator.Core.Shared.RepoHead>>(
                            Dependinator.Core.Shared.RepoHead.None
                        )
                )
            );
            canvasService
                .Setup(c => c.LoadAsync(Path, It.IsAny<bool?>()))
                .Returns(async () => AssertOk(await ModelService.LoadAsync(Path)));
            Sync = new AppCloudSyncService(
                new Lazy<ICanvasService>(() => canvasService.Object),
                cloud,
                new Lazy<IModelService>(() => ModelService),
                modelMgr,
                new ApplicationEvents(new Mock<IJSInterop>().Object)
            );
        }

        public ModelService ModelService { get; }
        public AppCloudSyncService Sync { get; }

        // A device that parses the model (VS Code), with every container shown once
        public static async Task<Device> ParsedAsync(FakeCloud cloud)
        {
            Device device = new(cloud, isParsedHere: true);
            AssertOk(await device.ModelService.LoadAsync(Path));
            device.LayOut();
            return device;
        }

        // A device that makes the model itself but does not parse it from code (a demo model)
        public static async Task<Device> ShownAsync(FakeCloud cloud)
        {
            Device device = new(cloud, isParsedHere: false);
            AssertOk(await device.ModelService.LoadAsync(Path));
            device.LayOut();
            return device;
        }

        // A device that takes the model from the cloud's list (the browser app)
        public static async Task<Device> OpenedFromCloudAsync(FakeCloud cloud)
        {
            Device device = new(cloud, isParsedHere: false);
            await device.Sync.RefreshSyncStateAsync();
            AssertOk(await device.Sync.LoadCloudModelAsync(device.Sync.CloudModels.Single()));
            device.LayOut();
            return device;
        }

        public Node NodeOf(string name) => modelMgr.WithModel(m => m.Nodes[NodeId.FromName(name)]);

        public string? AliasOf(string name) => NodeOf(name).Alias;

        public Rect BoundaryOf(string name) => NodeOf(name).Boundary;

        public void SetAlias(string name, string alias)
        {
            modelMgr.WithModel(m => m.Nodes[NodeId.FromName(name)].SetAlias(alias));
            ModelService.TriggerSave();
        }

        // The user zooms inside a container
        public void ZoomInside(string name, double zoom)
        {
            modelMgr.WithModel(m => m.Nodes[NodeId.FromName(name)].ContainerZoom = zoom);
            ModelService.TriggerSave();
        }

        // As NodeEditService moves a node: its container is then one the user arranged
        public void Move(string name, Rect boundary)
        {
            using (var model = modelMgr.UseModel())
            {
                Node node = model.Nodes[NodeId.FromName(name)];
                node.Boundary = boundary;
                node.Parent.IsChildrenLayoutCustomized = true;
            }
            ModelService.TriggerSave();
        }

        void LayOut()
        {
            using var model = modelMgr.UseModel();
            foreach (var node in model.Root.DescendantsAndSelfPreOrder().ToList())
            {
                if (node.IsChildrenLayoutRequired)
                    NodeLayout.AdjustChildren(node);
            }
        }
    }
}

using Dependinator.UI.Modeling.Dtos;
using Dependinator.UI.Shared.CloudSync;
using Dependinator.UI.Shared.Types;
using Shared;

namespace Dependinator.UI.Tests.Shared;

public class CloudModelSerializerTests
{
    [Fact]
    public void CreateDocument_AndReadModel_ShouldRoundTripModelDto()
    {
        ModelDto modelDto = new()
        {
            Name = "/models/sample.model",
            Zoom = 1.5,
            Offset = new Pos(4, 8),
            ViewRect = new Rect(1, 2, 3, 4),
            Nodes = [],
            Links = [],
            Lines = [],
        };

        CloudModelDocument document = CloudModelSerializer.CreateDocument(@" \models\sample.model ", modelDto);

        Assert.Equal("/models/sample.model", document.NormalizedPath);
        Assert.Equal(CloudModelPath.CreateKey("/models/sample.model"), document.ModelKey);

        Result<ModelDto> result = CloudModelSerializer.ReadModel(document);

        var roundTrippedModel = AssertOk(result);
        Assert.Equal(modelDto.Name, roundTrippedModel.Name);
        Assert.Equal(modelDto.Zoom, roundTrippedModel.Zoom);
        Assert.Equal(modelDto.Offset, roundTrippedModel.Offset);
        Assert.Equal(modelDto.ViewRect, roundTrippedModel.ViewRect);
    }

    // The hash of a snapshot is of what the model is made of: a device that parses the model
    // sends the snapshot again when that changed, and one that shows it takes it then.
    [Fact]
    public void CreateDocument_HashShouldBeTheStructureHash()
    {
        ModelDto modelDto = Model([Node("App"), Node("App.Core", parent: "App")]) with
        {
            Zoom = 2.0,
            Offset = new Pos(10, 20),
        };

        CloudModelDocument document = CloudModelSerializer.CreateDocument("/models/test.model", modelDto);

        Assert.Equal(CloudModelSerializer.GetStructureHash(modelDto), document.ContentHash);
    }

    // What a device and the cloud last had in common is each device's own: it does not travel
    // to the cloud, and a model that was never synced is saved without it.
    [Fact]
    public void CreateDocument_ShouldLeaveOutTheSyncMark()
    {
        ModelDto model = Model([Node("App")]);
        ModelDto synced = model with { CloudSync = new CloudSyncMark("account", "hash", "version", "rules", "layout") };

        CloudModelDocument document = CloudModelSerializer.CreateDocument("/models/sample.model", synced);

        Assert.Null(AssertOk(CloudModelSerializer.ReadModel(document)).CloudSync);
        Assert.DoesNotContain("CloudSync", System.Text.Json.JsonSerializer.Serialize(model));
    }

    // The structure is what a parse makes: the same for the same source, whatever was laid out
    // or in which order the model was put together.
    [Fact]
    public void GetStructureHash_ShouldBeTheSame_WhateverTheLayoutAndTheOrder()
    {
        LinkDto link = new("App.Core", "App.Api", "Type");
        ModelDto model = Model([Node("App"), Node("App.Core", parent: "App"), Node("App.Api", parent: "App")], [link]);
        ModelDto laidOutOtherwise = Model(
            [
                Node("App.Api", parent: "App") with
                {
                    Boundary = new Rect(10, 20, 100, 100),
                    Color = "red",
                },
                Node("App") with
                {
                    Zoom = 0.5,
                    IsChildrenLayoutRequired = true,
                },
                Node("App.Core", parent: "App"),
            ],
            [link]
        ) with
        {
            Lines = [new LineDto { LineId = "1", SegmentPoints = [new Pos(1, 2)] }],
        };

        Assert.Equal(
            CloudModelSerializer.GetStructureHash(model),
            CloudModelSerializer.GetStructureHash(laidOutOtherwise)
        );
    }

    [Fact]
    public void GetStructureHash_ShouldDiffer_WhenAParseMadeSomethingElse()
    {
        ModelDto model = Model([Node("App"), Node("App.Core", parent: "App")]);
        string hash = CloudModelSerializer.GetStructureHash(model);

        ModelDto moreNodes = Model([Node("App"), Node("App.Core", parent: "App"), Node("App.Api", parent: "App")]);
        ModelDto otherLine = Model([
            Node("App"),
            Node("App.Core", parent: "App") with
            {
                Properties = new() { FileSpan = new Dependinator.Core.Parsing.FileSpan("Core.cs", 3, 9) },
            },
        ]);
        ModelDto moreLinks = Model(model.Nodes, [new LinkDto("App.Core", "App", "Type")]);

        Assert.NotEqual(hash, CloudModelSerializer.GetStructureHash(moreNodes));
        Assert.NotEqual(hash, CloudModelSerializer.GetStructureHash(otherLine));
        Assert.NotEqual(hash, CloudModelSerializer.GetStructureHash(moreLinks));
    }

    // A note or a drawn link is the user's, sent with the layout: counted as structure, an
    // edit on one device was a new snapshot, taken by every device that shows the model
    [Fact]
    public void GetStructureHash_ShouldBeTheSame_WhateverTheUserDrew()
    {
        ModelDto model = Model([Node("App"), Node("App.Core", parent: "App")]);
        ModelDto withNote = Model(
            [.. model.Nodes, Node("App.Note 1", parent: "App") with { IsManual = true }],
            [new LinkDto("App.Note 1", "App.Core", "None") { IsManual = true }]
        );

        Assert.Equal(CloudModelSerializer.GetStructureHash(model), CloudModelSerializer.GetStructureHash(withNote));
    }

    static ModelDto Model(IReadOnlyList<NodeDto> nodes, IReadOnlyList<LinkDto>? links = null) =>
        new()
        {
            Name = "/models/sample.model",
            Nodes = nodes,
            Links = links ?? [],
        };

    static NodeDto Node(string name, string parent = "") =>
        new()
        {
            Name = name,
            ParentName = parent,
            Type = "Type",
        };
}

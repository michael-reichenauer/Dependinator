using Dependinator.Core.Shared;
using Dependinator.UI.Modeling.Dtos;
using Dependinator.UI.Modeling.Models;
using Dependinator.UI.Modeling.Sharing;
using Dependinator.UI.Shared;
using Dependinator.UI.Shared.Types;

namespace Dependinator.UI.Tests.Models;

// A model and its files in the repo are kept the same: what the files say goes into the model,
// and an edit of the user's into the files.
public class ModelSharingTests
{
    const string Path = "/work/App.slnx";

    // The repo's files, the device's config and the open model (as it is saved)
    (string Rules, string Layout)? repoFiles;
    bool isInRepo = true;
    int writeCount;
    Action? whileWriting;
    Error? writeError;
    readonly Config config = new();
    ModelDto model = Parsed();
    string openPath = Path;
    readonly List<ModelDto> reloads = [];
    readonly List<string> errors = [];
    readonly ModelSharing sharing;

    public ModelSharingTests()
    {
        var files = new Mock<IModelFilesService>();
        files
            .Setup(f => f.ReadAsync(Path))
            .ReturnsAsync(() =>
                (Result<SharedModelFiles>)
                    new SharedModelFiles(
                        isInRepo,
                        ".dependinator/App.rules",
                        ".dependinator/App.layout",
                        repoFiles?.Rules,
                        repoFiles?.Layout
                    )
            );
        files
            .Setup(f => f.WriteAsync(Path, It.IsAny<string>(), It.IsAny<string>()))
            .ReturnsAsync(
                (string _, string rules, string layout) =>
                {
                    if (writeError is not null)
                        return (Result)writeError;
                    repoFiles = (rules, layout);
                    writeCount++;
                    whileWriting?.Invoke();
                    return Result.Ok;
                }
            );

        var liveModel = new Mock<IModel>();
        liveModel.Setup(m => m.SerializeToDto()).Returns(() => model);
        var modelMgr = new Mock<IModelMgr>();
        modelMgr.SetupGet(m => m.ModelPath).Returns(() => openPath);
        modelMgr.Setup(m => m.UseModel()).Returns(liveModel.Object);

        var modelList = new Mock<IModelListService>();
        modelList.SetupGet(m => m.HasWorkspace).Returns(true);
        modelList.Setup(m => m.IsLocalPath(Path)).Returns(true);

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

        var events = new Mock<IApplicationEvents>();
        events
            .Setup(e => e.TriggerErrorReported(It.IsAny<string>(), It.IsAny<ErrorAction?>()))
            .Callback((string message, ErrorAction? _) => errors.Add(message));

        sharing = new ModelSharing(
            files.Object,
            modelMgr.Object,
            modelList.Object,
            configService.Object,
            events.Object
        );
    }

    Task<bool> SyncAsync(bool? parsedClean = null) => sharing.SyncAsync(Path, parsedClean, reloaded =>
        {
            model = reloaded;
            reloads.Add(reloaded);
            return Task.CompletedTask;
        });

    // The user changes the open model
    void Edit(Func<ModelDto, ModelDto> edit)
    {
        model = edit(model);
        sharing.MarkEdited();
    }

    // A teammate's change arrives in the repo's files (a pull)
    void Pull(Func<ModelDto, ModelDto> teammatesEdit)
    {
        var theirs = ModelFiles.Of(
            teammatesEdit(new ModelFiles(repoFiles!.Value.Rules, repoFiles.Value.Layout).ApplyTo(Parsed()))
        );
        repoFiles = (theirs.Rules, theirs.Layout);
    }

    async Task ShareAsync()
    {
        AssertOk(await sharing.ShareAsync(Path));
        writeCount = 0;
    }

    [Fact]
    public async Task SyncAsync_ShouldWriteNothing_WhenTheModelIsNotShared()
    {
        await SyncAsync();
        Edit(m => WithAlias(m, "App.Core", "The core"));
        await SyncAsync();

        Assert.Equal(SharingStatus.NotShared, sharing.State.Status);
        Assert.Equal(".dependinator/App.layout", sharing.State.LayoutName);
        Assert.False(sharing.IsWritePending);
        Assert.Null(repoFiles);
        Assert.Empty(reloads);
    }

    [Fact]
    public async Task SyncAsync_ShouldBeUnavailable_WhenTheModelIsInNoRepo()
    {
        isInRepo = false;

        await SyncAsync();

        Assert.Equal(SharingStatus.Unavailable, sharing.State.Status);
        AssertError(await sharing.ShareAsync(Path));
    }

    [Fact]
    public async Task ShareAsync_ShouldWriteTheModelsFiles_AndRememberTheChoice()
    {
        model = WithAlias(model, "App.Core", "The core");
        await SyncAsync();

        AssertOk(await sharing.ShareAsync(Path));

        Assert.Equal(SharingStatus.Shared, sharing.State.Status);
        Assert.Contains("\"alias\":\"The core\"", repoFiles!.Value.Layout);
        Assert.Equal(SharingChoice.Shared, config.SharingChoices[Path]);
        Assert.Empty(reloads);
    }

    [Fact]
    public async Task SyncAsync_ShouldWriteTheUsersEdit_AndLeaveTheModel()
    {
        await ShareAsync();

        Edit(m => WithAlias(m, "App.Core", "The core"));
        Assert.True(sharing.IsWritePending);
        await SyncAsync();

        Assert.Contains("\"alias\":\"The core\"", repoFiles!.Value.Layout);
        Assert.Equal(1, writeCount);
        Assert.False(sharing.IsWritePending);
        Assert.Empty(reloads);
    }

    [Fact]
    public async Task RemoveMissingCodeAsync_ShouldRemoveTheLinesAboutNodesTheModelDoesNotHave()
    {
        model = WithAlias(model, "App.Core", "The core");
        await SyncAsync();
        await ShareAsync();
        repoFiles = (repoFiles!.Value.Rules, repoFiles.Value.Layout + "{\"node\":\"App.Gone\",\"alias\":\"Old\"}\n");
        await SyncAsync();

        Assert.Equal(["App.Gone"], await sharing.GetMissingCodeAsync(Path));
        AssertOk(await sharing.RemoveMissingCodeAsync(Path, ["App.Gone", "App.NotListed"]));
        await SyncAsync();

        Assert.Empty(await sharing.GetMissingCodeAsync(Path));
        Assert.DoesNotContain("App.Gone", repoFiles!.Value.Layout);
        Assert.Contains("\"alias\":\"The core\"", repoFiles.Value.Layout);
        Assert.Empty(reloads);
        Assert.Empty(errors);
    }

    [Fact]
    public async Task GetMissingCodeAsync_ShouldGiveNone_ForAModelThatIsNotShared()
    {
        await SyncAsync();

        Assert.Empty(await sharing.GetMissingCodeAsync(Path));
        AssertError(await sharing.RemoveMissingCodeAsync(Path, []));
    }

    // A refresh gave a moved node what the user had set on the old one (RenameGuess): the
    // files say it under the new name from then on, like an edit
    [Fact]
    public async Task SyncAsync_ShouldWriteWhatARefreshCarriedOver()
    {
        await ShareAsync();

        model = WithAlias(model, "App.UI", "The screens");
        sharing.MarkCarried(new(["App.UI"], [], false));
        await SyncAsync(parsedClean: true);

        Assert.Contains("\"alias\":\"The screens\"", repoFiles!.Value.Layout);
        Assert.Equal(1, writeCount);
        Assert.Empty(reloads);
    }

    // A node that came back in the parse that carried (a compile error fixed, a branch
    // switched back to) has its lines waiting in the files: they are not written over
    [Fact]
    public async Task SyncAsync_ShouldKeepTheLinesOfNodesThatCameBack_WhenWritingWhatARefreshCarriedOver()
    {
        await ShareAsync();
        repoFiles = (repoFiles!.Value.Rules, repoFiles.Value.Layout + "{\"node\":\"App.Back\",\"alias\":\"Kept\"}\n");
        await SyncAsync(parsedClean: true);

        model = model with { Nodes = [.. model.Nodes, Node("App.Back", "App", new Rect(540, 60, 100, 100))] };
        model = WithAlias(model, "App.UI", "The screens");
        sharing.MarkCarried(new(["App.UI"], [], false));
        await SyncAsync(parsedClean: true);

        Assert.Contains("\"alias\":\"The screens\"", repoFiles!.Value.Layout);
        Assert.Contains("{\"node\":\"App.Back\",\"alias\":\"Kept\"}", repoFiles.Value.Layout);
        Assert.Equal("Kept", Assert.Single(reloads).Nodes.Single(n => n.Name == "App.Back").Alias);
        Assert.Equal("The screens", reloads[0].Nodes.Single(n => n.Name == "App.UI").Alias);
    }

    // The first parse of a workspace model the user shares brings its sources' own diagrams
    // before the first sync: they are written where the files say nothing, drawn notes too
    [Fact]
    public async Task SyncAsync_ShouldWriteWhatCameBeforeTheFirstSyncOfASharedDiagram()
    {
        await ShareAsync();
        var shared = repoFiles;
        sharing.Clear();

        model = WithAlias(model, "App.UI", "The screens");
        model = model with
        {
            Nodes =
            [
                .. model.Nodes,
                Node("App.UI.Note", "App.UI", new Rect(5, 5, 50, 50), "None") with
                {
                    IsManual = true,
                    IsNote = true,
                },
            ],
        };
        sharing.MarkCarried(new(["App.UI", "App.UI.Note"], [], false));
        await SyncAsync(parsedClean: true);

        Assert.NotEqual(shared, repoFiles);
        Assert.Contains("\"alias\":\"The screens\"", repoFiles!.Value.Layout);
        Assert.Contains("App.UI.Note", repoFiles.Value.Layout);
        Assert.Empty(reloads);
    }

    // A source brings its rules into a workspace model with the first parse, before the first
    // sync of a shared diagram on a device without a saved model: the team's rules in the
    // files are not the model's yet, and stay
    [Fact]
    public async Task SyncAsync_ShouldAddTheRulesASourceBrought_ToTheRulesOfTheFiles()
    {
        model = model with { Rules = [new RuleDto { From = "App.Core", To = "App.UI" }] };
        await ShareAsync();
        sharing.Clear();

        model = model with { Rules = [new RuleDto { From = "App.UI", To = "App.Core" }] };
        sharing.MarkCarried(new([], [], false) { IsRulesAdded = true });
        await SyncAsync(parsedClean: true);

        Assert.Contains("[\"App.Core\",\"App.UI\"]", repoFiles!.Value.Rules);
        Assert.Contains("[\"App.UI\",\"App.Core\"]", repoFiles.Value.Rules);
        Assert.Equal(2, model.Rules.Count);
    }

    // The same error is not said again by the syncs that edits start, but it is after the
    // user's own step in the sharing dialog, and so is another error
    [Fact]
    public async Task SyncAsync_ShouldReportAFailureAgain_AfterTheUsersChoice_AndWhenItIsAnotherError()
    {
        await ShareAsync();

        writeError = new Error("The folder cannot be written.");
        Edit(m => WithAlias(m, "App.Core", "One"));
        await SyncAsync();
        await sharing.SetChoiceAsync(Path, SharingChoice.Shared);
        await SyncAsync();
        Assert.Equal(2, errors.Count);

        writeError = new Error("The disk is full.");
        await SyncAsync();
        Assert.Equal(3, errors.Count);
    }

    // A sync runs at every edit: a write that keeps failing is said once, and again only
    // after a sync worked in between
    [Fact]
    public async Task SyncAsync_ShouldReportAFailureOnce_UntilASyncWorksAgain()
    {
        await ShareAsync();

        writeError = new Error("The folder cannot be written.");
        Edit(m => WithAlias(m, "App.Core", "One"));
        await SyncAsync();
        Edit(m => WithAlias(m, "App.Core", "Two"));
        await SyncAsync();
        Assert.Single(errors);

        writeError = null;
        await SyncAsync();
        Assert.Contains("\"alias\":\"Two\"", repoFiles!.Value.Layout);

        writeError = new Error("The folder cannot be written.");
        Edit(m => WithAlias(m, "App.Core", "Three"));
        await SyncAsync();
        Assert.Equal(2, errors.Count);
    }

    // Rules that name another node after a refresh are written, with the other rules
    [Fact]
    public async Task SyncAsync_ShouldWriteTheRulesARefreshRenamedTheNodesOf()
    {
        model = model with { Rules = [new RuleDto { From = "App.Core", To = "App.UI" }] };
        await SyncAsync();
        await ShareAsync();

        model = model with { Rules = [new RuleDto { From = "App.Shared", To = "App.UI" }] };
        sharing.MarkCarried(new([], [], true));
        await SyncAsync(parsedClean: true);

        Assert.Contains("App.Shared", repoFiles!.Value.Rules);
        Assert.DoesNotContain("App.Core", repoFiles.Value.Rules);
        Assert.Empty(reloads);
    }

    // The files already say what the new node looks like (lines kept from the branch where
    // it has that name): they win over the guess
    [Fact]
    public async Task SyncAsync_ShouldKeepWhatTheFilesSayAboutACarriedNode()
    {
        model = WithAlias(model, "App.UI", "From the files");
        await SyncAsync();
        await ShareAsync();

        model = WithAlias(model, "App.UI", "A guess");
        sharing.MarkCarried(new(["App.UI"], [], false));
        await SyncAsync(parsedClean: true);

        Assert.Contains("\"alias\":\"From the files\"", repoFiles!.Value.Layout);
        Assert.Equal("From the files", model.Nodes.Single(n => n.Name == "App.UI").Alias);
    }

    // A carry is a guess, not the user's edit: no line about missing code is dropped for it,
    // also after a parse without errors
    [Fact]
    public async Task SyncAsync_ShouldKeepTheLinesOfMissingCode_WhenWritingWhatACleanRefreshCarriedOver()
    {
        await ShareAsync();
        repoFiles = (repoFiles!.Value.Rules, repoFiles.Value.Layout + "{\"node\":\"App.Gone\",\"alias\":\"Old\"}\n");
        await SyncAsync(parsedClean: true);
        await SyncAsync(parsedClean: true);

        model = WithAlias(model, "App.Shared", "Common");
        sharing.MarkCarried(new(["App.Shared"], [], false));
        await SyncAsync(parsedClean: true);

        Assert.Contains("\"alias\":\"Common\"", repoFiles!.Value.Layout);
        Assert.Contains("App.Gone", repoFiles.Value.Layout);
    }

    // The parse that carried had errors: code that did not compile is missing from the
    // model, and its lines stay although the parse before was clean
    [Fact]
    public async Task SyncAsync_ShouldKeepTheLinesOfMissingCode_WhenWritingWhatAnUncleanRefreshCarriedOver()
    {
        await ShareAsync();
        repoFiles = (repoFiles!.Value.Rules, repoFiles.Value.Layout + "{\"node\":\"App.Gone\",\"alias\":\"Old\"}\n");
        await SyncAsync(parsedClean: true);
        await SyncAsync(parsedClean: true);

        model = WithAlias(model, "App.UI", "The screens");
        sharing.MarkCarried(new(["App.UI"], [], false));
        await SyncAsync(parsedClean: false);

        Assert.Contains("\"alias\":\"The screens\"", repoFiles!.Value.Layout);
        Assert.Contains("App.Gone", repoFiles.Value.Layout);
    }

    // A pull or a branch switch brings the moved code and the files together: what the
    // files say about the new node is the team's, and the guess gives way
    [Fact]
    public async Task SyncAsync_ShouldTakeTheFiles_WhenTheyChangedWithTheCodeARefreshCarriedOverFor()
    {
        await ShareAsync();

        Pull(m => WithAlias(m, "App.UI", "The team's name"));
        model = WithAlias(model, "App.UI", "A guess");
        sharing.MarkCarried(new(["App.UI"], [], false));
        await SyncAsync(parsedClean: true);

        Assert.Equal(0, writeCount);
        Assert.Equal("The team's name", model.Nodes.Single(n => n.Name == "App.UI").Alias);

        // And it is no edit that waits for the next sync
        await SyncAsync();
        Assert.Equal(0, writeCount);
    }

    // A parse, a layout the app made: the files change only for what the user did
    [Fact]
    public async Task SyncAsync_ShouldNotWrite_WhenTheUserEditedNothing()
    {
        await ShareAsync();

        model = model with { Nodes = [.. model.Nodes, Node("App.New", "App", new Rect(1, 2, 3, 4))] };
        await SyncAsync();

        Assert.Equal(0, writeCount);
        Assert.Empty(reloads);
    }

    [Fact]
    public async Task SyncAsync_ShouldGiveTheModelWhatATeammateChanged()
    {
        await ShareAsync();

        Pull(m => WithAlias(m, "App.UI", "The screens"));
        await SyncAsync();

        var reloaded = Assert.Single(reloads);
        Assert.Equal("The screens", reloaded.Nodes.Single(n => n.Name == "App.UI").Alias);
        Assert.Equal(0, writeCount);

        // In line now: nothing more to do
        await SyncAsync();
        Assert.Single(reloads);
    }

    // The user's edit and a pull that the file watcher has not reported yet: both are kept
    [Fact]
    public async Task SyncAsync_ShouldMergeTheUsersEditWithWhatTheFilesGotMeanwhile()
    {
        await ShareAsync();

        Pull(m => WithAlias(m, "App.UI", "The screens"));
        Edit(m => WithAlias(m, "App.Core", "The core"));
        await SyncAsync();

        Assert.Contains("\"alias\":\"The core\"", repoFiles!.Value.Layout);
        Assert.Contains("\"alias\":\"The screens\"", repoFiles.Value.Layout);
        var reloaded = Assert.Single(reloads);
        Assert.Equal("The screens", reloaded.Nodes.Single(n => n.Name == "App.UI").Alias);
        Assert.Equal("The core", reloaded.Nodes.Single(n => n.Name == "App.Core").Alias);
    }

    // A fresh clone: the files are there before the user did anything to the model
    [Fact]
    public async Task SyncAsync_ShouldUseTheTeamsFiles_WhenTheModelHasNothingOfItsOwn()
    {
        var theirs = ModelFiles.Of(WithAlias(Parsed(), "App.UI", "The screens"));
        repoFiles = (theirs.Rules, theirs.Layout);

        await SyncAsync();

        Assert.Equal(SharingStatus.Shared, sharing.State.Status);
        Assert.Equal("The screens", Assert.Single(reloads).Nodes.Single(n => n.Name == "App.UI").Alias);
        Assert.Equal(SharingChoice.Shared, config.SharingChoices[Path]);
    }

    [Fact]
    public async Task SyncAsync_ShouldAskFirst_WhenTheTeamsFilesArriveBesideTheUsersOwnDiagram()
    {
        model = WithAlias(model, "App.Core", "My core");
        var theirs = ModelFiles.Of(WithAlias(Parsed(), "App.UI", "The screens"));
        repoFiles = (theirs.Rules, theirs.Layout);

        await SyncAsync();
        Edit(m => WithAlias(m, "App.Shared", "Mine too"));
        await SyncAsync();

        Assert.Equal(SharingStatus.TeamFilesWaiting, sharing.State.Status);
        Assert.Empty(reloads);
        Assert.Equal(0, writeCount);

        // "Use the team's diagram"
        await sharing.SetChoiceAsync(Path, SharingChoice.Shared);
        await SyncAsync();

        Assert.Equal(SharingStatus.Shared, sharing.State.Status);
        var reloaded = Assert.Single(reloads);
        Assert.Equal("The screens", reloaded.Nodes.Single(n => n.Name == "App.UI").Alias);
        Assert.Null(reloaded.Nodes.Single(n => n.Name == "App.Core").Alias);
        Assert.Equal(0, writeCount);
    }

    [Fact]
    public async Task ShareAsync_ShouldReplaceTheTeamsFilesWithTheUsersDiagram()
    {
        model = WithAlias(model, "App.Core", "My core");
        var theirs = ModelFiles.Of(WithAlias(Parsed(), "App.UI", "The screens"));
        repoFiles = (theirs.Rules, theirs.Layout);
        await SyncAsync();

        AssertOk(await sharing.ShareAsync(Path));

        Assert.Contains("\"alias\":\"My core\"", repoFiles!.Value.Layout);
        Assert.DoesNotContain("The screens", repoFiles.Value.Layout);
        Assert.Equal(SharingStatus.Shared, sharing.State.Status);
        Assert.Empty(reloads);
    }

    [Fact]
    public async Task SyncAsync_ShouldLeaveTheFilesAndTheModel_WhenTheDiagramIsPersonal()
    {
        var theirs = ModelFiles.Of(WithAlias(Parsed(), "App.UI", "The screens"));
        repoFiles = (theirs.Rules, theirs.Layout);
        await sharing.SetChoiceAsync(Path, SharingChoice.Personal);

        await SyncAsync();
        Edit(m => WithAlias(m, "App.Core", "My core"));
        await SyncAsync();

        Assert.Equal(
            new SharingState(SharingStatus.Personal, ".dependinator/App.rules", ".dependinator/App.layout", true),
            sharing.State
        );
        Assert.Empty(reloads);
        Assert.Equal(0, writeCount);
    }

    // A branch without the files (main, before the pull request that shares the diagram is
    // merged): an edit there must not add them
    [Fact]
    public async Task SyncAsync_ShouldNotWriteTheFilesAgain_WhenTheBranchHasNone()
    {
        await ShareAsync();
        repoFiles = null;

        await SyncAsync();
        Edit(m => WithAlias(m, "App.Core", "The core"));
        await SyncAsync();

        Assert.Equal(SharingStatus.NotShared, sharing.State.Status);
        Assert.Null(repoFiles);
    }

    // What the files say about code the model does not have is kept until the model is all of
    // a parse without errors, and the user edits it
    [Fact]
    public async Task SyncAsync_ShouldDropLinesOfMissingCode_OnlyWhenTheModelIsAllOfACleanParse()
    {
        var theirs = ModelFiles.Of(
            WithAlias(Parsed() with { Nodes = [.. Parsed().Nodes, Node("App.Gone", "App")] }, "App.Gone", "Was here")
        );
        repoFiles = (theirs.Rules, theirs.Layout);
        await SyncAsync();
        Assert.Equal(SharingStatus.Shared, sharing.State.Status);

        // Not parsed yet, or parsed with errors: the code may only be missing for now
        Edit(m => WithAlias(m, "App.Core", "The core"));
        await SyncAsync();
        Assert.Contains("Was here", repoFiles!.Value.Layout);
        await SyncAsync(parsedClean: false);
        Edit(m => WithAlias(m, "App.Core", "The core 2"));
        await SyncAsync();
        Assert.Contains("Was here", repoFiles.Value.Layout);

        await SyncAsync(parsedClean: true); // No edit: nothing is written
        Assert.Contains("Was here", repoFiles.Value.Layout);

        Edit(m => WithAlias(m, "App.UI", "The screens"));
        await SyncAsync();
        Assert.DoesNotContain("Was here", repoFiles.Value.Layout);
        Assert.Contains("The core 2", repoFiles.Value.Layout);
        Assert.Empty(reloads);
    }

    // A pull brings new code and the files' lines about it: until that code is parsed, the
    // lines are about nodes the model does not have yet, and an edit must not remove them
    [Fact]
    public async Task SyncAsync_ShouldKeepLinesOfCodeThatAPullBrought_UntilItIsParsed()
    {
        await ShareAsync();
        await SyncAsync(parsedClean: true);

        Pull(m => WithAlias(m with { Nodes = [.. m.Nodes, Node("App.New", "App")] }, "App.New", "Pulled"));
        await SyncAsync(); // The file watcher
        Edit(m => WithAlias(m, "App.Core", "The core"));
        await SyncAsync();
        Assert.Contains("Pulled", repoFiles!.Value.Layout);

        // Parsed: the node is there and gets what the file says
        model = model with { Nodes = [.. model.Nodes, Node("App.New", "App")] };
        await SyncAsync(parsedClean: true);
        Assert.Equal("Pulled", model.Nodes.Single(n => n.Name == "App.New").Alias);
    }

    // The parse can have started before the pull: the sync after it is the first to see the
    // files, and the code they are about is not in the model yet
    [Fact]
    public async Task SyncAsync_ShouldKeepLinesOfCodeThatAPullBrought_WhenAParseEndsRightAfterIt()
    {
        await ShareAsync();
        await SyncAsync(parsedClean: true);

        Pull(m => WithAlias(m with { Nodes = [.. m.Nodes, Node("App.New", "App")] }, "App.New", "Pulled"));
        await SyncAsync(parsedClean: true);
        Edit(m => WithAlias(m, "App.Core", "The core"));
        await SyncAsync();

        Assert.Contains("Pulled", repoFiles!.Value.Layout);
    }

    // A teammate took the test projects in: the model is to be parsed with them
    [Fact]
    public async Task SyncAsync_ShouldAskForAParse_WhenTheFilesChangeWhatTheModelIsParsedFrom()
    {
        await ShareAsync();
        Assert.False(await SyncAsync(parsedClean: true));

        Pull(m => m with { IncludeTestProjects = true });
        Assert.True(await SyncAsync());
        Assert.True(Assert.Single(reloads).IncludeTestProjects);

        // ... and nothing of the files goes before that parse
        Assert.False(await SyncAsync());
    }

    // The user goes on editing while an edit is written with what a pull brought: the model
    // is not put back to what it was before the second edit
    [Fact]
    public async Task SyncAsync_ShouldKeepAnEditMadeWhileTheFilesAreWritten()
    {
        await ShareAsync();
        Pull(m => WithAlias(m, "App.UI", "The screens"));
        Edit(m => WithAlias(m, "App.Core", "The core"));
        whileWriting = () =>
        {
            whileWriting = null;
            Edit(m => WithAlias(m, "App.Shared", "Second edit"));
        };

        await SyncAsync();
        Assert.Empty(reloads);
        Assert.True(sharing.IsWritePending);

        await SyncAsync();
        var reloaded = Assert.Single(reloads);
        Assert.Equal("The screens", reloaded.Nodes.Single(n => n.Name == "App.UI").Alias);
        Assert.Equal("The core", reloaded.Nodes.Single(n => n.Name == "App.Core").Alias);
        Assert.Equal("Second edit", reloaded.Nodes.Single(n => n.Name == "App.Shared").Alias);
        Assert.Contains("Second edit", repoFiles!.Value.Layout);
        Assert.Contains("The screens", repoFiles.Value.Layout);
    }

    // A merge can leave a thing twice (the last line wins): such a file is applied once, and
    // rewritten with the user's next edit
    [Fact]
    public async Task SyncAsync_ShouldApplyAMergedFileOnce()
    {
        await ShareAsync();
        var layout =
            repoFiles!.Value.Layout
            + """{"node":"App.UI","alias":"First"}"""
            + "\n"
            + """{"node":"App.UI","alias":"Second"}"""
            + "\n";
        repoFiles = (repoFiles.Value.Rules, layout);

        await SyncAsync();
        await SyncAsync();

        Assert.Equal("Second", Assert.Single(reloads).Nodes.Single(n => n.Name == "App.UI").Alias);
        Assert.Equal(layout, repoFiles.Value.Layout);

        Edit(m => WithAlias(m, "App.Core", "The core"));
        await SyncAsync();

        Assert.DoesNotContain("First", repoFiles.Value.Layout);
        Assert.Contains("Second", repoFiles.Value.Layout);
        Assert.Single(reloads);
    }

    [Fact]
    public async Task SyncAsync_ShouldDoNothing_WhenAnotherModelIsOpen()
    {
        await ShareAsync();
        Pull(m => WithAlias(m, "App.UI", "The screens"));
        openPath = "/work/Other.slnx";

        await SyncAsync();

        Assert.Empty(reloads);
        Assert.Empty(errors);
    }

    static ModelDto WithAlias(ModelDto model, string nodeName, string alias) =>
        model with
        {
            Nodes = [.. model.Nodes.Select(n => n.Name == nodeName ? n with { Alias = alias } : n)],
        };

    static NodeDto Node(string name, string parent, Rect? boundary = null, string type = "Namespace") =>
        new()
        {
            Name = name,
            ParentName = parent,
            Type = type,
            Boundary = boundary,
        };

    static ModelDto Parsed() =>
        new()
        {
            Name = Path,
            LayoutVersion = 4,
            Nodes =
            [
                Node("", "", type: "Root"),
                Node("App", "", new Rect(0, 0, 1000, 800), "Solution"),
                Node("App.Core", "App", new Rect(60, 60, 100, 100)),
                Node("App.UI", "App", new Rect(220, 60, 100, 100)),
                Node("App.Shared", "App", new Rect(380, 60, 100, 100)),
            ],
            Links = [new LinkDto("App.UI", "App.Core", "Namespace")],
        };
}

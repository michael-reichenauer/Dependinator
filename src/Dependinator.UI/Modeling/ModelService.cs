using Dependinator.Core.Shared;
using Dependinator.UI.Diagrams;
using Dependinator.UI.Diagrams.Cycles;
using Dependinator.UI.Modeling.Dtos;
using Dependinator.UI.Modeling.Models;
using Dependinator.UI.Modeling.Sharing;
using Dependinator.UI.Shared.Types;
// The diagram model of nodes, links, and lines: loading, refreshing, layout, naming, structure,
// and persistence of the model shown on the canvas.
using Dependinator.UI.Shared.VsCode;

namespace Dependinator.UI.Modeling;

record ModelInfo(string Path, Rect ViewRect, double Zoom);

// Where a source of a workspace model is shown: the user's choice (null: Automatic, "": at the
// top, else a node's name), where Automatic puts it ("" for the top), and the nodes it can be
// shown in (SourceNesting.Places).
public record SourcePlaces(string? ShownIn, string AutomaticParent, IReadOnlyList<SourcePlace> Places);

// A node a source can be shown in: another source's root, or a project in it (listed below its
// root, indented)
public record SourcePlace(string NodeName, string Label, bool IsProject = false);

interface IModelService
{
    // Loads the model at the path (cached layout if any, else a fresh parse). includeTestProjects
    // sets the parse flag for a model that has no persisted value yet, i.e. the retry after a
    // first parse failed because the solution only has test projects. sourceChoices likewise is
    // the choice of sources for a workspace model that has none saved yet.
    Task<Result<ModelInfo>> LoadAsync(
        string path,
        bool? includeTestProjects = null,
        IReadOnlyList<SourceChoice>? sourceChoices = null
    );
    Task<Result> RefreshAsync();

    // Parses the model again after files of the kinds changed (IsParsedFrom). A workspace model
    // parses only its sources of those kinds, and keeps what it has of the others.
    Task<Result> RefreshChangedAsync(IReadOnlyCollection<string> changedKinds);
    Task<Result> SetIncludeTestProjectsAsync(bool includeTestProjects);

    // Whether the model has been opened here before, so that its layout and settings are saved.
    Task<bool> HasSavedModelAsync(string path);

    // The sources found in the workspace, each with whether it is in the workspace model at the
    // path: its saved choice when that model is the open one, else the choice that is proposed,
    // or what was chosen for a first parse that failed (those are not IsNew).
    IReadOnlyList<SourceChoice> GetSourceChoices(string workspaceModelPath);

    // Changes which sources the open workspace model is made of, and parses the kinds of
    // sources that it then has more or fewer of.
    Task<Result> SetSourceChoicesAsync(IReadOnlyList<SourceChoice> choices);

    // Where the source with the root node can be shown in the open workspace model, by source
    // path (GetSourcePlacesByPath: each source in the model), or null for a node that is no
    // source's root.
    SourcePlaces? GetSourcePlaces(string rootName);
    bool IsSourceRoot(string nodeName);
    IReadOnlyDictionary<string, SourcePlaces> GetSourcePlacesByPath();

    // Shows the source with the root node where the user chose (null: Automatic, "": at the top)
    // and says whether it moved now (else a parse moves it at its end)
    bool SetSourcePlace(string rootName, string? shownIn);

    // Gives a source of the workspace model the diagram of its own model again, as when the
    // source came into the model (SourceLayout): its shared files, else its model saved here.
    // What the user arranged in the source since is replaced; rules are only added.
    Task<Result> TakeSourceDiagramAsync(string rootName);

    // Source files changed since the last successful parse, as reported while automatic refresh
    // is off (VS Code); the Re-parse button shows a dot until a parse succeeds.
    // The open model is parsed from files of one of the kinds, as the VS Code extension names
    // the files that changed (WorkspaceSources.ChangeKind: "script", "bicep" or "code"). A
    // workspace model is also made anew when the sources of the workspace changed
    // (WorkspaceSources.SourcesChangedKind): it can have one more or one less.
    bool IsParsedFrom(string sourceKinds);

    bool HasSourceChanges { get; }
    void MarkSourceChanged();
    void Clear();
    void ClearCache();
    void CheckLineVisibility();
    Result<ModelDto> GetCurrentModelDto();

    // Changes when the open model's content changes the way saving sees it (ModelContentStamp),
    // so the cloud sync looks at the model again only then: panning and zooming leave it.
    ModelContentStamp ContentStamp { get; }

    // Changes when what the open model is made of can have changed (a parse, an edit, a load):
    // unlike ContentStamp not for a layout the app made or a sync mark, so the cloud sync makes
    // the structure hash (CloudModelSerializer.GetStructureHash) again only then.
    ModelContentStamp StructureStamp { get; }

    // Whether this host makes the model at the path by parsing its source (a solution of this
    // workspace), as opposed to showing what was saved or synced of it (a design model, a
    // model of another machine, any model in the browser app but the demos).
    bool IsParsedHere(string path);

    // A parse (or what else changes the open model as a whole) is at work: the model is then
    // not all of one parse, and nothing should be made of it for other devices.
    bool IsBeingParsed { get; }

    // Records what the open model, which is the one at modelPath, and its cloud copy have in
    // common now (CloudSyncMark; null: nothing, its cloud copy is gone). Saved with the model.
    void SetCloudSync(string modelPath, CloudSyncMark? mark);
    Task<Result> WriteModelAsync(string modelPath, ModelDto modelDto);

    // Changes the open model, which is the one at modelPath, as a whole, at a time when no
    // parse is changing it: change gets the model as it is and gives the model to load in its
    // place (what the cloud sync made of it), or null to leave it. The view stays this
    // device's. True when the model was changed; an error when another model was opened
    // meanwhile.
    Task<Result<bool>> ChangeCurrentModelAsync(string modelPath, Func<ModelDto, ModelDto?> change);

    // How the open model is shared through its repo (ModelSharing): whether its rules and
    // layout are files there, which the model is then kept the same as.
    SharingState Sharing { get; }

    // The branch and commit of the repo a model's code is in (RepoHead.None: in none)
    Task<Result<RepoHead>> GetRepoHeadAsync(string path);

    // Reads the open model's files in the repo again and brings the model in line with them:
    // called when they changed (a pull, a branch switch, a teammate's commit).
    Task SyncSharedFilesAsync();

    // The same, in a host that is not told when files change (the web host): looks whether
    // they did, which is cheap enough to do every few seconds.
    Task SyncSharedFilesIfChangedAsync();

    // Writes the open model's rules and layout as its files in the repo, and keeps them the
    // same from then on.
    Task<Result> ShareInRepoAsync();

    // Shared: use the files the repo has; Personal: keep the diagram to this device.
    Task SetSharingChoiceAsync(SharingChoice choice);

    // What the open model's shared layout file says about code the model does not have.
    Task<MissingCode> GetSharedMissingCodeAsync();

    // Removes that from the file.
    Task<Result> RemoveSharedMissingCodeAsync(IReadOnlyCollection<string> names);
}

// The nodes a shared layout file has lines about and the model does not have. IsParsedClean:
// the model is all of a parse without errors, so they are not just code that did not compile.
record MissingCode(IReadOnlyList<string> Names, bool IsParsedClean);

// What a change to the open model's saved content moves: a save request or a model load (Saves,
// bumped after the change), or another model. Read before the content, so content read after
// the stamp is at least as new as the stamp. Like the local save, it leaves out a change that
// requests no save (a lazy layout while rendering or a go to, which a later load makes again
// the same way): the next save shows it. The layout generation and the structure version are
// left out on purpose: they also move for zooming into new containers and for the explorer's
// line focus, and each move hashed the model again (600 ms).
readonly record struct ModelContentStamp(string Path, long Saves);

[Scoped]
class ModelService : IModelService, IDisposable
{
    static readonly TimeSpan SaveDelay = TimeSpan.FromSeconds(0.5);
    static readonly TimeSpan MaxSaveDelay = TimeSpan.FromSeconds(10);

    readonly IModelMgr modelMgr;
    readonly IModelListService modelListService;
    readonly Parsing.IParserService parserService;
    readonly IStructureService modelStructureService;
    readonly IPersistenceService persistenceService;
    readonly IApplicationEvents applicationEvents;
    readonly IProgressService progressService;
    readonly IVsCodeSendService vsCodeSendService;
    readonly ISaveStatusService saveStatusService;
    readonly IModelSharing sharing;

    // One parse of the open model at a time, and no replacement of it (a pulled cloud copy)
    // in the middle of one.
    readonly SemaphoreSlim refreshGate = new(1, 1);

    // The parse that makes a model with no saved copy (LoadAsync). It fills the model outside
    // refreshGate (it must not wait for a refresh of the model the user just left), so what
    // replaces the model waits for it as well: for the first parse of that model, not for one
    // of a model the user left since (it goes on for as long as it takes).
    (string Path, Task End) firstParse = ("", Task.CompletedTask);

    // While a parse puts its items into the model, which is then not all of one parse (the
    // projects of the kept sources are stamped at the end), a change of a source's place is only
    // saved, and the parse nests the sources at its end. Both are read and set under the model
    // lock, so a change cannot fall between the parse's nesting and its end.
    bool isUpdatingItems;
    bool isNestPending;

    // The model is all of a parse that had no errors (not what was saved of an earlier one,
    // maybe of another branch, and not what a broken build left of it), which the sync of a
    // shared model's files is told after each parse (ModelSharing.canDropMissing).
    bool isParsedClean;
    readonly Debouncer saveDebouncer = new();
    readonly Debouncer viewSaveDebouncer = new();

    // Save requests and the last request each finished save covered, for the save status (a
    // request after a save captured the model is still pending). Guarded by saveStatusLock, which
    // also orders the status changes.
    readonly object saveStatusLock = new();
    long saveRequests;
    long savedRequests;
    long viewSaveRequests;
    long savedViewRequests;

    // Save requests and model loads (ModelContentStamp.Saves), bumped after the change
    long contentVersion;

    // The ones of them that can have changed what the model is made of (StructureStamp): all
    // but the saves of a layout, of what the diagram shows and of the sync mark
    long structureVersion;

    // Reported source changes, and how many of them the last successful parse covered (it covers
    // those reported before it started, so a change saved during the parse keeps the dot).
    int sourceChanges;
    int parsedSourceChanges;

    public ModelService(
        IModelMgr modelMgr,
        IModelListService modelListService,
        Parsing.IParserService parserService,
        IStructureService modelStructureService,
        IPersistenceService persistenceService,
        IApplicationEvents applicationEvents,
        IProgressService progressService,
        IVsCodeSendService vsCodeSendService,
        ISaveStatusService saveStatusService,
        IModelSharing sharing
    )
    {
        this.sharing = sharing;
        this.vsCodeSendService = vsCodeSendService;
        this.saveStatusService = saveStatusService;
        this.modelMgr = modelMgr;
        this.modelListService = modelListService;
        this.parserService = parserService;
        this.modelStructureService = modelStructureService;
        this.persistenceService = persistenceService;
        this.applicationEvents = applicationEvents;
        this.progressService = progressService;
        this.applicationEvents.SaveNeeded += TriggerSave;
        this.applicationEvents.DerivedSaveNeeded += OnDerivedSaveNeeded;
        this.applicationEvents.ViewSaveNeeded += TriggerViewSave;
    }

    public void Dispose()
    {
        applicationEvents.SaveNeeded -= TriggerSave;
        applicationEvents.DerivedSaveNeeded -= OnDerivedSaveNeeded;
        applicationEvents.ViewSaveNeeded -= TriggerViewSave;
        saveDebouncer.Dispose();
        viewSaveDebouncer.Dispose();
    }

    public void ClearCache()
    {
        applicationEvents.TriggerModelChanged();
        // What it is called for is what the diagram shows: no edit, and nothing of the structure
        TriggerDerivedSave(isLayoutOnly: true);
    }

    public void Clear()
    {
        using (var model = modelMgr.UseModel())
        {
            model.Clear();
            isParsedClean = false;
        }
        sharing.Clear();
        BumpContentVersion();
        applicationEvents.TriggerModelChanged();
    }

    public ModelContentStamp ContentStamp
    {
        get
        {
            long saves = Interlocked.Read(ref contentVersion);
            return new ModelContentStamp(modelMgr.ModelPath, saves);
        }
    }

    public ModelContentStamp StructureStamp => new(modelMgr.ModelPath, Interlocked.Read(ref structureVersion));

    long BumpContentVersion(bool isLayoutOnly = false)
    {
        if (!isLayoutOnly)
            Interlocked.Increment(ref structureVersion);
        return Interlocked.Increment(ref contentVersion);
    }

    public Result<ModelDto> GetCurrentModelDto()
    {
        using (var model = modelMgr.UseModel())
        {
            if (string.IsNullOrWhiteSpace(model.Path))
                return new Error("Model is not loaded");

            return model.SerializeToDto();
        }
    }

    // The first parse of a model the user left goes on for as long as it takes: it is not
    // of the open model.
    public bool IsBeingParsed =>
        refreshGate.CurrentCount == 0
        || (firstParse is var parse && parse.Path == modelMgr.ModelPath && !parse.End.IsCompleted);

    public bool IsParsedHere(string path) => !ModelPaths.IsDesignModel(path) && modelListService.IsLocalPath(path);

    public void SetCloudSync(string modelPath, CloudSyncMark? mark)
    {
        using var model = modelMgr.UseModel();
        if (model.Path != modelPath || model.CloudSync == mark)
            return;
        model.CloudSync = mark;
        TriggerDerivedSave(isLayoutOnly: true);
    }

    public async Task<Result<bool>> ChangeCurrentModelAsync(string modelPath, Func<ModelDto, ModelDto?> change)
    {
        if (string.IsNullOrWhiteSpace(modelMgr.ModelPath))
            return new Error("Model is not loaded");

        // What the change is made of was fetched while the user went on: loaded into another
        // model that was opened meanwhile, it would replace that model.
        if (modelMgr.ModelPath != modelPath)
            return NoLongerOpen(modelPath);

        // Not in the middle of a parse: the nodes the parse had passed would be the changed
        // model's, look removed from the source to the parse, and lose their layout.
        if (firstParse is var parse && parse.Path == modelPath)
            await parse.End;
        await refreshGate.WaitAsync();
        try
        {
            if (modelMgr.ModelPath != modelPath)
                return NoLongerOpen(modelPath);

            // Read, changed and put in place as one step: an edit made between them (the
            // server host: a node dropped on the circuit's thread) would be replaced by the
            // model from before it, with nothing left to tell that it was made.
            ModelDto? current = null;
            ModelDto? changed = null;
            var info = await LoadCachedModelDataAsync(modelPath, model =>
            {
                current = model.SerializeToDto();
                if (change(current) is not ModelDto made)
                    return null;
                // The view is each device's own: a model that comes from another device
                // has that device's, which would move this one's diagram under the user.
                return changed = made with
                {
                    Zoom = current.Zoom,
                    Offset = current.Offset,
                    ViewRect = current.ViewRect,
                };
            });
            if (info is null || current is null || changed is null)
                return false;
            TriggerDerivedSave();

            // What was edited on the other device goes into the repo's files of a shared model
            sharing.MarkEdited();
            await SyncSharedFilesInGateAsync(modelPath);
            // And it can be what the model is parsed from (its sources, test projects)
            if (!ModelSharing.IsParsedTheSame(current, changed))
                RefreshAsync().RunInBackground();
            return true;
        }
        finally
        {
            refreshGate.Release();
        }
    }

    static Error NoLongerOpen(string modelPath) =>
        new($"'{ModelPaths.DisplayName(modelPath)}' is no longer the open model");

    public Task<Result> WriteModelAsync(string modelPath, ModelDto modelDto)
    {
        return persistenceService.WriteAsync(modelPath, modelDto);
    }

    // The sources chosen for a workspace model whose first parse has not succeeded yet. The
    // choice is saved with the model, which is there only once it is parsed: until then the
    // next try starts from this (GetSourceChoices). Forgotten once that model is open.
    IReadOnlyList<WorkspaceSource> unparsedSourceChoices = [];

    public async Task<Result<ModelInfo>> LoadAsync(
        string path,
        bool? includeTestProjects = null,
        IReadOnlyList<SourceChoice>? sourceChoices = null
    )
    {
        Clear();
        if (includeTestProjects is { } include)
            modelMgr.WithModel(m => m.IncludeTestProjects = include);
        if (sourceChoices is not null)
        {
            unparsedSourceChoices = SourceChoices.ToSaved(sourceChoices, []);
            modelMgr.WithModel(m => m.WorkspaceSources = unparsedSourceChoices);
        }

        Log.Info("Loading ...", path);
        using var _ = Timing.Start($"Load model {path}");

        // Try read cached model (with ui layout)
        var cachedResult = await ReadCachedModelAsync(path);
        if (cachedResult is not ModelInfo modelInfo)
        {
            Log.Info("Failed to read cached model", cachedResult.Error.Message);
            if (ModelPaths.IsDesignModel(path))
            {
                // A design model has no source to re-parse: an unreadable cache means its content
                // is gone, which the user must hear rather than silently get an empty model.
                if (cachedResult.Error.Message.Contains("format version", StringComparison.OrdinalIgnoreCase))
                {
                    applicationEvents.TriggerErrorReported(
                        $"The saved model '{path}' was written by an older version and could not be read, so it was opened empty."
                    );
                }
                return await CreateEmptyModelAsync(path);
            }

            // An .slnx opened for the first time takes over the model of its .sln (a migration)
            if (await ReadMigratedSlnModelAsync(path) is ModelInfo migratedInfo)
            {
                TriggerDerivedSave();
                RefreshAsync().RunInBackground();
                return migratedInfo;
            }

            TaskCompletionSource parseEnd = new(TaskCreationOptions.RunContinuationsAsynchronously);
            firstParse = (path, parseEnd.Task);
            Result<ModelInfo> parsedModelInfo;
            try
            {
                parsedModelInfo = await ParseNewModelAsync(path);
                if (parsedModelInfo is ModelInfo)
                {
                    MarkParsed(isAllParsed: true);
                    await SyncSharedFilesInGateAsync(path, isAfterParse: true);
                }
            }
            finally
            {
                parseEnd.TrySetResult();
            }
            if (parsedModelInfo is ModelInfo && IsWorkspaceModel(path))
                unparsedSourceChoices = [];
            TriggerDerivedSave();
            applicationEvents.TriggerModelChanged();
            applicationEvents.TriggerUIStateChanged();
            return parsedModelInfo;
        }

        if (IsWorkspaceModel(path))
            unparsedSourceChoices = [];
        RefreshAfterFilesSyncAsync(path).RunInBackground();
        return modelInfo;
    }

    // First what the repo's files of a shared model say (they can be newer than what was saved
    // here: a pull while the app was closed), then the parse: it meets the layout the files give.
    async Task<Result> RefreshAfterFilesSyncAsync(string path)
    {
        await InRefreshGateAsync(path, () => SyncSharedFilesInGateAsync(path));

        // Another model opened meanwhile has its own parse
        return modelMgr.ModelPath == path ? await RefreshAsync() : Result.Ok;
    }

    public void CheckLineVisibility()
    {
        using var model = modelMgr.UseModel();
        LineVisibility.Update(model);
    }

    // Creates and persists a new empty design model (root node only). Design models are
    // manually edited and never parsed; the persisted model is their only source of truth,
    // so it is written immediately (not debounced) to survive an instant reload.
    async Task<Result<ModelInfo>> CreateEmptyModelAsync(string path)
    {
        Log.Info("Creating empty design model", path);
        ModelDto modelDto;
        using (var model = modelMgr.UseModel())
        {
            model.Path = path;
            model.UpdateStamp = DateTime.UtcNow;
            modelDto = model.SerializeToDto();
        }
        BumpContentVersion();

        if (await persistenceService.WriteAsync(path, modelDto) is Error e)
            return e;

        applicationEvents.TriggerModelChanged();
        applicationEvents.TriggerUIStateChanged();
        return new ModelInfo(path, Rect.None, 0);
    }

    async Task<Result<ModelInfo>> ReadCachedModelAsync(string path)
    {
        using var progress = progressService.Start("Loading ...");
        var modelResult = await persistenceService.ReadAsync(path);
        if (modelResult is not ModelDto model)
            return modelResult.Error;

        // Panning and zooming save only the view record, so it can be newer than the model's
        // view (a missing record is fine: models saved before it existed have none).
        if (await persistenceService.ReadViewAsync(path) is ViewDto view)
            model = view.ApplyTo(model);

        var modelInfo = await LoadCachedModelDataAsync(path, model);

        return modelInfo;
    }

    // The saved model of the .sln beside an .slnx, renamed to be the .slnx's (SlnxMigration),
    // or null when the path is no .slnx or the .sln has no saved model.
    // Only for an .slnx that has no saved model at all: one that cannot be read (an older format,
    // a broken file) is the user's own and is not replaced by the .sln's.
    async Task<ModelInfo?> ReadMigratedSlnModelAsync(string path)
    {
        if (SlnxMigration.SlnPath(path) is not { } slnPath || await persistenceService.ExistsAsync(path))
            return null;
        if (await persistenceService.ReadAsync(slnPath) is not ModelDto slnModel)
            return null;
        if (SlnxMigration.FromSlnModel(slnModel, path) is not { } model)
            return null;
        if (await persistenceService.ReadViewAsync(slnPath) is ViewDto view)
            model = view.ApplyTo(model);

        Log.Info("Taking over the model of the .sln for", path);
        var modelInfo = await LoadCachedModelDataAsync(path, model);
        applicationEvents.TriggerInfoReported(
            $"Kept the layout of {SlnxMigration.FileName(slnPath)} for {SlnxMigration.FileName(path)}."
        );
        return modelInfo;
    }

    public bool HasSourceChanges => sourceChanges != parsedSourceChanges;

    public void MarkSourceChanged()
    {
        bool hadSourceChanges = HasSourceChanges;
        sourceChanges++;
        if (!hadSourceChanges)
            applicationEvents.TriggerUIStateChanged();
    }

    public Task<Result> RefreshAsync() => RefreshAsync(null);

    public Task<Result> RefreshChangedAsync(IReadOnlyCollection<string> changedKinds) => RefreshAsync(changedKinds);

    // changedKinds: the kinds of files that changed, or null to parse everything.
    // Refreshes run one at a time: each plans from what the one before left in the model (the
    // sources it has), and removes what it did not update.
    async Task<Result> RefreshAsync(IReadOnlyCollection<string>? changedKinds)
    {
        var path = modelMgr.ModelPath;
        await refreshGate.WaitAsync();
        try
        {
            // A refresh that waited is of the model it was asked for, not of one opened since
            if (modelMgr.ModelPath != path)
            {
                Log.Info("Another model was opened, refresh skipped", path);
                return Result.Ok;
            }

            return await RefreshModelAsync(changedKinds);
        }
        finally
        {
            refreshGate.Release();
        }
    }

    async Task<Result> RefreshModelAsync(IReadOnlyCollection<string>? changedKinds)
    {
        var path = modelMgr.ModelPath;
        if (ModelPaths.IsDesignModel(path))
        {
            Log.Info("Design model, parsing skipped", path);
            return Result.Ok;
        }

        if (!modelListService.IsLocalPath(path))
        {
            Log.Info("Not a local path", path);
            return Result.Ok;
        }

        var before = ModelChangeSummary.Capture(modelMgr);
        var cyclesBefore = CycleChangeSummary.Capture(modelMgr);
        var result = await ParseAndUpdateAsync(path, true, changedKinds);
        if (result is not bool isUpdated)
            return result.Error;
        if (!isUpdated)
            return Result.Ok;

        using (var model = modelMgr.UseModel())
        {
            // Another model was opened while this one was parsed: what the parse did not
            // update is all of that model
            if (model.Path != path)
                return Result.Ok;
            // Code that was moved or renamed keeps what the user set on it. For a shared
            // diagram that is a change of its files, written like an edit unless the files
            // changed with the code (ModelSharing.MarkCarried).
            var carried = RenameGuess.CarryOver(model, modelStructureService, out var renames);
            modelStructureService.ClearNotUpdated(model);
            carried = carried with { IsRules = ruleRenames.Apply(model, path, renames) };
            if (!carried.IsEmpty)
            {
                sharing.MarkCarried(carried);
                // A carried hidden or dimmed state: the parse set the lines' visibility before
                LineVisibility.Update(model);
                model.BumpVisibilityVersion();
            }
            PassThroughService.UpdatePassThroughFlags(model, isCodeChanged: true);
        }
        MarkParsed(isAllParsed: changedKinds is null || !ModelPaths.IsWorkspace(path));

        applicationEvents.TriggerModelChanged();
        TriggerDerivedSave();
        applicationEvents.TriggerUIStateChanged();

        // The parse can have brought the code that the shared files arrange (a branch switch
        // changes both, a first clone has the files before the model)
        await SyncSharedFilesInGateAsync(path, isAfterParse: true);

        // A refresh runs in the background, so say what it changed (nothing: stay quiet), and
        // whether that broke or made a cycle.
        string[] summaries =
        [
            .. new[]
            {
                ModelChangeSummary.Describe(before, ModelChangeSummary.Capture(modelMgr)),
                CycleChangeSummary.Describe(cyclesBefore, CycleChangeSummary.Capture(modelMgr)),
            }.OfType<string>(),
        ];
        if (summaries.Length > 0)
            applicationEvents.TriggerInfoReported($"Model refreshed: {string.Join("; ", summaries)}.");
        return Result.Ok;
    }

    async Task<Result<ModelInfo>> ParseNewModelAsync(string path)
    {
        if (await ParseAndUpdateAsync(path) is Error e)
            return e;

        return new ModelInfo(path, Rect.None, 0);
    }

    internal static void RequireChildrenLayout(IModel model)
    {
        foreach (var node in model.Nodes.Values.Where(n => !NodeLayout.IsFilledByPassThrough(n)))
        {
            if (node.Children.Count > 0 && !node.IsChildrenLayoutCustomized)
                node.IsChildrenLayoutRequired = true;
        }
    }

    public bool IsParsedFrom(string sourceKinds)
    {
        var path = modelMgr.ModelPath;
        var kinds = sourceKinds.Split(',');
        if (!ModelPaths.IsWorkspace(path))
            return kinds.Contains(WorkspaceSources.ChangeKind(path));

        // A workspace model is parsed from the files of every source in it, and has something
        // to do when it gets or loses a source.
        // A change of only these kinds leaves it as it is when none of its sources is of
        // them, and it neither gets nor loses a source.
        return IsWorkspaceModel(path)
            && !modelMgr.WithModel(m => PlanSources(m, SourceChoicesOf(m), kinds).IsNothingToDo);
    }

    // Whether the path is the model of this workspace (not another folder's workspace model).
    bool IsWorkspaceModel(string path) => ModelListService.IsSamePath(path, modelListService.WorkspaceModelPath);

    public Task<bool> HasSavedModelAsync(string path) => persistenceService.ExistsAsync(path);

    public IReadOnlyList<SourceChoice> GetSourceChoices(string workspaceModelPath)
    {
        IReadOnlyList<WorkspaceSource> saved = modelMgr.WithModel(m =>
            ModelListService.IsSamePath(m.Path, workspaceModelPath) ? m.WorkspaceSources : unparsedSourceChoices
        );
        return SourceChoices.Of(modelListService.WorkspaceFolder, modelListService.WorkspaceSourcePaths, saved);
    }

    public async Task<Result> SetSourceChoicesAsync(IReadOnlyList<SourceChoice> choices)
    {
        if (!ModelPaths.IsWorkspace(modelMgr.ModelPath))
            return new Error("The open model is not a workspace model.");

        var isMoved = false;
        using (var model = modelMgr.UseModel())
        {
            model.WorkspaceSources = SourceChoices.ToSaved(choices, model.WorkspaceSources);
            isMoved = NestSourcesNowOrAfterParse(model); // A source's place can be all that changed
        }

        // Save before refreshing, as for the test projects below: the refresh can fail.
        if (isMoved)
            applicationEvents.TriggerModelChanged();
        applicationEvents.TriggerUIStateChanged();
        TriggerSave();

        // No files changed: only the kinds of the sources that were added or taken out are parsed.
        return await RefreshAsync([]);
    }

    public async Task<Result> SetIncludeTestProjectsAsync(bool includeTestProjects)
    {
        if (modelMgr.WithModel(m => m.IncludeTestProjects == includeTestProjects))
            return Result.Ok;

        modelMgr.WithModel(m => m.IncludeTestProjects = includeTestProjects);

        // Update the menu checkbox immediately; the re-parse below can take a while.
        applicationEvents.TriggerUIStateChanged();

        // Save before refreshing: RefreshAsync returns early for design models and non-local
        // paths, before it reaches its own TriggerSave.
        TriggerSave();

        return await RefreshAsync();
    }

    // False: there was nothing to do, the model is as it was (a refresh for changedKinds of a
    // workspace model that has no source of those kinds, and neither gets nor loses a source).
    async Task<Result<bool>> ParseAndUpdateAsync(
        string path,
        bool isRefresh = false,
        IReadOnlyCollection<string>? changedKinds = null
    )
    {
        using var _ = Timing.Start($"Parsed and added model items {path}");
        int coveredSourceChanges = sourceChanges;
        // Read before any model-lock block is opened; the model lock is thread-affine and must
        // never be held across the parse await.
        var isWorkspace = ModelPaths.IsWorkspace(path);
        if (isWorkspace && !IsWorkspaceModel(path))
        {
            // Its sources are another folder's: the ones found here would make another model.
            var error = new Error("This workspace model is of another folder than the one that is open.");
            applicationEvents.TriggerErrorReported(
                $"Failed to parse '{ModelPaths.DisplayName(path)}'. {error.Message}"
            );
            return error;
        }

        // The sources of a workspace model that are parsed this time, and the ones that are in
        // the model but not parsed (keptSources): the model keeps what it has of those.
        IReadOnlyList<SourceChoice> keptSources = [];
        var isNothingToDo = false;
        var parseOptions = modelMgr.WithModel(m =>
        {
            var sources = isWorkspace ? SourceChoicesOf(m) : [];
            var plan = PlanSources(m, sources, changedKinds);
            keptSources = plan.Kept;
            isNothingToDo = isWorkspace && changedKinds is not null && plan.IsNothingToDo;
            return new Parsing.SolutionParseOptions
            {
                IncludeTestProjects = m.IncludeTestProjects,
                Sources = [.. plan.Parsed.Select(c => c.Path)],
                HasOtherSources = plan.Kept.Count > 0,
                // The root names the sources had when last parsed, which they keep, also the
                // ones that are left out now (WorkspaceItems)
                KnownSources =
                [
                    .. sources
                        .Select(c => (c.Path, SourceChoices.Saved(m.WorkspaceSources, c.Key)?.RootName))
                        .Where(source => source.RootName is not null)
                        .Select(source => new Parsing.ParsedSource(source.Path, source.RootName!)),
                ],
            };
        });
        if (isNothingToDo)
            return false;

        var isParsed = true;
        using (
            var progress = isRefresh
                ? progressService.StartDiscreet()
                : progressService.Start($"Parsing {ModelPaths.DisplayName(path)} …")
        )
        {
            // Let the renderer process the progress state before potentially CPU-heavy parse work starts.
            await Task.Yield();

            Log.Info("Parsing ...");
            await vsCodeSendService.NotifyStatusAsync("parsing");

            // Nothing to parse when a source was only taken out of a workspace model
            isParsed = !(isWorkspace && changedKinds is not null && parseOptions.Sources.Count == 0);
            var parseResult = isParsed ? await ParseAsync(path, parseOptions) : NoItems;
            await vsCodeSendService.NotifyStatusAsync("idle");
            if (parseResult is not IReadOnlyList<Parsing.Item> items)
            {
                // A failed parse leaves an empty (or unchanged) diagram, which on its own looks
                // like a solution without dependencies, so always tell the user what went wrong.
                Error e = parseResult.Error;
                Log.Warn($"Failed to parse {path}: {e.AllMessages()}");
                // The path travels with the action: a failed first parse leaves no model behind
                // (the path is only set below, after a successful parse), so there is nothing to
                // refresh and the retry has to load the solution again.
                var action =
                    e.Message.Contains("only test projects", StringComparison.OrdinalIgnoreCase)
                        ? new ErrorAction("Include test projects", ErrorActionKind.IncludeTestProjects, path)
                    : e.Message.Contains("only test files", StringComparison.OrdinalIgnoreCase)
                        ? new ErrorAction("Include test files", ErrorActionKind.IncludeTestProjects, path)
                    : isRefresh ? new ErrorAction("Retry", ErrorActionKind.RetryRefresh)
                    : new ErrorAction("Retry", ErrorActionKind.RetryLoad, path);
                applicationEvents.TriggerErrorReported(
                    $"Failed to parse '{ModelPaths.DisplayName(path)}'. {e.Message}",
                    action
                );
                return e;
            }

            // The sources that are new in a workspace model bring the layout of their own model
            var (newRoots, slnInModel) = isWorkspace
                ? modelMgr.WithModel(m =>
                {
                    List<Parsing.ParsedSource> roots =
                    [
                        .. items
                            .Select(i => i.Source)
                            .OfType<Parsing.ParsedSource>()
                            .Where(s => !m.Nodes.ContainsKey(NodeId.FromName(s.RootName))),
                    ];
                    return (roots, SlnxSourcesWithSlnInModel(m, roots));
                })
                : ([], new HashSet<string>());
            // Not their shared files when the workspace model has files of its own that the
            // user has not decided about: on a fresh clone those are the diagram, and what
            // the sources' files brought would look like a diagram of the user's own to ask about
            var sourceLayouts = await ReadSourceModelsAsync(
                newRoots,
                slnInModel,
                withFiles: newRoots.Count > 0 && !await sharing.HasUndecidedFilesAsync(path)
            );

            // A refresh whose model was closed while it parsed (another one was opened) is not
            // of the model that is open now.
            if (isRefresh && modelMgr.ModelPath != path)
            {
                Log.Info("Another model was opened while parsing, refresh dropped", path);
                return false;
            }

            try
            {
                using (var model = modelMgr.UseModel())
                {
                    isUpdatingItems = true;
                    // A parsed source's root stays where the model shows it (SourceNesting)
                    if (isWorkspace)
                        items = SourceNesting.KeepParents(model, items);
                    model.Path = path;
                    model.UpdateStamp = DateTime.UtcNow;
                    // Each parse reports all problems of what it parsed, so they replace the last
                    // parse's, but for the problems of the sources that were not parsed this time.
                    model.SetParseProblems([
                        .. items.Select(i => i.Problem).OfType<Parsing.ParseProblem>(),
                        .. model.ParseProblems.Where(p => keptSources.Any(source => IsSameKey(source.Key, p.Source))),
                    ]);
                }

                applicationEvents.TriggerModelChanged();
                await AddOrUpdateAllItems(items);

                using (var model = modelMgr.UseModel())
                {
                    if (isWorkspace)
                        UpdateWorkspaceSources(
                            model,
                            parseOptions.Sources,
                            [.. keptSources.Select(c => c.Path)],
                            items
                        );
                    // Rendering during the progressive parse of a new model may have laid out nodes
                    // before all their children's links had arrived; re-flag them so the next render
                    // lays out each node with the complete dependency graph (before the sources'
                    // own layouts are brought in, which are kept).
                    if (!isRefresh)
                        RequireChildrenLayout(model);
                    foreach (var (rootName, savedModel, files) in sourceLayouts)
                    {
                        // The source's diagram is as its shared files say, on the code as it
                        // is now; without files, as its own model was saved here
                        if (SourceModelOf(model, rootName, savedModel, files) is not { } sourceModel)
                            continue;
                        var isRules = SourceLayout.Apply(model, modelStructureService, sourceModel, rootName);
                        // For a shared workspace diagram what came along is written to its
                        // files where they say nothing about those nodes (as a carry)
                        sharing.MarkCarried(SourceLayout.Brought(model, rootName) with { IsRulesAdded = isRules });
                    }
                    (isUpdatingItems, isNestPending) = (false, false);
                    if (isWorkspace)
                        NestSources(model);
                    PassThroughService.UpdatePassThroughFlags(model);
                }
            }
            finally
            {
                // Also a parse that failed on the way changed the model (the hashes of the
                // cloud sync are kept per stamp) ...
                BumpContentVersion();
                // ... and still applies a change of place made meanwhile
                if (EndUpdatingItems())
                {
                    applicationEvents.TriggerModelChanged();
                    TriggerDerivedSave();
                }
            }

            // Line descriptions can only be applied once all links (and thus lines) have been added
            ApplyLineDescriptions(items);
        }

        // The source changes that were only marked (automatic refresh is off) are covered by a
        // parse of everything, or of the kinds VS Code says changed, not by one that only adds
        // or removes some sources.
        if (changedKinds is null || changedKinds.Count > 0 || isParsed && keptSources.Count == 0)
            parsedSourceChanges = coveredSourceChanges;
        CheckLineVisibility();

        return true;
    }

    IReadOnlyList<SourceChoice> SourceChoicesOf(IModel model) =>
        SourceChoices.Of(
            modelListService.WorkspaceFolder,
            modelListService.WorkspaceSourcePaths,
            model.WorkspaceSources
        );

    // The saved models of the sources, by their root names in the workspace model; a source
    // that was never opened on its own has none. An .slnx then has its .sln's (SourceLayout
    // maps the root's name), unless the workspace model had the .sln in it (slnInModel): its
    // projects keep their names and so the places the workspace model gave them.
    // What each source that is new in a workspace model brings: its own saved model, and its
    // shared files when the repo has them (they go first, see where they are applied).
    async Task<IReadOnlyList<(string RootName, ModelDto? Model, ModelFiles? Files)>> ReadSourceModelsAsync(
        IReadOnlyList<Parsing.ParsedSource> sources,
        IReadOnlySet<string> slnInModel,
        bool withFiles
    )
    {
        var models = await Task.WhenAll(
            sources.Select(async source =>
            {
                var own = await persistenceService.ReadAsync(source.Path) is ModelDto model ? model : null;
                var saved = own
                    ?? (
                        !slnInModel.Contains(source.Path)
                        && SlnxMigration.SlnPath(source.Path) is { } slnPath
                        && await persistenceService.ReadAsync(slnPath) is ModelDto slnModel
                            ? slnModel
                            : null
                    );
                // A solution migrated inside the workspace model keeps what the user set on
                // its projects there: nothing is brought over them
                var files =
                    withFiles && !slnInModel.Contains(source.Path)
                        ? await sharing.ReadSharedAsync(source.Path, hasOwnModel: saved is not null)
                        : null;
                return (source.RootName, Model: saved, Files: files);
            })
        );
        return [.. models.Where(m => m.Model is not null || m.Files is not null)];
    }

    // The source's diagram is as its shared files say, on the code as it is now; without
    // files (or when they name its nodes another way than the workspace model), as its own
    // model was saved here
    static ModelDto? SourceModelOf(IModel model, string rootName, ModelDto? savedModel, ModelFiles? files) =>
        files is not null
        && !(savedModel is not null && SourceLayout.IsRootRenamed(savedModel, rootName))
        && SourceLayout.Parsed(model, rootName) is { } parsed
        && SourceLayout.IsAbout(files, parsed)
            ? files.ApplyTo(parsed)
            : savedModel;

    // The .slnx sources whose .sln the workspace model has in it (a migrated solution)
    IReadOnlySet<string> SlnxSourcesWithSlnInModel(IModel model, IReadOnlyList<Parsing.ParsedSource> sources) =>
        sources
            .Where(source =>
                SlnxMigration.SlnPath(source.Path) is { } slnPath
                && SourceChoices
                    .Saved(model.WorkspaceSources, WorkspaceSources.Key(modelListService.WorkspaceFolder, slnPath))
                    ?.IsInModel == true
            )
            .Select(source => source.Path)
            .ToHashSet(StringComparer.Ordinal);

    static readonly Result<IReadOnlyList<Parsing.Item>> NoItems = new List<Parsing.Item>();

    static bool IsSameKey(string key, string? otherKey) =>
        string.Equals(key, otherKey, StringComparison.OrdinalIgnoreCase);

    // What a refresh of a workspace model does with its sources: the ones it parses, the ones
    // in the model that it does not parse (the model keeps what it has of them), and whether
    // the model has a source that is no longer in it, of which everything is removed.
    record SourcePlan(IReadOnlyList<SourceChoice> Parsed, IReadOnlyList<SourceChoice> Kept, bool HasRemoved)
    {
        public bool IsNothingToDo => Parsed.Count == 0 && !HasRemoved;
    }

    // All included sources are parsed, or after a change of some kinds of files (changedKinds)
    // only the sources of those kinds. A kind is also parsed when the model gets a source of
    // it, or loses one (WorkspaceSource.IsInModel): sources of one kind can share nodes (a
    // project of two solutions), so they are parsed together.
    static SourcePlan PlanSources(
        IModel model,
        IReadOnlyList<SourceChoice> sources,
        IReadOnlyCollection<string>? changedKinds
    )
    {
        IReadOnlyList<SourceChoice> included = [.. sources.Where(c => c.IsIncluded)];
        var saved = model.WorkspaceSources;

        // A model that does not say which sources it has (it was saved by an earlier version,
        // or its only parse failed) is parsed as a whole. When the user then takes a source
        // out, there is no saying what the model has of it, so all that is not parsed goes.
        if (changedKinds is null || !saved.Any(s => s.IsInModel))
            return new SourcePlan(included, [], HasRemoved: changedKinds is { Count: 0 });

        var added = included.Where(c => SourceChoices.Saved(saved, c.Key)?.IsInModel != true).Select(c => c.Path);
        var removed = saved
            .Where(s => s.IsInModel && !included.Any(c => IsSameKey(c.Key, s.Path)))
            .Select(s => s.Path)
            .ToList();
        var kinds = changedKinds
            .Concat(added.Concat(removed).Select(WorkspaceSources.ChangeKind))
            .ToHashSet(StringComparer.Ordinal);

        IReadOnlyList<SourceChoice> parsed =
        [
            .. included.Where(c => kinds.Contains(WorkspaceSources.ChangeKind(c.Path))),
        ];
        return new SourcePlan(parsed, [.. included.Except(parsed)], removed.Count > 0);
    }

    // After a parse of a workspace model: saves each parsed source's root node with the choice
    // of sources, and which sources the model now has (the parsed and the kept ones). It keeps
    // what the model had from a source that was not parsed this time (keptPaths) or could not
    // be parsed (its problem item says why), so neither empties that part of the diagram.
    void UpdateWorkspaceSources(
        IModel model,
        IReadOnlyList<string> parsedPaths,
        IReadOnlyList<string> keptPaths,
        IReadOnlyList<Parsing.Item> items
    )
    {
        var rootNames = items
            .Select(i => i.Source)
            .OfType<Parsing.ParsedSource>()
            .GroupBy(source => source.Path)
            .ToDictionary(group => group.Key, group => group.First().RootName);

        // The choice as it is now: the user can have changed it while the parse ran.
        var choices = SourceChoicesOf(model);
        model.WorkspaceSources = SourceChoices.ToSaved(
            choices,
            model.WorkspaceSources,
            rootNames,
            inModelPaths: [.. parsedPaths, .. keptPaths]
        );

        // The roots of the other sources, which can be shown inside a kept one, go by their own
        var allRoots = model
            .WorkspaceSources.Select(s => s.RootName)
            .OfType<string>()
            .ToHashSet(StringComparer.Ordinal);
        bool IsFailed(SourceChoice c) => parsedPaths.Contains(c.Path) && !rootNames.ContainsKey(c.Path);
        foreach (var choice in choices.Where(c => IsFailed(c) || keptPaths.Contains(c.Path)))
        {
            if (SourceChoices.Saved(model.WorkspaceSources, choice.Key)?.RootName is { } rootName)
                modelStructureService.KeepNodeTree(model, rootName, allRoots);
        }
    }

    public SourcePlaces? GetSourcePlaces(string rootName) =>
        modelMgr.WithModel(m =>
            ModelPaths.IsWorkspace(m.Path)
            && NestedSources(m) is var sources
            && sources.Any(s => s.RootName == rootName)
                ? PlacesOf(m, sources, rootName)
                : null
        );

    public bool IsSourceRoot(string nodeName) => modelMgr.WithModel(m => IsSourceRoot(m, nodeName));

    internal static bool IsSourceRoot(IModel model, string nodeName) =>
        ModelPaths.IsWorkspace(model.Path) && model.WorkspaceSources.Any(s => s.RootName == nodeName && IsNested(s));

    public IReadOnlyDictionary<string, SourcePlaces> GetSourcePlacesByPath() =>
        modelMgr.WithModel(m =>
        {
            if (!ModelPaths.IsWorkspace(m.Path))
                return new Dictionary<string, SourcePlaces>();
            var sources = NestedSources(m);
            Dictionary<string, string> paths = new(StringComparer.OrdinalIgnoreCase);
            foreach (var choice in SourceChoicesOf(m))
                paths.TryAdd(choice.Key, choice.Path);
            Dictionary<string, SourcePlaces> places = [];
            foreach (var source in sources.Where(s => paths.ContainsKey(s.Key)))
                places.TryAdd(paths[source.Key], PlacesOf(m, sources, source.RootName));
            return places;
        });

    SourcePlaces PlacesOf(IModel model, IReadOnlyList<SourceNesting.Source> sources, string rootName)
    {
        var automatic = SourceNesting.Parents(
            model,
            modelListService.WorkspaceFolder,
            [.. sources.Select(s => s.RootName == rootName ? s with { ShownIn = null } : s)]
        );
        return new SourcePlaces(
            sources.First(s => s.RootName == rootName).ShownIn,
            automatic.GetValueOrDefault(rootName, ""),
            SourceNesting.Places(model, sources, rootName)
        );
    }

    public bool SetSourcePlace(string rootName, string? shownIn)
    {
        var isMoved = false;
        using (var model = modelMgr.UseModel())
        {
            if (!ModelPaths.IsWorkspace(model.Path))
                return false;
            model.WorkspaceSources =
            [
                .. model.WorkspaceSources.Select(s =>
                    s.RootName == rootName && IsNested(s) ? s with { ShownIn = shownIn } : s
                ),
            ];
            isMoved = NestSourcesNowOrAfterParse(model);
        }

        applicationEvents.TriggerModelChanged();
        applicationEvents.TriggerUIStateChanged();
        TriggerSave();
        return isMoved;
    }

    public async Task<Result> TakeSourceDiagramAsync(string rootName)
    {
        var path = modelMgr.ModelPath;
        Result result = new Error("Another model was opened.");
        await InRefreshGateAsync(path, async () =>
        {
            var sourcePath = modelMgr.WithModel(m =>
                IsSourceRoot(m, rootName)
                    ? SourceChoicesOf(m)
                        .FirstOrDefault(c =>
                            m.WorkspaceSources.Any(s => s.RootName == rootName && IsSameKey(s.Path, c.Key))
                        )
                        ?.Path
                    : null
            );
            if (sourcePath is null)
            {
                result = new Error("The source is no longer in this model.");
                return;
            }

            var read = await ReadSourceModelsAsync(
                [new Parsing.ParsedSource(sourcePath, rootName)],
                new HashSet<string>(),
                withFiles: true
            );
            using (var model = modelMgr.UseModel())
            {
                var (_, savedModel, files) = read.FirstOrDefault();
                if (SourceModelOf(model, rootName, savedModel, files) is not { } sourceModel)
                {
                    result = new Error(
                        "This source has no diagram of its own yet: neither shared in the repo nor opened here."
                    );
                    return;
                }
                SourceLayout.Apply(model, modelStructureService, sourceModel, rootName);
                PassThroughService.UpdatePassThroughFlags(model);
            }

            applicationEvents.TriggerModelChanged();
            applicationEvents.TriggerUIStateChanged();
            CheckLineVisibility();
            TriggerSave();
            result = Result.Ok;
        });
        return result;
    }

    // Nests the sources (under the model lock), or leaves it to the parse that is putting in its
    // items (isUpdatingItems)
    bool NestSourcesNowOrAfterParse(IModel model)
    {
        if (!isUpdatingItems)
            return NestSources(model);
        isNestPending = true;
        return false;
    }

    // After a parse that did not reach its own nesting: nests if a change of place came meanwhile
    bool EndUpdatingItems()
    {
        using var model = modelMgr.UseModel();
        if (!isUpdatingItems)
            return false;
        var isPending = isNestPending;
        (isUpdatingItems, isNestPending) = (false, false);
        return isPending && ModelPaths.IsWorkspace(model.Path) && NestSources(model);
    }

    // Shows each source of a workspace model inside the source whose folder holds it, or where
    // the user chose, and says whether one moved
    bool NestSources(IModel model) =>
        SourceNesting.Apply(model, modelStructureService, modelListService.WorkspaceFolder, NestedSources(model));

    // A source the workspace model has (and so nests)
    static bool IsNested(WorkspaceSource source) => source.IsIncluded && source.IsInModel;

    // The sources in a workspace model, for SourceNesting
    static IReadOnlyList<SourceNesting.Source> NestedSources(IModel model) =>
        [
            .. model
                .WorkspaceSources.Where(s => IsNested(s) && s.RootName is not null)
                .Select(s => new SourceNesting.Source(s.Path, s.RootName!, s.ShownIn)),
        ];

    async Task<Result<IReadOnlyList<Parsing.Item>>> ParseAsync(string path, Parsing.SolutionParseOptions options)
    {
        using var _ = Timing.Start($"Parsed {path}");
        try
        {
            return await parserService.ParseAsync(path, options);
        }
        catch (Exception e)
        {
            // The parser may run in the LSP process, where a lost/failed RPC call throws
            // instead of returning a result.
            Log.Exception(e, $"Failed to call parser for {path}");
            return new Error("The parser could not be reached.", e);
        }
    }

    // The user edited the model: it is saved, and written to the repo's files of a shared
    // model. What the app itself makes of the model (a parse, a layout, a correction on load)
    // is saved with TriggerDerivedSave instead, which writes no files.
    public void TriggerSave()
    {
        sharing.MarkEdited();
        TriggerDerivedSave();
    }

    // A layout the app refined (LayoutRefineService)
    void OnDerivedSaveNeeded() => TriggerDerivedSave(isLayoutOnly: true);

    long TriggerDerivedSave(bool isLayoutOnly = false)
    {
        long version = BumpContentVersion(isLayoutOnly);
        lock (saveStatusLock)
        {
            saveRequests++;
            UpdateSaveStatus();
        }
        saveDebouncer.Debounce(SaveDelay, MaxSaveDelay, Save);
        return version;
    }

    void Save()
    {
        long request;
        lock (saveStatusLock)
            request = saveRequests;

        ModelDto modelData;
        string modelPath;
        using (var model = modelMgr.UseModel())
        {
            modelPath = model.Path;
            if (modelPath == "")
            {
                MarkSaved(ref savedRequests, request);
                return;
            }

            modelData = model.SerializeToDto();
        }

        SaveModelAsync(modelPath, modelData, request).RunInBackground();
        if (sharing.IsWritePending)
            SyncSharedFilesAsync().RunInBackground();
    }

    async Task SaveModelAsync(string modelPath, ModelDto modelData, long request)
    {
        try
        {
            if (await persistenceService.WriteAsync(modelPath, modelData) is Error e)
                Log.Warn($"Failed to save model '{modelPath}': {e.Message}");

            // The view record overrides the model's view on load, so bring it up to date now
            // that the model is written: it may be missing (a new model) or older than the view.
            TriggerViewSave();
        }
        finally
        {
            MarkSaved(ref savedRequests, request);
        }
    }

    // Panning, zooming and resizing write only the small view record: writing the whole model
    // after every navigation cost a large serialization and transfer each time.
    void TriggerViewSave()
    {
        lock (saveStatusLock)
        {
            viewSaveRequests++;
            UpdateSaveStatus();
        }
        viewSaveDebouncer.Debounce(SaveDelay, MaxSaveDelay, SaveView);
    }

    void SaveView()
    {
        long request;
        lock (saveStatusLock)
            request = viewSaveRequests;

        ViewDto view;
        string modelPath;
        using (var model = modelMgr.UseModel())
        {
            modelPath = model.Path;
            if (modelPath == "")
            {
                MarkSaved(ref savedViewRequests, request);
                return;
            }

            view = new ViewDto
            {
                Zoom = model.Zoom,
                Offset = model.Offset,
                ViewRect = model.ViewRect,
            };
        }

        SaveViewAsync(modelPath, view, request).RunInBackground();
    }

    async Task SaveViewAsync(string modelPath, ViewDto view, long request)
    {
        try
        {
            if (await persistenceService.WriteViewAsync(modelPath, view) is Error e)
                Log.Warn($"Failed to save the view of '{modelPath}': {e.Message}");
        }
        finally
        {
            MarkSaved(ref savedViewRequests, request);
        }
    }

    // A finished save, written or failed (logged), no longer counts as pending. Saves can finish
    // out of order, so the latest request covered is kept.
    void MarkSaved(ref long saved, long request)
    {
        lock (saveStatusLock)
        {
            saved = Math.Max(saved, request);
            UpdateSaveStatus();
        }
    }

    // Called with saveStatusLock held, so the status changes reach the service in order
    void UpdateSaveStatus() =>
        saveStatusService.SetPending(savedRequests < saveRequests || savedViewRequests < viewSaveRequests);

    public SharingState Sharing => sharing.State;

    public Task<Result<RepoHead>> GetRepoHeadAsync(string path) => sharing.GetHeadAsync(path);

    // Waits for a parse of the model to end: a model that is replaced in the middle of one
    // (by what the files say) would lose what the parse had passed.
    public async Task SyncSharedFilesAsync()
    {
        var path = modelMgr.ModelPath;
        if (path == "")
            return;
        await InRefreshGateAsync(path, () => SyncSharedFilesInGateAsync(path));
    }

    public async Task SyncSharedFilesIfChangedAsync()
    {
        if (await sharing.HaveFilesChangedAsync(modelMgr.ModelPath))
            await SyncSharedFilesAsync();
    }

    public async Task<Result> ShareInRepoAsync()
    {
        var path = modelMgr.ModelPath;
        Result result = new Error("Another model was opened.");
        await InRefreshGateAsync(path, async () => result = await sharing.ShareAsync(path));
        return result;
    }

    readonly RenamedRefs.Renames ruleRenames = new();

    public async Task<MissingCode> GetSharedMissingCodeAsync() =>
        new(await sharing.GetMissingCodeAsync(modelMgr.ModelPath), isParsedClean);

    public async Task<Result> RemoveSharedMissingCodeAsync(IReadOnlyCollection<string> names)
    {
        var path = modelMgr.ModelPath;
        Result result = new Error("Another model was opened.");
        await InRefreshGateAsync(path, async () =>
        {
            result = await sharing.RemoveMissingCodeAsync(path, names);
            await SyncSharedFilesInGateAsync(path);
        });
        return result;
    }

    public async Task SetSharingChoiceAsync(SharingChoice choice)
    {
        var path = modelMgr.ModelPath;
        await sharing.SetChoiceAsync(path, choice);
        await InRefreshGateAsync(path, () => SyncSharedFilesInGateAsync(path));
    }

    // Runs the action when no parse is changing the model at the path, if that is still the
    // open model then.
    async Task InRefreshGateAsync(string path, Func<Task> actionAsync)
    {
        if (firstParse is var parse && parse.Path == path)
            await parse.End;
        await refreshGate.WaitAsync();
        try
        {
            if (modelMgr.ModelPath == path)
                await actionAsync();
        }
        finally
        {
            refreshGate.Release();
        }
    }

    // Called where no parse can change the model meanwhile: with the refresh gate, in the first
    // parse of a model, or before a model's first refresh starts.
    // isAfterParse: a parse has just changed what the model is made of.
    // What the files change in the model is saved, and the cloud sync finds it in the model
    // (it compares the model's rules and layout with what it last synced).
    async Task SyncSharedFilesInGateAsync(string path, bool isAfterParse = false)
    {
        bool isParseNeeded = await sharing.SyncAsync(path, isAfterParse ? isParsedClean : null, async modelDto =>
        {
            await LoadCachedModelDataAsync(path, modelDto);
            TriggerDerivedSave();
        });
        // The files changed what the model is parsed from (a teammate took test projects in)
        if (isParseNeeded)
            RefreshAsync().RunInBackground();
    }

    // A parse succeeded. isAllParsed: of all the model's sources, not only the ones whose
    // files changed (the others are then as they were).
    void MarkParsed(bool isAllParsed)
    {
        using var model = modelMgr.UseModel();
        isParsedClean = model.ParseProblems.Count == 0 && (isAllParsed || isParsedClean);
    }

    async Task<ModelInfo> LoadCachedModelDataAsync(string path, ModelDto modelDto) =>
        (await LoadCachedModelDataAsync(path, _ => modelDto))!;

    // made: the model to load, made from the open one while nothing else can change it, or
    // null to leave the open one (the answer is then null).
    async Task<ModelInfo?> LoadCachedModelDataAsync(string path, Func<IModel, ModelDto?> made)
    {
        ModelDto modelDto;
        using (var model = modelMgr.UseModel())
        {
            if (made(model) is not ModelDto dto)
                return null;
            modelDto = dto;
            model.Clear();
            model.SetFromDto(path, modelDto);
        }

        bool isChangedByLoad = await Task.Run(() => SetNodeAndLinkDtos(modelDto));
        BumpContentVersion();
        // The loaded model is not the saved one, and nobody changed it: it is saved as it is now
        if (isChangedByLoad)
            TriggerDerivedSave();

        // Compute line visibility before triggering the render so the first cached tile
        // uses correct hidden state (lines to hidden nodes must render as hidden).
        CheckLineVisibility();
        applicationEvents.TriggerModelChanged();
        applicationEvents.TriggerUIStateChanged();
        return new ModelInfo(path, modelDto.ViewRect, modelDto.Zoom);
    }

    async Task AddOrUpdateAllItems(IReadOnlyList<Parsing.Item> items)
    {
        using var _ = Timing.Start($"Added or updated {items.Count} items");
        await Task.Run(async () =>
        {
            foreach (var batch in items.Chunk(100))
            {
                await Task.Yield();
                AddOrUpdateItems(batch);
            }
        });
    }

    void AddOrUpdateItems(IReadOnlyList<Parsing.Item> parsedItems)
    {
        using var model = modelMgr.UseModel();
        foreach (var parsedItem in parsedItems)
        {
            if (parsedItem.Node is not null)
                modelStructureService.AddOrUpdateNode(model, parsedItem.Node);
            if (parsedItem.Link is not null)
                modelStructureService.AddOrUpdateLink(model, parsedItem.Link);
        }
    }

    void ApplyLineDescriptions(IReadOnlyList<Parsing.Item> parsedItems)
    {
        using var model = modelMgr.UseModel();
        foreach (var parsedItem in parsedItems)
        {
            if (parsedItem.LineDescription is not null)
                modelStructureService.SetLineDescription(model, parsedItem.LineDescription);
        }
    }

    // True when the model is not as it was saved: a node saved as waiting for a layout that
    // has nothing to lay out (it is filled by a pass-through node, and a version before Nov 23
    // 2026 saved the flag that each load set).
    bool SetNodeAndLinkDtos(ModelDto modelDto)
    {
        using var model = modelMgr.UseModel();
        modelDto.Nodes.ForEach(n => modelStructureService.SetNodeDto(model, n));
        modelDto.Links.ForEach(l => modelStructureService.SetLinkDto(model, l));
        modelDto.Lines.ForEach(l => modelStructureService.SetLineLayoutDto(model, l));
        PassThroughService.UpdatePassThroughFlags(model);
        // The saved rows were laid out with the saved fold of their cards' private rows.
        foreach (var node in model.Nodes.Values)
            MemberCard.RestoreLayoutState(node);
        RequireChildrenLayoutIfOlder(model, modelDto.LayoutVersion);

        return modelDto.Nodes.Any(dto =>
            dto.IsChildrenLayoutRequired
            && model.Nodes.TryGetValue(NodeId.FromName(dto.Name), out var node)
            && !node.IsChildrenLayoutRequired
        );
    }

    // A model saved with an older automatic layout gets it redone (lazily, as containers are
    // shown), except in the containers the user arranged; the flags are saved with the model
    // until each container is laid out. Member rows are never arranged by hand (their card
    // keeps them in order), so containers with members are laid out again even when arranged.
    internal static void RequireChildrenLayoutIfOlder(IModel model, int layoutVersion) =>
        RequireChildrenLayoutIfOlder(model.Nodes.Values, layoutVersion);

    internal static void RequireChildrenLayoutIfOlder(IEnumerable<Node> nodes, int layoutVersion)
    {
        if (layoutVersion >= NodeLayout.CurrentLayoutVersion)
            return;
        foreach (var node in nodes.Where(n => !NodeLayout.IsFilledByPassThrough(n)))
        {
            if (node.Children.Count > 0 && !node.IsChildrenLayoutCustomized)
                node.IsChildrenLayoutRequired = true;
            if (node.IsChildrenLayoutCustomized && NodeLayout.HasMemberChildren(node))
                node.IsChildrenLayoutRequired = true;
            // Before version 4 nested types sat right of a type's card; now they go below it.
            if (layoutVersion < 4 && node.IsChildrenLayoutCustomized && NodeViewPolicy.IsMemberCardNode(node))
                NodeLayout.ForgetCustomLayout(node);
        }
    }
}

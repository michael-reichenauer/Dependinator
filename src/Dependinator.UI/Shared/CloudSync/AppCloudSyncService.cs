using Dependinator.Core.Shared;
using Dependinator.UI.Diagrams;
using Dependinator.UI.Modeling;
using Dependinator.UI.Modeling.Dtos;
using Dependinator.UI.Modeling.Models;
using Dependinator.UI.Modeling.Sharing;
using Shared;

namespace Dependinator.UI.Shared.CloudSync;

sealed record AppCloudSyncTimings(
    TimeSpan ActiveRefreshInterval,
    TimeSpan AutoSyncMinInterval,
    TimeSpan IdleRefreshInterval,
    TimeSpan MaxIdleRefreshDuration
)
{
    public static readonly AppCloudSyncTimings Default = new(
        ActiveRefreshInterval: TimeSpan.FromSeconds(5),
        AutoSyncMinInterval: TimeSpan.FromSeconds(5),
        IdleRefreshInterval: TimeSpan.FromSeconds(10),
        MaxIdleRefreshDuration: TimeSpan.FromMinutes(5)
    );
}

// UI-facing service contract for cloud sync operations and derived sync state.
interface IAppCloudSyncService
{
    event Action Changed;
    event Action<string> BackgroundSyncError;

    // Raised when an automatic sync changed the model without the user asking (a pull), so
    // the UI can say why the diagram just changed.
    event Action<string> BackgroundSyncInfo;

    bool IsAvailable { get; }

    // True while the initial authentication state is still being determined
    // (e.g. waiting for Clerk.js to load and the first /auth/me call to return).
    bool IsConnecting { get; }

    // True once the account's cloud model list has been read for the first time (or there is
    // no cloud, no account, or the sign-in check failed): CloudModels means something from then
    // on. The list arrives a network round trip after IsConnecting turns false.
    bool HasLoadedCloudModels { get; }

    CloudAuthState AuthState { get; }

    // Whether the open model has a copy in the cloud that it was synced with.
    bool IsCurrentModelSynced { get; }
    bool HasLocalChangesSinceLastSync { get; }
    bool HasRemoteChangesSinceLastSync { get; }
    IReadOnlyList<CloudModelMetadata> CloudModels { get; }
    string? CurrentNormalizedModelPath { get; }

    // Returns a simplified state derived from auth and local/remote change flags.
    CloudSyncState GetCloudSyncState();

    // Starts authentication flow and refreshes derived sync state.
    Task<Result> LoginAsync();

    // Starts logout flow and clears cloud-backed state from UI cache.
    Task<Result> LogoutAsync();

    // Syncs the open model with its cloud copy now, without waiting for the next automatic sync.
    Task<Result> SyncNowAsync();

    // Downloads a selected remote model and opens it in the canvas.
    Task<Result<CloudModelMetadata>> LoadCloudModelAsync(CloudModelMetadata cloudModel);

    // Deletes the remote copy of the current model and its sync mark.
    Task<Result> DeleteCurrentCloudModelAsync();

    // Edits of the open model that another device made of another branch than the one checked
    // out here, which wait in the cloud for the user to say (null: none). Nothing of the model
    // is synced while they wait.
    WaitingEdits? WaitingEdits { get; }

    // Takes the waiting edits on the branch that is checked out here.
    Task<Result> TakeWaitingEditsAsync();

    // Checks the open model against the cloud now, in the background, and syncs what there is
    // to sync: something outside the model and its files changed that a sync goes by (another
    // branch was checked out, so edits that waited for it can be taken).
    void CheckNow();

    // The branch and commit of the code the open model's picture is of, on a device that
    // shows a snapshot another device parsed (null: parsed here, or not known).
    ParsedFromDto? ShownSnapshotSource { get; }
}

// Edits made on Branch, waiting on a device whose repo is on OwnBranch; Version: of the cloud's
// user's part that has them.
sealed record WaitingEdits(string Branch, string OwnBranch, string Version);

// Aggregates cloud sync concerns for the app: transport selection, auth state, model lists, and
// the sync of the open model with its cloud copy.
//
// A model in the cloud is two parts (docs/notes/MODEL-FILES.md, phase 3):
// - The snapshot: the model as a parse made it. A device that parses the model
//   (IModelService.IsParsedHere) sends it when a parse made something new of the model
//   (the structure hash) and never takes it; a device that only shows the model (the browser
//   app) takes it and never sends it, but for a model the cloud does not have.
// - The user's part: the rules and the layout as the two texts a shared diagram has as files
//   (ModelFiles). Every device sends and takes it, merged line by line with what the device
//   and the cloud last had in common (the model's CloudSyncMark): a thing is as this device
//   has it where it changed it since, and as the cloud has it elsewhere. So two devices that
//   both changed a model both keep their changes, and of two changes to the same thing the one
//   that is synced last stays. Nothing is a conflict for the user to resolve.
[Scoped]
class AppCloudSyncService : IAppCloudSyncService, IDisposable
{
    readonly Lazy<ICanvasService> canvasServiceLazy;
    readonly ICloudSyncService cloudSyncService;
    readonly Lazy<IModelService> modelServiceLazy;
    readonly IModelMgr modelMgr;
    readonly IApplicationEvents applicationEvents;

    static readonly CloudAuthState unavailableAuthState = new(IsAvailable: false, IsAuthenticated: false, User: null);

    readonly AppCloudSyncTimings syncTimings;
    readonly Func<DateTimeOffset> utcNow;
    readonly Func<TimeSpan, CancellationToken, Task> delayAsync;

    readonly SemaphoreSlim syncOperationLock = new(1, 1);

    // One sync check (the state refresh and the automatic sync it leads to) at a time.
    readonly SemaphoreSlim checkLock = new(1, 1);

    // How often a user's part is merged and sent again within one sync when another device
    // stored its own in between; the next check goes on from there.
    const int MaxUserPartAttempts = 3;

    readonly Debouncer uiStateRefreshDebouncer = new();
    readonly object idleRefreshLock = new();
    readonly object backgroundErrorLock = new();
    readonly HashSet<string> reportedBackgroundErrors = [];

    // The refresh flags are intentionally not synchronized: a lost update only delays a refresh
    // until the next UI event, and the scheduling paths self-heal via the finally in RefreshUiStateAsync.
    bool isUiStateRefreshInProgress;
    bool isUiStateRefreshQueued;
    bool hasResolvedInitialAuth;
    bool hasLoadedCloudModels;
    bool isDisposed;
    bool isIdleRefreshLoopRunning;
    DateTimeOffset idleRefreshDeadlineUtc = DateTimeOffset.MinValue;
    CancellationTokenSource? idleRefreshCancellationTokenSource;
    DateTimeOffset lastSyncStateRefreshUtc = DateTimeOffset.MinValue;
    LocalPart? cachedLocalPart;
    LocalHash? cachedStructureHash;
    DateTimeOffset lastAutoSyncAttemptUtc = DateTimeOffset.MinValue;
    CloudAuthState authState = unavailableAuthState;
    bool isCurrentModelSynced;
    bool hasLocalChangesSinceLastSync;
    bool hasRemoteChangesSinceLastSync;
    IReadOnlyList<CloudModelMetadata> cloudModels = [];

    // The edits of another branch that wait for the user's word, the model they are of, and
    // the version of the cloud's part that the user said to take on this branch.
    WaitingEdits? waitingEdits;
    string waitingEditsPath = "";
    string takenEditsVersion = "";
    ParsedFromDto? shownSnapshotSource;

    public AppCloudSyncService(
        Lazy<ICanvasService> canvasServiceLazy,
        ICloudSyncService cloudSyncService,
        Lazy<IModelService> modelServiceLazy,
        IModelMgr modelMgr,
        IApplicationEvents applicationEvents,
        AppCloudSyncTimings? appCloudSyncTimings = null,
        Func<DateTimeOffset>? utcNowProvider = null,
        Func<TimeSpan, CancellationToken, Task>? delayAsyncProvider = null
    )
    {
        this.canvasServiceLazy = canvasServiceLazy;
        this.cloudSyncService = cloudSyncService;
        this.modelServiceLazy = modelServiceLazy;
        this.modelMgr = modelMgr;
        this.applicationEvents = applicationEvents;

        this.syncTimings = appCloudSyncTimings ?? AppCloudSyncTimings.Default;
        this.utcNow = utcNowProvider ?? (() => DateTimeOffset.UtcNow);
        this.delayAsync = delayAsyncProvider ?? TaskDelayAsync;

        applicationEvents.UIStateChanged += HandleUiStateChanged;
    }

    public event Action Changed = null!;
    public event Action<string> BackgroundSyncError = null!;
    public event Action<string> BackgroundSyncInfo = null!;

    public bool IsAvailable => cloudSyncService.IsAvailable;
    public bool IsConnecting => IsAvailable && !hasResolvedInitialAuth && !authState.IsAuthenticated;
    public bool HasLoadedCloudModels => !IsAvailable || hasLoadedCloudModels;
    public CloudAuthState AuthState => authState;
    public bool IsCurrentModelSynced => isCurrentModelSynced;
    public bool HasLocalChangesSinceLastSync => hasLocalChangesSinceLastSync;
    public bool HasRemoteChangesSinceLastSync => hasRemoteChangesSinceLastSync;
    public IReadOnlyList<CloudModelMetadata> CloudModels => cloudModels;
    public WaitingEdits? WaitingEdits => waitingEditsPath == modelMgr.ModelPath ? waitingEdits : null;
    public ParsedFromDto? ShownSnapshotSource => shownSnapshotSource;
    public string? CurrentNormalizedModelPath =>
        string.IsNullOrWhiteSpace(modelMgr.ModelPath) ? null : CloudModelPath.Normalize(modelMgr.ModelPath);

    public CloudSyncState GetCloudSyncState()
    {
        if (!IsAvailable)
            return CloudSyncState.NotAvailable;
        if (!AuthState.IsAuthenticated)
            return CloudSyncState.NotAuthenticated;
        if (HasLocalChangesSinceLastSync)
            return CloudSyncState.HasLocalChanges;
        if (HasRemoteChangesSinceLastSync)
            return CloudSyncState.HasRemoteChanges;
        return CloudSyncState.IsSynced;
    }

    // Triggers login through transport and refreshes snapshot state afterwards.
    public async Task<Result> LoginAsync()
    {
        var loginResult = await cloudSyncService.LoginAsync();
        if (loginResult is not CloudAuthState state)
            return loginResult.Error;

        authState = state;
        return await RefreshSnapshotAndNotifyAsync(allowAutoSync: false);
    }

    public async Task<Result> LogoutAsync()
    {
        var logoutResult = await cloudSyncService.LogoutAsync();
        if (logoutResult is not CloudAuthState state)
            return logoutResult.Error;

        authState = state;
        ResetSyncSnapshot(clearCloudModels: true);
        CancelIdleRefreshLoop();
        NotifyChanged();
        return Result.Ok;
    }

    public async Task<Result> SyncNowAsync()
    {
        await checkLock.WaitAsync();
        try
        {
            if (await RefreshSyncStateAsync() is Error refreshError)
                return refreshError;
            if (!ShouldEvaluateAutoSync())
                return new Error("Sign in to sync this model.");

            lastAutoSyncAttemptUtc = utcNow();
            Result result = await SyncCurrentModelAsync();
            NotifyChanged();
            return result;
        }
        finally
        {
            checkLock.Release();
        }
    }

    // Loads a selected cloud model into workspace and records what was loaded as synced.
    public async Task<Result<CloudModelMetadata>> LoadCloudModelAsync(CloudModelMetadata cloudModel)
    {
        return await ExecuteSyncOperationAsync(() => LoadCloudModelCoreAsync(cloudModel));
    }

    // Deletes the remote copy of the current model and drops the model's sync mark, so the
    // model that is left here is one that was never synced.
    public async Task<Result> DeleteCurrentCloudModelAsync()
    {
        await syncOperationLock.WaitAsync();
        try
        {
            string modelPath = modelMgr.ModelPath;
            if (string.IsNullOrWhiteSpace(modelPath))
                return new Error("Model is not loaded.");

            if (await cloudSyncService.DeleteAsync(modelPath) is Error error)
                return error;

            modelServiceLazy.Value.SetCloudSync(modelPath, null);
            RemoveCloudModel(modelPath);
            ResetSyncSnapshot(clearCloudModels: false);

            Log.Info("DeleteCurrentCloudModelAsync");
            NotifyChanged();
            return Result.Ok;
        }
        finally
        {
            syncOperationLock.Release();
        }
    }

    async Task<Result<T>> ExecuteSyncOperationAsync<T>(Func<Task<Result<T>>> syncOperation)
        where T : notnull
    {
        await syncOperationLock.WaitAsync();
        try
        {
            return await syncOperation();
        }
        finally
        {
            syncOperationLock.Release();
        }
    }

    async Task<Result<CloudModelMetadata>> LoadCloudModelCoreAsync(CloudModelMetadata cloudModel)
    {
        string normalizedPath = cloudModel.NormalizedPath;
        Result<PulledModel> pullResult = await cloudSyncService.PullAsync(normalizedPath);
        if (pullResult is NotFoundError)
            return new Error($"Cloud model for '{normalizedPath}' no longer exists.");
        if (pullResult is not PulledModel pulled)
            return pullResult.Error;
        var userPartResult = await cloudSyncService.PullUserPartAsync(normalizedPath);
        if (userPartResult is not CloudUserPart userPart)
            return userPartResult.Error;

        // The snapshot with the user's part in place of what the snapshot has of it (it was the
        // sending device's when that device last parsed). A model from before the two parts has
        // none: its own is all there is, and the first sync sends it.
        ModelDto model = userPart.Exists ? FilesOf(userPart).ApplyTo(pulled.Model) : pulled.Model;
        model = model with
        {
            CloudSync = new CloudSyncMark(
                Account,
                pulled.ContentHash,
                userPart.Version,
                userPart.Rules,
                userPart.Layout,
                pulled.Model.ParsedFrom
            ),
        };
        if (await modelServiceLazy.Value.WriteModelAsync(normalizedPath, model) is Error writeError)
            return writeError;

        await canvasServiceLazy.Value.LoadAsync(normalizedPath);
        UpsertCloudModel(cloudModel with { UserPartVersion = userPart.Exists ? userPart.Version : null });
        NotifyChanged();
        return cloudModel;
    }

    // A sync check: the state refresh and the automatic sync it leads to, and its error told to
    // the user. Called with checkLock held.
    async Task CheckAsync(bool isAutoSyncThrottled)
    {
        Result result = await RefreshSnapshotAndNotifyAsync(allowAutoSync: true, isAutoSyncThrottled);
        if (result is Error error)
        {
            NotifyBackgroundSyncError(error.Message);
            return;
        }

        // A successful check clears the dedup set so an error that recurs after recovery is
        // reported again (and the set cannot grow unbounded).
        lock (backgroundErrorLock)
        {
            reportedBackgroundErrors.Clear();
        }
    }

    // Rebuilds sync snapshot and optionally performs automatic sync work before notifying listeners.
    async Task<Result> RefreshSnapshotAndNotifyAsync(bool allowAutoSync, bool isAutoSyncThrottled = true)
    {
        if (await RefreshSyncStateAsync() is Error refreshError)
            return refreshError;

        if (allowAutoSync && await TryAutoSyncIfNeededAsync(isAutoSyncThrottled) is Error autoSyncError)
            return autoSyncError;

        NotifyChanged();
        return Result.Ok;
    }

    async Task<Result> TryAutoSyncIfNeededAsync(bool isThrottled)
    {
        if (!ShouldEvaluateAutoSync())
            return Result.Ok;

        if (isThrottled && !IsAutoSyncAttemptDue())
            return Result.Ok;

        if (!hasLocalChangesSinceLastSync && !hasRemoteChangesSinceLastSync)
            return Result.Ok;

        lastAutoSyncAttemptUtc = utcNow();
        return await SyncCurrentModelAsync();
    }

    bool ShouldEvaluateAutoSync()
    {
        if (!cloudSyncService.IsAvailable || !authState.IsAuthenticated)
            return false;

        return !string.IsNullOrWhiteSpace(modelMgr.ModelPath);
    }

    bool IsAutoSyncAttemptDue()
    {
        TimeSpan elapsedSinceLastAutoSync = utcNow() - lastAutoSyncAttemptUtc;
        return elapsedSinceLastAutoSync >= syncTimings.AutoSyncMinInterval;
    }

    async Task<Result> SyncCurrentModelAsync()
    {
        string modelPath = modelMgr.ModelPath;
        await syncOperationLock.WaitAsync();
        try
        {
            Result result = await SyncModelAsync(modelPath);
            // Another model opened meanwhile is nothing to tell the user about: the next
            // check is of that model.
            if (result is Error && modelMgr.ModelPath != modelPath)
            {
                Log.Info("Another model was opened while syncing, sync dropped", modelPath);
                return Result.Ok;
            }
            if (result is not Error && modelMgr.ModelPath == modelPath)
                RefreshFlags(modelPath);
            return result;
        }
        finally
        {
            syncOperationLock.Release();
        }
    }

    // Brings the open model and its cloud copy in line: the snapshot one way (sent by a device
    // that parses the model, taken by one that does not), the user's part both ways.
    async Task<Result> SyncModelAsync(string modelPath)
    {
        IModelService modelService = modelServiceLazy.Value;
        if (modelService.GetCurrentModelDto() is not ModelDto model || modelMgr.ModelPath != modelPath)
            return Result.Ok;

        // A parse is filling the model: what is there now is part of it, which is no
        // snapshot, and its texts lack what the nodes still to come say. The next check syncs.
        if (modelService.IsBeingParsed)
            return Result.Ok;

        CloudModelMetadata? cloud = GetCurrentCloudModel(cloudModels, modelPath);
        CloudSyncMark? mark = OwnMark(model.CloudSync);
        ModelFiles ours = ModelFiles.Of(model, FilesOf(mark));
        bool isParsedHere = modelService.IsParsedHere(modelPath);

        // Where the code is at on a device that parses it: what its snapshot is stamped with
        // and the branch its edits are made on. A device that shows a snapshot goes by the
        // stamp of that snapshot.
        // A head that could not be read is not "in no repo": nothing is synced, so edits that
        // wait stay waiting and the snapshot keeps its stamp.
        RepoHead head = RepoHead.None;
        if (isParsedHere)
        {
            var headResult = await modelService.GetRepoHeadAsync(modelPath);
            if (headResult is not RepoHead read)
                return headResult.Error;
            head = read;
        }

        // "" for a detached head (a checked out tag or commit; a rebase or a bisect is read
        // as the branch it is of): code of no branch
        ParsedFromDto? source = mark?.ParsedFrom;
        string ownBranch = head.Branch;
        ParsedFromDto? ownSource = head == RepoHead.None ? null : new(ownBranch, head.Commit);
        bool isShared = modelService.Sharing.Status == SharingStatus.Shared;

        // Whether a cloud's part is of another branch than this repo's, for a diagram whose
        // edits are written to the repo's files (see below). A detached head is on no branch,
        // so another one than any: the files it writes to are of whatever is checked out next.
        bool IsOfAnotherBranch(CloudUserPart part) =>
            isShared
            && head != RepoHead.None
            && part.Branch is { Length: > 0 } partBranch
            && partBranch != ownBranch
            && part.Version != takenEditsVersion;

        // The same edits still wait for the same branch: not asked for again
        if (
            WaitingEdits is { } waiting
            && isShared
            && waiting.Version == cloud?.UserPartVersion
            && waiting.OwnBranch == ownBranch
        )
            return Result.Ok;

        // The cloud's user's part, asked for before anything is sent: a cloud service from
        // before the two parts does not have it, and this app's snapshots are not what the
        // apps that use that service expect.
        CloudUserPart theirs;
        if (mark is not null && cloud?.UserPartVersion == mark.UserPartVersion)
            theirs = new CloudUserPart(cloud.ModelKey, mark.UserPartVersion, mark.Rules, mark.Layout);
        else
        {
            var theirsResult = await cloudSyncService.PullUserPartAsync(modelPath);
            if (theirsResult is NotFoundError)
                return new Error(
                    "The device sync service is older than this app and cannot sync with it yet. "
                        + "Nothing is synced until the service is updated."
                );
            if (theirsResult is not CloudUserPart pulledPart)
                return theirsResult.Error;
            theirs = pulledPart;
        }

        // The cloud's snapshot is taken by a device that does not parse the model. A cloud
        // copy without a user's part (made before the two parts) has it in its snapshot, which
        // is then read for it by every device, before a snapshot of this one replaces it.
        string snapshotHash = mark?.SnapshotHash ?? "";
        bool isSnapshotToTake = cloud is not null && !isParsedHere && cloud.ContentHash != snapshotHash;
        ModelDto? pulledSnapshot = null;
        ModelFiles? theirFiles = theirs.Exists ? FilesOf(theirs) : null;
        if (cloud is not null && (isSnapshotToTake || !theirs.Exists))
        {
            Result<PulledModel> pullResult = await cloudSyncService.PullAsync(modelPath);
            if (pullResult is NotFoundError)
            {
                // Deleted since the list was read: the next check sends this device's model
                RemoveCloudModel(modelPath);
                return Result.Ok;
            }
            if (pullResult is not PulledModel pulled)
                return pullResult.Error;
            theirFiles ??= ModelFiles.Of(pulled.Model);
            if (isSnapshotToTake)
            {
                Log.Info("Took the snapshot", modelPath);
                (pulledSnapshot, snapshotHash) = (pulled.Model, pulled.ContentHash);
                source = pulled.Model.ParsedFrom;
            }
        }

        // A diagram that is shared through its repo has its edits written to the repo's files,
        // which are the branch's: edits another device made of another branch are not written
        // into this one before the user says so. They stay in the cloud, and nothing of the
        // model is synced until they are taken here or this branch is the one they were made
        // on. Edits that change nothing here (they came with the code) are no question.
        if (IsOfAnotherBranch(theirs) && Merge(mark, ours, theirFiles) != ours)
        {
            SetWaitingEdits(modelPath, new WaitingEdits(theirs.Branch!, ownBranch, theirs.Version));
            return Result.Ok;
        }
        SetWaitingEdits(modelPath, null);

        // A model the cloud does not have starts with its snapshot: the list is of snapshots,
        // and a part stored without one could not be seen or deleted from any device.
        if (cloud is null)
        {
            if (isParsedHere)
                source = ownSource;
            var pushResult = await cloudSyncService.PushAsync(modelPath, model with { ParsedFrom = source });
            if (pushResult is not CloudModelMetadata pushed)
                return pushResult.Error;
            Log.Info("Sent the snapshot", modelPath);
            cloud = pushed with { UserPartVersion = theirs.Exists ? theirs.Version : null };
            UpsertCloudModel(cloud);
            snapshotHash = pushed.ContentHash;

            // The snapshot is the whole model, the user's part as it is now included. Should
            // the part not get stored below, the next sync reads it from this snapshot as the
            // cloud's side: marked now with what that reading gives (a model that was read
            // has its lines by id alone, and nothing kept of an earlier text), what is edited
            // until then is a change from it and stays. The merges of this sync still go by
            // the mark it started with.
            if (!theirs.Exists)
            {
                ModelFiles asRead = ModelFiles.Of(
                    model with
                    {
                        Lines = [.. model.Lines.Select(l => l with { Ends = null })],
                    }
                );
                modelService.SetCloudSync(
                    modelPath,
                    new CloudSyncMark(
                        Account,
                        snapshotHash,
                        CloudUserPart.NoVersion,
                        asRead.Rules,
                        asRead.Layout,
                        source
                    )
                );
            }
        }

        // Beside a snapshot the cloud has, the user's part is stored before this device's is: a cloud copy with a
        // snapshot and no user's part is one made before the two parts, whose snapshot is
        // read for it (above). Sent the other way round, a sync that failed between the two
        // left this device's own snapshot to be read as the cloud's side the next time.
        ModelFiles merged = Merge(mark, ours, theirFiles);
        // The branch the stored part is said to be of. A detached head says none of its
        // own and leaves the part's as it is: without one, a device on another branch would
        // take the part's edits without a question.
        string? EditsBranch() =>
            (isParsedHere ? ownBranch : source?.Branch) is { Length: > 0 } branch ? branch
            : isParsedHere && head != RepoHead.None ? theirs.Branch ?? LastBranch()
            : null;

        // A part known from the mark alone comes without its branch: this device stored or
        // merged it on the branch it last synced as
        string? LastBranch() => mark?.ParsedFrom?.Branch is { Length: > 0 } last ? last : null;
        for (int attempt = 1; !theirs.Exists || merged != FilesOf(theirs); attempt++)
        {
            var pushResult = await cloudSyncService.PushUserPartAsync(modelPath, theirs.Version, merged, EditsBranch());
            if (pushResult is not CloudUserPartResult pushed)
                return pushResult.Error;
            theirs = pushed.Current;
            if (pushed.IsStored)
            {
                Log.Info("Sent the rules and layout", modelPath);
                break;
            }

            // A part that is gone: the cloud's model was deleted meanwhile, which is not a part
            // that says everything was removed. The next check finds no model in the list and
            // sends this device's, snapshot and part.
            if (!theirs.Exists)
            {
                RemoveCloudModel(modelPath);
                return Result.Ok;
            }

            // Another device stored its own in between: merged with that, and sent again,
            // unless it is of another branch (as above)
            if (attempt == MaxUserPartAttempts)
                return Result.Ok;
            if (IsOfAnotherBranch(theirs) && Merge(mark, ours, FilesOf(theirs)) != ours)
            {
                SetWaitingEdits(modelPath, new WaitingEdits(theirs.Branch!, ownBranch, theirs.Version));
                return Result.Ok;
            }
            merged = Merge(mark, ours, FilesOf(theirs));
        }
        cloud = cloud with { UserPartVersion = theirs.Version };
        UpsertCloudModel(cloud);

        // A snapshot that could not be sent is sent by the next sync: the user's part is
        // stored by now, which the mark says either way.
        Error? snapshotError = null;
        if (isParsedHere)
        {
            // The branch is part of a snapshot's hash: sent again for another branch though
            // the code is the same, since the stamp is what a device that shows the snapshot
            // says its picture and its edits are of
            string structureHash = CloudModelSerializer.GetSnapshotHash(
                CloudModelSerializer.GetStructureHash(model),
                ownSource?.Branch
            );
            if (structureHash == snapshotHash)
            {
                // As this device last sent or met it
            }
            else if (structureHash == cloud.ContentHash)
                (snapshotHash, source) = (structureHash, ownSource);
            else if (
                await cloudSyncService.PushAsync(modelPath, model with { ParsedFrom = ownSource }) is var pushResult
                && pushResult is CloudModelMetadata pushed
            )
            {
                Log.Info("Sent the snapshot", modelPath);
                UpsertCloudModel(pushed with { UserPartVersion = theirs.Version });
                snapshotHash = structureHash;
                source = ownSource;
            }
            else
                snapshotError = pushResult.Error;
        }

        // The model
        CloudSyncMark newMark = new(Account, snapshotHash, theirs.Version, merged.Rules, merged.Layout, source);
        if (pulledSnapshot is null && ModelFiles.Of(model, merged) == merged)
        {
            // The model says what the merged part says already. An edit made since is a
            // change from this mark for the next sync.
            modelService.SetCloudSync(modelPath, newMark);
            return snapshotError ?? Result.Ok;
        }

        var changeResult = await modelService.ChangeCurrentModelAsync(modelPath, current =>
        {
            // Edited while the cloud was asked: what was merged is not the model's part
            // any more. Nothing is marked, so the next sync merges the edit from the same
            // start, with what was just sent as the cloud's side.
            if (ModelFiles.Of(current, FilesOf(mark)) != ours)
                return null;
            return merged.ApplyTo(pulledSnapshot ?? current) with { CloudSync = newMark };
        });
        if (changeResult is not bool isChanged)
            return changeResult.Error;
        if (isChanged && !isDisposed)
            BackgroundSyncInfo?.Invoke("Updated this model with changes from another device.");
        return snapshotError ?? Result.Ok;
    }

    void SetWaitingEdits(string modelPath, WaitingEdits? waiting)
    {
        bool isNew = waiting is not null && (waiting != waitingEdits || waitingEditsPath != modelPath);
        (waitingEdits, waitingEditsPath) = (waiting, modelPath);
        if (isNew && !isDisposed)
            BackgroundSyncInfo?.Invoke(
                $"Edits made on branch '{waiting!.Branch}' wait in the cloud. Take them from the sync menu."
            );
    }

    public async Task<Result> TakeWaitingEditsAsync()
    {
        if (WaitingEdits is not { } waiting)
            return Result.Ok;
        takenEditsVersion = waiting.Version;
        waitingEdits = null;
        return await SyncNowAsync();
    }

    // The user's part after a sync, of three: what this device and the cloud last had in
    // common (the mark), what the model says now and what the cloud says now. Without a mark
    // the device meets the cloud's part for the first time (a new device, a model parsed anew):
    // a thing is as the cloud has it, and what only the model has is added.
    static ModelFiles Merge(CloudSyncMark? mark, ModelFiles ours, ModelFiles? theirFiles)
    {
        if (theirFiles is null)
            return ours;
        if (mark is null)
            return theirFiles.MergedWith(null, ours);

        // One side as it was: the other side as it is, to the letter. A model whose own texts
        // come back from the merge is not loaded anew (the usual case: an edit made here).
        ModelFiles origin = FilesOf(mark);
        return theirFiles == origin ? ours
            : ours == origin ? theirFiles
            : ours.MergedWith(origin, theirFiles);
    }

    static ModelFiles FilesOf(CloudUserPart part) => new(part.Rules, part.Layout);

    [return: System.Diagnostics.CodeAnalysis.NotNullIfNotNull(nameof(mark))]
    static ModelFiles? FilesOf(CloudSyncMark? mark) => mark is null ? null : new(mark.Rules, mark.Layout);

    // A mark of the signed-in account's cloud. One made with another account is of another
    // cloud copy: merged from it, what that copy had and this one has not would count as
    // deleted here.
    CloudSyncMark? OwnMark(CloudSyncMark? mark) => mark?.Account == Account ? mark : null;

    // Not the user's name or address: the mark is saved with the model
    string Account
    {
        get
        {
            string user = authState.User?.Email ?? authState.User?.UserId ?? "";
            byte[] hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(user));
            return Convert.ToHexString(hash, 0, 8).ToLowerInvariant();
        }
    }

    // Refreshes authentication state and invalidates local cloud snapshot when unauthenticated.
    async Task<Result> RefreshAuthStateAsync()
    {
        if (!cloudSyncService.IsAvailable)
        {
            authState = unavailableAuthState;
            ResetSyncSnapshot(clearCloudModels: true);
            hasResolvedInitialAuth = true;
            return Result.Ok;
        }

        Result<CloudAuthState> authResult = await cloudSyncService.GetAuthStateAsync();
        // The auth state is now determined (signed in or not), so stop showing the
        // transient "connecting" indicator even if the call failed.
        hasResolvedInitialAuth = true;
        if (authResult is not CloudAuthState state)
            return authResult.Error;

        authState = state;
        if (!authState.IsAuthenticated)
            ResetSyncSnapshot(clearCloudModels: true);

        return Result.Ok;
    }

    // Refreshes cached cloud model list and current-model sync state.
    public async Task<Result> RefreshSyncStateAsync()
    {
        if (await RefreshAuthStateAsync() is Error authError)
        {
            hasLoadedCloudModels = true; // No list is coming while signing in fails
            NotifyChanged();
            return authError;
        }

        var modelsResult = await RefreshCloudModelsAsync();
        hasLoadedCloudModels = true;
        if (modelsResult is Error modelsError)
            return modelsError;

        string modelPath = modelMgr.ModelPath;
        if (!cloudSyncService.IsAvailable || string.IsNullOrWhiteSpace(modelPath))
        {
            ResetSyncSnapshot(clearCloudModels: false);
            return Result.Ok;
        }

        return await RefreshSyncStateForCurrentModelAsync(modelPath);
    }

    Task<Result> RefreshSyncStateForCurrentModelAsync(string modelPath)
    {
        RefreshFlags(modelPath);
        MarkSyncStateRefreshed();
        return Task.FromResult(Result.Ok);
    }

    // What a sync of the open model would do, without asking the cloud more than its list:
    // something to send (a model or a snapshot the cloud does not have, rules or layout
    // changed here) and something to take (a newer snapshot, a user's part changed there).
    void RefreshFlags(string modelPath)
    {
        IModelService modelService = modelServiceLazy.Value;
        CloudModelMetadata? cloud = GetCurrentCloudModel(cloudModels, modelPath);
        if (!authState.IsAuthenticated || GetLocalPart() is not { } local)
        {
            (isCurrentModelSynced, hasLocalChangesSinceLastSync, hasRemoteChangesSinceLastSync) = (false, false, false);
            shownSnapshotSource = null;
            return;
        }

        CloudSyncMark? mark = local.Mark;
        shownSnapshotSource = modelService.IsParsedHere(modelPath) ? null : mark?.ParsedFrom;
        isCurrentModelSynced = cloud is not null && mark is not null;
        if (cloud is null)
        {
            (hasLocalChangesSinceLastSync, hasRemoteChangesSinceLastSync) = (true, false);
            return;
        }

        bool isParsedHere = modelService.IsParsedHere(modelPath);
        bool isSnapshotToSend =
            isParsedHere
            && GetCurrentModelStructureHashOrDefault() is { } modelHash
            // The branch as it was at the last sync: the repo is not asked here
            && CloudModelSerializer.GetSnapshotHash(modelHash, mark?.ParsedFrom?.Branch) is var structureHash
            && structureHash != mark?.SnapshotHash
            && structureHash != cloud.ContentHash;
        bool isSnapshotToTake = !isParsedHere && cloud.ContentHash != mark?.SnapshotHash;
        bool isUserPartChangedHere = mark is null || cloud.UserPartVersion is null || local.Files != FilesOf(mark);
        bool isUserPartChangedThere =
            cloud.UserPartVersion is not null && cloud.UserPartVersion != mark?.UserPartVersion;

        hasLocalChangesSinceLastSync = isSnapshotToSend || isUserPartChangedHere;
        hasRemoteChangesSinceLastSync = isSnapshotToTake || isUserPartChangedThere;
    }

    // Reads remote model metadata list for the current authenticated user.
    async Task<Result> RefreshCloudModelsAsync()
    {
        if (!cloudSyncService.IsAvailable || !authState.IsAuthenticated)
        {
            cloudModels = [];
            return Result.Ok;
        }

        var listResult = await cloudSyncService.ListAsync();
        if (listResult is not CloudModelList modelList)
        {
            cloudModels = [];
            return listResult.Error;
        }

        cloudModels = modelList.Models;
        return Result.Ok;
    }

    // Clears computed sync flags and optionally clears remote model list cache.
    void ResetSyncSnapshot(bool clearCloudModels)
    {
        isCurrentModelSynced = false;
        hasLocalChangesSinceLastSync = false;
        hasRemoteChangesSinceLastSync = false;
        if (clearCloudModels)
            cloudModels = [];

        MarkSyncStateRefreshed();
    }

    // Tracks last sync-state refresh time for UI debounce calculations.
    void MarkSyncStateRefreshed()
    {
        lastSyncStateRefreshUtc = utcNow();
    }

    public void CheckNow()
    {
        if (isDisposed)
            return;
        _ = CheckUnthrottledAsync();
    }

    async Task CheckUnthrottledAsync()
    {
        await checkLock.WaitAsync();
        try
        {
            await CheckAsync(isAutoSyncThrottled: false);
        }
        finally
        {
            checkLock.Release();
        }
    }

    // Debounces sync-state refreshes when canvas/UI signals change.
    void HandleUiStateChanged()
    {
        QueueUiStateRefresh();
        RestartIdleRefreshLoop();
    }

    void QueueUiStateRefresh()
    {
        if (isDisposed)
            return;

        isUiStateRefreshQueued = true;
        ScheduleUiStateRefresh();
    }

    // Schedules a delayed refresh based on throttle window to avoid excessive recomputation.
    void ScheduleUiStateRefresh()
    {
        if (isDisposed || isUiStateRefreshInProgress)
            return;

        TimeSpan elapsedSinceLastRefresh = utcNow() - lastSyncStateRefreshUtc;
        if (elapsedSinceLastRefresh >= syncTimings.ActiveRefreshInterval)
        {
            _ = RefreshUiStateAsync();
            return;
        }

        TimeSpan remainingDelay = syncTimings.ActiveRefreshInterval - elapsedSinceLastRefresh;
        int delayMilliseconds = Math.Max(1, (int)Math.Ceiling(remainingDelay.TotalMilliseconds));
        uiStateRefreshDebouncer.Debounce(delayMilliseconds, () => _ = RefreshUiStateAsync());
    }

    // Refreshes sync state in the background while avoiding overlapping refresh loops.
    async Task RefreshUiStateAsync()
    {
        if (isDisposed || isUiStateRefreshInProgress || !isUiStateRefreshQueued)
            return;

        isUiStateRefreshInProgress = true;
        isUiStateRefreshQueued = false;

        await checkLock.WaitAsync();
        try
        {
            await CheckAsync(isAutoSyncThrottled: true);
        }
        finally
        {
            checkLock.Release();
            isUiStateRefreshInProgress = false;
            if (isUiStateRefreshQueued)
                ScheduleUiStateRefresh();
        }
    }

    // Extends the idle-check window on UI activity. A single loop keeps polling until the
    // sliding deadline passes; extending only moves the deadline instead of restarting the loop.
    void RestartIdleRefreshLoop()
    {
        if (
            isDisposed
            || syncTimings.IdleRefreshInterval <= TimeSpan.Zero
            || syncTimings.MaxIdleRefreshDuration <= TimeSpan.Zero
        )
            return;

        CancellationToken loopToken;
        lock (idleRefreshLock)
        {
            idleRefreshDeadlineUtc = utcNow() + syncTimings.MaxIdleRefreshDuration;
            if (isIdleRefreshLoopRunning)
                return;

            isIdleRefreshLoopRunning = true;
            idleRefreshCancellationTokenSource = new CancellationTokenSource();
            loopToken = idleRefreshCancellationTokenSource.Token;
        }

        _ = RunIdleRefreshLoopAsync(loopToken);
    }

    async Task RunIdleRefreshLoopAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested && !isDisposed)
            {
                TimeSpan remainingIdleDuration;
                lock (idleRefreshLock)
                {
                    remainingIdleDuration = idleRefreshDeadlineUtc - utcNow();
                    if (remainingIdleDuration <= TimeSpan.Zero)
                    {
                        // Deciding to stop inside the lock guarantees that a concurrent deadline
                        // extension either is seen by this loop or starts a new one.
                        StopIdleRefreshLoopWhileLocked();
                        return;
                    }
                }

                TimeSpan delayDuration =
                    remainingIdleDuration < syncTimings.IdleRefreshInterval
                        ? remainingIdleDuration
                        : syncTimings.IdleRefreshInterval;
                await delayAsync(delayDuration, cancellationToken);
                if (cancellationToken.IsCancellationRequested || isDisposed)
                    return;

                QueueUiStateRefresh();
            }
        }
        catch (OperationCanceledException)
        {
            // Ignore cancellation; it is only used to stop idle checks on logout or dispose.
        }
    }

    void StopIdleRefreshLoopWhileLocked()
    {
        isIdleRefreshLoopRunning = false;
        idleRefreshCancellationTokenSource?.Dispose();
        idleRefreshCancellationTokenSource = null;
    }

    void CancelIdleRefreshLoop()
    {
        CancellationTokenSource? tokenSourceToCancel;
        lock (idleRefreshLock)
        {
            tokenSourceToCancel = idleRefreshCancellationTokenSource;
            idleRefreshCancellationTokenSource = null;
            isIdleRefreshLoopRunning = false;
            idleRefreshDeadlineUtc = DateTimeOffset.MinValue;
        }

        tokenSourceToCancel?.Cancel();
        tokenSourceToCancel?.Dispose();
    }

    // Notifies all listeners if the service is still active.
    void NotifyChanged()
    {
        if (isDisposed)
            return;

        Changed?.Invoke();
    }

    void NotifyBackgroundSyncError(string errorMessage)
    {
        if (isDisposed || string.IsNullOrWhiteSpace(errorMessage))
            return;

        bool shouldNotify;
        lock (backgroundErrorLock)
        {
            shouldNotify = reportedBackgroundErrors.Add(errorMessage);
        }

        if (shouldNotify)
            BackgroundSyncError?.Invoke(errorMessage);
    }

    // The open model's rules and layout as texts and its sync mark, kept while what the model's
    // content depends on is unchanged (IModelService.ContentStamp): the sync state is checked
    // every few seconds while the user pans or zooms, and making the model's saved form each
    // time froze the browser app (the demo, 11k nodes).
    LocalPart? GetLocalPart()
    {
        IModelService modelService = modelServiceLazy.Value;
        ModelContentStamp contentStamp = modelService.ContentStamp;
        if (cachedLocalPart is { } cached && cached.Stamp == contentStamp && cached.Account == Account)
            return cached;

        if (modelService.GetCurrentModelDto() is not ModelDto model)
            return null;

        CloudSyncMark? mark = OwnMark(model.CloudSync);
        cachedLocalPart = new LocalPart(contentStamp, Account, mark, ModelFiles.Of(model, FilesOf(mark)));
        return cachedLocalPart;
    }

    sealed record LocalPart(ModelContentStamp Stamp, string Account, CloudSyncMark? Mark, ModelFiles Files);

    sealed record LocalHash(ModelContentStamp Stamp, string Hash);

    // Kept while the model's structure is (IModelService.StructureStamp): it takes a pass
    // over the whole model (80-160 ms for the demo on a server, several times that in the
    // browser), and a model the app lays out bit by bit as it is looked at would need it
    // after each of those layouts.
    string? GetCurrentModelStructureHashOrDefault()
    {
        IModelService modelService = modelServiceLazy.Value;
        ModelContentStamp structureStamp = modelService.StructureStamp;
        if (cachedStructureHash is { } cached && cached.Stamp == structureStamp)
            return cached.Hash;

        if (modelService.GetCurrentModelDto() is not ModelDto currentModelDto)
            return null;

        string hash = CloudModelSerializer.GetStructureHash(currentModelDto);
        cachedStructureHash = new LocalHash(structureStamp, hash);
        return hash;
    }

    void UpsertCloudModel(CloudModelMetadata cloudModel)
    {
        string normalizedPath = cloudModel.NormalizedPath;
        List<CloudModelMetadata> updatedCloudModels = [.. cloudModels];
        int existingIndex = updatedCloudModels.FindIndex(existingCloudModel =>
            string.Equals(existingCloudModel.NormalizedPath, normalizedPath, StringComparison.OrdinalIgnoreCase)
        );
        if (existingIndex >= 0)
            updatedCloudModels[existingIndex] = cloudModel;
        else
            updatedCloudModels.Add(cloudModel);

        cloudModels = updatedCloudModels;
    }

    void RemoveCloudModel(string modelPath)
    {
        string normalizedPath = CloudModelPath.Normalize(modelPath);
        cloudModels = cloudModels
            .Where(cloudModel =>
                !string.Equals(cloudModel.NormalizedPath, normalizedPath, StringComparison.OrdinalIgnoreCase)
            )
            .ToList();
    }

    // Finds remote metadata that matches the active local model path.
    static CloudModelMetadata? GetCurrentCloudModel(IReadOnlyList<CloudModelMetadata> cloudModels, string modelPath)
    {
        string normalizedModelPath = CloudModelPath.Normalize(modelPath);
        return cloudModels.FirstOrDefault(cloudModel =>
            string.Equals(cloudModel.NormalizedPath, normalizedModelPath, StringComparison.OrdinalIgnoreCase)
        );
    }

    // Stops listeners and disposes service-level resources.
    public void Dispose()
    {
        isDisposed = true;
        applicationEvents.UIStateChanged -= HandleUiStateChanged;
        CancelIdleRefreshLoop();
        uiStateRefreshDebouncer.Dispose();
        syncOperationLock.Dispose();
        // checkLock is left to the garbage collector: a check that waits for it may still be
        // on its way after the dispose.
    }

    static Task TaskDelayAsync(TimeSpan delay, CancellationToken cancellationToken) =>
        Task.Delay(delay, cancellationToken);
}

using Dependinator.Core.Shared;
using Dependinator.UI.Modeling.Dtos;
using Dependinator.UI.Modeling.Models;

namespace Dependinator.UI.Modeling.Sharing;

// What the user chose for a model that can be shared through its repo; kept per device (Config).
enum SharingChoice
{
    // Not chosen yet: the app indicates that the diagram is only on this device
    Undecided,

    // The repo's files are the diagram: read when they change, written with every edit
    Shared,

    // The diagram stays on this device (and in the user's cloud): nothing is read or written
    Personal,
}

enum SharingStatus
{
    // Cannot be shared here: no workspace, no git repo, or a model that is not parsed from it
    Unavailable,

    // In a repo that has no files of this model (on this branch)
    NotShared,

    // The repo's files and the model are kept the same
    Shared,

    // The user keeps this diagram to this device
    Personal,

    // The repo has files of this model, and the model has an arrangement or rules of its own
    // that differ: the user says which of the two it is to be
    TeamFilesWaiting,
}

// HasTeamFiles: the repo has files of this model (which a personal diagram does not use).
// HasOwnContent: the user arranged this model or gave it rules, so there is something to share
// (only said for a model that is not shared).
record SharingState(
    SharingStatus Status,
    string RulesName = "",
    string LayoutName = "",
    bool HasTeamFiles = false,
    bool HasOwnContent = false
)
{
    public static readonly SharingState Unavailable = new(SharingStatus.Unavailable);
}

// Keeps the open model and its files in the repo the same (docs/notes/MODEL-FILES.md): the
// files are the diagram a team shares, so what they say replaces the model's own rules and
// layout, and an edit of the user's is written to them. Each call is made by ModelService, at
// a time when no parse is changing the model.
interface IModelSharing
{
    SharingState State { get; }

    // Another model is being opened
    void Clear();

    // The user edited the model: the next sync writes the files
    void MarkEdited();

    // A refresh carried what the user set on nodes that are gone over to the new nodes they
    // were moved or renamed to (RenameGuess), the ones named, with their lines and the rules
    // about them: those are written to the files, unless the files changed too by then. A pull or a branch switch brings code and
    // files together, and what the files say about the new nodes is then the team's.
    void MarkCarried(RenameGuess.Carried carriedOver);

    // Whether an edit waits to be written to the files of a shared model
    bool IsWritePending { get; }

    // The files of a model that is not the open one, when they say what its diagram looks
    // like for this user (a source of a workspace model brings it along): the user uses the
    // repo's files for it, or has not decided and has no diagram of their own for it
    // (hasOwnModel; with one, opening that model asks first). Null when there are none or
    // they cannot be read.
    Task<ModelFiles?> ReadSharedAsync(string path, bool hasOwnModel);

    // Whether the repo has files for the model and the user has not said whether to use
    // them: the first sync then asks when the model has a diagram of its own.
    Task<bool> HasUndecidedFilesAsync(string path);

    // Reads the files and brings them and the model in line: an edit made here since the last
    // sync is written (merged with what the files got meanwhile), and what the files say that
    // the model does not is given to the model (reloadAsync loads the changed model).
    // parsedClean: said after a parse of the model, true when the model is now all of a parse
    // without errors; null when no parse ended since the last sync.
    // True when the files changed what the model is parsed from (the sources of a workspace
    // model, test projects): the model is to be parsed again.
    Task<bool> SyncAsync(string path, bool? parsedClean, Func<ModelDto, Task> reloadAsync);

    // Whether the repo's files are no longer as they were at the last sync (changed, added or
    // removed): a cheap look for a host that is not told of file changes (the web host).
    Task<bool> HaveFilesChangedAsync(string path);

    // Writes the model's rules and layout as the repo's files, over the ones that are there.
    Task<Result> ShareAsync(string path);

    Task SetChoiceAsync(string path, SharingChoice choice);

    // The nodes the shared layout file says something about and the model does not have
    // (LayoutFile.MissingIn); none for a model that is not shared.
    Task<IReadOnlyList<string>> GetMissingCodeAsync(string path);

    // Removes from the shared layout file what it says about such nodes.
    Task<Result> RemoveMissingCodeAsync(string path, IReadOnlyCollection<string> names);

    // The branch and commit of the repo the model is in; RepoHead.None for a model outside a
    // repo. An error when it could not be read: that is not "in no repo".
    Task<Result<RepoHead>> GetHeadAsync(string path);
}

[Scoped]
class ModelSharing(
    IModelFilesService modelFilesService,
    IModelMgr modelMgr,
    IModelListService modelListService,
    IConfigService configService,
    IApplicationEvents applicationEvents
) : IModelSharing
{
    // One sync at a time: each starts from what the one before left
    readonly SemaphoreSlim gate = new(1, 1);

    // The files as they were when the model and they were last brought in line, and the texts
    // the model gave right then. They differ for files that were not written by the app as they
    // are (a merge left a thing twice): such files are not applied again until either changes.
    ModelFiles? syncedFiles;
    ModelFiles? syncedModelFiles;
    string syncedPath = "";
    bool isEdited;
    RenameGuess.Carried? carried;

    // The model is all of a parse without errors, made after the files last changed outside
    // the app: only then is code that the model does not have really gone, and what the files
    // say about it can go when the user's next edit is written. A pull brings code and the
    // files' lines about it together, and until that code is parsed the lines are about nodes
    // the model does not have yet.
    bool canDropMissing;

    public SharingState State { get; private set; } = SharingState.Unavailable;

    public bool IsWritePending => isEdited && State.Status == SharingStatus.Shared;

    public void Clear()
    {
        (syncedFiles, syncedModelFiles, syncedPath, isEdited, canDropMissing) = (null, null, "", false, false);
        carried = null;
        failing = null;
        SetState(SharingState.Unavailable);
    }

    // Added to the ones of a carry that is not written yet (a write that failed)
    public void MarkCarried(RenameGuess.Carried carriedOver) =>
        carried = carried is null ? carriedOver : carried.With(carriedOver);

    public void MarkEdited()
    {
        isEdited = true;
        if (State.Status == SharingStatus.NotShared && !State.HasOwnContent)
            SetState(State with { HasOwnContent = true });
    }

    public async Task<bool> SyncAsync(string path, bool? parsedClean, Func<ModelDto, Task> reloadAsync)
    {
        if (!CanBeShared(path))
            return false;

        await gate.WaitAsync();
        try
        {
            var result = await SyncFilesAsync(path, parsedClean, reloadAsync);
            if (result is not bool isParseNeeded)
            {
                Report(path, result.Error);
                return false;
            }
            failing = null;
            return isParseNeeded;
        }
        catch (Exception e)
        {
            // In VS Code the files are read and written by the language server, where a lost
            // call throws
            Report(path, new Error(e));
            return false;
        }
        finally
        {
            gate.Release();
        }
    }

    async Task<Result<bool>> SyncFilesAsync(string path, bool? parsedClean, Func<ModelDto, Task> reloadAsync)
    {
        if (!IsOpen(path))
            return false;
        var readResult = await ReadFilesAsync(path);
        if (readResult is not Found(var found, var choice))
            return readResult.Error;
        if (!IsOpen(path))
            return false; // Another model was opened meanwhile
        if (syncedPath != path)
        {
            // What was carried is of this model (Clear resets it when another is opened): the
            // parse that carried can come before the first sync
            (syncedFiles, syncedModelFiles, syncedPath, isEdited, canDropMissing) = (null, null, path, false, false);
        }

        if (!found.IsInRepo)
        {
            SetState(SharingState.Unavailable);
            return false;
        }
        if (!found.IsShared || choice == SharingChoice.Personal)
        {
            // Nothing to keep in line. Files that come later (a pull, a branch) are new to the model
            (syncedFiles, syncedModelFiles, isEdited, canDropMissing) = (null, null, false, false);
            carried = null;
            var status = choice == SharingChoice.Personal ? SharingStatus.Personal : SharingStatus.NotShared;
            // Looked at once per model: an edit says so from then on (MarkEdited)
            var hasOwnContent =
                status == SharingStatus.NotShared
                && (
                    State.Status == SharingStatus.NotShared
                        ? State.HasOwnContent
                        : ModelFiles.Of(Capture().Model).HasContent
                );
            SetState(StateOf(found, status) with { HasOwnContent = hasOwnContent });
            return false;
        }

        var theirs = new ModelFiles(found.Rules ?? "", found.Layout ?? "");
        var (model, wasEdited) = Capture();
        // Changed outside the app: about code that may not be parsed yet. Also when this sync
        // follows a parse: the parse can have started before the files and their code came.
        var isChangedOutside = theirs != syncedFiles;
        // After a parse with errors too: this very sync can write (what the refresh carried
        // over), and code that did not compile is missing from the model
        if (isChangedOutside || parsedClean == false)
            canDropMissing = false;

        // What a refresh carried over to moved or renamed nodes is written. Not when the files
        // changed as well: they came with the code, and say what the new nodes are to look like.
        // At the first sync of a diagram the user shares, the files are new to this session
        // but not to the user: what came with the first parse (a source's own diagram in a
        // workspace model) is written where they say nothing.
        var isFirstOfShared = syncedFiles is null && choice == SharingChoice.Shared;
        var carriedOver = isChangedOutside && !isFirstOfShared ? null : carried;
        carried = null;

        if (choice != SharingChoice.Shared)
        {
            // The team's files are new to this device: a diagram the user arranged another way
            // is not replaced without a word
            if (ModelFiles.Of(model).HasContent && ModelFiles.Of(model, theirs) != theirs)
            {
                isEdited = false;
                SetState(StateOf(found, SharingStatus.TeamFilesWaiting));
                return false;
            }
            await SetConfigChoiceAsync(path, SharingChoice.Shared);
        }

        ModelFiles files;
        ModelFiles modelFiles;
        if (wasEdited && syncedFiles is not null)
        {
            // The user's edit is written. What the files got since the last sync (a pull that
            // the file watcher has not reported yet) is kept where the user changed nothing.
            modelFiles = ModelFiles.Of(model, syncedFiles, keepMissing: !canDropMissing);
            files = theirs == syncedFiles ? modelFiles : modelFiles.MergedWith(syncedFiles, theirs);
            if (files != theirs && await modelFilesService.WriteAsync(path, files.Rules, files.Layout) is Error e)
            {
                isEdited = true; // The next sync tries again
                return e;
            }
        }
        else if (carriedOver is not null && (syncedFiles is not null || isFirstOfShared))
        {
            // Only the carried nodes and lines are written as the model has them, and only the
            // ones the files say nothing about; the rules as the model has them when one of
            // them names another node now (they were as the files say before the refresh). Every other node is as the files say: a node that came
            // back in the same parse (a compile error fixed, a branch switched back to) has
            // its lines waiting there, and the model takes them below. No line about missing
            // code is dropped: this is a guess, not the user's edit.
            var said = LayoutFile.NodesIn(theirs.Layout);
            var names = carriedOver
                .Nodes.Where(n => !said.Contains(n))
                .Concat(carriedOver.Drawn)
                .ToHashSet(StringComparer.Ordinal);
            var own = model.Nodes.Where(n => names.Contains(n.Name)).ToDictionary(n => n.Name);
            var applied = theirs.ApplyTo(model);
            applied = applied with { Nodes = [.. applied.Nodes.Select(n => own.GetValueOrDefault(n.Name, n))] };
            // Notes, zones and drawn nodes that came along are no nodes of the files yet
            var all = carriedOver.Nodes.Concat(carriedOver.Drawn).ToHashSet(StringComparer.Ordinal);
            var there = applied.Nodes.Select(n => n.Name).ToHashSet(StringComparer.Ordinal);
            var linked = applied.Links.Select(l => (l.SourceName, l.TargetName)).ToHashSet();
            applied = applied with
            {
                Nodes =
                [
                    .. applied.Nodes,
                    .. model.Nodes.Where(n => n.IsManual && all.Contains(n.Name) && !there.Contains(n.Name)),
                ],
                Links =
                [
                    .. applied.Links,
                    .. model.Links.Where(l =>
                        l.IsManual
                        && all.Contains(l.SourceName)
                        && all.Contains(l.TargetName)
                        && !linked.Contains((l.SourceName, l.TargetName))
                    ),
                ],
            };
            applied = WithLinesOf(model, applied, carriedOver.Lines);
            if (carriedOver.IsRules)
            {
                applied = applied with
                {
                    Rules = model.Rules,
                    KindRules = model.KindRules,
                    DismissedRules = model.DismissedRules,
                    KindDismissedRules = model.KindDismissedRules,
                    AllowedViolations = model.AllowedViolations,
                    KindAllowedViolations = model.KindAllowedViolations,
                    AcceptedCycles = model.AcceptedCycles,
                };
            }
            else if (carriedOver.IsRulesAdded)
            {
                applied = WithRulesOf(model, applied);
            }
            files = ModelFiles.Of(applied, syncedFiles ?? theirs, keepMissing: true);
            carried = carriedOver; // Stays for the next sync when the write fails or throws
            if (files != theirs && await modelFilesService.WriteAsync(path, files.Rules, files.Layout) is Error e)
                return e;
            carried = null;
            modelFiles = ModelFiles.Of(model, files);
        }
        else
        {
            files = theirs;
            modelFiles = ModelFiles.Of(model, files);
            if (files == syncedFiles && modelFiles == syncedModelFiles)
                modelFiles = files; // Nothing changed since they were brought in line
        }

        var isParseNeeded = false;
        if (modelFiles != files)
        {
            if (!IsOpen(path))
                return false;
            if (isEdited)
            {
                // Edited again while the files were written: the model is not replaced by what
                // it was before that edit. The next sync starts over from the same files as
                // this one did, with the model as it is then.
                return false;
            }
            var applied = files.ApplyTo(model);
            await reloadAsync(applied);
            if (!IsOpen(path))
                return false;
            // An edit made during the reload stays to be written (the mark is left)
            modelFiles = ModelFiles.Of(Capture(isSyncOfEdits: false).Model, files);
            isParseNeeded = !IsParsedTheSame(model, applied);
        }

        (syncedFiles, syncedModelFiles) = (files, modelFiles);
        if (isParseNeeded)
            canDropMissing = false;
        else if (parsedClean is { } isClean && !isChangedOutside)
            canDropMissing = isClean;
        SetState(StateOf(found, SharingStatus.Shared));
        return isParseNeeded;
    }

    public async Task<bool> HaveFilesChangedAsync(string path)
    {
        // The user has yet to say what the team's files are to this model: nothing is done
        // with them until then
        if (!CanBeShared(path) || State.Status is SharingStatus.Unavailable or SharingStatus.TeamFilesWaiting)
            return false;
        if (await modelFilesService.ReadAsync(path) is not SharedModelFiles found || !IsOpen(path))
            return false;
        if (State.Status != SharingStatus.Shared)
            return found.IsShared != State.HasTeamFiles;
        return !found.IsShared || new ModelFiles(found.Rules ?? "", found.Layout ?? "") != syncedFiles;
    }

    public async Task<Result> ShareAsync(string path)
    {
        if (!CanBeShared(path))
            return new Error("This model cannot be shared through a repo.");

        await gate.WaitAsync();
        try
        {
            var readResult = await ReadFilesAsync(path);
            if (readResult is not Found(var found, _))
                return readResult.Error;
            if (!found.IsInRepo)
                return new Error("This model is not in a git repo.");

            // What the files say about code this model does not have is kept (another branch's)
            ModelFiles? theirs = found.IsShared ? new ModelFiles(found.Rules ?? "", found.Layout ?? "") : null;
            var files = ModelFiles.Of(Capture().Model, theirs);
            if (await modelFilesService.WriteAsync(path, files.Rules, files.Layout) is Error e)
                return e;
            await SetConfigChoiceAsync(path, SharingChoice.Shared);
            if (!IsOpen(path))
                return Result.Ok;

            (syncedFiles, syncedModelFiles, syncedPath) = (files, files, path);
            SetState(StateOf(found, SharingStatus.Shared) with { HasTeamFiles = true });
            return Result.Ok;
        }
        catch (Exception e)
        {
            // In VS Code a lost call to the language server throws
            return new Error("The language server could not be reached.", e);
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<ModelFiles?> ReadSharedAsync(string path, bool hasOwnModel)
    {
        if (!CanBeShared(path))
            return null;
        try
        {
            if (await ReadFilesAsync(path) is not Found(var found, var choice) || !found.IsShared)
                return null;
            bool isUsed = choice == SharingChoice.Shared || (choice == SharingChoice.Undecided && !hasOwnModel);
            return isUsed ? new ModelFiles(found.Rules ?? "", found.Layout ?? "") : null;
        }
        catch (Exception)
        {
            return null; // A lost call to the language server: the source comes without
        }
    }

    public async Task<bool> HasUndecidedFilesAsync(string path)
    {
        if (!CanBeShared(path))
            return false;
        try
        {
            return await ReadFilesAsync(path) is Found(var found, SharingChoice.Undecided) && found.IsShared;
        }
        catch (Exception)
        {
            return false;
        }
    }

    public async Task<IReadOnlyList<string>> GetMissingCodeAsync(string path)
    {
        if (!CanBeShared(path) || State.Status != SharingStatus.Shared)
            return [];
        try
        {
            if (await ReadFilesAsync(path) is not Found(var found, _) || !found.IsShared || !IsOpen(path))
                return [];
            return LayoutFile.MissingIn(found.Layout, Capture(isSyncOfEdits: false).Model);
        }
        catch (Exception)
        {
            return []; // A lost call to the language server: nothing to show
        }
    }

    public async Task<Result> RemoveMissingCodeAsync(string path, IReadOnlyCollection<string> names)
    {
        await gate.WaitAsync();
        try
        {
            if (!CanBeShared(path) || State.Status != SharingStatus.Shared)
                return new Error("This diagram is not shared in the repo.");
            var readResult = await ReadFilesAsync(path);
            if (readResult is not Found(var found, _))
                return readResult.Error;
            if (!found.IsShared || !IsOpen(path))
                return new Error("This diagram is not shared in the repo.");

            // Only the file changes: the model says nothing about nodes it does not have, so
            // the next sync finds the two in line as before
            var layout = LayoutFile.WithoutMissing(found.Layout, Capture(isSyncOfEdits: false).Model, names);
            return await modelFilesService.WriteAsync(path, found.Rules ?? "", layout);
        }
        catch (Exception e)
        {
            // In VS Code a lost call to the language server throws
            return new Error("The language server could not be reached.", e);
        }
        finally
        {
            gate.Release();
        }
    }

    // In VS Code the language server reads it: a lost call throws, and one to a server that
    // is gone never answers (the cloud sync waits for this with its locks held).
    static readonly TimeSpan HeadTimeout = TimeSpan.FromSeconds(10);

    public async Task<Result<RepoHead>> GetHeadAsync(string path)
    {
        if (!CanBeShared(path))
            return RepoHead.None;
        try
        {
            return await modelFilesService.GetHeadAsync(path).WaitAsync(HeadTimeout);
        }
        catch (Exception e)
        {
            return new Error("The repo's branch could not be read.", e);
        }
    }

    public async Task SetChoiceAsync(string path, SharingChoice choice)
    {
        await gate.WaitAsync();
        try
        {
            failing = null; // The user's own step: the sync that follows says how it went
            await SetConfigChoiceAsync(path, choice);
        }
        finally
        {
            gate.Release();
        }
    }

    // Only a model that is parsed from the files of this workspace has a place in its repo.
    bool CanBeShared(string path) =>
        modelListService.HasWorkspace && ModelPaths.IsParseable(path) && modelListService.IsLocalPath(path);

    bool IsOpen(string path) => modelMgr.ModelPath == path;

    // The model whose sync failed last and was reported, with the error: a sync runs at
    // every edit, and one message says it until a sync works again (a language server that
    // is down, a folder that cannot be written). Another error is said, and so is the same
    // one after something the user did in the sharing dialog (it must not look as if it
    // worked). The log has every try.
    (string Path, string Message)? failing;

    void Report(string path, Error error)
    {
        Log.Warn($"Failed to sync the shared files of '{path}': {error.AllMessages()}");
        if (failing == (path, error.Message))
            return;
        failing = (path, error.Message);
        applicationEvents.TriggerErrorReported(
            $"The diagram's files in the repo could not be read or written. {error.Message}"
        );
    }

    // The files' rules, allowed dependencies, accepted cycles and dismissed rules, and the
    // model's that the files do not have (what the files say about the same nodes stays).
    static ModelDto WithRulesOf(ModelDto model, ModelDto files)
    {
        var rules = Model.RulesOf(files).ToHashSet();
        var dismissed = Model.DismissedRulesOf(files).ToHashSet();
        var allowed = Model.AllowedViolationsOf(files);
        var cycles = Model.AcceptedCyclesOf(files);
        bool IsNewAllowed(AllowedViolation? a) => a is not null && !allowed.Any(a.IsSameDependency);
        return files with
        {
            Rules = [.. files.Rules, .. model.Rules.Where(r => !rules.Contains(new ArchitectureRule(r.From, r.To)))],
            KindRules =
            [
                .. files.KindRules,
                .. model.KindRules.Where(r => Model.ToRule(r) is { } rule && !rules.Contains(rule)),
            ],
            DismissedRules =
            [
                .. files.DismissedRules,
                .. model.DismissedRules.Where(r =>
                    !dismissed.Contains(DismissedRule.Of(new ArchitectureRule(r.From, r.To)))
                ),
            ],
            KindDismissedRules =
            [
                .. files.KindDismissedRules,
                .. model.KindDismissedRules.Where(r =>
                    Model.ToRule(r) is { } rule && !dismissed.Contains(DismissedRule.Of(rule))
                ),
            ],
            AllowedViolations =
            [
                .. files.AllowedViolations,
                .. model.AllowedViolations.Where(a =>
                    IsNewAllowed(new AllowedViolation(a.From, a.To, a.Source, a.Target, ""))
                ),
            ],
            KindAllowedViolations =
            [
                .. files.KindAllowedViolations,
                .. model.KindAllowedViolations.Where(a => IsNewAllowed(Model.ToAllowed(a))),
            ],
            AcceptedCycles =
            [
                .. files.AcceptedCycles,
                .. model.AcceptedCycles.Where(a =>
                    !cycles.Any(c => c.IsSameCycle(new AcceptedCycle(a.Container, a.Members, "")))
                ),
            ],
        };
    }

    record Found(SharedModelFiles Files, SharingChoice Choice);

    // The repo's files of the model and the user's choice for it.
    async Task<Result<Found>> ReadFilesAsync(string path)
    {
        var read = await modelFilesService.ReadAsync(path);
        if (read is not SharedModelFiles files)
            return read.Error;

        var config = await configService.GetAsync();
        return new Found(files, config.SharingChoices.GetValueOrDefault(path, SharingChoice.Undecided));
    }

    // The model as it is saved, and whether the user edited it since the last sync (which this
    // sync then covers).
    (ModelDto Model, bool WasEdited) Capture(bool isSyncOfEdits = true)
    {
        using var model = modelMgr.UseModel();
        var wasEdited = isEdited;
        if (isSyncOfEdits)
            isEdited = false;
        return (model.SerializeToDto(), wasEdited);
    }

    // The model as the files say (applied), with the named lines as the open model has them
    // where the files say nothing of their own about them.
    static ModelDto WithLinesOf(ModelDto model, ModelDto applied, IReadOnlyList<string> lineIds)
    {
        if (lineIds.Count == 0)
            return applied;
        var ids = lineIds.ToHashSet(StringComparer.Ordinal);
        var own = model.Lines.Where(l => ids.Contains(l.LineId)).ToDictionary(l => l.LineId);
        foreach (var line in applied.Lines.Where(l => l.Label is not null || l.IsSegmentsUserSet == true))
            own.Remove(line.LineId);
        return applied with { Lines = [.. applied.Lines.Where(l => !own.ContainsKey(l.LineId)), .. own.Values] };
    }

    // Whether two forms of the model are parsed from the same: the files also carry which
    // sources a workspace model is made of and whether test projects are in it.
    internal static bool IsParsedTheSame(ModelDto model1, ModelDto model2) =>
        model1.IncludeTestProjects == model2.IncludeTestProjects
        && model1
            .WorkspaceSources.Select(s => (s.Path, s.IsIncluded))
            .Order()
            .SequenceEqual(model2.WorkspaceSources.Select(s => (s.Path, s.IsIncluded)).Order());

    Task SetConfigChoiceAsync(string path, SharingChoice choice) =>
        configService.SetAsync(config =>
        {
            if (choice == SharingChoice.Undecided)
                config.SharingChoices.Remove(path);
            else
                config.SharingChoices[path] = choice;
        });

    static SharingState StateOf(SharedModelFiles found, SharingStatus status) =>
        new(status, found.RulesName, found.LayoutName, found.IsShared);

    void SetState(SharingState state)
    {
        if (State == state)
            return;
        State = state;
        applicationEvents.TriggerUIStateChanged();
    }
}

# Sharing a diagram through the repo

A model is two things in one saved document today: what the parser and the layout make of the
code, and what people decided (rules, an arrangement, colors, labels). The plan is to keep the
second part as two small text files in the repo, `.dependinator/<model>.rules` and
`.dependinator/<model>.layout`, so that teammates get a diagram with the code, branches each
have their own, and a rule is a one-line diff in a pull request. The first part stays a local
cache that a parse makes again.

The design with its trade-offs is https://claude.ai/artifact/Xz9ESSxw857qJ5jq4UY4xA (Dec 15
2026). Michael's decisions (Dec 15 and 16) are listed at its end; the ones that shape the code:

- The files are committed and shared by the team, in `.dependinator/` at the repo root, and are
  created by a deliberate "Share this diagram in the repo" (the app indicates and asks once).
  A user can keep a diagram personal (a setting per repo): then the same two texts live in the
  local database.
- Rules and accepted cycles are a file of their own, apart from the layout.
- Any move in a container stores that whole container, one line per container.
- Hidden and dimmed nodes are shared. The view (zoom, offset) and unfolded cards are not.
- A node move may show as a changed file at once.
- In the cloud the later edit wins (no conflict dialog), VS Code writes edits from the browser
  into the files, and on another branch it asks first. The browser app can edit rules too.
- No backward compatibility is needed.

## Phase 1 (built, Dec 16 2026): the texts

`src/Dependinator.UI/Modeling/Sharing/`: the two texts of a model and what they do to one.

- `ModelFiles.Of(modelDto, previous, keepMissing)` gives the two texts of a model, and
  `files.ApplyTo(modelDto)` gives a model the user's part of the texts in place of its own. Both
  work on the saved form (`ModelDto`), like `SourceLayout`, so they need no live model.
- `LineFile` is the format: one JSON object per line, a header line first, lines sorted by kind
  and name, names written as they are (`List<T>`). A reader skips what is no JSON object
  (conflict markers, half a line) and takes the last line for a subject, so a `merge=union`
  merge cannot break a file. A value of the wrong type is "not set", never an error. Lines of a
  kind the version does not know are kept and written back, and so are unknown properties on a
  line it knows (`KnownProperties`): an older version must not remove what a teammate's newer
  one wrote. A new property therefore goes into `KnownProperties` with the code that reads it.
- `RulesFile`: `rule`, `allow`, `cycle`, `dismissed` lines, rule kinds by the names the AI and
  the MCP tools use (`ArchitectureRule.KindNames`). Nothing is dropped for missing nodes: the
  model keeps such a rule and shows it as unresolved.
- `LayoutFile`: `option`, `source`, `in` (a container the user arranged, with the places of all
  its children), `node` (alias, colors, icon, visibility, and a drawn node's own data), `line`
  (bends and label, by its two ends) and `link` (a drawn link). Examples are at the top of each
  class and pinned in `ModelFilesTests`.

What to know before building on it:

- **A line is named by its ends, but a saved `LineDto` has only the hashed id** (and the names
  only with a label). `LineDto.Ends` carries them from `Model.SerializeToDto` in memory only
  (`[JsonIgnore]`, so the content hash of a saved model is unchanged). A `ModelDto` read from
  storage has no ends: its routed lines without a label are written only when the old text
  names them (the id is matched). Make the texts from a live model's DTO.
- **`keepMissing` decides about lines for code that is gone.** With it, what the old text says
  about nodes the model does not have is kept (an alias, a container, a child's place in a
  container, a line with a missing end). Without it they are dropped. The design: drop only when
  the file is written for an edit of the user's after a parse without errors. A parse that is
  still running (a fresh clone fills the model in batches) looks like missing code too: phase 2
  must never write with `keepMissing: false` then.
- **What `ApplyTo` does with places.** A container in the text is arranged as the text says. A
  child the text does not place keeps its place when the model had the container arranged
  already, else it loses it and the container is flagged for a layout (which places only the
  new children of an arranged container). A container the text does not have is the layout's
  again. What a node inherits from a hidden ancestor is worked out again from the text.
  A line drawn in a container that the text arranges anew loses its automatic bends (they were
  made for the old places) and is straight until it is routed again; with a DTO read from
  storage no ends are known, so then every automatic bend goes when any container is arranged
  anew. Phase 2 should route those lines (`LineRoutes`) once the model is loaded.
- Member rows are not in a container's line: their card places them (`MemberCard`), by how it
  is folded on each device.
- Places are written as whole numbers, a container's zoom with 6 decimals and its offset with
  one, so a model is not byte-identical after a round trip. It is stable from then on.
- Not in the texts: a container the user only panned or zoomed inside (that does not set
  `IsChildrenLayoutCustomized`), and a node's automatic color. Whether teammates should see the
  same automatic colors is open.
- Measured on the demo (12,865 nodes, server): 29 ms to write, 54 ms to apply. The browser app
  is about 10 times slower.

## Phase 2 (built, Dec 16 2026): the files in the repo

A model that is parsed from a workspace in a git repo can be shared. Nothing is written until
the user says so.

- **Where the files are read and written:** Core's `[Rpc] IModelFilesService`
  (`ModelFilesService`), in the language server for VS Code and in the web host itself. The
  repo root is the folder with `.git` at or above the model's folder (it can be above the
  workspace folder), the files are `.dependinator/<name>.rules` and `.layout`, and the name is
  the model's place in the repo: `App` for `App.sln` at the root (a solution's is without the
  extension, so an `.sln` and its `.slnx` share their files), `infra.main.bicep` for
  `infra/main.bicep`, `workspace` for the workspace model. Two models can still get one name
  (`infra/main.bicep` and a root `infra.main.bicep`, a root `workspace.sln` and the workspace
  model): not handled. A write is a temp file moved in place, leaves a file with the same text alone,
  and adds the folder's `.gitattributes` (`*.rules` and `*.layout`: `text eol=lf merge=union`)
  when there is none. A read gives LF line ends whatever the checkout made of them.
- **Keeping the model and the files the same:** `Modeling/Sharing/ModelSharing.cs`
  (`IModelSharing.SyncAsync`), called by `ModelService` only when no parse is changing the
  model: after opening a saved model (before the parse), after each parse
  (a branch switch changes the code and the files, and a first clone has the files before the
  model), after the cloud sync changed the model, half a second after an edit of the user's
  (`TriggerSave` marks it, the debounced `Save` starts the sync), and when the files changed.
  - No edit since the last sync: what the files say that the model does not is given to the
    model. It is reloaded from its own saved form with the texts applied (`ModelFiles.ApplyTo`,
    then `LoadCachedModelDataAsync`); the cloud sync sees the change as any other, in the
    model's texts.
  - An edit since the last sync: the model's texts are written. If the files changed too since
    the last sync (a pull the watcher has not reported yet), the three texts are merged line by
    line first (`ModelFiles.MergedWith`: this side where it changed a thing, the other side
    elsewhere), written, and given to the model.
  - `syncedFiles` and `syncedModelFiles` remember the files and the model's texts at the last
    sync. They differ for a file the app did not write as it is (a `merge=union` merge left a
    thing twice): such a file is applied once and not again until either changes, and the
    user's next edit writes it in order.
  - Lines about code the model does not have are dropped only when an edit is written and the
    model is all of a parse without errors that was made after the files last changed outside
    the app (`ModelSharing.canDropMissing`, told by `ModelService.isParsedClean` after each
    parse): a pull brings code and the lines about it together, and until that code is parsed
    the lines are about nodes the model does not have yet.
  - The files also carry what the model is parsed from (the sources of a workspace model,
    test projects). When they change that, `SyncAsync` returns true and the model is parsed
    again.
  - An edit made while a sync writes is not lost: the sync then stops before it replaces the
    model, and the next one starts over from the same files.
- **When the files changed:** in VS Code the extension watches `**/.dependinator/*.{rules,layout}`
  (and the same folder of a repo root above the workspace folders, which that pattern does not
  see) and posts `ui/modelFilesChanged` (500 ms after the last event); the web host has no watcher,
  so `SharingIndicator` asks every 2 s whether the files are as they were
  (`SyncSharedFilesIfChangedAsync`, one read and a text compare). The app's own writes come
  back the same way and say nothing new.
- **The user's choice** is per model and device (`Config.SharingChoices`): undecided, shared or
  personal. `SharingState.Status`:
  - `NotShared`: the repo has no files of the model (on this branch). Once the model has
    something to share (`HasOwnContent`), the app bar shows `SharingIndicator`, which opens
    `SharingDialog` ("Share in the Repo", "Keep It Personal", "Not Now"); the Export menu has
    "Share Diagram in the Repo …" always.
  - `Shared`: the user shared it, or the files were there and the model had nothing of its own
    (a fresh clone joins without a question).
  - `TeamFilesWaiting`: the files arrived beside a diagram the user arranged another way. The
    dialog opens by itself, once: use the team's, keep mine personal, or replace the team's
    with mine. Nothing is read or written until the user says.
  - `Personal`: nothing is read or written; the dialog (from the menu) leads back.
- A branch without the files (main, before the pull request that shares the diagram is merged)
  is `NotShared`: an edit there does not add the files. Back on the branch with the files they
  are applied again, and what was arranged meanwhile is replaced.
- **A bent line brings its container's places.** `LayoutFile.Write` writes the `in` line of a
  container that has a line the user bent, also when nobody arranged the container: a teammate
  whose layout places the nodes another way would get the bends beside them.
- **A zone's name has a random part** in a model that can be shared (`DiagramPlacement.
  RandomShortName`, "Zone 3f9a2c"; its label is the alias): on two branches the first free name
  is the same one, and after a merge the two zones would be one.

What to know:

- **GitHub's merge button does not use `merge=union`** (checked Dec 16 2026: no official
  statement, but https://github.com/orgs/community/discussions/9288 asks for it, and GitLab
  and Bitbucket have the same request open). A pull request whose branch and base both
  changed the same lines of a file shows a conflict on GitHub, although `git merge` on a
  machine resolves it. Changes to different lines merge everywhere.
- The dev host's own models are in this repo: sharing one there writes `.dependinator/` here.
  The e2e test (`ShareInRepoTests`) shares `examples/bicep/webshop.bicep` and removes its
  files. No other e2e test may open that model on its own: while the files are there it is a
  shared diagram to every test (they run two at a time).
- In a cloud session the dev host's model paths are `/workspaces/Dependinator/...` while its
  workspace folder is the real path, so a model is "not in the workspace" and cannot be
  shared: bind-mount the repo at `/workspaces/Dependinator` and start the host from there.
- Not tried in VS Code (a cloud session cannot run it): the watcher message, a branch switch,
  a merge.

Left open: see "What is left, and what Michael decided about it" at the end.

## Next

Phases 1 to 4 are built. What is left is listed at the end.

## The cloud copy (phase 3, part 1, Dec 16 2026)

The cloud keeps a model as two parts, and the app syncs them differently (how and why is in
`.claude/rules/ui.md`, "Cloud sync: a snapshot one way, rules and layout line by line"):

- **The snapshot** (`<key>.json.gz`, the whole model as before) goes one way: sent by a
  device that parses the model (VS Code, the dev host) when its structure is new, taken by a
  device that only shows it (the browser app).
- **The user's part** (`<key>.user.json`: the same two texts as the files in
  `.dependinator/`) goes both ways and is merged line by line against what both sides had at
  the last sync (`CloudSyncMark`, saved with the model). Stored only when the cloud's part is
  still the one merged with (the blob's ETag), else merged again. No conflict dialog: of two
  changes to the same thing the one synced last stays.
- API: `GET/PUT /api/models/{key}/user` (`CloudUserPart`, `CloudUserPartUpdate`,
  `CloudUserPartResult`); the list carries each model's `UserPartVersion`. Through the same
  layers as the snapshot (`CloudSyncHttpClient`, `ICloudSyncRpcService`, `ICloudSyncService`).
- With a shared diagram the two channels meet in the model: an edit from another device
  changes the model, which is an edit for the files (written in VS Code), and a teammate's
  change of the files changes the model, which the next sync sends. Both merge by line.
- Tests: `AppCloudSyncServiceTests` and `CloudSyncOfModelsTests` run two or three devices
  against one `FakeCloud`; `BlobCloudModelStoreTests` run the ETag conditions on Azurite.
- Not tried on two real devices from a cloud session: Michael checks VS Code and the browser
  app (or the iPad) on the same account.
- A cloud copy from before this change has no user's part: the first device that syncs
  reads it from the copy's snapshot. Old app versions do not read the user's part and still
  push whole documents with their conflict dialog, and this version syncs nothing with a
  service that lacks the user's part (it says so). **A preview's extension uses the
  production service, so it does not sync until the release** that brings the service.

## Branches in the cloud copy (phase 3, part 2, Dec 16 2026)

- **The stamp.** A device that parses the model reads its repo's branch and commit
  (`IModelFilesService.GetHeadAsync`: `.git/HEAD`, the branch's file or `packed-refs`, a
  worktree's `gitdir` and `commondir`; no git process) and sends them in the snapshot
  (`ModelDto.ParsedFrom`). The user's part names the branch of the code its last change was
  made of (`CloudUserPart.Branch`): the checked out branch on a parsing device, the snapshot's
  branch on a device that shows it. A rebase or a bisect is read as the branch it was started
  on; another detached head (a checked out tag or commit) has no branch, only a commit:
  edits of any branch wait there, and a part stored from there keeps its branch. The branch is part of the snapshot's hash, so the same code on another
  branch is a new snapshot for a device that shows it. A repo that keeps its refs as a
  reftable is read as no repo (no stamp, no question).
- **The browser app** says in the sync menu which branch and commit its picture is of.
- **Edits of another branch wait.** With a shared diagram an edit from the cloud is written
  to the repo's files, which belong to the checked out branch. So when the cloud's part was
  made of another branch and would change the model, VS Code takes nothing and sends nothing,
  says so once, and the sync menu explains the two ways on: switch to that branch (the edits
  are then taken by themselves) or "Take them on <this branch>". A personal diagram takes
  edits as they come: it is one diagram for all branches of the device.
- The app does not switch the branch itself, and it does not remember across a restart that
  edits were taken here (the sync mark does, once the sync that took them is through).
- **A branch switch is noticed at once in VS Code** (Dec 16): the extension watches
  `.git/HEAD` of each workspace folder and of each repo root above one (`extension.ts`,
  `watchHead`) and sends `ui/repoHeadChanged`, on which the app checks the cloud again
  without the automatic sync's pause (`IAppCloudSyncService.CheckNow`), so edits that wait
  for a branch are offered or taken when it is checked out. Before, a switch that changed
  neither code nor diagram was noticed only at the next sync. A worktree's `HEAD` is
  outside its folder and is not watched. Not tried in VS Code from a cloud session.
- Not tried on real devices from a cloud session. A part stored by an app from before the
  stamp has no branch and is taken without a question.

## Moved and renamed code, and lines about code that is gone (phase 4, Dec 16 2026)

- **The rename guess is made in the refresh, not in the files** (`Modeling/RenameGuess.cs`,
  called by `ModelService` just before `ClearNotUpdated`): that is the one moment the nodes
  that go and the nodes that are new are both known, and it works for every model, shared or
  not. A new node (`Node.AddedStamp` is this parse's stamp) is taken as a node the parse did
  not give when the two have the same short name and type and no other node of either group
  has; a container whose own name changed is taken as the old one when all its matched
  children came from there. Carried over: alias, colors, icon, hidden or dimmed, a
  container's arrangement, and a node's place when the user arranged its container and that
  is the same or the old one's match (elsewhere the layout owns the places, and a
  pass-through node has none of its own). Everything else in a renamed container is the
  node of its name in the new one, also a name that several nodes elsewhere have.
- **What names the old node follows it** (`RenamedRefs`, Dec 16): rules, dismissed rules,
  allowed dependencies and accepted cycles name the new node; a line's label goes to the
  same line of the new node (parked as a pending label when that line is not drawn yet),
  its bends only when every renamed end got its place back (bends are places). For a
  shared diagram `RenameGuess.Carried` names the nodes, the line ids and whether rules
  changed, and `ModelSharing` writes just those over what the files say. Rules follow
  only after a parse without errors: they are decisions, nothing of the old name is kept
  for them, and code that is gone may only not compile. A rename seen by a parse with
  errors (common in the middle of a change) waits in `RenamedRefs.Renames` for the next
  parse without, and is dropped when the old node is there again by then. Kept in memory
  only: a restart in between leaves the rule on the old name. A label that was
  carried is taken off the old line, so none is parked to come back, older than the
  user's later change, when the rename is undone.
- **Which nodes go is `ClearNotUpdated`'s question, not the stamp's** (review, Dec 16): a
  container the parser never names itself (an external namespace, made by
  `GetOrCreateParent`) has an old stamp at every refresh and stays while something is in
  it. `RenameGuess.Gone` asks as the removal does (old stamp, no link of this parse, all
  children gone); taken by the stamp alone, a hidden `Microsoft.Extensions.Logging` hid a
  new `Serilog.Extensions.Logging`.
- **Only within one source** (a workspace source's root, which can be shown inside another
  source, else the node at the top): two sources of a workspace model often
  have files of the same name, and one can be taken out as another is put in. Still a
  guess by name: on a branch switch of a model that is not shared, unrelated code with the
  one same name can get a node's look. A project moved to another solution is not followed.
- After a carry the lines' visibility is set again and the visibility version bumped (the
  parse did both before the carry). The children of a carried arrangement that got no
  place back lose the place the layout gave them while the parse was drawn, so the
  container places them anew instead of leaving them under another child.
- **For a shared diagram the carried nodes are written to the files**
  (`ModelSharing.MarkCarried` with their names): without that the next sync took the files,
  which say nothing of the new names, and the carried part was gone again. Only those nodes
  are written as the model has them, every other node as the files say: written like an
  edit (the whole model), the lines kept for nodes that came back in the same parse (a
  compile error fixed, a branch switched back to) were written over with nothing. Not when the files changed since the last sync: a pull or a
  branch switch brings moved code and its files together, and what the files say about the
  new nodes is the team's. So the first teammate who opens Dependinator after a rename gets
  a changed layout file to commit. A carry after a parse with errors is written with the
  lines of missing code kept (`canDropMissing` is of the parse before).
- A guess made in the text of the files was considered and dropped: applied to the text at
  every sync it has to give the same answer whatever the state of the parse, or the model
  and the files take turns replacing each other.
- **Lines about missing code** are listed in the Shared in the Repo dialog
  (`LayoutFile.MissingIn`, the nodes the layout file names and the model does not have) with
  "Remove These Lines" (`LayoutFile.WithoutMissing`, `ModelSharing.RemoveMissingCodeAsync`:
  a change of the file's text alone, the next sync finds model and file in line). The
  dialog says when the last parse had errors. The list is of when the dialog opened
  (reading it takes the files and the whole model, too much for every UI change), and the
  button removes the lines of the listed nodes only (the names are
  passed along): what went missing since, by a parse with errors or a branch switch, stays. The rules file is not touched: rules about
  missing nodes are shown and removed in the Rules panel.
- More from the reviews (Dec 16): a carried node the files already say something about is
  written as the files say (lines kept from the branch where it has that name win over the
  guess); a carry write never drops lines about missing code, whatever the parse was (a
  guess is not the user's edit); the names stay marked until the write succeeded, and a
  second carry adds to them. What the user set on a new node while the parse was drawn is
  not replaced.
- **A container with a note, zone or drawn node in it is followed too** (Dec 16). The
  refresh keeps such a container for the drawn node, so it did not count as gone.
  `RenameGuess.Gone` now ignores drawn children, and after the carry the drawn children of
  each matched old node are moved to the new one (`IStructureService.MoveNode`). They are named in
  `Carried.Drawn`: the shared files say their old container, so the carried write takes
  them from the model. From the review: only after a parse without errors (with errors
  the container stays for its drawn node as before, since a moved note does not go back
  when the code compiles again), and a match is dropped when the old container stays
  anyway, for a drawn node deeper in it that has no match to move to.
- Review finding not acted on: "Remove These Lines" drops a container's line when all its
  places are of missing nodes. That only resets an arrangement if the model's children had
  places the file did not, and then model and file were not in line before either.
- Not tried in VS Code from a cloud session.

## The workspace model and its sources' files (Dec 16 2026)

- A source that is new in a workspace model brings its own diagram along (`SourceLayout`,
  `docs/notes/WORKSPACE-MODEL.md`). When the repo has shared files for that source and the
  user did not keep its diagram personal (`ModelSharing.ReadSharedAsync`), the diagram is
  what the files say: they are applied to the source as the workspace model just parsed it
  (`SourceLayout.Parsed`), so it also works where the source's own model was never opened,
  and for code that is newer than a saved model. Without files the saved model is taken as
  before. The files are not taken: when the
  user kept that source's diagram personal, or has not decided and has a saved model of it
  (opening that model asks first); for a solution migrated to `.slnx` inside the workspace
  model (its projects keep what the user set there); and when the workspace model has
  files of its own the user has not decided about (`HasUndecidedFilesAsync`: on a fresh
  clone those are the diagram, and what the sources brought would count as an own diagram
  to ask about).
- **The source's rules come along too** (Dec 16, `SourceLayout.ApplyRules`): rules,
  dismissed rules, allowed dependencies and accepted cycles whose nodes are all inside the
  source's root. A rule about an external is not taken (Externals is the workspace
  model's own), and what the workspace model already says about the same nodes stays (a
  rule it has or has dismissed, a decision about the same cycle). Rules are only added,
  also in a shared workspace diagram's files (`Carried.IsRulesAdded`, `WithRulesOf`: a
  rename's `IsRules` replaces the files' rules by the model's, which would drop the
  team's rules at a first parse without a saved model). Other sources shown inside the
  source are left out of all of it (`SourceLayout.Own`): files that say nothing about
  them would reset them.
- By itself only when the source is new in the workspace model: later changes of the
  source's files do not flow into the workspace model, which is a diagram of its own
  (following them would replace what the user arranged there). **On request they do**:
  a source root's node menu has "Take Its Own Diagram …" beside "Show Inside"
  (`IModelService.TakeSourceDiagramAsync`, after a question, no undo). It does what a new
  source does, also for a migrated `.slnx`, and counts as the user's edit (saved, written
  to a shared workspace diagram's files). The source's files are read by the same rule
  (`ReadSharedAsync`: not when its diagram is personal, or undecided with a saved model).
- Names are the source's own: a root the workspace renamed on a name clash
  (`WorkspaceItems.Renamed`) takes its saved model, which maps the names
  (`SourceLayout.IsRootRenamed`, and `IsAbout` for files that name no node of the source).
  Without a saved model the files are applied to the names that fit (in C# all but the root).
- For a workspace diagram that is itself shared, what came along is marked like a carry
  (`SourceLayout.Brought`, `ModelSharing.MarkCarried`): written to `workspace.layout` where
  that file says nothing about those nodes, with the notes and drawn nodes that came along.
  Before, the next sync applied the files and the brought layout was gone again. Also at
  the first sync of a diagram the user shares (`isFirstOfShared`: the first parse on a
  device whose saved model is gone comes before it).

## Devices that never came to rest (Dec 17 2026)

Michael's first try on two devices after release v0.100.504500: "Updated this model with
changes from another device" on both, again and again, a slow UI, and edits that got lost.

- **Cause: a derived, device-dependent value in the user's part.** A namespace shown as its
  assembly (`PassThroughService`) had its container transform fitted at every load (the
  flags are not saved, so every load is "new"). The fit goes by Settings › Layout density,
  which is each device's own. For a container the user arranged, zoom and offset are in its
  `in` line: a compact and a balanced device each wrote its own zoom after every load, sent
  it, and made the other load the model again, for ever. A shared diagram's files got the
  same rewrite at each edit (three `in` lines changed for one alias). Now the transform of a
  container the user arranged is kept (`NormalizeChainTransforms`), whatever it is, also the
  zoom a new container starts with. It is fitted only at the end of a refresh
  (`isCodeChanged`), when the code made the namespace the only one of its assembly: its zoom
  was made for the small box it had. That fit is by the device's density too, but it happens
  once per change of the code, and the later edit wins. A zoom of 0 or less from a file is
  left out (`LayoutFile.ApplyPlaces`) and fitted.
- **The rule:** nothing that a device derives by its own settings (density, view, folding)
  may end up in the texts of `ModelFiles`, or the devices send it to each other for ever.
  `CloudSyncOfModelsTests.AssertAtRestAsync` is the check; a new derived value needs a
  case there with two devices that differ in the setting.
- How it was found, for the next time: two devices in the unit harness and in the real app
  were at rest with equal settings. The real app with this repo's shared files and an edit
  stored through the API (`SignedInUiTests` style, the user's part logged at each version)
  showed the `in` lines change by a constant factor 1.24 = 0.62 / 0.5, the compact and
  balanced coverage.
- **The browser tests' host has its own folder** (`.dependinator-e2e/`, `Build.IsTestMode`,
  gitignored): the repo's own `workspace.*` files (committed Dec 17) made the workspace
  model of the tests a shared diagram, with the "Your team shares this diagram" question
  over the page (dev's e2e was red from that commit on).
- Seen and left: a device that only shows a model says "Updated this model with changes from
  another device" at its first sync, when it takes the snapshot, though nothing changed for
  the user. In the "Your team shares this diagram" question, a workspace model whose
  sources the user only chose counts as "arranged another way".

## What is left, and what Michael decided about it (Dec 16 2026)

Michael went through the open list on Dec 16.

**Not real problems, closed: do not propose them again.**

- A note or a drawn node with the same name on two branches is one node after a merge (the
  last line wins; only zones have a random part in their name).
- A change of the files that arrives in the middle of a drag reloads the model under it.
- An edit in the first moment after a shared model is opened, before its files were read
  for the first time, is replaced by the files.
- Lines whose automatic bends were dropped when a container was arranged anew stay straight
  until they are routed again (`LineRoutes`).
- A cloud part stored by an app from before the branch stamp is taken without a question.
- The name guess on a branch switch of a diagram that is not shared.
- A rule's rename that waits for a parse without errors is lost on a restart
  (`RenamedRefs.Renames` is in memory only).

**Postponed, maybe later.**

- Two models whose files get the same name in `.dependinator/`.
- A project moved to another solution is not followed by the rename guess.

**Done on Dec 16** (each described in its section above): a failed read or write of the
files is reported once per model and error until a sync works again (`ModelSharing.Report`,
`failing`), not at every try, but again after the user's own choice in the sharing dialog; a branch switch is noticed at once in VS Code; a renamed
container with a note or zone in it is followed; a source brings its rules into the
workspace model, and its own diagram again on request.

Still open, small: "Remove These Lines" can drop a container's line when all its places
are of missing nodes; a worktree's branch switch is not watched.

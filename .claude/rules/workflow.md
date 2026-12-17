# Workflow rules and decisions

How this project is worked on, beyond CLAUDE.md. Always loaded, in local and cloud sessions alike.

## Branches, merges and releases

- **Branches** are named after the work, with the `mr/` prefix and a short kebab-case description
  (`mr/release-process`, `mr/fix-diagram-zoom`), branched from `dev`; never generated names.
- **Work on a feature branch and open a pull request into `dev`**; never commit or push to `dev` or
  `main` directly (the one exception: the `release` skill's notes commit). Do not merge the PR
  until the user says so, and link it in the report. After a merge, name the merged branch in the
  report; the user deletes branches (or GitHub deletes head branches).
- **Review before merging into `dev`.** Have the commits to be merged (`dev..<branch>`) reviewed
  in a fresh context first: the `code-review` skill on `<branch>` against `dev`, or a new session.
  Commits that fix review findings count as unreviewed until someone reviews them. Fix what holds
  up, report the findings and get the user's go-ahead before merging. One such review found 15
  issues, among them a cache bug that would have shipped.
- **Merge messages describe the change** as one summary line, then `- ` lines, for users where it
  matters. They are raw material for the release notes, not the notes themselves. The message
  goes in as the merge commit of the pull request, not through a local `git merge` into `dev`.
- **Releases only through the Release workflow, when the user asks** (the `release` skill,
  `docs/RELEASING.md`): a preview from `dev`, a release from `main`, the notes written in
  `CHANGELOG.md`'s `## [Unreleased]` beforehand. Nothing is published by a push or a merge. Never
  merge into `main` or push it by hand, and never merge `main` into `dev`; the workflow makes the
  release commits.
- **A requested release needs no confirmation** (Michael, Nov 23, 2026): when he asks for a
  "release", a "production release" or a "real release", go straight ahead as for a preview. Write
  the notes, commit them, run the workflow, and show the notes in the reply that starts the run.
  Ask only when it is unclear whether he means a preview or a release, and still never release
  without being asked.
- **Previews go to the Marketplace's pre-release track too** (decided with the user Oct 26, 2026).
  The minutes-based build number grows across previews and releases, so never introduce the
  odd/even minor convention, and never publish a version lower than one already on the
  Marketplace.
- **Whenever you are blocked or waiting on the user**, notify them: they are often not watching.
- A 401 in the Release workflow's Marketplace step means the `VSCE_PAT` secret (an Azure DevOps
  PAT, expires around July 2027) needs a new token.
- CI timing baseline (Oct 2026, before the Release workflow): a full gate took ~10.5 min.
  Per-browser e2e time varies ±30 s run to run (~3.4 s per test), so compare a range of runs, not two.

## Changes list

When a feature or larger change is done, add it to `docs/notes/CHANGES-2026.md` in the same work:
under its area section with the month or date, and in that month's line of "The year in short"
if it is headline-worthy. Skip bug fixes, package bumps and e2e flake fixes unless they change how
the project works. In 2027 start `CHANGES-2027.md` in the same format (ask the user first).

## Shell and build traps

- `pkill -f` / `pgrep -f` match their own Bash command line: a pattern that also appears elsewhere
  in the same command (say a later `dotnet run --project ./src/Dependinator.Web`) kills the
  tool's shell (exit 144) and silently skips the rest. Stop processes by pid, found by port
  (`lsof -ti tcp:5000 -sTCP:LISTEN`), in a call of their own, then build or start in the next call.
  `func start` and the `dotnet watch` host can ignore SIGTERM: `kill -9` them by pid, including
  the `Api.dll` func workers. `./scripts/watch` is a chain (script → `dotnet watch` → watch host
  → `dotnet run` → `Dependinator.Web`); a surviving watch host relaunches the app on the next
  edit, so kill every level.
- `dotnet csharpier format .` also rewrites XML files (`Directory.Packages.props` is not in its
  style): format single files, or revert the collateral XML diff.
- An incremental build can leave stale binaries (CSharpier.MsBuild touches sources; a running
  `dotnet watch` hot-reloads in process only). When a failure contradicts the source, check the
  dll's timestamp, delete the project's `obj/` and `bin/`, and rebuild.
- A debug build of the browser app (`dotnet run --project src/Dependinator.Wasm --launch-profile
  http`) validates service lifetimes at start (the Development environment): a singleton that
  takes a scoped service stops the page on its loading ring, with the error only in the browser
  console (Nov 29: the template's scoped `HttpClient`, taken by the singleton `ParserService`
  through the browser source parser). Release builds do not check. A debug build is also slow, not
  hung: the demo model takes over a minute to show (interpreted, 42 000 items).
- `./scripts/watch` restarted the app on every page load when a project's generated
  `obj/.../AssemblyInfo.cs` changed during a parse: the Roslyn parser's design-time build of this
  solution rewrote Core's `BuildTime` metadata, and dotnet watch restarts on any Compile item change.
  Core now skips AssemblyInfo in design-time builds; keep build-time-varying values out of them.
- The dev host's demo paths (`ExampleModel.WorkingSolutionPath`, the `gen-demo` output) are
  hardcoded to `/workspaces/Dependinator`, the devcontainer path. In a cloud session (repo at
  `/home/user/Dependinator`) the dev host shows "Solution file not found" and `record-demo` waits
  for a model that never comes: `mkdir -p /workspaces && ln -sfn /home/user/Dependinator
  /workspaces/Dependinator` first. The README image (`docs/images/bicep.png`; the READMEs start with the
  demo animation, `docs/images/demo.webp`, since Dec 17) can be re-shot with a Playwright script
  that searches a node and steps the wheel zoom, saving a screenshot per step to pick from (zoom
  drifts away from the pointer as containers open).
- In GitHub Codespaces a 2-core/8 GB machine is too small for `./scripts/e2e` (Nov 19): when
  available memory falls under ~1 GB the Codespaces host sends SIGTERM to processes in the
  container (seen with `strace`: `si_pid=0`, no kernel OOM kill), so the app logs "Application is
  shutting down..." mid-run and nearly every test fails with "Target crashed" or
  `ERR_CONNECTION_REFUSED`. `devcontainer.json` asks for 4 cores/16 GB (`hostRequirements`); an
  existing codespace needs "Change machine type". `/dev/shm` (64 MB) was not the cause:
  Playwright's Chromium does not use it. 4 cores/16 GB alone was not enough either (Nov 19, VS
  Code with C# Dev Kit takes ~7 GB) until the host's memory growth was fixed (the e2e rules,
  "Memory of closed circuits"): a run now peaks at ~3 GB for the app.
- To look at the VS Code webview page in a browser (Nov 29): publish the Wasm app in Release
  (`npm run prepare:wasm --prefix ./src/Dependinator.VsCodeExt`), serve the extension's `media/`
  folder statically, and load the html that `webview.ts` generates with a stub
  `acquireVsCodeApi`.
- `./scripts/watch` can die on hot reload (Roslyn `EmitHelpers.EmitDifference` exception) and
  leave Azurite/func holding ports 10000/7071. Check :5000 after edits.

## Decided or parked: don't re-propose unprompted

- UX review: parse diff and pinned containers are parked (`docs/notes/UX-REVIEW-SUMMARY.md`).
- Splitting `ModelService` / `AppCloudSyncService` was deferred as not worth the risk. If
  AppCloudSyncService is reworked anyway, extracting its refresh scheduler (with scheduler tests)
  is the sanctioned split.
- Pass-through namespaces are view-level (`Node.IsPassThrough`). Renaming nodes at parse time was
  rejected: it churns node identity and breaks references and search.
- AI help: the Claude Code route (`claude -p` on the user's subscription) is an experimental
  opt-in in Settings › AI, behind a warning, because the policy for a published extension is
  unclear. Michael is the only user for now and plans to hide it again later. Keep it out of the
  README and the tour.
- Line anchors stay centered edge midpoints; spreading them was tried and rejected.
- All children of a node open as containers at the same zoom (Nov 12, Michael). Opening each node
  by its own size on screen (Oct 14 to Nov 12) left icons beside open containers over a 3x zoom
  range, which looked odd and surprising. Not a setting: a design choice, not a preference.

## Ideas waiting for a session

- **Problems indicator, next:** phases 1-3 are done (Oct 21): `ProblemService` +
  `App/ProblemIndicator.razor` show open cycles and broken rules as warnings, and compile errors as
  errors (`ParseProblem` on `Item`, one per C# project or Bicep file, saved in
  `ModelDto.ParseProblems`). Decided with the user: errors only as a brief summary (the editor lists
  each error), no compile warnings for now (many users never fix them, so the indicator would always
  be on), rule violations counted per broken rule. Phase 3: `GetNodeProblems` counts each problem at
  its node and every ancestor, `BadgeSvg.Problem` draws the badge (View menu toggle); badges
  are baked into tiles, so `SvgService` clears the tiles when that dictionary's instance changes.
  Still open: a namespace commented in several files and links to missing targets (delegate
  `Invoke`) as problems, unresolved rules (info, list only).
- **Hidden nodes, next:** phase 1 (Oct 23) made dim/hide per node (`NodeVisibility`, the outermost
  dimmed or hidden ancestor decides for its whole subtree, View › Reveal Hidden Nodes is a
  temporary peek). Phase 2 (Oct 23): `HiddenNodesPanel` lists the user-set nodes
  (`HiddenNodeService`, cached on `Model.VisibilityVersion`), opened from `HiddenNodesIndicator` in
  the app bar; going to a hidden node turns Reveal on. Phase 3 (Oct 23): `BadgeSvg.Hidden`,
  a grey count on the top-left of the direct parent of user-hidden nodes only (decided with the
  user: not every ancestor, for now), View toggle, node menu "List Hidden Children". The badge is
  not clickable (pointer events pass through, like the problem badge). Still open: hide rules (by
  pattern), once these have been lived with.
- **Ask your model (roadmap idea 5), next:** phase 1 (Oct 29) is the Ask panel (`AskPanel.razor`,
  `AskModel.cs`) on the Claude Code route with the MCP model tools; node names in backticks become
  links (short name in the text). Phase 2 (Oct 29): the API key route, `ModelToolsAgent`'s own
  tool-use loop (Sonnet, 15 turns) over the app's MCP server as a client (`McpAgentTools`), live
  lookup lines from `IModelQueries.Asked`, the cost per answer. Phase 3 (Oct 29): follow-ups (the
  last 3 exchanges in the prompt), the `read_source` tool, `./scripts/ask-eval` (run it after a
  prompt or tool change). Phase 4 (Nov 10, Michael picked "the Ask panel is the one place"): the
  panel asks about the selected nodes (`AskContext`, chips, "with everything inside"), examples per
  context (`AskExamples`), About Node and the node menus lead into it. Phase 5 (Nov 10): an
  answer that proposes a change names it (`ModelAnswer.Change`, the schema's `change`) and gets
  "Do it with <default>" (`AiFixButton` with `Verb`, `ClaudeCodeFix` per answer, `AskChangePrompt`;
  ask-eval's `change` expectation, tried on the Claude Code route). Improve Comments stays its
  own dialog. Phase 6 (Nov 10): "Copy prompt" and, in VS Code, "Ask in Copilot Chat" in the panel's
  provider menu give the question to an AI outside the panel, which uses the MCP server itself
  (`AskModelPrompt.BuildForOtherAi`); its answer is not brought back into the panel. Still open: tool results carried across
  follow-ups, more eval cases from real questions. No paste-the-answer-back route (decided with the user:
  multi-turn tools).
- **Copilot provider (roadmap idea 10), next:** phase 1 (Nov 2) asks a VS Code language model
  (`vscode.lm`, `IVsCodeModelService`, `AiSource.Copilot`) for answers; the user tried it (works
  in his normal VS Code; a debug VS Code had Copilot disabled). Phase 2 (Nov 2): the model tools
  (Ask panel, Suggest rules), the tool loop in C# in the LSP (`VsCodeToolsAgent` over
  `McpAgentTools`), the extension making one `sendRequest` per turn. Phase 3 (Nov 2): editing
  code by handing the fix prompt to Copilot Chat in agent mode ("Fix with Copilot",
  `OpenAgentChatAsync`, `workbench.action.chat.open` with `mode: "agent"`; it edits with its own
  tools and Keep/Undo review, no changed-files report back, the file watcher re-parses). Chat uses
  its own model picker, not Settings › AI's. Still open, only if the hand-off feels too
  disconnected: our own workspace-limited edit tools (read file, replace text) applied as VS Code
  `WorkspaceEdit`s. Cannot be tried in a cloud session (no Copilot login): the user checks it in
  VS Code.
- **Codebase tour (roadmap idea 9), next:** phase 1 (Nov 3) is Help › Tour This Codebase
  (`CodebaseTour.cs`: `TourPrompt`, `TourService`; `TourPanel`, `TourCallout`), all providers, the
  tour played over the diagram, not saved. Phase 2: save the tour with the model (stops by node
  name, so it survives a refresh and travels with cloud sync; plays in the browser app without AI),
  edit it (remove, reorder, edit text, "Add to tour" from the node menu). Phase 3: topic tours
  ("how does cloud sync work"), "Play as tour" from an Ask answer, `ask-eval` cases.
- **Rules and cycles, next** (design doc https://claude.ai/artifact/MmaLqut6aKQvpEoRJxvGYi,
  Nov 4): phase 1 is suggestion memory and rule reasons (`DismissedRule`, `ArchitectureRule.Reason`),
  phase 2 Fix later for rule violations (`AllowedViolation.IsToFix`, `RuleReport.ToFix`), phase 3
  rule kinds (`RuleKind`: `OnlyMayUse`, `Layers`, then `Independent` and `NoCycles`, which reuses
  `CycleService.Compute`; `RuleService.IsBreaking`), then `SiblingsIndependent` ("the parts of
  X are independent"). Suggest rules proposes and checks every kind (`SuggestedRule.Kind/Nodes`,
  answer `{kind, nodes, why}`), dismissals cover every kind (`KindDismissedRules`), and the MCP
  `check_rule` takes a kind. Name-pattern rules ("*.Tests may use anything") were postponed by
  Michael (Nov 4). Cycles stay their own always-on detector; only the decisions are shared.
- **Workspace model, next** (`docs/notes/WORKSPACE-MODEL.md`, design doc
  https://claude.ai/artifact/6f9JbUbR7w2yT13DngeXdu): phase 1 (Nov 13) is the model of the whole
  workspace beside the per-source models, the sources dialog and the combined parse. Phase 2
  (Nov 13): a refresh parses only the sources whose kind of file changed, and VS Code notices
  a new or removed source without a restart (cannot be tried in a cloud session: Michael
  checks it in VS Code). Phase 3 (Nov 13): a source new in the workspace model brings the
  layout of its own model (`SourceLayout`). Phase 4 (Nov 13): a workspace never opened before
  starts on it in VS Code (Michael's choice). Nesting (Nov 15, Michael picked "A now, then B"
  from https://claude.ai/artifact/TjJ7nqiLUDeiHgd7f9L4v2): a source is shown inside the source
  whose folder holds it, in the deepest project (`SourceNesting`, PR #243), and phase 2: the
  user's own choice per source ("Shown in" in the sources dialog, "Show Inside" on a source's
  root, starting on Automatic). Moving nodes inside a source by hand was ruled out: the parser
  owns that tree.
  Then the Go parser (the TypeScript helper approach, `go/packages`).
- **Sharing a diagram through the repo, next** (`docs/notes/MODEL-FILES.md`, design doc
  https://claude.ai/artifact/Xz9ESSxw857qJ5jq4UY4xA, Michael's decisions Dec 15 and 16): phase 1
  (Dec 16) is the user's part of a model as two texts (`Modeling/Sharing/`: `ModelFiles`,
  `RulesFile`, `LayoutFile`). Phase 2 (Dec 16): the files in `.dependinator/` (`ModelSharing`,
  Core's `IModelFilesService`, `SharingDialog`, `SharingIndicator`), shared by a deliberate
  "Share in the Repo", personal per model, a question when the team's files arrive beside an
  own diagram. Cannot be tried in a cloud session: Michael checks VS Code, two branches and a
  merge. Left open is listed in the note. Phase 3, part 1 (Dec 16): the cloud keeps a parsed
  snapshot (one way) and the user's part (rules and layout, merged line by line, no conflict
  dialog; the ui rules, "Cloud sync"). Part 2 (Dec 16): a snapshot and the edits name their
  branch, the browser app shows which branch and commit its picture is of, and VS Code holds
  back edits made on another branch until the user takes them (only for a diagram shared in
  the repo; cannot be tried in a cloud session). Phase 4 (Dec 16): a refresh carries the
  user's part of a node over to the node its code was moved or renamed to (`RenameGuess`,
  for every model), and the sharing dialog lists and removes the layout file's lines about
  code that is gone; rules and the labels and bends of lines follow a renamed node too
  (`RenamedRefs`), and a source new in a workspace model brings what its shared files say
  (`SourceLayout.Parsed`), with its rules, and its own diagram again on request (the source
  root's "Take Its Own Diagram …"). Michael closed or postponed the rest of the open list
  (Dec 16, the note's last section: do not re-propose the closed ones). Decided: one line per arranged container, hidden nodes shared, rules
  in a file of their own, no backward compatibility.
- **AI bulk review** of all or selected open cycles, each answer still signed off by the user.
  Settle first: a cost and time estimate (cents and up to a minute per cycle, ~2 at a time), the
  sign-off UX (verdict badges, a "Next" button), the paste route, cancellation.
- **Passkeys** (branch `mr/passkey`, unmerged, still on the old `Try()` pattern): a Clerk
  Dashboard toggle plus a "Manage Account" menu item; production needs a paid Clerk plan;
  domain-bound, so the item is hidden in the VS Code host.
- **Google/Apple sign-in:** a dashboard toggle on the Clerk development instance
  (`renewed-hen-98`), which production still uses. A Clerk production instance needs its own
  OAuth clients, DNS on dependinator.com, and the VS Code loopback sign-in page hosted on
  dependinator.com. Cloud storage is keyed by a hash of the email claim, so models survive a
  sign-in method switch.

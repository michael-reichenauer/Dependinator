---
paths:
  - "tests/Dependinator.E2E.Tests/**"
  - "scripts/e2e"
---

# e2e tests: rules learned from failures

Read together with `tests/Dependinator.E2E.Tests/README.md` (parallelism cap, verify-and-retry
page objects). Each rule below comes from a real CI or local failure.

## Before re-running or debugging

- Tests never reach the internet: `E2ETestBase` routes Clerk and Google Fonts away and gives each
  context a signed-out Clerk stub (they cost 1-3 s of every page load, and a Clerk CDN hiccup or
  Cloudflare check failed unrelated tests at once). A test that needs a real third-party script
  must route it back in itself. Without `-s`, `./scripts/e2e` runs the app with cloud sync off.
- The first test warms the app up (one load, 2 min allowed): the first load after start took over
  30 s on one core and failed the first tests of a run on their app-ready wait.
- A different test failing each run with no code change: suspect parallelism or machine load
  (`maxParallelThreads` is 2 because the default gave ~50% failing runs). Re-measure the baseline
  in the same session before bisecting app commits; before raising the cap, run the suite a
  dozen times and count failures. Not the cause of flakes: the app's memory (about 3 GB RSS at
  the peak of a run since Nov 19; see "Memory of closed circuits" below).
- To provoke load flakes, run the suite pinned to one core (`taskset -c 0 ./scripts/e2e -t`), with
  the same tracing setting as the runs you compare: tracing (`-t`) doubles the one-core
  suite time (about 22 min against 11) and is itself load. That is why CI runs `-r` (untraced, then
  only the failed tests again with tracing, Oct 23): a CI trace of a flake shows its passing
  re-run, so reproduce a flake traced and pinned locally. A clean two-core run proves little.
- A timeout at ~15 s is a real render stall (`E2ETestBase` sets the Expect timeout to 15 s because
  the 5 s default flaked on slow runners): read the trace (`E2E_TRACE=1`, `./scripts/trace`; CI
  uploads `playwright-traces-<browser>`) instead of re-running.
- `LineDimTests` failed once in a full run and passed 3/3 alone: rerun a suspect class alone first
  (`E2E=1 BROWSER=chromium dotnet test tests/Dependinator.E2E.Tests --no-build --filter
  "FullyQualifiedName~LineDimTests"` against an app started with `DEPENDINATOR_E2E=1`; keep the
  default base URL `http://127.0.0.1:5000`, since `localhost` can resolve to ::1, where nothing
  listens); investigate if it fails alone.
- A very slow but green firefox/webkit run is a Blazor circuit reconnecting (unfixed; the 5 min
  `JSInteropDefaultCallTimeout` in the Web `Program.cs` is a suspect, set in Feb 2026 to make
  loading large cached models more reliable).
- Fixed flakes whose return means the fix fell short. Read the trace; don't just re-run:
  - menu-open timeouts despite the `AppPage` retries;
  - truncated note text (the Blazor echo window exceeds `FillReliablyAsync`'s 250 ms);
  - a search that finds nothing (one of the parse-wait layers regressed);
  - Settings submenu checks;
  - WebKit line clicks that select nothing (`SelectLineAsync` timing out on the line toolbar):
    the hover rule restyles a hit target again (see the Lines rules in `ui.md`).

## Memory of closed circuits (Nov 19 2026)

The host once grew ~1.4 GB a minute to over 7 GB, and a 16 GB codespace (VS Code takes ~7 GB)
stopped it mid-run: everything after failed with `ERR_CONNECTION_REFUSED`. Two causes, both fixed:
- Closing a Playwright context fires no `pagehide`, so Blazor got no disconnect beacon and kept
  each test's circuit, with its full model, for the 3-minute disconnected-circuit retention:
  `E2ETestBase.LeavePageAsync` goes to `about:blank` before the context closes.
- A disposed circuit stays alive while any timer on its renderer is pending. Each
  `IJSStreamReference` (every IndexedDB read, `Database.GetDatabaseValueAsync`) leaves
  ASP.NET Core's `RemoteJSDataStream.ThrowOnTimeout`, an uncancellable
  `Task.Delay(JSInteropDefaultCallTimeout)`, 5 minutes in the web host. `ModelMgr.Dispose` clears
  the model, so what stays is a small shell. Passing a token to JS calls does not help (it is a
  framework delay) and drops `JSRuntime`'s default timeout.

To look again: `dotnet-gcdump` (counts per type after a full GC), `dotnet-dump` with `gcroot`
and `dumpheap -live`. .NET 11 runtime-async continuations hide paths from `gcroot` (it often
says "0 roots" for live objects) and from `dumpasync`; a `RuntimeAsyncTaskContinuation`'s raw
fields (`dp <addr>`, then `dumpobj` each pointer) show what the method captured.

## Driving the app

- Verify every gesture through the `AppPage` helpers; ask what UI change proves an action
  landed, and wait for it.
- Never act on state you have not seen. Blazor Server applies state on the server, so an Escape or
  drag sent right after a click races mode arming or a navigation's landing: use
  `App.CancelModeAsync()`, `App.DeselectAsync()`, and `Expect(App.ModeBanner).ToBeVisibleAsync()`
  before dragging an armed area.
- A go to enables Back (`RecordJump`) before its flight has moved the view (it measures the
  canvas first), and Back or Forward pressed from the very view it returns to records nothing
  for the other direction. A test that goes back right after a jump must first see the view
  leave the start view (`ViewHistoryTests.WaitForNodeWidthToLeaveAsync`): WebKit under load
  lost that race twice in a row in a release run (Nov 20 2026).
- The app ignores canvas shortcuts while a dialog or menu popover is open, including the fade-out
  after a menu click. `AppPage.OpenSearchViaHotkeyAsync` waits for `KeyboardOwners` to be empty
  and retries; any shortcut sent after a menu or dialog needs the same wait.
- A keystroke to a MudBlazor dialog that is still animating in is lost: `SearchDialog.CloseAsync`
  presses Escape until the field is hidden. Put verify-and-retry in page objects, not sleeps in
  tests.
- A click on a submenu item that opens something goes through
  `AppPage.ClickSubMenuItemUntilVisibleAsync(parent, item, expected)`, which opens the submenu
  anew per attempt. `OpenSubMenuItemAsync` then `ClickUntilVisibleAsync` failed in CI (Dec 16
  2026, "Choose Sources" right after a parse the step before had started): the menu closed
  under the click, the detached item timed the click out, and that helper never reopens.
- The first Escape after a submenu opens is always lost (all browsers), so `CloseMenuAsync` costs
  5 s while a submenu is open. Never hover a nested submenu item with a bare `HoverAsync`: use the
  three-argument `OpenSubMenuItemAsync(parent, child, item)`. Check a submenu item's state with
  `ExpectSubMenuItemCheckedAsync` (reopens per attempt); never re-click a toggle to retry it.
  Click a checkbox-style item with `ToggleSubMenuItemAsync`: it lets the clicked menu close before
  reading the state back. Reopening right after the click found the fading popover's item, then
  polled it after it vanished under a closed menu (ThemeTests and LineDimTests, Oct 23 2026).
  The same holds for any menu click followed by another menu open (an Undo, then Edit again):
  wait for the menu to be gone first (`Expect(App.MenuItem("menu-search")).ToBeHiddenAsync()`;
  LineLabelsTests waited 30 s to click a detached item, Nov 23 2026).
- Blazor Server drops a click or key press whose element re-renders before the server handles
  it, and Playwright reports it as done. After a step that re-renders its surroundings (a panel
  loading its AI providers, a radio that adds a field, a dialog closing), use
  `App.ClickUntilVisibleAsync`, `App.ClickUntilGoneAsync` or `App.PressUntilVisibleAsync`, and
  wait for the re-render first when there is something to see (Ask, Tour and PNG export flakes,
  Nov 2026).
- A retry must not press Escape with no menu or dialog open: the canvas takes it and clears the
  selection, and every further attempt waits for a node toolbar that is gone
  (`ResetPopoversAsync` checks `KeyboardOwners`). A navigation no longer selects its node (since
  Nov 13 it marks it with corner brackets, `App.NodeHighlight`): `App.NavigateToNodeAsync` waits
  for the brackets and then selects the node with a click, and
  `NavigateToNodeWithoutSelectingAsync` only waits. When a navigation still selected, a test's own
  selection was replaced a moment later. Together these were a third of the CI flakes of Oct
  28-Nov 11 2026 (HiddenNodesTests).
- Read a canvas element's place with `App.WaitForStableBoxAsync(locator, what)`, never
  `(await x.BoundingBoxAsync())!`: a read during a re-render (its tile being replaced) returns
  null, and the `!` turned it into a NullReferenceException (TooltipTests on Firefox in two
  releases, LineLabelTests on Chromium, Nov 11-16 2026).
- `App.SelectLineAsync` waits for the line toolbar, which proves nothing when a line is selected
  already: going from line to line, wait for the clicked line's selection overlay
  (`polyline[stroke-dasharray='3,50']` beside its hit target, found by the line's `data-name`;
  `LineStubTests.SelectShownLineAsync`). An Escape sent while the click was still measured
  stepped back to the stub first, then the click selected the line again (Nov 13 2026).
- CI writes the failed tests and their messages to the run's summary page
  (`scripts/test-summary`), e2e ones with "passed on the re-run (flaky)". Job logs download in a
  cloud session with `gh api repos/<owner>/<repo>/actions/jobs/<id>/logs`.
- Before a reload that must find an edit, `App.WaitForSavedAsync()` (the app's
  `data-save-pending` mark), never a sleep: a model write took 2 s on a loaded one-core runner.
  Pan, zoom and resize save only the small view record (`<model path>.view`), not the model.
- Fill inputs with `AppPage.FillReliablyAsync` (a Blazor echo can overwrite a fill). Open search
  only once the model has rendered (`WaitForModelRenderedAsync`), and wait for
  `search.SelectedItem` before pressing Enter (Enter on an empty result list does nothing).
- Press keys on the element (`search.Field.PressAsync("Enter")`), not through `Page.Keyboard`: a
  global keystroke is lost when the field momentarily loses focus.
- A node's label class depends on how it renders (`text.iconName`, `text.nodeName`,
  `text.memberName`, zones `text.zoneName`): label locators match all of them
  (`NodeLabelSelector`). Container-only assertions call `WaitForContainerNodeAsync` first, since
  the zoom decides whether a node draws as container or icon.
- Clicks resolve through `event.target.id`: a click inside a container selects the child under it,
  and a node's icon or name carries no id. `SelectContainerNodeAsync` tries points in the header
  strip.
- At the initial view only `Demo.sln` is selectable, so `SelectContainerNodeAsync("Demo.UI")`
  fails. Navigate in first: `App.NavigateToNodeAsync(AppPage.InsideMain)`, then
  `WaitForContainerNodeAsync("Main")`, then `SelectContainerNodeAsync("Demo.UI.Main")`.
- Navigate by exact full name (`App.NavigateToNodeAsync`, `SearchDialog.ResultByFullName`), never
  by a short fuzzy query: its ranking lands unpredictably (even "Demo.UI.Main" lists the member
  `OnInitialized()` above the class, a known unfixed wart).
- Edit mode is off by default: tests that edit call `App.EnableEditModeAsync()`. Nested Bicep
  nodes are addressed by long name (`App.Node("rgPlatform.networking")`); the test host reopens
  the C# demo on reload, so Bicep persistence tests reopen it (`App.OpenOtherModelAsync`).
- The test host has a workspace, like VS Code: its Models menu lists only the workspace's models
  (the demo `Demo.sln` standing in for the working solution, then the repository's solution and
  Bicep files). A demo, design or cloud model is opened with `App.OpenOtherModelAsync(name)`
  (the Models dialog), and while it is open the breadcrumb bar is up without a selection (the
  back button and the model with its kind), so `Expect(breadcrumb).ToBeHiddenAsync()` only
  holds on a workspace model.
- The Models menu's first section is the model of the whole workspace (`menu-workspace-model`
  under the header "Whole workspace", with `menu-choose-sources` below it while it is open;
  the other models are `menu-model-item` under "Single sources"; `WholeWorkspaceModelTests`).
  Opening it for the first time shows the sources dialog and then parses for real: a test
  ticks only the small sources (`main.bicep`, the `shop` sample), never the solution, which
  takes most of a minute.

## Browsers

Every push, a push to `dev` included, runs chromium only and without sync. All three browsers
plus sync run only in the Release workflow's gate, so a browser-specific bug first surfaces
when a preview or release is made. Run touched tests with `-b firefox` and `-b webkit` before
trusting a chromium-only run for a release.

- Clipboard: `GrantPermissionsAsync(["clipboard-read", "clipboard-write"])` throws on firefox and
  webkit. Guard on `BROWSER`, or stub `navigator.clipboard` with `Page.AddInitScriptAsync`.
- WebKit keeps a stale `:hover` after a re-render: click hover-revealed buttons with
  `AppPage.ClickRowHoverButtonAsync(row, testId)`.
- WebKit misreports the box of a standalone canvas `<text>` (offset by its own x/y): click through
  the `g.hoverable` group box (`App.Node(label)`), never a text box; a line label through its
  `rect.line-label-hit` (the slide test pressed the empty canvas there, Nov 13).
- The canvas draws a line in every tile it crosses, so a selected line's handles can be in the
  page several times: count them by id and press one that `elementFromPoint` reaches
  (`LineBendTests.HandlesAsync`).

## State shared between parallel tests

One `Dependinator.Web` process serves both parallel test classes, so statics are shared by all
circuits, and a parallel test's page load resets a static toggle mid-test. Per-user settings live
in scoped services (`IViewOptions`, `IPointerEventService`); `DColors.IsDark` and
`NodeLayout.SetDensity` are still static. Theme tests assert per-circuit signals (html
`data-theme`) and restore Light. A test that sets such a static (the layout density test)
goes in `[Collection(ProcessWideStateCollection.Name)]`, which runs alone after the parallel
tests: run in parallel it flaked both ways (Nov 2026), its dialog read Balanced after another
page load, and other tests laid out the demo Spacious and missed their container clicks. Close menus with `App.CloseMenuAsync()` before wheel gestures (an
open menu overlay swallows them).

## Demo-model facts the tests rely on

`src/Dependinator.Wasm/wwwroot/demo.model` (the solution parsed, "Dependinator" renamed "Demo"):
- `AppPage.InsideMain` = `Demo.UI.Main.OnInitialized()`, and Main's `DemoTheme` member
  (shift-click test).
- `Demo.UI.Main` reaches `Demo.Core.Shared.ModelPaths` in 3 hops (Main → Canvas → AppBar →
  ModelPaths) with no direct Core dependency; Main has lines to Externals/MudBlazor.
- At the InsideMain view: `Demo.UI.Main→Demo.UI.Shared (7)` (2.4 px while Main is selected) and
  `Demo.UI.Main→Demo.UI.Diagrams (1)` (stays 1 px).
- `Demo.Core.CloudSync` has a stub on each side (used from Demo.Lsp, Demo.Web and Demo.UI; uses
  types of `Shared`), and its line back to `Utils` runs under its incoming stub. `Demo.Core.Parsing`
  has only the incoming one. A selected stub's lines lie over it: the three into CloudSync cover
  its incoming stub from end to end (Utils is level with it on the left since the Dec 16
  regeneration), so the test that rests on a selected stub uses the outgoing one (one line).
- `Demo.UI (dll)→Shared (dll)` has a bend, and the selected line's toolbar lies over its first
  tenth: a wheel there does not zoom, so the line end tag test zooms right at the source end.
- Framed by a go to, `Demo.Core.Utils`'s incoming stub draws 9 lines, one per other assembly
  (`Demo.UI (dll)→Demo.Core.Utils (553)`): they are all out of view (one line per far container).
- Cycles are picked by name, never `.First`: the `Result ↔ Result<T>` pair is the accept case in
  test mode, a "TaskExtensions" cycle the break case.

After `./scripts/gen-demo csharp` run the full e2e suite (a regeneration once broke nine tests);
regenerating the Bicep demo is safe. A change that only adds a property to a few items can be
patched into the existing gzipped JSON instead (the language icon on the root, Nov 15 2026): a
regeneration then picked up that day's code changes, and the shifted lines broke
`LineToolbarTests` and `LineStubTests`.

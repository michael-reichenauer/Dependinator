# Change Log

What changed for the people who use Dependinator, in each release, newest first. A release includes
the previews before it. Releases with nothing users notice are left out.

**Unreleased** lists what is not yet in an official release: changes already out in a preview
(pre-release) and changes still waiting for the next preview. They move under a version heading
with the next official release.

## [Unreleased]

## [v0.102.527409] - 2027-01-02

### Improved

- The packages Dependinator is built on are up to date, among them one in the VS Code extension with fixes for moderate-severity security advisories

## [v0.101.507339] - 2026-12-19

### Fixed

- Cloud sync between two devices with different **Layout density** settings no longer reloads the model again and again ("Updated this model with changes from another device" on both devices, a slow app and edits that got lost); a diagram shared in the repo no longer gets its layout file rewritten by it

## [v0.100.504500] - 2026-12-17

### New

- **Share Diagram in the Repo …** keeps a diagram's layout and rules as two text files in `.dependinator/` at the repo root, so a team shares one diagram through git: the files are written with every edit and read again after a pull or a branch switch, they are made to merge without conflicts, and a diagram can be kept personal instead
- Code that is moved or renamed now keeps its look after a refresh: the alias, colors, icon, hidden or dimmed state and arrangement go to the node the code is now, and rules, allowed dependencies, accepted cycles, line labels, bends, notes and zones follow it
- **Take Its Own Diagram …** in the node menu of a source in the model of the whole workspace arranges that source as in its own model again; a source that is new there also brings the rules about its own code, and its diagram as shared in the repo

### Changed

- Cloud sync no longer asks about conflicts: rules and layout edited on two devices are merged, and the parsed code comes from the device that parses it (VS Code), which the browser app shows with the branch and commit it is of in the sync menu
- With a diagram shared in the repo, edits made on another device for another branch wait in VS Code until that branch is checked out, or until **Take them here** in the sync menu

## [v0.99.494598] - 2026-12-10

### New

- **This AI can change the code** in **Settings › AI** makes Your AI chat count as an AI that changes code, such as a Claude Code project: as the default it is the button of the fix actions, "Do it" under an answer and **Improve comments**, which copy their prompt for it

### Improved

- The "used by", "uses" and "contains" chips in a node's hover card can now be clicked to show what uses it, what it uses or its children; the card stays while the pointer moves to it, and the card of a long press on a touch screen has the same chips to tap
- A line's hover card now has "source" and "target" chips that go to that end of the line, and a stub's card a "show lines" chip and the places it lists as names to click; these cards stay while the pointer moves to them, and the card of a long press has the same chips and names to tap
- The node and line toolbars, the context menus and the Dependencies explorer now say **Show used by** and **Show uses** instead of "Show references" and "Show dependencies", the same words as the hover card, which lists "used by" before "uses"
- **Improve comments** now has a third scope, the node and its children, between the node alone and everything inside it at all levels
- The namespace icon now shows four small squares between its braces, so it is easier to tell from a type

## [v0.98.490079] - 2026-12-07

### Improved

- The packages Dependinator is built on are up to date, among them one in the VS Code extension with a fix for a low-severity security advisory

## [v0.97.485788] - 2026-12-04

### New

- On a touch screen such as an iPad, a finger held on a node, a line or the canvas opens its context menu, with the hover card of the node or line beside it; dragging the held finger away closes the menu and moves the node or pans as before

### Improved

- A line's hover card now sums up its links, grouped by where they start and end with the largest group first, where it named only the first three; a line of a few links still lists them
- A stub's hover card now lists where its lines come from or go to, with counts, and says that a click shows these lines

### Fixed

- The Dependinator view in VS Code shows no black circle while it starts: its loading ring appears only when the start takes a while, and follows the dark theme

## [v0.96.471272] - 2026-11-24

### Improved

- The "packages are not installed" problem of a TypeScript or JavaScript project now says to run `npm install` and in which folder, and mentions a bundler alias only when a missing package is not one a `package.json` asks for

### Fixed

- The editor toolbar button that opens Dependinator is visible in VS Code in a browser (a GitHub codespace), where it was there but empty
- **Sync Conflict** shows only when the model was edited on both devices, where it showed at nearly every open of a synced model: without edits here the newer cloud copy is taken, whatever a refresh or the automatic layout changed
- A model taken from the cloud keeps this device's zoom and position, and never lands on another model that was opened meanwhile
- A model deleted on this device only (**Local Only** in the delete dialog) takes the cloud copy when it is opened again

## [v0.95.465607] - 2026-11-20

### Fixed

- The VS Code extension works in a GitHub codespace opened in the browser: its language server starts, where the diagram showed "Language server unavailable", **Dependinator: Connect Claude Code** works, and the cloud sync sign-in finishes

## [v0.94.464480] - 2026-11-19

### New

- **Suggest Line Labels …** asks an AI for the labels of up to 40 lines without one in a single question, so they share a style: in the Edit menu and the canvas menu for the whole model, and in a container's menu for the lines inside it (edit mode). The answer is a list to tick, and the ticked labels are added as one undo step, with their descriptions too when asked for; it works with any AI provider, or an AI chat with the answer pasted back, for C# models as well as Bicep
- **Open prompts in** in **Settings › AI**: the page that the Open button beside a copied prompt goes to, such as a Claude Code project, instead of a new chat on claude.ai; every copied prompt now has that button, the fix prompts, **Improve comments**, About Node and the Ask panel's prompts too

### Improved

- Copied change prompts fit the AI they go to: for an AI chat, the fix, "Do it" and **Improve comments** prompts carry the code and ask for the edits back to paste in; for a coding agent (**This AI can read the code** in **Settings › AI**, on by itself for a claude.ai/code address), they say where the paths start and ask it to make the change on a branch and open a pull request
- VS Code stays signed in to cloud sync for a year after signing in (was 180 days)

## [v0.93.463127] - 2026-11-18

### New

- The root of each solution, Bicep deployment and script project shows a tile in its language's color with its letters (C#, TS, JS, Bicep), also offered in a new Languages group of the icon picker; a Bicep deployment's root shows the Bicep tile instead of its target scope's Azure icon, unless the file or the user picked another icon
- Alignment guides while dragging nodes in edit mode: a dragged node snaps to the edges and centres of nearby nodes beside it, a thin teal line shows the alignment, and the aligned position is kept on drop instead of snapping to the grid

### Improved

- TypeScript and JavaScript declarations and members are described by the `//` lines or `/* */` block directly above them too, not only by JSDoc, as C# comments are read; tool directives (eslint, `@ts-`, `#region`) and license headers are left out, and `-> Target: text` comment lines describe dependency lines; a removed comment clears its description on the next refresh
- The icon dialog's Default row shows the icon the parser gives the node
- Line labels find a free spot on their line by themselves, the first one from the middle outwards that is clear of nodes, the names under icons and other labels; a label dragged by hand stays where it was put, and **Place automatically** in the label dialog (was **To the middle**) gives it back to the placement
- In VS Code, Settings has a VS Code section with **Follow the active editor**, **Refresh the diagram when source files change** and the refresh delay; they are VS Code's own settings, so a change in either place shows in the other
- C# diagrams no longer show code a source generator wrote, such as the helper types behind `[GeneratedRegex]` and the Azure Functions worker's executor; your own partial classes that a generator completes, Razor components and checked-in generated code stay, and a use of a generated member links to its type

### Fixed

- Icon colors are no longer offered for icons that keep their own colors, such as language tiles and cloud icons, where a picked color was ignored

## [v0.92.459054] - 2026-11-15

### New

- TypeScript and JavaScript projects open as models: a project (a `tsconfig.json`, a `jsconfig.json`, or a `package.json` for plain JavaScript) is found in the workspace and listed by its folder name, like solutions and Bicep deployments. It is drawn as folders and files with their classes, interfaces, enums and types, and each file's functions and variables as rows on its card; lines follow what the TypeScript compiler resolves, through imports, path aliases and re-exports to the member that is used, and to the packages under Externals
- A monorepo's solution-style `tsconfig.json` is one model of all the projects it references
- In VS Code a TypeScript or JavaScript project needs nothing installed, and its diagram refreshes when a script file is saved; test files are left out unless **Settings › Include test files** is on
- One model for the whole workspace: with two or more solutions, Bicep deployments or script projects in the workspace, the Models menu offers a model of them all, side by side with one Externals. The first time it opens, "What is in this model?" picks the sources (all but those in test, sample and example folders), and **Choose Sources …** in the menu and in Settings changes them later; a source that cannot be parsed is a problem in the problem indicator
- A source that comes into the workspace model brings what was done in its own model: node places, display names, colors, icons, hidden nodes, notes, zones, and routed and labelled lines
- The workspace model shows a source inside the project or source whose folder holds it, such as a script project inside the solution beside it; **Shown in** in **Choose Sources …**, or **Show Inside** in a source's node menu, puts it elsewhere or at the top level
- .NET solutions in the `.slnx` format open as models like `.sln` ones. A solution moved to `.slnx` keeps the layout, notes, rules, accepted cycles and view of its `.sln` model, and while the old `.sln` is still beside it, only the `.sln` is listed
- In VS Code a workspace with several sources that was never opened in Dependinator starts on the model of the whole workspace, asking first which sources it shows
- A selected line whose end is out of view gets a tag at the edge of the view naming the node at that end; a click goes there and keeps the line selected, so the tag of the other end leads back
- In edit mode a selected line has a small handle on each segment that bends the line when dragged; a bend dragged back onto the straight line, or double-clicked, goes away, and **Straighten line** in the line toolbar removes them all
- **Re-route line** in the line toolbar routes the selected line again around the nodes where they stand, and **Reset Lines** in the node menu does so for every line between the node's children; both remove the bends set by hand, as one undo step

### Improved

- The Models dialog lists the built-in demo models
- A workspace model re-parses only the kind of sources whose files changed, and a solution, Bicep file or script project that is added or deleted shows up in the Models menu and in the workspace model without a restart
- A model picked in the Models menu loads in the background, so the menu closes at once
- A VS Code workspace starts on the model of it used last, also when that model was opened in another window
- Panning and zooming are smoother, most of all in Safari and on the iPad, where panning no longer repaints the whole diagram every frame
- A pinch on a touch screen keeps the point under the fingers, zooms faster than the fingers spread and pans with them
- A mouse wheel notch glides to its zoom around the pointer instead of jumping, and a quick spin keeps its speed; a Mac trackpad pinch zooms by how far the fingers move
- Zooming in or out one level no longer waits for the diagram to be drawn, since it is drawn ahead while the view rests
- When moved nodes are dropped, the lines that touch them, now cross a node or no longer need a detour are routed again around the nodes where they stand, instead of keeping their old bends; bends set by hand stay, and the move with its line changes is one undo step

### Changed

- In VS Code the Models menu lists only the workspace's models, each with its folder when there are several, the open one checked and synced ones marked; **Other Models …** (was **Manage Models …**) opens the Models dialog for cloud, design and demo models and models of other folders
- A model that is not one of the workspace's is a visit in VS Code: the menu names it in a "Viewing" row, and the breadcrumb bar stays up with its kind ("cloud model") and a button back to the workspace model used last
- All children of a node now open as containers at the same zoom while zooming in, instead of the bigger ones first; a bigger node is a bigger icon until then, and only a node resized by hand far beyond the layout's sizes opens by its own size on screen
- The lines between a container's edge and its children are drawn as short stubs with a ring at the child, instead of a fan of long lines to the edge. Selecting a stub draws its lines end to end to the nodes at the other end, one line per far container that is out of view or small on screen, split into lines to its nodes when panning toward it or zooming in; clicking one of them keeps the others, and `Escape` steps back to the stub, then clears
- A go to (search, the dependency explorer, the breadcrumb, links, lists, the tour, following the editor in VS Code, Back and Forward) flies to the node in one smooth pan and zoom, zooming out only as far as needed to show both places, and marks the node with amber corner brackets instead of selecting it, so the selection stays as it was; the mark lasts until the next click or key, and a wheel or pan stops the flight
- Line labels are smaller and part of their line: a description keeps its line breaks and shows at most 3 rows, the line's hover card shows them in full, and a click selects the line. In edit mode a label slides along its line when dragged, and **To the middle** in the label dialog puts it back
- The node, note and line toolbars are a calmer white bar with grey icons; the node toolbar starts with References and Dependencies and ends with **More**. The line toolbar no longer has the + and - buttons, the go to source and target buttons, or **Show source code**
- The node menu no longer has the Direct Lines section (**Split Lines One Level Deeper**, **Merge Lines Back One Level**, **Merge All Lines Back**): selecting a child's stub shows its own lines

### Fixed

- The tooltips of the menu button, the node toolbar's **More** and the color menu no longer stay up after their menu, or a dialog opened from it, closes
- Panning and zooming no longer stop for a moment every 5 seconds where cloud sync is available

## [v0.91.453241] - 2026-11-11

### New

- The Ask panel asks about the selected nodes: chips name them, with or without everything inside them, and with no selection the question is about the whole model. **Ask About Node** in the node menu and the right-click menu opens it for a node
- Example questions in the Ask panel fit what is asked about, grouped as Understand, Change and Improve, with **More examples** and a lightbulb that shows them again
- An Ask answer that proposes a change to the code (a split, a move, removing a dependency) offers to make it with Claude Code, with Copilot in VS Code, or as a prompt to copy for another AI
- The Ask panel's AI menu has **Copy prompt**, the question with its selected nodes and the conversation for an AI outside the panel, and in VS Code **Ask in Copilot Chat**
- **Settings › AI** has a model picker for Claude, listing the models your API key can ask, and one for Claude Code; Automatic keeps the choice Dependinator makes

### Improved

- The card shown when resting the mouse on a type or member reads like code: "Interface in Namespace", and a member as it is declared with its name in bold; code comments flow in the card instead of keeping the source file's line breaks
- A zoomed-in open container no longer shows a card when the mouse rests inside it, only on its name or on an open type's header
- The "+" handle for adding and linking nodes now appears only after the pointer has rested on a node for half a second, as a grey outline that turns blue when pointed at
- The cost of an Ask answer is priced by the model that answered
- The Ask panel opens at once the first time too; in VS Code it used to wait a few seconds for the list of AI providers

### Fixed

- Long names in a line's card no longer wrap one character per line
- A solution on C# 15 no longer shows false "feature is in Preview" compile errors in the problem indicator

## [v0.90.450284] - 2026-11-09

### Improved

- A type is drawn as a square again, like its icon, so its lines meet the icon instead of ending far to its sides; saved models are laid out again once, except containers you arranged yourself

### Fixed

- A member's signature and comment line up with its name on iPad Safari and in Firefox
- The iPad home-screen web app no longer shows a foggy blur over the top of the page and the toolbar (iPadOS 26); remove the home-screen icon and add it again to get the fix
- The canvas fits the window exactly, and the page no longer scrolls a few pixels

## [v0.89.445863] - 2026-11-06

### New

- An open type is drawn as a UML-like card: a lavender header with its name and kind, then its members in sections (fields, constructors, properties, events, methods; a Bicep module's parameters, variables, resources and outputs) with their signatures and comments, public members first and private ones muted with a small lock on their icon; nested types sit inside the card below the rows. Zooming in, a type goes from an icon to a summary card to the full card, and lines land on the member rows
- A large type folds its private members into a **+ N private** row; a click shows them and **hide N private** folds them again, and going to a private member opens them
- Resting the mouse on a node or line shows a card in the app's theme: a node's kind, container, description, how many nodes it uses and is used by, its members and its problems; a line's ends, link count, first links and whether it is part of a cycle or breaks a rule
- More kinds of architecture rules: **only X may use Y**, **layers** (each layer may use only the layers below it), **X is independent**, **no cycles inside X** and **the parts of X are independent**; **Suggest rules …** proposes and checks every kind
- **Fix later** in the rule review keeps a dependency that breaks a rule on the rule's to-fix list with the AI's suggested change as the plan, no longer counted as a problem, with a fix prompt to copy when it is time
- The line label dialog asks an AI for a label and description that match the other labels, with a few alternatives to pick from

### Improved

- **Suggest rules …** remembers the suggestions you dismissed and the ones it already made, and leaves them out of later answers; an added rule keeps the AI's reason, shown and editable in the Rules panel
- **Improve comments** also adds or rewrites a project's description
- A selected container lights only the lines leading out of it; the lines inside it stay dimmed until a child is selected or hovered

## [v0.88.441194] - 2026-11-03

### New

- **Menu › Settings …** opens one dialog for the preferences set once, saved as they change: **Appearance** (theme, and the layout density **Compact**, **Balanced** or **Spacious**), **Diagram** (soft lines, dimming unrelated lines, line widths by link count, problem and hidden node badges, which moved there from **View**), **Mouse** (inverted scroll zoom), **This model** (including test projects) and **AI**
- Resting the mouse on a node's icon or member row lights its lines for a moment, without clicking
- In VS Code, the AI help can ask **Copilot** (or another language model VS Code offers) for a review, About Node or suggested rules, with your Copilot plan, and Copilot can answer questions in the **Ask** panel too, looking things up in the model; **Settings › AI** picks it as the default and chooses the model
- **Help › Tour This Codebase …** has an AI (any of the providers, or your own AI chat) pick the 5 to 8 key parts of the codebase in the order a newcomer should read them; **Start tour** then zooms to each one with a few words on it, with **Back** and **Next**
- When an AI suggests accepting a cycle, **Ask how to break it** under its answer asks for the change that would break it anyway, which then gets the fix button; **Fix later** is offered beside **Accept** too
- In VS Code, **Fix with Copilot** in the cycle and rule reviews, and **Improve with Copilot** in **Improve comments**, hand the prompt to Copilot Chat in agent mode, which makes the change and lets you keep or undo each edit; the diagram re-parses when the files change

### Improved

- Lines are drawn soft so busy diagrams look calmer: a selected node's lines show at full strength and unrelated ones fade further, while cycle, broken rule and path lines always stay at full strength; **Settings › Diagram › Soft lines** turns it off
- The dark theme is softer: a very dark grey canvas instead of near black, pastel container frames instead of neon colors (a red frame no longer reads as an error), and off-white text
- The **Improve comments** dialog lays out its AI action like the review dialogs, with the AI menu beside it, and its button row only closes it
- The buttons that ask an AI look the same everywhere: a soft tint that is easy to spot without shouting, instead of a filled blue button in one dialog, a grey outline that looked like a dropdown in another, and no frame at all once there was an answer
- The cycle and rule reviews have one fix button, **Fix with** the default AI that can change code, with a **▾** menu beside it for another AI or **Copy fix prompt**, like the ask button

### Changed

- The theme is **Light** by default instead of following the system; **System** and **Dark** stay as choices, and a stored Light or Dark choice is kept
- The breadcrumb bar under the app bar shows only while a node is selected, to keep the diagram clear

## [v0.87.435765] - 2026-10-30

### New

- Previews of the VS Code extension can be installed from the Marketplace: **Switch to Pre-Release Version** on the extension's page in VS Code gets each preview as it comes out, and **Switch to Release Version** goes back
- A dependency that breaks an architecture rule can be reviewed like a cycle: ask Claude, Claude Code or your own AI chat whether to fix it or allow it; fixing gives a prompt for an AI that can change the code, and allowing keeps the dependency with a reason under its rule, where it is no longer counted as a problem
- **Settings › AI** picks the AI that every AI feature asks: **Claude** (your own API key), **Claude Code** (experimental, turned on there after a warning) or **your AI chat** (copy the prompt, paste the answer back); the first time you ask, the choices are shown and the one you pick becomes the default, and the **▾** menu beside the button asks another one once
- **Claude Code** (experimental) asks Claude Code on this computer with your own Claude login instead of an API key; it reads the code in the model's folder to check its answer
- **Fix with Claude Code** in the cycle and rule reviews lets Claude Code make the suggested change in the model's folder (edits only, no commands), after a warning about uncommitted changes; it shows the running time with **Stop**, then a summary and the changed files, and re-parses
- **AI agents can ask about the diagram**: the extension runs an MCP server that Copilot's agent mode lists as "Dependinator", and **Dependinator: Connect Claude Code** adds it to Claude Code for the folder; its tools find nodes and look up their dependencies, paths between them, cycles and architecture rules, and check a rule before it is added, while the diagram is open
- **Suggest rules …** in the Rules panel asks Claude, Claude Code or your own AI chat to suggest architecture rules for the model; Dependinator checks each one and shows what it would break today, and you tick the ones to add (Claude Code can check its own candidates through Dependinator's MCP server first)
- **About Node …** in the node menu shows a node's comment, what it contains and how many types it uses and is used by, with a question about the node ("What is this and why is it here?" by default) for Claude, Claude Code or your own AI chat
- **Ask About the Model** (View menu or the app bar) opens a panel for questions about the model: Claude or Claude Code looks the answer up with Dependinator's tools and reads a node's code when needed, the nodes in the answer are links to the diagram (**Show all** zooms to them), each lookup shows as a line while it works, and follow-up questions see the conversation until it is cleared
- **Improve Comments …** in the node menu and the **About Node** dialog lets Claude Code add or rewrite the comments of namespaces and types, of one or several nodes or of everything inside them, which the diagram shows as descriptions; without Claude Code the prompt is copied for any coding agent
- **Help › What's New** opens this change log

### Improved

- **Show prompt** in the cycle and rule reviews shows the prompt before it is sent or copied
- The two node names of a rule in the Rules panel go to and select their node, a broken dependency frames both of its classes with the line between them, and long rule names wrap instead of being clipped

### Fixed

- Code excerpts in AI prompts no longer start a line early or drop the type's closing line
- **Show Source Code** on a Razor component opens its `.razor` file, and its `@code` members open at their own line (re-parse to pick this up)

## [v0.86.429455] - 2026-10-26

### Improved

- The cycle review offers its two AI routes side by side under **Get an AI opinion**: **Ask Claude** (your own API key, a few cents) and **Use your AI chat** (free), each saying what happens; the AI chat route is laid out as steps, a pasted answer is read at once, and answers show where they came from ("Claude · Break", "Chat · Accept"); a failed ask offers the AI chat route instead
- **Help** is the last button in the app bar, after the problem and hidden nodes indicators

### Fixed

- The hidden nodes count in the app bar is drawn in the app bar's color like the other icons, instead of in red

## [v0.85.425921] - 2026-10-23

### New

- Each node can be dimmed or hidden on its own (**Dim Node**, **Hide Node**, **Show Node** in the node menu): a dimmed node and its lines are drawn faintly, a hidden one is left out, and what is inside follows; **View › Reveal Hidden Nodes** shows the hidden nodes for a moment without changing them
- A count in the toolbar shows how many nodes are dimmed or hidden, and a click (or **View › Show Hidden Nodes List**) lists them, each to dim, hide, show or go to, with a filter and **Show All**; going to a hidden node from the list, search, a link or a cycle reveals hidden nodes
- A grey badge on a node counts the children hidden in it (**View › Show Hidden Node Badges**), and **List Hidden Children** in the node menu lists just those
- In VS Code with `dependinator.autoRefresh.enabled` off, a dot on the Re-parse button shows that source files changed since the last parse
- **Help › Report a Bug** and **Help › Suggest an Improvement** open a new GitHub issue with the version and environment filled in

### Improved

- Panning, zooming and navigating save only the view, not the whole model, so moving around is lighter, and a model opens at the view it was last left at

### Changed

- Selected lines, and the lines in the dependency explorer, stay thin rather than widening with their number of links; **View › Line Widths by Link Count** turns the widths back on

### Fixed

- The diagram fills the window after an iPad is rotated, instead of being cut off on the right

## [v0.84.424430] - 2026-10-22

### New

- Cycles can be reviewed in a dialog: accept a cycle as intended with a reason (shown with it and saved with the model), or mark it to **Fix later**; an accepted cycle is reported again if another node joins it
- **Copy AI prompt** in the cycle review copies a prompt with the cycle and the source behind it for any AI chat, whose answer can be pasted back; **Open claude.ai** opens claude.ai to paste it into
- **Ask Claude** in the cycle review asks Claude, with your own API key, whether a cycle is intended or should be broken, and **Copy fix prompt** copies a prompt for breaking it; in VS Code the key is set with **Dependinator: Set Claude API Key**
- A problem indicator in the app bar counts open cycles, broken architecture rules and compile errors (one row per C# project or Bicep file), and lists them on a click
- Nodes show a badge with the number of problems in or inside them, red for compile errors and orange for cycles and broken rules; **View › Show Problem Badges** turns them off
- A refactor that breaks or changes an accepted cycle is pointed out

### Improved

- C# members are named and typed as they are written: constructors have their own icon, a static constructor has a node of its own, a C# 14 extension block shows as an `extension(Type)` node, and conversion operators and indexers no longer make up extra nodes
- Links to generic types and to extension methods reach the declared node
- A namespace commented in several files shows each comment with its file and line, and a license header is no longer taken for a namespace description
- Picking a cycle frames its nodes and dims the lines and cycles unrelated to it, without thickening its lines
- The cycles panel can be minimized like the dependencies explorer
- The VS Code tab of the diagram shows the Dependinator icon

### Changed

- The version is now `major.minor.build`, shown with its build time in the **About** dialog, and previews of the next release are published on GitHub

### Fixed

- Clicking a line selects it reliably in Safari and other WebKit browsers, a click close to a hovered line no longer misses, and a click on a selected line's dashed outline no longer deselects it
- C# source generators no longer cause false compile errors
- A design node name with a stray bracket, such as "Latency < 50ms", displays correctly

## [v0.83.0] - 2026-10-19

### Improved

- Nodes are sized by their amount of code and how connected they are, so the central parts of a model are drawn larger and small utilities stay small
- Containers are laid out with fewer line crossings and straighter lines, and large containers' layouts are refined in the background while the app is idle
- Larger nodes open as containers earlier while zooming in
- Saved models are laid out again with the new layout; containers you arranged yourself are kept
- **Reset Children Layout** and **Reset Descendants** can be undone, and a reset container follows the automatic layout again after a re-parse

### Fixed

- A node framed by **Show node** stays small enough to be drawn as an icon

## [v0.82.0] - 2026-10-14

### New

- Azure Bicep support: a deployment, an entry-point `.bicep` file and its local modules, opens as a dependency map, with resources drawn with Azure icons and nested under their deployment scope, such as a resource group; a module takes the icon of its main resource
- Bicep parameters, variables, outputs and auxiliary resources are shown as rows, and configuration lines are hidden by default (**View › Lines**)
- In VS Code, Bicep deployments are listed as workspace models, are re-parsed when a `.bicep` file changes, and the current Bicep file can be revealed in the diagram
- The web app's **Models** menu has a Bicep demo, a large example deployment
- Zones: labelled background areas for grouping nodes
- Line labels with an optional description, edited from the toolbar, the context menu or by double-clicking a line
- Display aliases show a node under a friendlier name in the diagram and in search
- **View › Rows** leaves out whole kinds of rows

### Improved

- Hiding nodes can be undone
- Search ranks the node whose name matches the query exactly first
- The first-run tour's zoom step points to **Settings › Invert Scroll Zoom**

## [v0.80.0] - 2026-10-08

### Improved

- Lines in the dependency explorer offer go to source and go to target
- The dependency explorer sits below the app bar and the breadcrumb, with the node's name in its subtitle, and no longer has a row button for showing a direct line
- The web app has a help page at `/help`

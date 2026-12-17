# CLAUDE.md

This file provides guidance to Claude Code (claude.ai/code) when working with code in this repository.

## Overview

Dependinator is a tool for visualizing and exploring software dependencies. It has multiple hosts (Blazor Server, Blazor WebAssembly), an Azure Functions API for cloud sync, a Language Server Protocol (LSP) server, and a VS Code extension.

## Solution Structure

The active solution is `Dependinator.slnx` targeting `net11.0`, except `src/Api`, `src/Shared` and `tests/Api.Tests`, which stay on `net10.0` until Azure Static Web Apps runs .NET 11 functions (`docs/notes/NET11-UPGRADE.md`). The SDK is pinned in `global.json` (the .NET 11 SDK, also needed for the C# 15 union patterns of `Result`/`Result<T>`); `Directory.Build.props` makes CS8509 an error. The solution file stays at the repo root; all project folders live under `src/`.

**Runtime/host projects:**
- `src/Dependinator.Web/` — Blazor Server host for local development
- `src/Dependinator.Wasm/` — Blazor WebAssembly host (Azure Static Web Apps target) and Web UI for VSCode Extension 
- `src/Api/` — Azure Functions host for cloud sync
- `src/Dependinator.Lsp/` — LSP server executable

**Core libraries:**
- `src/Dependinator.UI/` — shared UI, `App/`, `Diagrams/`, `Modeling/` components
- `src/Dependinator.Core/` — core parsing/domain logic/utilities (`Parsing/`, `Models/`, `Utils/`)
- `src/Dependinator.Roslyn/` — Roslyn-based parsing (`Parsing/`)
- `src/Dependinator.Bicep/` — Azure Bicep parsing (`Parsing/`) with the Bicep compiler library `Azure.Bicep.Core` (pinned in `Directory.Packages.props`, ignored by Dependabot); never write `Bicep.Core.*` qualified inside its `Dependinator.Bicep` namespace (see its `Usings.cs`)
- `src/Dependinator.TypeScriptParser/` — TypeScript and JavaScript parsing (`Parsing/`): runs its Node.js helper (`NodeParser/`, the TypeScript compiler API, bundled into one script by the project's build and embedded in the dll), which prints the model's items; a solution build therefore needs Node.js and npm
- `src/Dependinator.Reflection/` — reflection-based parsing of compiled assemblies/solutions (`Parsing/`); currently inactive, not referenced by any host
- `src/Dependinator.Claude/` — asks Claude with the user's own Anthropic API key (official `Anthropic` C# SDK); implements Core's `IClaudeService` RPC for the Web host and the LSP
- `src/Dependinator.Mcp/` — MCP server (official `ModelContextProtocol.AspNetCore` SDK): read-only tools over the open diagram (`ModelTools`) that ask Core's `[Rpc] IModelQueryService`, implemented by the UI (`Diagrams/Queries/ModelQueries.cs`); the Web host maps it at `/mcp` (local requests only, no token), the LSP runs it on loopback with a token (`McpHttpServer`, `Dependinator.Lsp/Mcp/`)
- `src/Shared/` — shared DTOs/models between client and API

**Test projects:** `tests/Api.Tests/`, `tests/Dependinator.UI.Tests/`, `tests/Dependinator.Core.Tests/`, `tests/Dependinator.Roslyn.Tests/`, `tests/Dependinator.Bicep.Tests/` (parses the sample deployment under its `Samples/`), `tests/Dependinator.TypeScriptParser.Tests/` (parses the sample projects under its `Samples/` with `node` from the PATH), `tests/Dependinator.Reflection.Tests/`, `tests/Dependinator.Claude.Tests/`, `tests/Dependinator.Mcp.Tests/`, `tests/Dependinator.Lsp.Tests/`, `tests/Dependinator.Architecture.Tests/` (NetArchTest layering guards), `tests/Dependinator.E2E.Tests/` (Playwright UI tests)

The solution groups projects into `Hosts`, `Libraries`, and `Tests` solution folders.

**VS Code extension (not part of `Dependinator.slnx`):**
- `src/Dependinator.VsCodeExt/` — TypeScript extension packaging the web UI + language server (`src/extension.ts`, `src/webview.ts`, `src/languageServer.ts`, `src/cloudSyncAuth.ts`)

**Examples (not part of `Dependinator.slnx`):**
- `examples/bicep/` — the "webshop" Bicep deployment (`webshop.bicep` + `modules/`), a large realistic model to try out and demo Bicep support; the Blazor Server host and VS Code list it automatically, and `tests/Dependinator.Bicep.Tests` compiles it without errors and checks its shape (keep it compiling when bumping `Azure.Bicep.Core`)

**Dev tools (not part of `Dependinator.slnx`):**
- `src/Dependinator.DemoGen/` — console tool that regenerates the embedded demo models (`demo.model` from the solution, `demo-bicep.model` from `examples/bicep`); run via `./scripts/gen-demo [csharp|bicep]` (kept out of the solution so it never appears in the parsed model)

## Build & Development Commands

```bash
# Build
./scripts/build                                        # builds Dependinator.Web
dotnet build Dependinator.slnx

# Run
./scripts/watch                                        # dotnet watch for Dependinator.Web + Azurite + Functions host (live dev)
./scripts/run                                          # publish Wasm in Release + Azurite + Functions host + SWA CLI

# Test
./scripts/test                                         # unit tests, then e2e (args forwarded to ./scripts/e2e, e.g. ./scripts/test -s -t)
dotnet test Dependinator.slnx                  # all unit tests (e2e are skipped)
dotnet test tests/Dependinator.UI.Tests/Dependinator.UI.Tests.csproj
dotnet test tests/Dependinator.Core.Tests/Dependinator.Core.Tests.csproj
dotnet test tests/Dependinator.Roslyn.Tests/Dependinator.Roslyn.Tests.csproj
dotnet test tests/Dependinator.Bicep.Tests/Dependinator.Bicep.Tests.csproj
dotnet test tests/Dependinator.TypeScriptParser.Tests/Dependinator.TypeScriptParser.Tests.csproj
dotnet test tests/Dependinator.Reflection.Tests/Dependinator.Reflection.Tests.csproj
dotnet test tests/Dependinator.Lsp.Tests/Dependinator.Lsp.Tests.csproj
dotnet test tests/Api.Tests/Api.Tests.csproj
dotnet test tests/Dependinator.Architecture.Tests/Dependinator.Architecture.Tests.csproj

# UI (Playwright) tests — see tests/Dependinator.E2E.Tests/README.md
./scripts/e2e                                          # chromium; starts its own app in test mode (stop ./scripts/watch first)
./scripts/e2e -b firefox                               # specific browser (chromium|firefox|webkit)
./scripts/e2e -a                                       # all three browsers (before releases)
./scripts/e2e -s                                       # also start Azurite + Functions for sync tests
./scripts/e2e -f SyncTests                             # only the tests whose full name contains the text
./scripts/e2e -t                                       # record Playwright traces into ./tests/Dependinator.E2E.Tests/traces
./scripts/e2e -r                                       # untraced, then re-run only the failed tests with tracing (CI does this)
./scripts/trace [6|path.zip]                           # view a recorded trace (serves viewer on :9322)
./scripts/ask-eval [-c] [case ...]                     # score the Ask panel's answers on scripts/ask-eval.json (API key route; -c Claude Code)
# CI: build.yml runs unit-tests.yml and e2e.yml (Chromium) on every push and publishes
# nothing; a PR into dev/main also gets a test site (azure-static-web-apps-*.yml).
# Previews and releases are made only by hand with release.yml (docs/RELEASING.md, the
# `release` skill): a preview builds dev and deploys the pre-release site, the Marketplace's
# pre-release track and a GitHub pre-release; a release merges dev into main, deploys production and publishes the
# extension. Both run the full gate first (all browsers + cloud sync).
# Dependabot PRs target dev (.github/dependabot.yml); security PRs still target main —
# merge their branch into dev instead, the main PR closes itself after the next release.
# issue-triage.yml fires the Claude issue-triage scheduled task (its API trigger, secret
# TRIAGE_FIRE_TOKEN) when an issue opens; issue events run main's copy, so edits apply after a release.
# CI e2e runs untraced and re-runs the failed tests with tracing; their traces are uploaded
# as an artifact on e2e failure.

# VS Code extension
npm install --prefix ./src/Dependinator.VsCodeExt
npm run compile --prefix ./src/Dependinator.VsCodeExt
npm run package --prefix ./src/Dependinator.VsCodeExt
npm run install:vsix --prefix ./src/Dependinator.VsCodeExt
./scripts/build-ext                                    # npm install + version bump + package
./scripts/install-ext                                  # ./scripts/build-ext + install the VSIX into VS Code
scripts/changelog unreleased                           # the notes of the next release (CHANGELOG.md's ## [Unreleased])
gh workflow run release.yml --ref dev -f kind=preview  # preview (or kind=release); see docs/RELEASING.md

# Icons
./scripts/import-icons                                 # re-import curated Azure/AWS/Google icons into src/Dependinator.UI/Diagrams/Icons/Library/ (manifests in scripts/cloud-icons/)
python3 scripts/language-icons/generate.py             # regenerate the language tiles of source roots (Library/Languages/; needs fonttools and Inter Bold)

# Demo models (pre-parsed, gzipped item lists in src/Dependinator.Wasm/wwwroot, also embedded in the parser libraries)
./scripts/gen-demo csharp                              # regenerate demo.model by parsing Dependinator.slnx (e2e tests encode its facts: run the full e2e suite after)
./scripts/gen-demo bicep                               # regenerate demo-bicep.model from examples/bicep/webshop.bicep (after changing the example)

# Demo animation (top of both READMEs)
./scripts/record-demo                                  # re-record docs/images/demo.webp (scenario in scripts/record-demo.mjs; needs ffmpeg, img2webp (apt install webp) + global @playwright/cli; it once left demo.model modified: check git status after)

# Packages
./scripts/updatepackages -u                            # upgrade non-major packages
./scripts/updatepackages -m                            # allow major upgrades
dotnet list Dependinator.slnx package --outdated
dotnet list Dependinator.slnx package --vulnerable
```

`./scripts/run` requires `func` (Azure Functions Core Tools), `azurite`, and `swa` (SWA CLI) to be installed.
`./scripts/watch` requires `func` and `azurite` (no SWA CLI needed).
`./scripts/cloud-setup` installs the whole build and test toolchain (all but `swa`) on a fresh Ubuntu 24.04 machine, such as a cloud session.

## Tooling & Conventions

- **Package versions:** centrally managed in `Directory.Packages.props`; avoid per-project version overrides.
- **Formatting:** CSharpier (`.csharpierrc.json`) + `.editorconfig`. Run `dotnet csharpier check .` to verify; `CSharpier.MsBuild` also enforces formatting during build.
- **Style:** 4-space indent, PascalCase for types/methods/properties/constants, nullable-aware code, braces preferred.
- **Results:** fallible operations return `Result` / `Result<T>` (`src/Dependinator.Core/Utils/Result.cs`), C# 15 unions matched on the case type. Propagate with `if (await X() is Error e) return e;` and `if (result is not T value) return result.Error;`; create errors with `new Error("...")`, `new Error("...", inner)` or `new Error(exception)`; wrap a throwing API with `Result.Catch(...)`; a `switch` over a result is exhaustive with its two arms (CS8509 is a build error). There is no `Try` helper, no typed value accessor and no `union` keyword (CSharpier cannot parse it yet). `NotFoundError` exists only for the cloud pull's 404. Name the exact declared type in a pattern: `Source`, `Item`, `Node` and `Link` exist in more than one namespace, and a pattern on the wrong twin compiles and never matches. Generic code matches `result.Value is T value`. Never use `default(Result)`. Tests assert with `AssertOk(result)` / `AssertError(result)` (`tests/Dependinator.Core.Tests/Utils/ResultAssert.cs`, linked into the other test projects).
- **.NET 11 follow-up:** everything but the Api, Shared and Api.Tests targets net11.0 (phase B1, Nov 18 2026); the checklist for moving those three is `docs/notes/NET11-UPGRADE.md` (phase B2, waiting for Azure Static Web Apps; `apiRuntime` in `staticwebapp.config.json` must name the Api's framework and moves with it).
- **Tests:** xUnit + Moq + Verify.Xunit. Name tests as `MethodName_ShouldDoX()`. Tests that parse the repository's own solution (`tests/Dependinator.Roslyn.Tests/Parsing/SourceParserTests.cs`, `tests/Dependinator.Reflection.Tests/Parsing/Solutions/SolutionParserTests.cs`) resolve `Dependinator.slnx` (at the repo root) dynamically via their project's `Root.cs` — do not hardcode `/workspaces/...` paths in tests.
- **UI/e2e tests:** `tests/Dependinator.E2E.Tests/` (Microsoft.Playwright + xUnit) run only via `./scripts/e2e`, which starts the app itself in test mode and refuses to run while another app is on port 5000 (or with `E2E=1` against an app started with `DEPENDINATOR_E2E=1`); they target `http://127.0.0.1:5000`. The browser builds follow the `Microsoft.Playwright.Xunit` version in `Directory.Packages.props`: `.devcontainer/post-create.sh` and `scripts/cloud-setup` read it from there; after a bump, re-run `post-create.sh` (or rebuild the devcontainer) to fetch matching browsers; in a cloud session `./scripts/e2e` fetches them itself.
- **Browser checks:** after UI changes, use the `ui-check` skill (`.claude/skills/ui-check/`) to verify behavior with `playwright-cli` and run `./scripts/e2e`.
- **Project knowledge:** the traps, decisions and parked ideas found while working live in `.claude/rules/`: `workflow.md` is always loaded, the others load with the files they concern (e2e tests, UI, parsing). Record new durable knowledge there, not in a local memory, so every session (cloud ones too) has it.

## Cloud sessions

Claude Code on the web runs in a fresh Ubuntu VM with the repo cloned, without the devcontainer. The SessionStart hook in `.claude/settings.json` runs `./scripts/cloud-setup --hook` when `CLAUDE_CODE_REMOTE=true`. It installs .NET SDK 10 and the `global.json` SDK, Azurite, `func`, the Playwright browsers and playwright-cli, then restores tools and packages, so `./scripts/test`, `./scripts/e2e [-a] [-s]` and the `ui-check` skill work as they do locally. Its one-line result is in the session context and its log in `/tmp/cloud-setup.log`. The environment's own setup script (claude.ai environment settings; its text is in the `scripts/cloud-setup` header) runs the same script when the container is built, so the toolchain is in the cached snapshot and the hook takes ~12 s. Sessions run as root with the repo at `/home/user/Dependinator`.

- The snapshot is kept for days, so it can be older than `dev`, and the hook is what brings it up to date. A session that starts above the repo (a project thread on claude.ai starts in `/home/user`) never runs the hook: there is no `/tmp/cloud-setup.log`. `./scripts/e2e` therefore installs the Playwright browsers it needs itself in a cloud session (`./scripts/cloud-setup --playwright`, no time when they are there). For anything else that is missing (a new `global.json` SDK, `func`), run `./scripts/cloud-setup` by hand.
- If the setup failed with a download error, the environment's network allowlist lacks a host. It needs Custom access: the Trusted defaults plus `builds.dotnet.microsoft.com`, `ci.dot.net`, `aka.ms`, `cdn.playwright.dev`, `playwright.download.prss.microsoft.com`, `crl3.digicert.com` (NuGet signature revocation checks), and for the app pages under test `renewed-hen-98.clerk.accounts.dev` and `fonts.gstatic.com`. Tell the user which host was blocked. The app's Application Insights telemetry hosts (`*.applicationinsights.azure.com`, `*.monitor.azure.com`) can stay blocked.
- A session started on `dev` or `main` creates its own `mr/<topic>` branch first. The GitHub proxy does not restrict which branches a push updates, so the rule against committing to `dev`/`main` is the only guard. Push the branch at the end of each turn or larger step: an idle VM is reclaimed, and the push is how the user gets the work. Each feature-branch push runs CI (unit tests + chromium e2e), so don't push after every small commit.

## Architecture Notes

The architecture overview with diagrams is `docs/ARCHITECTURE.md` (diagrams generated by `docs/architecture/generate.py`; update both when the architecture changes).

**Parsing pipeline:** `src/Dependinator.Core/Parsing/` orchestrates via `ParserService`, which dispatches to the first registered `ISourceParser` whose `CanParse(path)` matches (Roslyn for `.sln` and `.slnx`, Bicep for `.bicep`, TypeScript for a `tsconfig.json`, `jsconfig.json` or `package.json`, the browser stub for the demo model only). Roslyn-specific logic lives in `src/Dependinator.Roslyn/Parsing/`; Bicep parsing (an entry-point `.bicep` plus its local modules, resources drawn with Azure icons via a parser-supplied `NodeProperties.IconName`) lives in `src/Dependinator.Bicep/Parsing/`. TypeScript and JavaScript parsing (`src/Dependinator.TypeScriptParser/`, design in `docs/notes/TYPESCRIPT-PARSER.md`) starts a Node.js helper process per parse (Core's `HelperProcess`), on the editor's own runtime in VS Code (`initializationOptions.nodePath`) and on `node` from the PATH in the Web host; a project is a folder of `SourceFile` nodes with their functions and variables as member rows and their types inside. A workspace model (`docs/notes/WORKSPACE-MODEL.md`) is several of the workspace's sources in one diagram: its path is `<workspace folder>/.workspace` (`ModelPaths.IsWorkspace`, no file), the sources the user chose (`Model.WorkspaceSources`, the "What is in this model?" dialog `App/WorkspaceSourcesDialog.razor`) travel on `SolutionParseOptions.Sources`, and `ParserService` gives each to its own parser and combines the results (`WorkspaceItems`: roots side by side, a failed source as a `ParseProblem`). The older reflection/assembly parsing (Mono.Cecil + decompilation, MSBuild solutions, json model files) lives in `src/Dependinator.Reflection/` — inactive; re-activate by referencing the project and calling `AddDependinatorReflectionServices()`.

**Sharing a diagram through the repo:** a model parsed from a workspace in a git repo can keep its rules and layout as two text files in `.dependinator/` at the repo root (`docs/notes/MODEL-FILES.md`). `src/Dependinator.UI/Modeling/Sharing/` makes and applies the texts (`ModelFiles`) and keeps the open model and the files the same (`ModelSharing`, called by `ModelService` when no parse runs); Core's `[Rpc] IModelFilesService` reads and writes them where the source is (the LSP, the Web host). The user shares with `App/SharingDialog.razor` (`Config.SharingChoices`), and VS Code reports file changes with `ui/modelFilesChanged`. A refresh carries the user's part of a node over to the node its code was moved or renamed to (`Modeling/RenameGuess.cs`, for every model); the dialog lists and removes the layout file's lines about code that is gone.

**AI help (Claude):** the review dialogs for a cycle (`AcceptCycleDialog`) and for a dependency that breaks an architecture rule (`RuleReviewDialog`, which can allow it: `AllowedViolation`, saved with the model) share `Diagrams/Ai/AiOpinion.razor`: "Show prompt", and asking the default AI provider or another one (Claude, the experimental Claude Code, or "Use your AI chat": copy the prompt, paste the answer back). Prompts are `CyclePrompt`/`RulePrompt` (shared parts in `PromptParts`, source from `IWorkspaceFileService.ReadSourceFileAsync` in the Web host and VS Code); answers come as structured output through Core's `[Rpc] IClaudeService` via the UI's `IAiService`. Like cloud sync, the UI never calls the API itself: the Web host runs `src/Dependinator.Claude` in process with the key from `ANTHROPIC_API_KEY`; in VS Code the LSP runs it and asks the extension for the key (`Dependinator.VsCodeExt/src/claudeApiKey.ts`, VS Code secret storage, command "Dependinator: Set Claude API Key"). The standalone Wasm app offers neither source nor Claude. The Claude Code route (`ClaudeCodeRunner`, `claude -p` with the user's own Claude login, run by the Web host or the LSP) is off by default, since it is unclear whether Anthropic allows a third-party tool to use a subscription: Settings › AI (`Diagrams/Ai/AiSettings.razor`, the AI section of the Settings dialog `App/SettingsDialog.razor`) turns it on after a warning (`Config.UseClaudeCode`, read by `IAiService.IsClaudeCodeEnabledAsync`) and picks the default provider (`Config.DefaultAiProvider`). The providers are listed once in `Diagrams/Ai/AiProvider.cs` (`AiProvider.All`, with what each can do: `AiCapability`), `IAiService.GetChoiceAsync` gives the ones the user can ask now (`AiChoice`), and every place that asks shares `AiProviderMenu.razor`: `AiOpinion` shows the providers as cards until a default is picked, then one button for the default with the menu beside it for a one-off; the Ask panel shows a chip with the same menu. A new provider is an `AiSource` value, an `AiProvider` entry and its route in `IAiService`. Your AI chat changes code too where Settings › AI says the AI at its page reads and changes the code (`Config.AiChatReadsCode`/`AiChatChangesCode`, on by themselves for a claude.ai/code address): `GetChoiceAsync` then offers `AiProvider.CodingChat` in place of `Chat`, and the fix buttons and Improve Comments copy their prompt for it ("Fix with your AI chat"). The Copilot provider (`AiSource.Copilot`, VS Code only) asks a model VS Code offers to extensions: Core's `[Rpc] IVsCodeModelService` (`Dependinator.Lsp/VsCodeModels/`) forwards to the extension (`Dependinator.VsCodeExt/src/languageModels.ts`, `vscode.lm`), which forces an `answer` tool whose input schema is the answer's JSON schema (the API has no structured output); Settings › AI picks its model (`Config.CopilotModelId`). Claude's two routes have a model picker there too: the API key route lists the key's models from Anthropic's Models API (`IClaudeService.GetModelsAsync`, `Config.ClaudeModelId`; without a pick `ClaudeModels.Thorough` answers reviews and `ClaudeModels.Quick` questions and the tool loop), Claude Code takes an alias or a model name as `--model` (`Config.ClaudeCodeModel`; without a pick its own setting). `ClaudeModels` (`src/Dependinator.Claude`) holds what the Models API does not say, the list prices for the Ask panel's cost and which models have a server-side refusal fallback: update it when Anthropic releases a model. With the model tools (the Ask panel, Suggest rules) the LSP runs the tool loop (`VsCodeToolsAgent`, the same `McpAgentTools` as the API key route) and asks the extension one turn at a time (`dependinator/lm/turn`). "Fix with Copilot" (cycle and rule reviews; "Improve with Copilot" in Improve comments, so Copilot has `AiCapability.EditCode`) hands the prompt to Copilot Chat in agent mode (`IVsCodeModelService.OpenAgentChatAsync`, `dependinator/lm/openChat`, the extension runs `workbench.action.chat.open`); Copilot edits with its own Keep/Undo review and the file watcher re-parses. The Claude Code route runs in the model's folder with read-only tools (Read, Grep, Glob; only the user's own Claude settings, no MCP servers), so it can check the prompt's excerpts against the code. "Fix with Claude Code" (`Diagrams/Ai/ClaudeCodeFix.razor`, `IClaudeService.FixWithClaudeCodeAsync`) runs the fix prompt the same way with Edit and Write too (`--permission-mode acceptEdits`, still no command tools), after a warning when `git status` shows uncommitted changes; it reports the changed files and re-parses. "Suggest rules …" switches the Rules panel to `SuggestRulesView` (`SuggestRules.cs`; kept alive while hidden, so a slow answer still arrives) asks for architecture rules on any route, with a prompt of the model's containers and the dependencies between them (`SuggestRulesPrompt`); its Claude Code route also gets the app's own MCP server (`AskClaudeCodeAsync(..., withModelTools)`: `--mcp-config` from a private temp file with the address the host published in Core's `IModelToolsServer`, `--allowedTools mcp__dependinator`), so it can `check_rule` candidates. Dependinator re-checks every suggested rule itself (`IModelQueries.CheckRule`, again when the model or its rules change); the user adds rules one by one or all at once. Help › Tour This Codebase … (`TourPanel`, `CodebaseTour.cs`) asks any route the same way for a tour of 5–8 key nodes (`TourPrompt`, `SuggestRulesPrompt.Outline` without the externals), drops the stops that are no nodes, and plays it in `TourCallout`, zooming to each node. The Ask panel (`Diagrams/Ask/`: `AskPanel`, `AskModel.cs`) asks any tool-capable route about the whole model or the selected nodes (`AskContext`, example questions in `AskExamples`; About Node and the node menus lead into it); an answer that proposes a change to the code names it (`ModelAnswer.Change`) and offers "Do it with …" (`AiFixButton`, `ClaudeCodeFix`, prompt `AskChangePrompt`); the panel's provider menu also gives the question to an AI outside it ("Copy prompt", in VS Code "Ask in Copilot Chat"; `AskModelPrompt.BuildForOtherAi`), which looks things up with the MCP server itself and answers in its own view. The line label dialog (`Diagrams/Annotations/LineLabelDialog.razor`) has an `AiOpinion` that suggests a label and description on any route (`LineLabelPrompt`, `LineLabelSuggestion`). Suggest Line Labels … (Edit menu, canvas and container menus; `LineLabelsService`, `LineLabelsDialog.razor`) asks the same way for the labels of up to 40 unlabeled lines of the model or of a container in one answer (`LineLabelsPrompt`, `LineLabelsSuggestion`), listed to tick and added as one undo step (`LineLabelsCommand`).

**MCP server:** AI agents ask about the open diagram through `Dependinator.Mcp`. Its tools call `IModelQueryService`, which the UI answers on the most recently opened diagram (`ModelQueryService`, a singleton over the per-circuit `ModelQueries`), so the diagram must be open; in VS Code the call crosses the tunnel to the webview, with a time limit (`TimeLimitedModelQueries`) because a closed webview never answers. The extension (`Dependinator.VsCodeExt/src/mcpServer.ts`) keeps the token (secret storage) and port (workspace state), passes them in the LSP's `initializationOptions.mcp`, learns the URL from the `mcp/serverStarted` notification, registers the server for Copilot (`mcpServerDefinitionProviders`) and runs `claude mcp add` for "Dependinator: Connect Claude Code". To try it against the dev host: `claude mcp add --transport http dependinator http://localhost:5000/mcp`.

**Cloud sync auth:** All hosts use Clerk for authentication. The API validates Clerk-issued JWTs via JWKS. Browser hosts (Blazor Server and WASM) use Clerk.js for sign-in and attach Bearer tokens to API requests. The VS Code extension serves a local sign-in page with Clerk.js and stores the JWT in VS Code secrets. All API calls use Bearer tokens via the `Authorization` or `X-Dependinator-Authorization` header.

**Wasm cloud sync routing:** the browser-hosted `Dependinator.Wasm` calls `/api` directly; the VS Code-hosted `Dependinator.Wasm` routes cloud sync over the JSON-RPC tunnel to the LSP (`src/Dependinator.Lsp/CloudSync/`), which makes the API calls. The extension (`Dependinator.VsCodeExt/src/cloudSyncAuth.ts`) only performs the Clerk sign-in and stores the access token.

**VS Code extension cloud sync:** the extension serves a self-contained Clerk sign-in page from a local HTTP callback server. The `dependinator.cloudSync.baseUrl` setting controls which API endpoint is used (production, SWA CLI, or Functions direct).

**VS Code extension:** when editing functionality used by the extension, check `src/Dependinator.VsCodeExt/scripts/` for corresponding build steps.

**Layering:** dependency direction is `Hosts → UI → Core → Shared` (with `Roslyn → Core`, `Bicep → Core`, `TypeScriptParser → Core`, `Reflection → Core`, `Claude → Core` and `Mcp → Core`). `tests/Dependinator.Architecture.Tests/` (NetArchTest) enforces this — e.g. Core must not reference UI, Roslyn, Bicep, TypeScriptParser, Reflection, Claude, hosts, or UI frameworks (MudBlazor/ASP.NET Core), Core and UI must not reference the Anthropic or MCP SDKs (they ship to the browser), and Shared must not reference other Dependinator projects. Don't add references against this direction.

## Committing

Commit on your own whenever a good logical step is complete and would benefit from being a
separate commit: a working, formatted, tested unit of change (build green, unit tests green,
e2e where UI changed). A large task or phase may well end up as several commits rather than
one; the user reviews the commits in git afterwards. Pushing the feature branch is fine. Work on
the current feature branch, never directly on `main` or `dev`: `dev` moves only through merged pull
requests and `main` only through the Release workflow (`.claude/rules/workflow.md`).

## Commit Style

Imperative, concise subject under 72 chars (e.g., `Fix parsing of generic constraints`). Include rationale in commit body when non-obvious. Link issues with `Fixes #123` in PRs.

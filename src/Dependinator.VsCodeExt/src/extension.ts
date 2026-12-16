import * as vscode from "vscode";
import type { LanguageClient } from "vscode-languageclient/node";
import {
    registerLanguageClientLogging,
    registerUiMessageForwarding,
    startLanguageServer
} from "./languageServer";
import * as logger from "./logger";
import * as claudeApiKey from "./claudeApiKey";
import * as languageModels from "./languageModels";
import * as vsCodeSettings from "./vsCodeSettings";
import type { WebviewMessage } from "./types";
import {
    createDependinatorWebviewPanel,
    findOtherViewColumn,
    registerWebviewMessageHandler
} from "./webview";

const commandId = "dependinator.open";
// The editor toolbar button of VS Code in a browser (a codespace, vscode.dev). Its icon is one of
// VS Code's own: the browser did not draw the picture files of `dependinator.open`.
const browserToolbarCommandId = "dependinator.openFromBrowserToolbar";
const revealCommandId = "dependinator.reveal";
const searchCommandId = "dependinator.search";
const refreshCommandId = "dependinator.refresh";
const installInDevContainerCommandId = "dependinator.installInDevContainer";
const extensionId = "michaelreichenauer.dependinator";

// True in the browser bundle (dist/web), false in the Node bundle (dist/node); set by esbuild.js.
declare const IS_WEB_EXTENSION_HOST: boolean;

// Track the LSP client and the last active webview to route notifications.
let languageClient: LanguageClient | undefined;
let languageClientPromise: Promise<LanguageClient | undefined> | undefined;
let activePanel: vscode.WebviewPanel | undefined;

// The status bar entry: an always-available way to open the diagram, and a place where the
// webview reports that it is parsing (see "vscode/Status" below).
let statusBarItem: vscode.StatusBarItem | undefined;

function setStatus(state: string): void {
    if (!statusBarItem)
        return;
    if (state === "parsing") {
        statusBarItem.text = "$(sync~spin) Dependinator";
        statusBarItem.tooltip = "Dependinator is parsing the solution …";
        return;
    }
    statusBarItem.text = "$(type-hierarchy-sub) Dependinator";
    statusBarItem.tooltip = "Open the Dependinator dependency map";
}

// Follow the active editor: reveal the node for the file the user switched to, debounced so
// flipping through tabs does not fire a navigation per tab. Only while the diagram is visible
// and the setting is on.
let followTimer: ReturnType<typeof setTimeout> | undefined;

// The document the diagram was last pointed at, by following or by "Show source" opening it.
// Focusing that editor again (after a click in the diagram, or because the diagram just opened
// it) is not a switch, so it is not followed: it would jump the diagram back and drop a line
// selection.
let lastShownDocument: string | undefined;

function followActiveEditor(editor: vscode.TextEditor | undefined): void {
    if (!editor || !activePanel || !activePanel.visible)
        return;
    if (!vsCodeSettings.readSettings().followActiveEditor)
        return;
    if (editor.document.uri.toString() === lastShownDocument)
        return;

    if (followTimer)
        clearTimeout(followTimer);
    followTimer = setTimeout(() => {
        followTimer = undefined;
        sendShowNodeForEditor(editor);
    }, 300);
}

// Latch that gates UI->LSP messages until the server has sent "ui/lspReady".
// Resettable because vscode-languageclient restarts a crashed server, which sends
// a fresh "ui/lspReady" once it has initialized again.
let lspReady = false;
let resolveLspReady: (() => void) | undefined;
let lspReadyPromise = createLspReadyLatch();

function createLspReadyLatch(): Promise<void> {
    return new Promise<void>(resolve => {
        resolveLspReady = resolve;
    });
}

function markLspReady(): void {
    lspReady = true;
    resolveLspReady?.();
    resolveLspReady = undefined;
}

function resetLspReady(): void {
    if (!lspReady)
        return;

    lspReady = false;
    lspReadyPromise = createLspReadyLatch();
}

async function waitForLspReady(): Promise<void> {
    if (lspReady)
        return;
    await lspReadyPromise;
}

const scriptLanguageIds = ["typescript", "typescriptreact", "javascript", "javascriptreact"];
const scriptFileNames = ["tsconfig.json", "jsconfig.json", "package.json"];

/** True for a file of a TypeScript or JavaScript project: a source file, or the file that defines the project. */
function isScriptFile(path: string): boolean {
    const lowerPath = path.toLowerCase();
    const fileName = lowerPath.substring(lowerPath.lastIndexOf("/") + 1);
    return /\.(ts|tsx|mts|cts|js|jsx|mjs|cjs)$/.test(fileName) || scriptFileNames.includes(fileName);
}

/**
 * The kind of a changed file, as the UI is told it: "script" for a TypeScript or JavaScript
 * project's files, "bicep" for Bicep files and "code" for the others (a solution's files).
 */
function changeKindOf(path: string): string {
    if (isScriptFile(path))
        return "script";
    return isBicepFile(path) ? "bicep" : "code";
}

function isBicepFile(path: string): boolean {
    return /\.(bicep|bicepparam)$/i.test(path);
}

/**
 * True when a change to the file can change which sources the workspace has (the models the
 * UI lists). A file that can make a source and is added or removed: a solution, a Bicep file,
 * a script project's config, or a script file (a plain JavaScript project is a package.json
 * with source files). And a change in a file that says which files are sources: a Bicep file
 * (the deployments are the Bicep files no other one uses as a module) and a script project's
 * config (the projects among its "references" are not sources of their own).
 */
function canChangeSources(path: string, isAddedOrRemoved: boolean): boolean {
    const lowerPath = path.toLowerCase();
    const fileName = lowerPath.substring(lowerPath.lastIndexOf("/") + 1);
    if (fileName.endsWith(".bicep") || scriptFileNames.includes(fileName))
        return true;
    return isAddedOrRemoved && (/\.slnx?$/.test(fileName) || isScriptFile(path));
}

/** True for documents the model is parsed from: C# sources, Bicep files, and TypeScript and JavaScript files. */
function isSourceDocument(document: vscode.TextDocument): boolean {
    if (document.languageId === "csharp" || document.languageId === "bicep" || scriptLanguageIds.includes(document.languageId))
        return true;

    const fileName = document.fileName.toLowerCase();
    return fileName.endsWith(".cs") || fileName.endsWith(".bicep") || isScriptFile(document.uri.path);
}

function getDocumentPath(document: vscode.TextDocument): string | undefined {
    if (document.uri.scheme === "file" || document.uri.scheme === "vscode-remote")
        return document.uri.fsPath;

    const uri = document.uri.toString();
    return uri.length > 0 ? uri : undefined;
}

/** Asks the webview UI to reveal the node for the active source editor's file and line. */
function sendShowNodeForEditor(editor: vscode.TextEditor | undefined): void {
    if (!editor || !activePanel)
        return;

    if (!isSourceDocument(editor.document))
        return;

    const path = getDocumentPath(editor.document);
    if (!path)
        return;

    const line = editor.selection.active.line + 1;
    lastShownDocument = editor.document.uri.toString();
    activePanel.webview.postMessage({
        type: "ui/ShowNode",
        message: `${path}@${line}`
    });
}

// Path segments that never affect the parsed model; also guards against
// parse→change→parse loops since design-time builds can write under obj/.
const autoRefreshIgnoredSegments = ["/obj/", "/bin/", "/node_modules/", "/.git/"];

// What a TypeScript or JavaScript project builds, which is not its source.
const scriptOutputSegments = ["/dist/", "/out/", "/build/", "/coverage/"];

function isAutoRefreshRelevant(uri: vscode.Uri): boolean {
    // The path within the workspace: a workspace that is itself below a folder named "build"
    // or "bin" has source files all the same.
    const path = "/" + vscode.workspace.asRelativePath(uri, false).replace(/\\/g, "/").toLowerCase();
    if (autoRefreshIgnoredSegments.some(segment => path.includes(segment)))
        return false;
    return !isScriptFile(path) || !scriptOutputSegments.some(segment => path.includes(segment));
}

/**
 * The roots of the git repos that the workspace folders are inside of (not the folders that are
 * repo roots themselves): the nearest folder above each that has a `.git`.
 */
async function repoRootsAboveWorkspace(): Promise<vscode.Uri[]> {
    const roots = new Map<string, vscode.Uri>();
    for (const folder of vscode.workspace.workspaceFolders ?? []) {
        let current = folder.uri;
        let isWorkspaceFolder = true;
        for (;;) {
            if (await exists(vscode.Uri.joinPath(current, ".git"))) {
                if (!isWorkspaceFolder)
                    roots.set(current.toString(), current);
                break;
            }
            const parent = vscode.Uri.joinPath(current, "..");
            if (parent.path === current.path)
                break;
            current = parent;
            isWorkspaceFolder = false;
        }
    }
    return [...roots.values()];
}

async function exists(uri: vscode.Uri): Promise<boolean> {
    try {
        await vscode.workspace.fs.stat(uri);
        return true;
    } catch {
        return false;
    }
}

/**
 * Watches workspace source files and, a few seconds after the last change, asks the webview UI
 * to refresh (same as the Refresh toolbar button), or, with auto refresh off, to show that the
 * source has changed. Switching auto refresh back on refreshes changes seen while it was off.
 * Returns the disposables owning the watcher, its pending debounce timer and the config listener.
 */
function registerAutoRefresh(panel: vscode.WebviewPanel): vscode.Disposable {
    const watcher = vscode.workspace.createFileSystemWatcher(
        "**/{*.cs,*.csproj,*.sln,*.slnx,*.bicep,*.bicepparam,*.ts,*.tsx,*.mts,*.cts,*.js,*.jsx,*.mjs,*.cjs,tsconfig.json,jsconfig.json,package.json}"
    );
    let pendingTimer: ReturnType<typeof setTimeout> | undefined;
    let hasUnrefreshedChanges = false;
    // The kinds of the changed files, sent with the message (changeKindOf). The UI ignores a
    // change of the kind its model is not parsed from: a JavaScript build must not re-parse a
    // C# solution, and a model of the whole workspace parses only its sources of those kinds.
    // "sources" is added when the workspace can have got or lost a source (canChangeSources):
    // the UI then lists them again.
    const changedKinds = new Set<string>();
    // The kinds the UI was told of while auto refresh was off: refreshed when it is switched on
    const unrefreshedKinds = new Set<string>();

    const refresh = (): void => {
        hasUnrefreshedChanges = false;
        // This refresh covers the changes a pending timer waits to report
        if (pendingTimer) {
            clearTimeout(pendingTimer);
            pendingTimer = undefined;
        }
        const kinds = [...new Set([...unrefreshedKinds, ...changedKinds])].join(",");
        unrefreshedKinds.clear();
        changedKinds.clear();
        if (kinds === "")
            return; // Nothing changed: no kinds would mean every kind to the UI
        logger.log("Source files changed, refreshing diagram");
        panel.webview.postMessage({ type: "ui/refresh", message: kinds });
    };

    const onFileEvent = (uri: vscode.Uri, isAddedOrRemoved: boolean): void => {
        if (!isAutoRefreshRelevant(uri))
            return;
        changedKinds.add(changeKindOf(uri.path));
        if (canChangeSources(uri.path, isAddedOrRemoved))
            changedKinds.add("sources");

        const delaySeconds = vsCodeSettings.readSettings().autoRefreshDelaySeconds;
        if (pendingTimer)
            clearTimeout(pendingTimer);
        pendingTimer = setTimeout(() => {
            pendingTimer = undefined;
            if (vsCodeSettings.readSettings().autoRefreshEnabled) {
                refresh();
                return;
            }
            // Manual mode: only mark the diagram as out of date (a dot on the Re-parse button),
            // with the kinds changed since the last message: an earlier change of another kind
            // must not mark a model that has been re-parsed since.
            hasUnrefreshedChanges = true;
            const kinds = [...changedKinds].join(",");
            changedKinds.forEach(kind => unrefreshedKinds.add(kind));
            changedKinds.clear();
            panel.webview.postMessage({ type: "ui/sourceChanged", message: kinds });
        }, delaySeconds * 1000);
    };

    const configListener = vscode.workspace.onDidChangeConfiguration(e => {
        if (vsCodeSettings.affectsAutoRefreshEnabled(e)
            && hasUnrefreshedChanges && vsCodeSettings.readSettings().autoRefreshEnabled)
            refresh();
    });

    watcher.onDidCreate(uri => onFileEvent(uri, true));
    watcher.onDidChange(uri => onFileEvent(uri, false));
    watcher.onDidDelete(uri => onFileEvent(uri, true));

    // The files of a diagram that is shared through the repo (its layout and rules): a pull, a
    // branch switch or a teammate's commit changes them, and the UI then brings the diagram in
    // line, whether automatic refresh is on or not (it is no parse). The UI's own writes come
    // back here too; it sees that they say nothing new.
    const modelFilesWatcher = vscode.workspace.createFileSystemWatcher("**/.dependinator/*.{rules,layout}");
    let modelFilesTimer: ReturnType<typeof setTimeout> | undefined;
    const onModelFilesEvent = (): void => {
        if (modelFilesTimer)
            clearTimeout(modelFilesTimer);
        // A checkout writes the files one after the other
        modelFilesTimer = setTimeout(() => {
            modelFilesTimer = undefined;
            panel.webview.postMessage({ type: "ui/modelFilesChanged", message: "" });
        }, 500);
    };
    const modelFilesWatchers = [modelFilesWatcher];
    const watchModelFiles = (filesWatcher: vscode.FileSystemWatcher): void => {
        filesWatcher.onDidCreate(onModelFilesEvent);
        filesWatcher.onDidChange(onModelFilesEvent);
        filesWatcher.onDidDelete(onModelFilesEvent);
    };
    watchModelFiles(modelFilesWatcher);

    // The branch that is checked out: a switch that changes neither the code nor the diagram's
    // files is seen by no other watcher, and the device sync asks which branch its edits are
    // of. Git replaces .git/HEAD on a checkout. (A worktree's HEAD is outside the folder: there
    // the sync notices at its next check.)
    let headTimer: ReturnType<typeof setTimeout> | undefined;
    const onHeadEvent = (): void => {
        if (headTimer)
            clearTimeout(headTimer);
        headTimer = setTimeout(() => {
            headTimer = undefined;
            panel.webview.postMessage({ type: "ui/repoHeadChanged", message: "" });
        }, 500);
    };
    const watchHead = (folder: vscode.Uri): void => {
        const headWatcher = vscode.workspace.createFileSystemWatcher(new vscode.RelativePattern(folder, ".git/HEAD"));
        headWatcher.onDidCreate(onHeadEvent);
        headWatcher.onDidChange(onHeadEvent);
        modelFilesWatchers.push(headWatcher);
    };
    (vscode.workspace.workspaceFolders ?? []).forEach(folder => watchHead(folder.uri));
    // The files are at the root of the repo, which can be above the folder that is open: the
    // pattern above only sees files in the workspace folders.
    let isDisposed = false;
    void repoRootsAboveWorkspace().then(roots => {
        if (isDisposed)
            return;
        for (const root of roots) {
            const rootWatcher = vscode.workspace.createFileSystemWatcher(
                new vscode.RelativePattern(root, ".dependinator/*.{rules,layout}")
            );
            modelFilesWatchers.push(rootWatcher);
            watchModelFiles(rootWatcher);
            watchHead(root);
        }
    });

    return new vscode.Disposable(() => {
        if (pendingTimer)
            clearTimeout(pendingTimer);
        if (modelFilesTimer)
            clearTimeout(modelFilesTimer);
        if (headTimer)
            clearTimeout(headTimer);
        configListener.dispose();
        watcher.dispose();
        isDisposed = true;
        modelFilesWatchers.forEach(filesWatcher => filesWatcher.dispose());
    });
}

/** Opens a source file at a "<file-path>@<line>" location beside the webview. */
async function showEditorForLocation(fileLocation: string, panel: vscode.WebviewPanel): Promise<void> {
    if (fileLocation.length === 0) {
        logger.warn("ShowEditor called with empty file location");
        return;
    }

    const atIndex = fileLocation.lastIndexOf("@");
    const filePath = atIndex > 0 ? fileLocation.slice(0, atIndex) : fileLocation;
    const lineText = atIndex > 0 ? fileLocation.slice(atIndex + 1) : "";
    const parsedLine = Number.parseInt(lineText, 10);
    const line = Number.isFinite(parsedLine) && parsedLine > 0 ? parsedLine : 1;

    const uri = filePath.startsWith("file:")
        || filePath.startsWith("vscode-remote:")
        || filePath.startsWith("vscode-userdata:")
        ? vscode.Uri.parse(filePath)
        : vscode.Uri.file(filePath);

    try {
        const document = await vscode.workspace.openTextDocument(uri);
        // Set before showing: the active-editor event fires while the editor opens.
        lastShownDocument = document.uri.toString();
        const editor = await vscode.window.showTextDocument(document, {
            preview: false,
            viewColumn: findOtherViewColumn(panel.viewColumn)
        });
        const lineIndex = Math.max(0, line - 1);
        const position = new vscode.Position(lineIndex, 0);
        editor.selection = new vscode.Selection(position, position);
        editor.revealRange(
            new vscode.Range(position, position),
            vscode.TextEditorRevealType.InCenter
        );
    } catch (error) {
        logger.error("Failed to open editor for", fileLocation, error);
        vscode.window.showErrorMessage(`Dependinator: Could not open ${fileLocation}`);
    }
}

/**
 * Saves a file exported by the webview UI (e.g. an exported diagram image) via a save dialog.
 * The webview cannot download files itself (<a download> is blocked), so it sends the content
 * as base64 in a "vscode/SaveFile" message.
 */
async function saveFileFromWebview(message: unknown): Promise<void> {
    const { fileName, base64 } = (message ?? {}) as { fileName?: unknown; base64?: unknown };
    if (typeof fileName !== "string" || typeof base64 !== "string" || base64.length === 0) {
        logger.warn("SaveFile called with invalid message");
        return;
    }

    const workspaceFolder = vscode.workspace.workspaceFolders?.[0]?.uri;
    const defaultUri = workspaceFolder
        ? vscode.Uri.joinPath(workspaceFolder, fileName)
        : vscode.Uri.file(fileName);

    const targetUri = await vscode.window.showSaveDialog({ defaultUri });
    if (!targetUri)
        return;

    try {
        await vscode.workspace.fs.writeFile(targetUri, Buffer.from(base64, "base64"));
    } catch (error) {
        logger.error("Failed to save file", fileName, error);
        vscode.window.showErrorMessage(`Dependinator: Could not save ${fileName}`);
    }
}

/** Extension entry point: registers commands and starts the language server. */
export async function activate(context: vscode.ExtensionContext): Promise<void> {
    logger.log("Activating extension");
    const installCommand = vscode.commands.registerCommand(installInDevContainerCommandId, async () => {
        const workspaceFolder = vscode.workspace.workspaceFolders?.[0]?.uri;
        const isRemoteWorkspace = !!workspaceFolder && workspaceFolder.scheme !== "file";
        const isRemoteExtensionHost = context.extensionUri.scheme !== "file";

        if (isRemoteExtensionHost) {
            vscode.window.showInformationMessage("Dependinator is already installed in the dev container.");
            return;
        }

        if (!isRemoteWorkspace) {
            vscode.window.showInformationMessage(
                "Open a Dev Container workspace to install Dependinator in the container."
            );
            return;
        }

        try {
            await vscode.commands.executeCommand("workbench.view.extensions");
            await vscode.commands.executeCommand("workbench.extensions.search", `@id:${extensionId}`);
        } catch (error) {
            logger.warn("Failed to open Extensions view for dev container install.", error);
            await vscode.commands.executeCommand("workbench.view.extensions");
        }

        vscode.window.showInformationMessage(
            "In the Extensions view, select Dependinator and choose Install in Dev Container."
        );
    });
    context.subscriptions.push(installCommand);

    // The web extension host (vscode.dev, the browser bundle) can't start a .NET process, so
    // skip the server there. Not `vscode.env.uiKind`: that is Web for a codespace opened in the
    // browser too, where this extension runs in Node on the codespace and the server starts fine.
    const isWeb = IS_WEB_EXTENSION_HOST;

    // The MCP server runs in the LSP; its module runs claude, so it is node-only like cloud sync auth.
    if (!isWeb) {
        try {
            const mcpServer = await import("./mcpServer");
            mcpServer.registerMcpServerProvider(context);
        } catch (error) {
            logger.error("Dependinator MCP server registration failed", error);
        }
    }
    languageClientPromise = isWeb
        ? Promise.resolve(undefined)
        : startLanguageServer(context).catch(error => {
            logger.error("Dependinator language server failed to start", error);
            return undefined;
        });

    languageClientPromise.then(async client => {
        languageClient = client;
        if (!client)
            return;

        registerLanguageClientLogging(client);
        registerUiMessageForwarding(client, () => activePanel?.webview, markLspReady);
        client.onDidChangeState(event => {
            // State.Running === 2 (compared numerically to keep this module free of
            // vscode-languageclient value imports, which the web bundle cannot load).
            if (event.newState !== 2)
                resetLspReady();
        });

        // Before the awaited import below, so the UI's first AI dialog finds it registered.
        languageModels.registerLanguageModels(client);

        // Cloud sync auth handlers are node-only; loaded dynamically like the LSP itself.
        try {
            const cloudSyncAuth = await import("./cloudSyncAuth");
            cloudSyncAuth.registerCloudSyncAuth(client, context);
        } catch (error) {
            logger.error("Dependinator cloud sync auth failed to initialize", error);
        }
        claudeApiKey.registerClaudeApiKey(client, context);
    });

    // Opens (or reveals) the webview hosting the WASM UI and shows the active editor's node.
    const openPanel = async (): Promise<void> => {
        logger.log("Running command Open Dependinator");
        const activeTextEditor = vscode.window.activeTextEditor;
        if (activePanel) {
            activePanel.reveal(activePanel.viewColumn ?? vscode.ViewColumn.One);
            sendShowNodeForEditor(activeTextEditor);
            return;
        }
        const panel = createDependinatorWebviewPanel(context);

        // The webview UI isn't ready to handle ui/ShowNode until the diagram has loaded,
        // so remember the editor active at open time and reveal its node when the UI
        // reports "vscode/DiagramLoaded".
        let pendingShowNodeEditor: vscode.TextEditor | undefined = activeTextEditor;

        activePanel = panel;
        const autoRefresh = registerAutoRefresh(panel);
        const settingsForwarding = vsCodeSettings.registerSettingsChangeForwarding(panel.webview);
        panel.onDidDispose(() => {
            autoRefresh.dispose();
            settingsForwarding.dispose();
            if (activePanel === panel)
                activePanel = undefined;
            setStatus("idle");
        });

        registerWebviewMessageHandler(panel, async (message: WebviewMessage) => {
            if (message.type === "vscode/DiagramLoaded") {
                const editor = pendingShowNodeEditor;
                pendingShowNodeEditor = undefined;
                sendShowNodeForEditor(editor);
                return;
            }

            if (message.type === "vscode/SaveFile") {
                await saveFileFromWebview(message.message);
                return;
            }

            if (message.type === "vscode/Status") {
                setStatus(String(message.message ?? "idle"));
                return;
            }

            // The Settings dialog's VS Code section (vsCodeSettings.ts)
            if (message.type === "vscode/GetSettings") {
                vsCodeSettings.sendSettings(panel.webview);
                return;
            }

            if (message.type === "vscode/SetSetting") {
                await vsCodeSettings.setSetting(message.message, panel.webview);
                return;
            }

            if (message.type === "vscode/CopyToClipboard") {
                await vscode.env.clipboard.writeText(String(message.message ?? ""));
                return;
            }

            if (message.type === "vscode/OpenExternal") {
                const url = String(message.message ?? "");
                // Pass the string itself: openExternal accepts one at runtime and opens it
                // verbatim, while Uri.parse(url).toString() decodes and re-encodes the query,
                // which turns an escaped '+', '&' or '=' in a prefilled issue url into a
                // separator or space.
                if (url)
                    await vscode.env.openExternal(url as unknown as vscode.Uri);
                return;
            }

            if (message.type === "vscode/ShowEditor") {
                await showEditorForLocation(String(message.message ?? ""), panel);
                return;
            }

            if (message.type !== "lsp/message")
                return;

            // Messages from WebView UI to language server
            const client = await languageClientPromise;
            if (!client) {
                logger.error("No language client to send message to");
                // Forward error message back to WebView UI
                panel.webview.postMessage({
                    type: "ui/error",
                    message: "Language server unavailable"
                });
                return;
            }

            try {
                await waitForLspReady();
                // Forward messages to language server (from WebView UI)
                await client.sendNotification("lsp/message", {
                    message: message.message
                });
            } catch (error) {
                logger.error("Failed to send message to language server", error);
                // Forward error message back to WebView UI
                panel.webview.postMessage({
                    type: "ui/error",
                    message: String(error)
                });
            }
        });
    };

    statusBarItem = vscode.window.createStatusBarItem(vscode.StatusBarAlignment.Right, 50);
    statusBarItem.command = commandId;
    setStatus("idle");
    statusBarItem.show();

    context.subscriptions.push(
        statusBarItem,
        vscode.commands.registerCommand(commandId, openPanel),
        vscode.commands.registerCommand(browserToolbarCommandId, openPanel),
        vscode.commands.registerCommand(revealCommandId, openPanel),
        vscode.commands.registerCommand(refreshCommandId, () => {
            if (!activePanel) {
                vscode.window.showInformationMessage("Open Dependinator first (Dependinator: Open).");
                return;
            }
            activePanel.webview.postMessage({ type: "ui/refresh", message: "" });
        }),
        vscode.commands.registerCommand(claudeApiKey.setClaudeApiKeyCommandId, async () => {
            if (await claudeApiKey.askForApiKeyAsync(context))
                vscode.window.showInformationMessage("Dependinator: The Claude API key is saved.");
        }),
        // The id is mcpServer.connectClaudeCodeCommandId, written out: the web bundle cannot load that module.
        vscode.commands.registerCommand("dependinator.connectClaudeCode", async () => {
            if (isWeb) {
                vscode.window.showInformationMessage("Dependinator: Claude Code needs VS Code on the desktop.");
                return;
            }
            const mcpServer = await import("./mcpServer");
            await mcpServer.connectClaudeCode(context);
        }),
        vscode.commands.registerCommand(searchCommandId, async () => {
            // With the diagram already open the search dialog opens right away; otherwise the
            // diagram opens first (the UI is not listening before it has loaded).
            const wasOpen = !!activePanel;
            await openPanel();
            if (wasOpen)
                activePanel?.webview.postMessage({ type: "ui/search", message: "" });
        }),
        vscode.window.onDidChangeActiveTextEditor(followActiveEditor)
    );
}

/** Extension shutdown: stops the language server. */
export async function deactivate(): Promise<void> {
    if (languageClient) {
        await languageClient.stop();
    }
}

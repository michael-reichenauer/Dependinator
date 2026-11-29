import * as vscode from "vscode";
import type { WebviewMessage } from "./types";

const viewType = "dependinator.webview";

export type WebviewMessageHandler = (
    message: WebviewMessage,
    panel: vscode.WebviewPanel
) => void | Promise<void>;

/** Creates the webview panel that hosts the bundled Blazor WASM UI. */
export function createDependinatorWebviewPanel(
    context: vscode.ExtensionContext
): vscode.WebviewPanel {
    const targetColumn = findOtherViewColumn(vscode.window.tabGroups.activeTabGroup.viewColumn);
    const panel = vscode.window.createWebviewPanel(
        viewType,
        "Dependinator",
        targetColumn,
        {
            enableScripts: true,
            retainContextWhenHidden: true,
            localResourceRoots: [vscode.Uri.joinPath(context.extensionUri, "media")]
        }
    );
    // Same glyph as the editor toolbar button; the "-dark" file has dark edges for light themes.
    panel.iconPath = {
        light: vscode.Uri.joinPath(context.extensionUri, "resources", "icon-tree-dark.svg"),
        dark: vscode.Uri.joinPath(context.extensionUri, "resources", "icon-tree-light.svg")
    };

    panel.webview.html = getWebviewHtml(
        panel.webview,
        context.extensionUri,
        context.extension.packageJSON.version ?? ""
    );
    return panel;
}

/**
 * Finds a view column other than the excluded one so editors and the webview end up
 * side by side; falls back to a split when there is no other tab group yet.
 */
export function findOtherViewColumn(excludeColumn: vscode.ViewColumn | undefined): vscode.ViewColumn {
    const otherGroup = vscode.window.tabGroups.all.find(group => {
        const groupColumn = group.viewColumn;
        return groupColumn !== undefined
            && excludeColumn !== undefined
            && groupColumn !== excludeColumn;
    });

    if (otherGroup?.viewColumn !== undefined)
        return otherGroup.viewColumn;

    return vscode.ViewColumn.Beside;
}

/** Forwards typed messages posted by the WASM UI to the given handler. */
export function registerWebviewMessageHandler(
    panel: vscode.WebviewPanel,
    handler: WebviewMessageHandler
): void {
    panel.webview.onDidReceiveMessage(message => {
        if (!message || typeof message.type !== "string")
            return;
        return handler(message, panel);
    });
}

// The editor and OS the extension runs in, for prefilled issue reports (getEnvironmentInfo
// in jsInterop.js).
function getHostInfo() {
    return {
        appName: vscode.env.appName,
        vscodeVersion: vscode.version,
        uiKind: vscode.env.uiKind === vscode.UIKind.Web ? "web" : "desktop",
        remoteName: vscode.env.remoteName ?? "",
        // No `process` in the web extension host (vscode.dev), which bundles this file too.
        platform: typeof process !== "undefined" ? `${process.platform} ${process.arch}` : "browser"
    };
}

// The webview's own copy of Dependinator.Wasm's index.html: a stylesheet or loading markup
// added there must be added here too.
function getWebviewHtml(
    webview: vscode.Webview,
    extensionUri: vscode.Uri,
    extensionVersion: string
): string {
    // Use a webview-safe URI for bundled assets.
    const mediaUri = webview.asWebviewUri(vscode.Uri.joinPath(extensionUri, "media"));
    const baseUri = `${mediaUri.toString()}/`;
    const cspSource = webview.cspSource;
    const nonce = getNonce();

    return `<!DOCTYPE html>
<html lang="en">
<head>
    <meta charset="utf-8" />
    <meta http-equiv="Content-Security-Policy" content="default-src 'none'; img-src ${cspSource} data:; style-src ${cspSource} 'unsafe-inline'; font-src ${cspSource}; script-src ${cspSource} 'nonce-${nonce}' 'wasm-unsafe-eval' 'unsafe-eval'; connect-src ${cspSource}; worker-src ${cspSource} blob:;" />
    <meta name="viewport" content="width=device-width, initial-scale=1, maximum-scale=1, user-scalable=no" />
    <title>Dependinator</title>
    <base href="./" />
    <link href="${baseUri}_content/MudBlazor/MudBlazor.min.css" rel="stylesheet" />
    <!-- The styles of the loading ring below; without them it is a large black circle. -->
    <link href="${baseUri}css/app.css" rel="stylesheet" />
    <link href="${baseUri}_content/Dependinator.UI/css/dependinator.css" rel="stylesheet" />
    <link href="${baseUri}Dependinator.Wasm.styles.css" rel="stylesheet" />
    <link rel="icon" type="image/png" href="${baseUri}favicon.png" />
    <style>
        body {
            overflow: hidden;
        }
    </style>
</head>
<body>
    <script nonce="${nonce}">
        // Paint the last used theme's background before Blazor boots (the app stores it, see
        // applyTheme in jsInterop.js), Light (the default) until then; the app takes over from
        // there and follows the editor theme when the user picked System (watchSystemTheme).
        (function () {
            var isDark = false;
            try { isDark = localStorage.getItem("dep-theme") === "dark"; } catch (e) { }
            document.documentElement.setAttribute("data-theme", isDark ? "dark" : "light");
            document.body.style.backgroundColor = isDark ? "#101113" : "#FAFAFA";
        })();
    </script>
    <div id="app">
        <svg class="loading-progress">
            <circle r="40%" cx="50%" cy="50%" />
            <circle r="40%" cx="50%" cy="50%" />
        </svg>
        <div class="loading-progress-text"></div>
    </div>

    <div id="blazor-error-ui">
        An unhandled error has occurred.
        <a href="" class="reload">Reload</a>
        <a class="dismiss">x</a>
    </div>

    <script nonce="${nonce}">
        // Bridge base URL and VS Code messaging into the WASM app.
        const dependinatorBaseUri = "${baseUri}";
        const vscode = acquireVsCodeApi();
        window.dependinator = {
            getBaseUri: () => dependinatorBaseUri,
            postMessage: (message) => vscode.postMessage(message),
            extensionVersion: "${extensionVersion}",
            hostInfo: ${JSON.stringify(getHostInfo()).replace(/</g, "\\u003c")}
        };

        // Replace setTimeout/setInterval with Web Worker-backed versions.
        // Chromium can throttle the webview's renderer process timers to 1000ms
        // minimum (cross-origin iframe / background process classification).
        // Web Worker timers are exempt from this throttling by spec.
        // This must run before Blazor loads so all .NET timers (Task.Delay,
        // Timer, Debouncer, etc.) automatically use unthrottled timers.
        (function() {
            var w = new Worker(URL.createObjectURL(new Blob([\`
                var timers = new Map();
                self.onmessage = function(e) {
                    var d = e.data, id = d.id;
                    if (d.type === 'set') {
                        timers.set(id, setTimeout(function() {
                            timers.delete(id);
                            self.postMessage(id);
                        }, d.ms));
                    } else if (d.type === 'clear') {
                        var t = timers.get(id);
                        if (t !== undefined) { clearTimeout(t); timers.delete(id); }
                    } else if (d.type === 'setI') {
                        timers.set(id, setInterval(function() {
                            self.postMessage(id);
                        }, d.ms));
                    } else if (d.type === 'clearI') {
                        var t = timers.get(id);
                        if (t !== undefined) { clearInterval(t); timers.delete(id); }
                    }
                };
            \`], { type: 'application/javascript' })));
            var cbs = new Map(), nextId = 1;
            w.onmessage = function(e) {
                var cb = cbs.get(e.data);
                if (cb) {
                    if (!cb.iv) cbs.delete(e.data);
                    cb.fn();
                }
            };
            globalThis.setTimeout = function(fn, ms) {
                if (typeof fn !== 'function') return;
                var args = arguments.length > 2 ? Array.prototype.slice.call(arguments, 2) : null;
                var id = nextId++;
                cbs.set(id, { fn: args ? function() { fn.apply(null, args); } : fn, iv: false });
                w.postMessage({ type: 'set', id: id, ms: (ms | 0) });
                return id;
            };
            globalThis.clearTimeout = function(id) {
                cbs.delete(id);
                w.postMessage({ type: 'clear', id: id });
            };
            globalThis.setInterval = function(fn, ms) {
                if (typeof fn !== 'function') return;
                var args = arguments.length > 2 ? Array.prototype.slice.call(arguments, 2) : null;
                var id = nextId++;
                cbs.set(id, { fn: args ? function() { fn.apply(null, args); } : fn, iv: true });
                w.postMessage({ type: 'setI', id: id, ms: (ms | 0) });
                return id;
            };
            globalThis.clearInterval = function(id) {
                cbs.delete(id);
                w.postMessage({ type: 'clearI', id: id });
            };
        })();
    </script>
    <script nonce="${nonce}" src="${baseUri}_framework/blazor.webassembly.js" autostart="false"></script>
    <script nonce="${nonce}">
        Blazor.start({
            loadBootResource: function (type, name, defaultUri, integrity) {
                const url = new URL(defaultUri, dependinatorBaseUri);
                return url.toString();
            }
        });
    </script>
    <script nonce="${nonce}" src="${baseUri}_content/MudBlazor/MudBlazor.min.js"></script>
</body>
</html>`;
}

// CSP needs a nonce for inline scripts.
function getNonce(): string {
    const possible = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789";
    let text = "";
    for (let i = 0; i < 32; i++) {
        text += possible.charAt(Math.floor(Math.random() * possible.length));
    }
    return text;
}

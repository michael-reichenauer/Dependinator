export function showPrompt(message) {
  return prompt(message, 'Type anything here');
}

export function waitForAnimationFrame() {
  return new Promise(resolve => requestAnimationFrame(resolve));
}

// iOS Safari can fire "resize" on a rotation before window.innerWidth/innerHeight hold the new
// size, and nothing once they settle, so the canvas kept its landscape width in portrait (#100).
// So also listen to orientationchange and to the page's own size, and check again once the size
// has settled. The .NET side debounces the calls and acts only when the size has changed.
const resizeSettleMs = 500;

export function listenToWindowResize(elementId, instance, functionName) {
  let settleTimer = null;

  function resizeEventHandler() {
    instance.invokeMethodAsync(functionName);
    clearTimeout(settleTimer);
    settleTimer = setTimeout(() => instance.invokeMethodAsync(functionName), resizeSettleMs);
  }

  window.addEventListener("resize", resizeEventHandler);
  window.addEventListener("orientationchange", resizeEventHandler);
  if (typeof ResizeObserver !== "undefined") {
    new ResizeObserver(resizeEventHandler).observe(document.documentElement);
  }
}

// The app's keyboard shortcuts, forwarded to KeyboardService as (key, ctrl, shift, alt).
// Only listed keys are forwarded (and their browser default prevented), and never while a
// text field, a dialog or an open menu owns the keyboard: MudBlazor dialogs/menus handle
// Escape and arrows themselves, and a Delete typed into the note dialog must stay a Delete.
// Note: in a normal browser tab Ctrl+T (new tab) is owned by the browser chrome and never
// reaches the page; it works in the VS Code webview. Cmd counts as Ctrl on macOS.
const shortcutKeys = new Set([
  "Escape", "Delete", "Backspace", "Home",
  "ArrowUp", "ArrowDown", "ArrowLeft", "ArrowRight",
  "+", "-", "=", "0",
]);
const ctrlShortcutKeys = new Set(["f", "t", "z", "y", "0", "+", "-", "="]);

export function listenToKeyboard(instance, functionName) {
  document.addEventListener("keydown", function (e) {
    const target = e.target;
    if (target && (target.isContentEditable || /^(INPUT|TEXTAREA|SELECT)$/.test(target.tagName)))
      return;
    // Dialogs and open menus own the keyboard (tooltips are popovers too, but not menus).
    if (document.querySelector(".mud-dialog-container, .mud-popover-open .mud-list, .mud-popover-open .mud-menu-list"))
      return;

    const ctrl = e.ctrlKey || e.metaKey;
    const key = ctrl ? e.key.toLowerCase() : e.key;
    const isShortcut = ctrl ? ctrlShortcutKeys.has(key) : shortcutKeys.has(key);
    if (!isShortcut)
      return;
    // Alt combos are left to the browser/VS Code, except Alt+Left/Right (view history back/
    // forward) and Alt+Up (zoom out one container level).
    if (e.altKey && key !== "ArrowLeft" && key !== "ArrowRight" && key !== "ArrowUp")
      return;

    e.preventDefault();
    instance.invokeMethodAsync(functionName, key, ctrl, e.shiftKey, e.altKey);
  });
}

// Reports whether the surrounding environment is dark and keeps reporting changes: the OS/
// browser color scheme, or, inside the VS Code webview, the editor theme kind (VS Code sets
// vscode-light / vscode-dark / vscode-high-contrast on the body and swaps them on change).
export function watchSystemTheme(instance, functionName) {
  const isVsCodeDark = () =>
    document.body.classList.contains("vscode-dark") || document.body.classList.contains("vscode-high-contrast");
  if (isVsCodeWebView()) {
    new MutationObserver(() => instance.invokeMethodAsync(functionName, isVsCodeDark()))
      .observe(document.body, { attributes: true, attributeFilter: ["class"] });
    return isVsCodeDark();
  }

  const query = window.matchMedia ? window.matchMedia("(prefers-color-scheme: dark)") : null;
  if (!query)
    return false;
  query.addEventListener("change", e => instance.invokeMethodAsync(functionName, e.matches));
  return query.matches;
}

// Applies the theme to the page around the app (the body behind the canvas, seen while
// loading and around dialogs). The choice is mirrored into localStorage so the host page can
// paint the right background before Blazor boots (see index.html / _Host.cshtml).
export function applyTheme(isDark) {
  document.documentElement.setAttribute("data-theme", isDark ? "dark" : "light");
  document.body.style.backgroundColor = isDark ? "#101113" : "#FAFAFA";
  try { localStorage.setItem("dep-theme", isDark ? "dark" : "light"); } catch (_) { }
}

export function preventDefaultTouchEvents(elementId) {
  // Prevent default touch events(scrolling, zooming, etc.), handled by the app
  document.getElementById(elementId).addEventListener('touchstart', function (e) {
    e.preventDefault();
  }, { passive: false });
  document.getElementById(elementId).addEventListener('touchmove', function (e) {
    e.preventDefault();
  }, { passive: false });
  document.getElementById(elementId).addEventListener('touchend', function (e) {
    e.preventDefault();
  }, { passive: false });
}

export function clickElement(elementId) {
  document.getElementById(elementId).click();
}

// WebKit/Safari fails to re-bind url(#gradient) paint servers inside <use> shadow
// trees after the diagram content subtree is replaced, leaving all icons without
// their gradient fills until reload. Re-attaching the <defs> node at its current
// position forces WebKit to re-resolve the references. No-op on other engines.
export function refreshSvgPaintServers(elementId) {
  if (!("webkitConvertPointFromNodeToPage" in window)) return;
  const svg = document.getElementById(elementId);
  const defs = svg?.querySelector("defs");
  if (defs) {
    defs.parentNode.insertBefore(defs, defs.nextSibling);
  }
}

export function openUrl(url) {
  window.open(url, "_blank", "noopener");
}

// Downloads a text file (e.g. an exported SVG). In the VS Code webview <a download> does not
// work, so the file is sent to the extension host, which shows a save dialog instead.
export function downloadFile(fileName, mimeType, text) {
  if (isVsCodeWebView()) {
    postVsCodeMessage({ type: "vscode/SaveFile", message: { fileName: fileName, base64: textToBase64(text) } });
    return;
  }
  downloadBlob(fileName, new Blob([text], { type: mimeType }));
}

// Rasterizes a standalone SVG document to a PNG at width*scale x height*scale and downloads
// it. The SVG is loaded via a data: URL, not a blob: URL — the VS Code webview CSP only
// allows img-src data:, and data: works in all hosts. The SVG document must have explicit
// width/height attributes, or Firefox refuses to draw it.
export function downloadSvgAsPng(fileName, svgText, width, height, scale) {
  return new Promise((resolve, reject) => {
    const image = new Image();
    image.onload = () => {
      try {
        const canvas = document.createElement("canvas");
        canvas.width = Math.round(width * scale);
        canvas.height = Math.round(height * scale);
        canvas.getContext("2d").drawImage(image, 0, 0, canvas.width, canvas.height);

        if (isVsCodeWebView()) {
          const dataUrl = canvas.toDataURL("image/png");
          const base64 = dataUrl.substring(dataUrl.indexOf(",") + 1);
          postVsCodeMessage({ type: "vscode/SaveFile", message: { fileName: fileName, base64: base64 } });
          resolve();
          return;
        }

        canvas.toBlob(blob => {
          if (!blob) {
            reject(new Error("Failed to create the PNG image"));
            return;
          }
          downloadBlob(fileName, blob);
          resolve();
        }, "image/png");
      } catch (error) {
        reject(error);
      }
    };
    image.onerror = () => reject(new Error("Failed to render the SVG image"));
    image.src = "data:image/svg+xml;charset=utf-8," + encodeURIComponent(svgText);
  });
}

function downloadBlob(fileName, blob) {
  const url = URL.createObjectURL(blob);
  const link = document.createElement("a");
  link.href = url;
  link.download = fileName;
  document.body.appendChild(link);
  link.click();
  link.remove();
  URL.revokeObjectURL(url);
}

function textToBase64(text) {
  const bytes = new TextEncoder().encode(text);
  let binary = "";
  bytes.forEach(byte => binary += String.fromCharCode(byte));
  return btoa(binary);
}

export function reloadPage() {
  location.reload();
}

// Marks the app as ready once the initial model has loaded and rendered, so UI/e2e
// tests can wait on [data-app-ready=true] instead of guessing with timeouts.
export function setAppReady(ready) {
  document.body.setAttribute("data-app-ready", ready ? "true" : "false");
}

// Marks a pending save (debounced or being written) of the model or its view, so UI/e2e tests
// can wait on [data-save-pending=false] before a reload instead of sleeping.
export function setSavePending(pending) {
  document.body.setAttribute("data-save-pending", pending ? "true" : "false");
}

export function postVsCodeMessage(message) {
  if (window.dependinator && typeof window.dependinator.postMessage === "function") {
    window.dependinator.postMessage(message);
    return true;
  }
  return false;
}

// Copies text to the clipboard; true when it worked. The async clipboard API needs a secure
// context and a user gesture (both given: https/localhost and a menu click); the hidden
// textarea is the fallback for browsers that still refuse it.
export async function copyToClipboard(text) {
  try {
    if (navigator.clipboard && window.isSecureContext) {
      await navigator.clipboard.writeText(text);
      return true;
    }
  } catch {
    // Fall through to the legacy path
  }
  try {
    const area = document.createElement("textarea");
    area.value = text;
    area.setAttribute("readonly", "");
    area.style.position = "fixed";
    area.style.opacity = "0";
    document.body.appendChild(area);
    area.select();
    const ok = document.execCommand("copy");
    document.body.removeChild(area);
    return ok;
  } catch {
    return false;
  }
}

export function isVsCodeWebView() {
  return !!(window.dependinator && typeof window.dependinator.postMessage === "function");
}

// The version of the VS Code extension hosting this webview, injected by the extension host.
export function getVsCodeExtensionVersion() {
  return (window.dependinator && window.dependinator.extensionVersion) || "";
}

// What the browser (and, in VS Code, the extension host) knows about the environment, as
// "Name: value" lines for a prefilled issue report (IssueReport.cs).
export function getEnvironmentInfo() {
  const lines = [];
  const host = window.dependinator && window.dependinator.hostInfo;
  if (host) {
    lines.push(`VS Code: ${host.appName} ${host.vscodeVersion} (${host.uiKind}, remote: ${host.remoteName || "none"})`);
    lines.push(`OS: ${host.platform}`);
  } else {
    // userAgentData is Chromium only; the user agent below has the OS in other browsers too.
    const platform = (navigator.userAgentData && navigator.userAgentData.platform) || navigator.platform;
    if (platform) lines.push(`OS: ${platform}`);
  }
  lines.push(`Browser: ${navigator.userAgent}`);
  lines.push(`Language: ${navigator.language}`);
  lines.push(`Window: ${window.innerWidth}x${window.innerHeight} @${window.devicePixelRatio}x`);
  return lines.join("\n");
}

export function listenToVsCodeMessages(instance, functionName) {
  window.addEventListener("message", (event) => {
    if (!event || !event.data || !event.data.type) {
      return;
    }

    instance.invokeMethodAsync(functionName, event.data);
  });
}

export function getBoundingRectangle(elementId) {
  var element = document.getElementById(elementId);
  if (element == null) {
    return null;
  }
  return elementId === "svgcanvas" ? canvasFrameRect(element) : element.getBoundingClientRect();
}

// Where the diagram canvas is on the page: the rect of the frame around the svg (Canvas.razor).
// While a pan or zoom moves the svg by a CSS transform (GestureTransform), the svg's own rect and
// its events' offsetX/offsetY are those of the moved element, not of the canvas on screen.
function canvasFrameRect(svg) {
  return (svg.parentElement ?? svg).getBoundingClientRect();
}

// Id of the topmost id-bearing element at a viewport point. Used to find the drop target of a
// drag-to-link gesture, since pointer capture keeps event.target at the drag-start element.
// Relies on overlays (e.g. the link-drag preview line) being pointer-events: none.
export function getElementIdAtPoint(x, y) {
  const element = document.elementFromPoint(x, y);
  if (element == null) {
    return "";
  }
  const withId = element.closest("[id]");
  return withId ? withId.id : "";
}

export function getWindowSizeDetails(parm) {
  var e = window, a = 'inner';

  if (!('innerWidth' in window)) {
    a = 'client';
    e = document.documentElement || document.body;
  }

  let windowSize =
  {
    innerWidth: e[a + 'Width'],
    innerHeight: e[a + 'Height'],
    screenWidth: window.screen.width,
    screenHeight: window.screen.height
  };

  return windowSize;
}

// Coalesces high-frequency input events (wheel and pointermove, per pointer) to at most one
// .NET call per animation frame, since each call re-renders the UI (and round-trips over
// SignalR on Blazor Server). Dropped events are not lost: their movement/scroll deltas are
// accumulated into the queued event. Discrete events (pointerdown/up/cancel, contextmenu) are
// sent immediately, flushing pending queued events first so a coalesced move can never arrive
// after its pointerup.
const inputBatchers = new Map(); // elementId -> { queue, rafId }

function getInputBatcher(elementId) {
  let batcher = inputBatchers.get(elementId);
  if (!batcher) {
    batcher = { queue: new Map(), rafId: 0 };
    inputBatchers.set(elementId, batcher);
  }
  return batcher;
}

function flushInputBatch(batcher) {
  if (batcher.rafId) {
    cancelAnimationFrame(batcher.rafId);
    batcher.rafId = 0;
  }
  const sends = [...batcher.queue.values()];
  batcher.queue.clear();
  for (const send of sends) send();
}

function scheduleBatchedInput(batcher, key, send) {
  batcher.queue.set(key, send); // Latest wins per key; the caller accumulated the deltas
  if (!batcher.rafId) {
    batcher.rafId = requestAnimationFrame(() => {
      batcher.rafId = 0;
      flushInputBatch(batcher);
    });
  }
}

function mouseEventData(eventName, event) {
  // Offsets from the canvas frame, not event.offsetX/Y (see canvasFrameRect); the same values
  // while the svg is not moved.
  const frame = canvasFrameRect(event.currentTarget);
  return {
    Type: eventName,
    TargetId: event.target.id,
    OffsetX: event.clientX - frame.left,
    OffsetY: event.clientY - frame.top,
    ClientX: event.clientX,
    ClientY: event.clientY,
    ScreenX: event.screenX,
    ScreenY: event.screenY,
    PageX: event.pageX,
    PageY: event.pageY,
    MovementX: event.movementX,
    MovementY: event.movementY,
    Button: event.button,
    Buttons: event.buttons,
    ShiftKey: event.shiftKey,
    CtrlKey: event.ctrlKey,
    AltKey: event.altKey,
    DeltaX: event.deltaX,
    DeltaY: event.deltaY,
    DeltaZ: event.deltaZ,
    DeltaMode: event.deltaMode,
  };
}

function pointerEventData(eventName, event) {
  const data = mouseEventData(eventName, event);
  data.Time = Date.now();
  data.PointerId = event.pointerId;
  data.PointerType = event.pointerType;
  return data;
}

export function addMouseEventListener(elementId, eventName, instance, functionName) {
  const batcher = getInputBatcher(elementId);

  function eventHandler(event) {
    // Suppress the browser's native right-click menu so the app can show its own.
    if (eventName == "contextmenu") {
      event.preventDefault();
      // A long press opens the menu itself (addLongPressListener); some browsers (Android,
      // Windows touch screens) also send their own event for it, at their own time: dropped by
      // its pointer type, and for a moment after a finger went down or our own event was sent.
      if (event.pointerType === "touch" || Date.now() < longPressMenuUntil) return;
    }

    const data = mouseEventData(eventName, event);

    if (eventName == "wheel") {
      const previous = batcher.queue.get("wheel")?.data;
      data.WheelTicks = Math.sign(event.deltaY);
      if (previous) {
        data.DeltaX += previous.DeltaX;
        data.DeltaY += previous.DeltaY;
        data.DeltaZ += previous.DeltaZ;
        data.WheelTicks += previous.WheelTicks;
      }
      const send = () => instance.invokeMethodAsync(functionName, data);
      send.data = data;
      scheduleBatchedInput(batcher, "wheel", send);
      return;
    }

    flushInputBatch(batcher);
    instance.invokeMethodAsync(functionName, data);
  }

  document.getElementById(elementId).addEventListener(eventName, eventHandler)
}

// A long press is the touch screen's right-click: a finger (or a pen) held still on the canvas
// for a moment sends a "contextmenu" event to .NET, with where the finger is, what is under it
// and the item whose hover card a mouse resting there would show (TipId), since a finger cannot
// hover. Safari on the iPad sends no contextmenu event of its own for a long press. A second
// finger (a pinch), a release or a move (a drag) before the time is up is no long press.
const longPressDelayMs = 500; // As long as a press can be and still be a click (PointerEventService.ClickTimeout)
const longPressMaxMove = 10; // px a resting finger may drift
const longPressNativeGuardMs = 700;
// The browser's own contextmenu events are dropped until then. Always a time, never "while the
// finger is down": a release that never arrives (the pressed element was drawn anew and lost the
// pointer) must not leave the mouse without its right-click.
let longPressMenuUntil = 0;

export function addLongPressListener(elementId, instance, functionName) {
  const element = document.getElementById(elementId);
  const batcher = getInputBatcher(elementId);
  const pointers = new Set();
  let press = null; // The one finger down: { id, x, y, lastX, lastY, target, data, timer, isFired }

  function cancel() {
    if (!press) return;
    clearTimeout(press.timer);
    if (press.isFired) longPressMenuUntil = Date.now() + longPressNativeGuardMs;
    press = null;
  }

  function fire() {
    if (!press) return;
    press.isFired = true;
    longPressMenuUntil = Date.now() + longPressNativeGuardMs;

    // What is under the finger now: the view can have moved since the press (a pan by the
    // finger's own drift, a go to still flying), and the pressed element can have been drawn
    // anew. The pressed element stands in when something else lies over the canvas there.
    const under = document.elementFromPoint(press.lastX, press.lastY);
    const target = under && element.contains(under) ? under : press.target;
    const frame = canvasFrameRect(element);
    const data = press.data;
    data.TargetId = target.id;
    data.ClientX = press.lastX;
    data.ClientY = press.lastY;
    data.OffsetX = press.lastX - frame.left;
    data.OffsetY = press.lastY - frame.top;
    data.TipId = tooltipTargetAt?.(target, press.lastX, press.lastY) ?? "";
    flushInputBatch(batcher);
    instance.invokeMethodAsync(functionName, data);
  }

  element.addEventListener("pointerdown", (event) => {
    if (event.pointerType === "mouse") return;
    if (event.isPrimary) pointers.clear(); // No other finger is down: forget any that never got its release
    pointers.add(event.pointerId);
    cancel();
    // One finger, or a pen's tip: its barrel button and eraser are no long press.
    if (pointers.size !== 1 || event.button !== 0) return;
    press = {
      id: event.pointerId,
      x: event.clientX,
      y: event.clientY,
      lastX: event.clientX,
      lastY: event.clientY,
      target: event.target,
      data: pointerEventData("contextmenu", event),
      isFired: false,
    };
    press.timer = setTimeout(fire, longPressDelayMs);
    // A browser's own long press event can come before ours and without a pointer type.
    longPressMenuUntil = Date.now() + longPressDelayMs + longPressNativeGuardMs;
  });

  element.addEventListener("pointermove", (event) => {
    if (!press || press.isFired || event.pointerId !== press.id) return;
    press.lastX = event.clientX;
    press.lastY = event.clientY;
    if (Math.hypot(event.clientX - press.x, event.clientY - press.y) > longPressMaxMove) cancel();
  }, { passive: true });

  function onUp(event) {
    pointers.delete(event.pointerId);
    if (press?.id === event.pointerId) cancel();
  }
  element.addEventListener("pointerup", onUp);
  element.addEventListener("pointercancel", onUp);
}

// Moves an element that reaches past the window's top or bottom edge back inside (the card
// beside a long press's context menu, whose height is known only once it is drawn).
export function keepInViewport(elementId) {
  const element = document.getElementById(elementId);
  if (!element) return;
  const margin = 8;
  element.style.transform = "";
  const rect = element.getBoundingClientRect();
  let shift = 0;
  if (rect.bottom > window.innerHeight - margin) shift = window.innerHeight - margin - rect.bottom;
  if (rect.top + shift < margin) shift = margin - rect.top;
  if (shift) element.style.transform = `translateY(${shift}px)`;
}

export function addPointerEventListener(elementId, eventName, instance, functionName) {
  const batcher = getInputBatcher(elementId);

  function eventHandler(event) {

    if (eventName == "pointerdown") {
      event.target.setPointerCapture(event.pointerId);
    }
    if (eventName == "pointerup" || eventName == "pointercancel") {
      event.target.releasePointerCapture(event.pointerId);
    }

    const data = pointerEventData(eventName, event);

    // Moves are batched per pointer, also the two of a pinch: a pinch zooms by the fingers'
    // positions (PointerEventService), not per move event, so the latest move of each is enough.
    if (eventName == "pointermove") {
      const key = "move:" + event.pointerId;
      const previous = batcher.queue.get(key)?.data;
      if (previous) {
        data.MovementX += previous.MovementX;
        data.MovementY += previous.MovementY;
      }
      const send = () => instance.invokeMethodAsync(functionName, data);
      send.data = data;
      scheduleBatchedInput(batcher, key, send);
      return;
    }

    flushInputBatch(batcher);
    instance.invokeMethodAsync(functionName, data);
  }

  document.getElementById(elementId).addEventListener(eventName, eventHandler)
}

// Hover preview of a node's lines: resting the mouse on a node icon or member row
// (data-line-preview, NodeSvg) for a moment lights that node's lines and fades the others to
// --line-preview-dim (Canvas.razor.cs), like a short-lived selection. Each line names its two
// end nodes in data-n (LineSvg), so one stylesheet rule does it, without a redraw; the rule
// also covers tiles drawn while it is on. Lines that mean something (explorer, cycle, path, rule)
// are not faded. A press, a key, the wheel or leaving the node ends it.
const linePreviewDelayMs = 250;

export function initLinePreview(elementId) {
  const svg = document.getElementById(elementId);
  if (!svg || svg.dataset.linePreviewInit) return;
  svg.dataset.linePreviewInit = "1";

  // One style element, reused if the canvas is created again (cleared, so no stale rule).
  let style = document.getElementById("line-preview-style");
  if (!style) {
    style = document.createElement("style");
    style.id = "line-preview-style";
    document.head.appendChild(style);
  }
  style.textContent = "";
  let shownId = null;
  let pendingId = null;
  let timer = null;

  function show(id) {
    shownId = id;
    style.textContent = id
      ? `#${elementId} .line-vis:not([data-n~="${id}"]):not(.line-accent, .line-cycle, .line-path, .line-rule) { opacity: var(--line-preview-dim) !important; }
         #${elementId} .line-vis[data-n~="${id}"] { opacity: 1 !important; }
         #${elementId} .line-vis.line-inner:not([data-n~="${id}"]) { opacity: 0 !important; }`
      : "";
  }

  function clear() {
    clearTimeout(timer);
    pendingId = null;
    if (shownId) show(null);
  }

  svg.addEventListener("pointerover", event => {
    if (event.pointerType !== "mouse" || event.buttons !== 0) return;
    const group = event.target.closest?.("[data-line-preview]");
    const id = group?.id?.split(".")[0] ?? null;
    if (!id) return clear();
    if (id === shownId || id === pendingId) return;
    clear();
    pendingId = id;
    timer = setTimeout(() => {
      pendingId = null;
      show(id);
    }, linePreviewDelayMs);
  });
  svg.addEventListener("pointerdown", clear);
  svg.addEventListener("wheel", clear, { passive: true });
  svg.addEventListener("pointerleave", clear);
  document.addEventListener("keydown", clear);
}

// Touch hover: a finger cannot hover, so the node a finger last pressed counts as hovered for
// its drag-to-link handle (the "+" beside a node in edit mode, NodeSvg.LinkHandleSvg), which
// the mouse reveals with :hover (Canvas.razor). The browser's own :hover of a pressed element
// is not to rely on: not every browser sets one for a finger, and the context menu of a long
// press comes up under the finger. One
// stylesheet rule names the node's hover group, so it also holds for tiles drawn anew. A press
// anywhere else ends it, except on that context menu (data-keeps-touch-hover): closing the menu
// leaves the handle to drag. The mouse ends it too (a touch screen with a mouse).
let isTouchHoverInit = false;

export function initTouchHover(elementId) {
  if (isTouchHoverInit) return;
  isTouchHoverInit = true;
  const style = document.createElement("style");
  style.id = "touch-hover-style";
  document.head.appendChild(style);
  let shownId = null;

  function show(id) {
    if (id === shownId) return;
    shownId = id;
    if (!id) {
      style.textContent = "";
      return;
    }
    // Without the canvas id, so the look of a handle under the pointer (Canvas.razor) still wins.
    const handle = `g.hoverable[id="${CSS.escape(id)}"] .linkhandle`;
    style.textContent = `${handle} { opacity: 1; visibility: visible; pointer-events: visible; transition: opacity 0.15s ease 0.5s, visibility 0s linear 0.5s; }
       ${handle} circle { fill: var(--linkhandle-fill); stroke: var(--linkhandle-line); stroke-width: 1px; }
       ${handle} ellipse { stroke: none; stroke-width: 0; }
       ${handle} path { stroke: var(--linkhandle-line); stroke-width: 1.2px; }`;
  }

  document.addEventListener("pointerdown", event => {
    if (event.pointerType === "mouse") return show(null);
    const target = event.target;
    if (document.getElementById(elementId)?.contains(target))
      return show(target.closest("g.hoverable[id]")?.id ?? null);
    if (!target.closest?.("[data-keeps-touch-hover]")) show(null);
  }, true);
  // A mouse that moves, not the events a browser makes up for a resting mouse when the page
  // changes under it (Chromium sends a mouse "pointerover" as the long press menu opens).
  document.addEventListener("pointermove", event => {
    if (shownId && event.pointerType === "mouse" && (event.movementX || event.movementY)) show(null);
  }, { capture: true, passive: true });
}

// Hover card of nodes and lines: the tiles carry no tooltip text; when the mouse rests on a
// node or line hover group (id "<id>.n" or "<id>.l") for a moment, .NET builds that one item's
// card (TooltipService.GetTooltipHtml) and it shows near the pointer, in one reused element.
// A press, a key, the wheel, a drag or leaving the item hides it. A card has chips and names
// to click (a node's "uses 3", "used by 5", "contains 12", a line's "source" and "target", a
// stub's "show lines" and places: data-tip-action, run by Canvas.RunTooltipAction),
// so it takes the pointer, and after the pointer leaves its item it stays for a moment
// (tooltipGraceMs) and for as long as the pointer is on it: the way to the chips crosses other
// items. A card with nothing to click (a note's) lets the pointer through and goes at once.
// A finger cannot rest over an
// item without pressing it, so touch never shows this card: a long press shows the item's card
// with its context menu instead (addLongPressListener asks tooltipTargetAt which item that is).
const tooltipDelayMs = 600;
const tooltipGraceMs = 350;
const tooltipOffset = 14;
// An open container larger than this on screen (px, its longer side) gets no card: the user is
// then looking at its children, and the container is under the pointer wherever it rests.
const tooltipOpenContainerMaxSize = 400;
const tooltipCanvasId = "canvas"; // The pointer is over no item

let tooltipCleanup = null;
let tooltipOwner = null;
let tooltipTargetAt = null; // (pressed element, client x, y) => the id of the item whose card shows there, or null

export function initTooltips(elementId, dotNetRef, token) {
  const svg = document.getElementById(elementId);
  if (!svg) return;
  // A canvas made again (a re-mounted component) replaces the listeners of the one before.
  tooltipCleanup?.();
  tooltipOwner = token;

  let card = document.getElementById("dep-tooltip");
  if (!card) {
    card = document.createElement("div");
    card.id = "dep-tooltip";
    card.className = "dep-tooltip";
    card.setAttribute("role", "tooltip");
    card.setAttribute("data-testid", "diagram-tooltip");
    document.body.appendChild(card);
  }
  card.hidden = true;

  let hoverId = null;
  let timer = null;
  let rearm = false; // The last rest showed nothing: the next one is looked at again
  let shown = null; // What the visible card is for
  let request = 0;
  let pointer = { x: 0, y: 0 };
  let linger = null; // The timer of a card that outlives its item for a moment
  let quiet = null; // Where a chip was clicked: no card for what is there

  function hideCard() {
    clearTimeout(linger);
    linger = null;
    shown = null;
    card.hidden = true;
  }

  function hide() {
    clearTimeout(timer);
    timer = null;
    hoverId = null;
    rearm = false;
    request++;
    hideCard();
  }

  // The pointer left what the card is for: a card with chips to click waits for the pointer to
  // arrive on it, any other goes at once.
  function dismiss() {
    if (card.hidden) return;
    if (!card.classList.contains("dep-tooltip-live")) return hideCard();
    linger ??= setTimeout(hideCard, tooltipGraceMs);
  }

  function keep() {
    clearTimeout(linger);
    linger = null;
  }

  function place() {
    const margin = 8;
    const width = card.offsetWidth;
    const height = card.offsetHeight;
    let x = pointer.x + tooltipOffset;
    let y = pointer.y + tooltipOffset + 4;
    if (x + width + margin > window.innerWidth) x = Math.max(margin, pointer.x - tooltipOffset - width);
    if (y + height + margin > window.innerHeight) y = Math.max(margin, pointer.y - tooltipOffset - height);
    card.style.left = `${x}px`;
    card.style.top = `${y}px`;
  }

  function isLargeOpenContainer(group) {
    if (group.dataset.open !== "1") return false;
    const rect = group.getBoundingClientRect();
    return Math.max(rect.width, rect.height) > tooltipOpenContainerMaxSize;
  }

  // An open type card's header strip (data-header-height, in the units of the group's rect).
  function isOnHeader(group) {
    const headerHeight = Number(group.dataset.headerHeight);
    const rect = group.querySelector("rect");
    const height = rect?.height.baseVal.value;
    if (!headerHeight || !height) return false;
    const box = rect.getBoundingClientRect();
    return pointer.y <= box.top + (headerHeight * box.height) / height;
  }

  // The open container whose name label is under the pointer. The label is no pointer target
  // (clicks pass through it), so it is found by where it is.
  function labelIdAtPointer() {
    for (const label of svg.querySelectorAll("text[data-tip-label]")) {
      const box = label.getBoundingClientRect();
      if (pointer.x >= box.left && pointer.x <= box.right && pointer.y >= box.top && pointer.y <= box.bottom)
        return label.dataset.tipLabel;
    }
    return null;
  }

  // What the card shows where the pointer rests: an open container's name stands for the
  // container, then the item under the pointer. A large open container counts only on its
  // header: elsewhere the user is looking at its children. Null for no card.
  function restTarget(id) {
    const labelId = labelIdAtPointer();
    if (labelId) return { id: labelId, isPlaceBound: true };
    if (id === tooltipCanvasId) return null;
    // Found anew: the tiles, and so the group, are drawn again after a zoom.
    const group = [...svg.querySelectorAll("g.hoverable[id], g.hoverableedit[id]")].find((g) => g.id === id);
    if (!group) return null;
    if (!isLargeOpenContainer(group)) return { id, isPlaceBound: false };
    return isOnHeader(group) ? { id, isPlaceBound: true } : null;
  }

  async function show(id) {
    timer = null;
    const target = restTarget(id);
    if (!target) {
      // Nothing here, but the next rest may be on a header or a name.
      rearm = true;
      return;
    }
    const thisRequest = ++request;
    let html = null;
    try {
      html = await dotNetRef.invokeMethodAsync("GetTooltipHtml", target.id);
    } catch {
      return; // The circuit or the component is gone
    }
    if (thisRequest !== request || hoverId !== id || !html) return;
    if (restTarget(id)?.id !== target.id) return; // Zoomed or moved while it was fetched
    keep();
    card.innerHTML = html;
    card.classList.toggle("dep-tooltip-live", !!card.querySelector("[data-tip-action]"));
    card.hidden = false;
    shown = target;
    place();
    // A card too large for the window is placed over the pointer: it must not take the press
    // meant for the item under it.
    const box = card.getBoundingClientRect();
    if (pointer.x >= box.left && pointer.x <= box.right && pointer.y >= box.top && pointer.y <= box.bottom)
      card.classList.remove("dep-tooltip-live");
  }

  // The hover group of an element; off every item a container's name may still be under the
  // pointer.
  function hoverIdOf(element) {
    const group = element?.closest?.("g.hoverable[id], g.hoverableedit[id]");
    return group?.id && (group.id.endsWith(".n") || group.id.endsWith(".l")) ? group.id : tooltipCanvasId;
  }

  tooltipTargetAt = (element, x, y) => {
    pointer = { x, y };
    return restTarget(hoverIdOf(element))?.id ?? null;
  };

  function onOver(event) {
    // A pen held above the screen hovers like a mouse; a finger does not.
    if (event.pointerType === "touch" || event.buttons !== 0) return hide();
    pointer = { x: event.clientX, y: event.clientY };
    const id = hoverIdOf(event.target);
    if (quiet) {
      if (Math.abs(pointer.x - quiet.x) < 3 && Math.abs(pointer.y - quiet.y) < 3) {
        hoverId = id;
        rearm = true; // A rest after the next real move is looked at
        return;
      }
      quiet = null;
    }
    if (id === hoverId) return;
    clearTimeout(timer);
    rearm = false;
    request++;
    hoverId = id;
    // Back on the item of a card that was about to go (from the card, or from beside the item)
    if (linger && restTarget(id)?.id === shown?.id) {
      timer = null;
      return keep();
    }
    dismiss();
    timer = setTimeout(() => show(id), tooltipDelayMs);
  }

  // Off the diagram: onto the card (which is no part of the svg), or away.
  function onLeave() {
    clearTimeout(timer);
    timer = null;
    hoverId = null;
    rearm = false;
    request++;
    dismiss();
  }

  // On the card nothing else is rested on; it stays until the pointer leaves it.
  function onCardEnter(event) {
    if (event.pointerType === "touch") return;
    onLeave();
    keep();
  }

  // A press on a chip is its click (onChipClick); anywhere else on the card it hides the card,
  // as a press on the diagram does.
  function onCardDown(event) {
    if (!event.target.closest?.("[data-tip-action]")) hide();
  }

  function onMove(event) {
    pointer = { x: event.clientX, y: event.clientY };
    if (event.buttons !== 0) return hide();
    // A card for a header or a name goes when the pointer leaves that place, though it is
    // still over the same item.
    if (!card.hidden && shown?.isPlaceBound && !linger && restTarget(hoverId)?.id !== shown.id) {
      dismiss();
      request++;
      rearm = true;
    } else if (linger && shown?.isPlaceBound && restTarget(hoverId)?.id === shown.id) {
      // Back on it: the card stays as it is, where it is
      keep();
      clearTimeout(timer);
      timer = null;
      rearm = false;
      return;
    }
    quiet = null; // A real move
    // The card waits until the mouse rests, not merely stays on one item (a large container
    // is under the pointer most of the time while zoomed in).
    if (timer || rearm) {
      clearTimeout(timer);
      rearm = false;
      const id = hoverId;
      timer = setTimeout(() => show(id), tooltipDelayMs);
    }
  }

  // A chip of this card, or of the card a long press shows with its context menu
  // (ContextMenu.razor, which closes with the action): both are filled with TooltipService's
  // html, so one listener serves them.
  function onChipClick(event) {
    const chip = event.target.closest?.(".dep-tooltip [data-tip-action]");
    if (!chip) return;
    hide();
    // The card is gone from under the pointer, which now rests on whatever was behind it:
    // that is no rest on an item, so no card comes for it until the pointer moves on.
    quiet = { x: event.clientX, y: event.clientY };
    dotNetRef.invokeMethodAsync("RunTooltipAction", chip.dataset.tipAction, chip.dataset.tipId).catch(() => {});
  }

  const options = { passive: true };
  svg.addEventListener("pointerover", onOver);
  svg.addEventListener("pointermove", onMove, options);
  svg.addEventListener("pointerdown", hide);
  svg.addEventListener("pointerleave", onLeave);
  svg.addEventListener("wheel", hide, options);
  card.addEventListener("pointerenter", onCardEnter);
  card.addEventListener("pointerleave", dismiss);
  card.addEventListener("pointerdown", onCardDown);
  card.addEventListener("wheel", hide, options);
  document.addEventListener("keydown", hide);
  document.addEventListener("click", onChipClick);

  tooltipCleanup = () => {
    hide();
    svg.removeEventListener("pointerover", onOver);
    svg.removeEventListener("pointermove", onMove, options);
    svg.removeEventListener("pointerdown", hide);
    svg.removeEventListener("pointerleave", onLeave);
    svg.removeEventListener("wheel", hide, options);
    card.removeEventListener("pointerenter", onCardEnter);
    card.removeEventListener("pointerleave", dismiss);
    card.removeEventListener("pointerdown", onCardDown);
    card.removeEventListener("wheel", hide, options);
    document.removeEventListener("keydown", hide);
    document.removeEventListener("click", onChipClick);
    tooltipCleanup = null;
    tooltipOwner = null;
    tooltipTargetAt = null;
  };
}

export function disposeTooltips(token) {
  if (tooltipOwner === token) tooltipCleanup?.();
}

const openDatabases = new Map();

function formatDatabaseError(prefix, error) {
  const detail = error?.message ?? "unknown error";
  return new Error(`${prefix}: ${detail}`);
}

function openDatabase(databaseName, version, onUpgradeNeeded) {
  return new Promise((resolve, reject) => {
    const request = version == null ? indexedDB.open(databaseName) : indexedDB.open(databaseName, version);
    let isSettled = false;

    request.onupgradeneeded = (event) => {
      try {
        if (onUpgradeNeeded) {
          onUpgradeNeeded(request.result, event);
        }
      } catch (error) {
        isSettled = true;
        reject(formatDatabaseError(`Failed upgrading database '${databaseName}'`, error));
      }
    };

    request.onsuccess = () => {
      if (isSettled) {
        request.result.close();
        return;
      }

      const db = request.result;
      db.onversionchange = () => {
        db.close();
        openDatabases.delete(databaseName);
      };
      resolve(db);
    };

    request.onerror = () => {
      isSettled = true;
      reject(formatDatabaseError(`Failed opening database '${databaseName}'`, request.error));
    };

    request.onblocked = () => {
      isSettled = true;
      reject(new Error(`Opening database '${databaseName}' was blocked by another open connection`));
    };
  });
}

async function getDatabase(databaseName) {
  let databasePromise = openDatabases.get(databaseName);
  if (!databasePromise) {
    databasePromise = openDatabase(databaseName);
    openDatabases.set(databaseName, databasePromise);
  }

  try {
    return await databasePromise;
  } catch (error) {
    openDatabases.delete(databaseName);
    throw error;
  }
}

function awaitRequest(request, description) {
  return new Promise((resolve, reject) => {
    request.onsuccess = () => resolve(request.result);
    request.onerror = () => reject(formatDatabaseError(description, request.error));
  });
}

function awaitTransaction(transaction, description) {
  return new Promise((resolve, reject) => {
    transaction.oncomplete = () => resolve();
    transaction.onerror = () => reject(formatDatabaseError(description, transaction.error));
    transaction.onabort = () => reject(formatDatabaseError(description, transaction.error));
  });
}

export async function initializeDatabase(databaseName, currentVersion, collectionNames) {
  const existingDatabasePromise = openDatabases.get(databaseName);
  if (existingDatabasePromise) {
    try {
      const existingDatabase = await existingDatabasePromise;
      existingDatabase.close();
    } catch (_) {
      // Ignore and continue with a fresh open below.
    } finally {
      openDatabases.delete(databaseName);
    }
  }

  const database = await openDatabase(databaseName, currentVersion, (db) => {
    collectionNames.forEach(collectionName => {
      if (!db.objectStoreNames.contains(collectionName)) {
        db.createObjectStore(collectionName, { keyPath: "id" });
      }
    });
  });

  openDatabases.set(databaseName, Promise.resolve(database));
}

export async function setDatabaseValue(databaseName, collectionName, value) {
  const db = await getDatabase(databaseName);
  const transaction = db.transaction(collectionName, "readwrite");
  const collection = transaction.objectStore(collectionName);
  const transactionCompletion = awaitTransaction(transaction, `Failed committing write to ${databaseName}.${collectionName}`);

  await awaitRequest(collection.put(value), `Failed writing value to ${databaseName}.${collectionName}`);
  await transactionCompletion;
}

async function getDatabaseValueText(databaseName, collectionName, id) {
  const db = await getDatabase(databaseName);
  const transaction = db.transaction(collectionName, "readonly");
  const collection = transaction.objectStore(collectionName);
  const value = await awaitRequest(
    collection.get(id),
    `Failed reading value ${databaseName}.${collectionName}.${id}`
  );

  if (value == null) {
    return null;
  }

  return JSON.stringify(value);
}

export async function getDatabaseValueStream(databaseName, collectionName, id) {
  const text = await getDatabaseValueText(databaseName, collectionName, id);
  if (text == null) {
    return null;
  }

  // When the call result type is IJSStreamReference, Blazor can wrap typed arrays/blobs as stream references.
  return new TextEncoder().encode(text);
}

export async function deleteDatabaseValue(databaseName, collectionName, id) {
  const db = await getDatabase(databaseName);
  const transaction = db.transaction(collectionName, "readwrite");
  const collection = transaction.objectStore(collectionName);
  const transactionCompletion = awaitTransaction(
    transaction,
    `Failed committing delete for ${databaseName}.${collectionName}.${id}`
  );

  await awaitRequest(collection.delete(id), `Failed deleting value ${databaseName}.${collectionName}.${id}`);
  await transactionCompletion;
}

export async function getDatabaseAllKeys(databaseName, collectionName) {
  const db = await getDatabase(databaseName);
  const transaction = db.transaction([collectionName], "readonly");
  const objectStore = transaction.objectStore(collectionName);

  const keys = await awaitRequest(objectStore.getAllKeys(), `Failed reading keys for ${databaseName}.${collectionName}`);
  return keys;
}

// --- Clerk authentication interop ---

// Waits for the Clerk global to exist and be fully loaded (up to 15 seconds).
// The Clerk CDN script sets window.Clerk but it may not be .loaded yet.
function waitForClerk(timeoutMs = 15000) {
  return new Promise((resolve, reject) => {
    function check() {
      const c = window.Clerk;
      if (c && c.loaded) return c;
      // Clerk object exists but hasn't finished initializing yet
      if (c && typeof c.load === "function") return null; // needs .load()
      return null;
    }

    const ready = check();
    if (ready) {
      resolve(ready);
      return;
    }

    const start = Date.now();
    const interval = setInterval(async () => {
      // If Clerk object exists but isn't loaded, try calling .load()
      const c = window.Clerk;
      if (c && !c.loaded && typeof c.load === "function") {
        clearInterval(interval);
        console.log("DEP: Clerk object found, calling .load()...");
        try {
          await c.load();
          console.log("DEP: Clerk.load() completed, loaded:", c.loaded);
          resolve(c);
        } catch (err) {
          console.error("DEP: Clerk.load() failed:", err);
          reject(new Error("Clerk.load() failed: " + err.message));
        }
        return;
      }

      if (c && c.loaded) {
        clearInterval(interval);
        console.log("DEP: Clerk loaded via polling");
        resolve(c);
        return;
      }

      if (Date.now() - start > timeoutMs) {
        clearInterval(interval);
        console.error("DEP: Clerk.js did not load in time. window.Clerk =", window.Clerk);
        reject(new Error("Clerk.js did not load in time."));
      }
    }, 200);
  });
}

export async function clerkIsLoaded() {
  const clerk = window.Clerk;
  return clerk !== null && clerk !== undefined && clerk.loaded === true;
}

export async function clerkGetToken() {
  try {
    const clerk = await waitForClerk();
    if (!clerk.session) {
      console.log("DEP: clerkGetToken - no session");
      return null;
    }
    // Try custom template first (longer expiry), fall back to default token.
    try {
      const token = await clerk.session.getToken({ template: 'dependinator' });
      if (token) {
        return token;
      }
    } catch (_) {
      console.warn("DEP: clerkGetToken - 'dependinator' template not available, using default token");
    }
    const token = await clerk.session.getToken();
    console.log("DEP: clerkGetToken - got token (default):", !!token);
    return token;
  } catch (err) {
    console.error("DEP: clerkGetToken failed:", err);
    return null;
  }
}

// Opens Clerk sign-in modal and waits for sign-in to complete (up to 5 minutes).
// Magic links open a new tab; the new tab detects the localStorage flag, shows a
// minimal page, and broadcasts sign-in completion. This tab picks up the new session
// via Clerk's cross-tab sync (addListener) without reloading.
export async function clerkSignIn() {
  console.log("DEP: clerkSignIn called (modal)");
  const clerk = await waitForClerk();
  if (clerk.user) return true;

  // Set flag so the magic-link redirect tab shows a minimal page instead of full WASM.
  // sessionStorage marks THIS tab as the initiator (survives reload, not shared with new tabs).
  localStorage.setItem("dep-clerk-signin", Date.now().toString());
  sessionStorage.setItem("dep-clerk-signin-initiator", "1");

  return new Promise((resolve) => {
    let resolved = false;

    let unsubscribeListener = null;

    function complete(success) {
      if (resolved) return;
      resolved = true;
      clearInterval(pollInterval);
      try { bc.close(); } catch (_) { }
      try { if (unsubscribeListener) unsubscribeListener(); } catch (_) { }
      try { clerk.closeSignIn(); } catch (_) { }
      localStorage.removeItem("dep-clerk-signin");
      sessionStorage.removeItem("dep-clerk-signin-initiator");
      console.log("DEP: clerkSignIn resolved:", success);
      resolve(success);
    }

    // Listen for broadcast from the magic-link redirect tab.
    // Don't resolve here — Clerk's cross-tab session sync may not have
    // completed yet. The addListener/poll below will fire once the session
    // is actually available in this tab.
    const bc = new BroadcastChannel("dep-clerk-auth");
    bc.onmessage = (event) => {
      if (event.data?.type === "signed-in") {
        console.log("DEP: Sign-in broadcast received from redirect tab");
      }
    };

    // Listen for Clerk session changes (cross-tab sync after magic link verification)
    unsubscribeListener = clerk.addListener((emission) => {
      if (emission.user || emission.session) {
        console.log("DEP: Sign-in detected via Clerk listener");
        complete(true);
      }
    });

    // Also poll clerk.user as fallback
    const pollInterval = setInterval(() => {
      if (clerk.user) {
        console.log("DEP: Sign-in detected via polling");
        complete(true);
      }
    }, 1000);

    // Open the modal sign-in UI. Magic link redirect URLs are provided here
    clerk.openSignIn({
      redirectUrl: window.location.origin + "/"
    });

    // Timeout after 5 minutes
    setTimeout(() => {
      console.log("DEP: Clerk sign-in timed out");
      complete(false);
    }, 300000);
  });
}

export async function clerkSignOut() {
  console.log("DEP: clerkSignOut called");
  const clerk = await waitForClerk();
  await clerk.signOut();
  return true;
}

export async function clerkIsAuthenticated() {
  try {
    const clerk = await waitForClerk();
    return !!clerk.user;
  } catch {
    return false;
  }
}

// --- End Clerk authentication interop ---

export function initializeFileDropZone(dropZoneElement, inputFileElement) {
  function onDragHover(e) {
    e.preventDefault();
    dropZoneElement.classList.add("hover");
  }

  function onDragLeave(e) {
    e.preventDefault();
    dropZoneElement.classList.remove("hover");
  }


  // Handle the paste and drop events
  function onDrop(e) {
    e.preventDefault();
    dropZoneElement.classList.remove("hover");

    // Set the files property of the input element and raise the change event
    inputFileElement.files = e.dataTransfer.files;
    const event = new Event('change', { bubbles: true });
    inputFileElement.dispatchEvent(event);
  }

  function onPaste(e) {
    // Set the files property of the input element and raise the change event
    inputFileElement.files = e.clipboardData.files;
    const event = new Event('change', { bubbles: true });
    inputFileElement.dispatchEvent(event);
  }

  dropZoneElement.addEventListener("dragenter", onDragHover);
  dropZoneElement.addEventListener("dragover", onDragHover);
  dropZoneElement.addEventListener("dragleave", onDragLeave);
  dropZoneElement.addEventListener("drop", onDrop);
  dropZoneElement.addEventListener('paste', onPaste);
}

// Scrolls an element's content to its end (the Ask panel's newest question and answer).
export function scrollToEnd(elementId) {
  const element = document.getElementById(elementId);
  if (element) element.scrollTop = element.scrollHeight;
}

// Scrolls an element into view (the Settings dialog's AI section, opened from an AI menu).
export function scrollIntoView(elementId) {
  document.getElementById(elementId)?.scrollIntoView({ block: "start" });
}

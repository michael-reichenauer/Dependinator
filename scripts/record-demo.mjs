// Records the animated demo (an animated WebP) at the top of the READMEs
// (docs/images/demo.webp).
//
// The scripted scenario (adjust the steps in run() below to change the demo):
//   1. Overview of the Dependinator.slnx model (fit to screen).
//   2. Ctrl+F search for "ModelService" and pick the result: the view flies to the node and
//      marks it with the go-to brackets.
//   3. A click selects the node; its toolbar appears.
//   4. "Show uses" opens the Dependencies explorer.
//   5. Tree items are expanded to drill into member-level dependencies.
//   6. The explorer is closed, the node's incoming line stub is clicked, and the wheel zooms
//      out a little to show the stub's lines end to end.
//   7. The wheel zooms in until the type opens into its UML-like member card.
//   8. Hovering the card's header shows the type's tooltip, then a member row's.
//   9. The view zooms back out (Fit to Screen).
//
// Run via ./scripts/record-demo (repo root), which starts the app if needed and sets
// NODE_PATH so the globally installed playwright (bundled with @playwright/cli
// in the devcontainer) is resolvable. Requires ffmpeg and img2webp (apt install webp).
//
// The app must be running at http://localhost:5000 (override with DEMO_URL)
// and must already have the Dependinator.slnx model loaded/parsed.

import { createRequire } from "module";
import { execFileSync } from "child_process";
import { mkdtempSync, mkdirSync, readdirSync, copyFileSync, statSync, rmSync } from "fs";
import { tmpdir } from "os";
import { join, dirname } from "path";
import { fileURLToPath } from "url";

const require = createRequire(import.meta.url);
const { chromium } = require("playwright");

const appUrl = process.env.DEMO_URL ?? "http://localhost:5000";
const repoRoot = join(dirname(fileURLToPath(import.meta.url)), "..");
const outFile = process.argv[2] ?? join(repoRoot, "docs/images/demo.webp");

// Recorded and published at 1280x720, so it stays sharp at the README's full width.
const viewport = { width: 1280, height: 720 };
const demoSize = process.env.DEMO_SIZE ?? "1280:720";
const demoFps = 10;
// Below about 70 the thin dependency lines start to break up.
const webpQuality = 70;

const searchText = "ModelService";
const searchResultFullName = "Dependinator.UI.Modeling.ModelService";
// Wheel steps from the searched node's zoom until the type shows its full member card.
const typeCardWheelSteps = 9;
// Wheel steps out (and back in) to show a selected stub's lines.
const stubZoomOutSteps = 3;
// The member row hovered for a member tooltip.
const tooltipMemberName = "LoadAsync";

const wait = (ms) => new Promise((resolve) => setTimeout(resolve, ms));

// A fake cursor (classic pointer arrow) that follows the Playwright mouse, so
// the demo shows what is being clicked (headless recordings have no cursor).
async function installFakeCursor(page) {
    await page.evaluate(() => {
        const cursor = document.createElement("div");
        cursor.id = "demo-cursor";
        cursor.style.cssText =
            "position:fixed;z-index:2147483647;left:-30px;top:-30px;width:18px;height:24px;pointer-events:none;";
        cursor.innerHTML =
            '<svg width="18" height="24" viewBox="0 0 18 24">' +
            '<path d="M1 1 L1 18 L5.5 14.5 L8.5 21 L11.5 19.5 L8.5 13 L14 12.5 Z" ' +
            'fill="white" stroke="black" stroke-width="1.4"/></svg>';
        document.body.appendChild(cursor);
        window.addEventListener(
            "mousemove",
            (e) => {
                cursor.style.left = e.clientX + "px";
                cursor.style.top = e.clientY + "px";
            },
            true
        );
    });
}

// Returns the bounding rect (viewport coordinates) of the element selected by
// pageFunction(arg), or null. pageFunction runs in the browser.
async function rectOf(page, pageFunction, arg) {
    return await page.evaluate(
        ({ fnSource, fnArg }) => {
            const el = eval(`(${fnSource})`)(fnArg);
            if (!el) return null;
            const r = el.getBoundingClientRect();
            return { x: r.x, y: r.y, w: r.width, h: r.height };
        },
        { fnSource: pageFunction.toString(), fnArg: arg }
    );
}

// Moves the fake cursor smoothly to the point and clicks.
async function moveAndClick(page, x, y) {
    await page.mouse.move(x, y, { steps: 30 });
    await wait(350);
    await page.mouse.down();
    await wait(80);
    await page.mouse.up();
}

async function clickRect(page, rect, xFraction = 0.5) {
    if (!rect) throw new Error("Element to click was not found");
    await moveAndClick(page, rect.x + rect.w * xFraction, rect.y + rect.h / 2);
}

const findTreeChevron = (name) => {
    const label = [...document.querySelectorAll(".mud-treeview p")].find(
        (p) => p.textContent.trim() === name
    );
    return label?.closest("li")?.querySelector("button.mud-treeview-item-expand-button");
};

// A diagram node's hover group (data-name holds the node's full name).
const findNode = (fullName) => document.querySelector(`g[data-name="${fullName}"]`);

// A member row of an open type card (its name text carries data-name, the member's short name).
const findMemberRow = (name) => document.querySelector(`text[data-name="${name}"]`);

const findTestId = (testId) => document.querySelector(`[data-testid=${testId}]`);

// The hit polyline of the stub (short line with a ring at the child) of a line into the node:
// selecting it draws what uses the node from outside its container.
const findIncomingStub = (fullName) => {
    const lines = [...document.querySelectorAll("g.line")].filter((g) => g.querySelector("circle.line-stub-ring"));
    const line = lines.find((g) => {
        const name = g.querySelector("g.hoverable")?.dataset.name ?? "";
        return name.includes(`→${fullName} (`);
    });
    return line?.querySelector("g.hoverable polyline");
};

// Waits until the app has been idle (no progress indicators, e.g. from model
// parsing) for a few seconds in a row. A busy server makes the Blazor Server
// UI lag far behind the scripted inputs.
async function waitForQuiet(page, timeoutMs = 300000) {
    const start = Date.now();
    for (let quiet = 0; quiet < 6; ) {
        if (Date.now() - start > timeoutMs) throw new Error("App never became idle");
        await wait(1000);
        const busy = await page.evaluate(
            () => !!document.querySelector(".app-progress-discreet, .app-progress-overlay")
        );
        quiet = busy ? 0 : quiet + 1;
    }
}

// Moves the cursor to a spot near the bottom edge that lies on no node and no line, so that no
// hover card shows while the view is held (which spots are free changes with the layout).
async function parkCursor(page) {
    const spot = await page.evaluate(
        ({ width, height }) => {
            const isFree = (x, y) => {
                const el = document.elementFromPoint(x, y);
                if (!el?.closest("#svgcanvas") || el.closest("g.line")) return false;
                // An open container that is large on screen shows no hover card.
                const node = el.closest("[data-name]");
                return !node || node.dataset.open === "1";
            };
            for (const y of [height - 15, height - 45, height - 75]) {
                for (let x = width - 280; x > 200; x -= 40) {
                    // Free with some room around it: a line's hit area is wider than the line.
                    if ([-12, 0, 12].every((d) => isFree(x + d, y) && isFree(x, y + d))) return { x, y };
                }
            }
            return { x: width - 280, y: height - 15 };
        },
        viewport
    );
    await page.mouse.move(spot.x, spot.y, { steps: 20 });
}

// Clicks Skip on the first-run tour callout if it is showing. Skip also marks the tour as
// seen for this browser profile, so it stays away for the rest of the recording.
async function dismissCoach(page) {
    await page.waitForSelector("[data-testid=coach-skip]", { timeout: 5000 }).catch(() => null);
    const skipped = await page.evaluate(() => {
        const skip = document.querySelector("[data-testid=coach-skip]");
        if (!skip) return false;
        skip.click();
        return true;
    });
    if (skipped) await wait(500);
}

async function fitToScreen(page, useCursor) {
    const menuButton = await rectOf(page, (id) => document.querySelector(`${id} button`), "[data-testid=appbar-menu]");
    if (useCursor) await clickRect(page, menuButton);
    else await page.evaluate(() => document.querySelector("[data-testid=appbar-menu] button").click());
    await wait(600);
    const fitItem = await rectOf(page, findTestId, "menu-fit-to-screen");
    if (useCursor) await clickRect(page, fitItem);
    else await page.evaluate(() => document.querySelector("[data-testid=menu-fit-to-screen]").click());
    await page.keyboard.press("Escape"); // close any lingering menu
    // Blur the menu button, so its "Menu" tooltip does not stay visible (the
    // short wait lets MudBlazor restore focus to the button first).
    await wait(500);
    await page.evaluate(() => document.activeElement?.blur());
}

async function run() {
    const workDir = mkdtempSync(join(tmpdir(), "dep-demo-"));
    // channel "chromium" uses the full chromium build (installed in the
    // devcontainer) instead of the headless-shell build, which may be missing.
    const browser = await chromium.launch({ channel: "chromium" });
    const context = await browser.newContext({
        viewport,
        recordVideo: { dir: workDir, size: viewport },
    });
    const page = await context.newPage();
    const videoStart = Date.now();

    console.log(`Loading ${appUrl} ...`);
    await page.goto(appUrl);
    await page.waitForSelector("#svgcanvas", { timeout: 30000 });
    await wait(4000); // let the model load and render

    // The first-run tour starts in a fresh browser profile; it is not part of the demo. It
    // only appears once the model has loaded, which on a freshly started app can take a
    // while, so keep dismissing it until the scene starts (see dismissCoach) and hide the
    // callout outright as a safety net, so it can never end up in the recording.
    await page.addStyleTag({ content: ".dep-coach { display: none !important; }" });
    await dismissCoach(page);

    // Hide snackbars (e.g. "Connection refused" when the cloud-sync API is not
    // running) — they are not part of the demo.
    await page.addStyleTag({ content: ".mud-snackbar { display: none !important; }" });
    await installFakeCursor(page);
    await page.mouse.move(640, 500);

    // Pre-roll (before the demo's first frame): navigate once into the model and
    // back. Fit to Screen only gives the nice opened-containers overview when
    // invoked while zoomed in (CanvasService.PanZoomToFit clamps maxZoom to the
    // current zoom), so navigate deep to a node first and wait until that
    // zoom-in animation (plus first-time rendering) has fully finished.
    // On a freshly started app the model may still be loading and the search
    // then finds nothing (it does not re-run when loading finishes) — retry
    // until results appear. A new browser profile parses the solution first, and the view
    // starts over when that parse is done: wait for it, or the overview is the closed root.
    await waitForQuiet(page);
    for (let attempt = 0; ; attempt++) {
        await page.keyboard.press("Control+f");
        await page.waitForSelector(".search-dialog input");
        await wait(700); // let the dialog's autofocus land before typing
        await page.evaluate(() => document.querySelector(".search-dialog input")?.focus());
        await page.keyboard.type(searchText);
        const found = await page
            .waitForSelector(".search-dialog__item", { timeout: 5000 })
            .catch(() => null);
        if (found) break;
        if (attempt >= 30) throw new Error("Model never became searchable");
        await page.keyboard.press("Escape");
        await wait(3000);
    }
    await wait(400);
    await page.keyboard.press("Enter");
    await wait(6000); // let the flight to the node and rendering finish
    await fitToScreen(page, false);
    await wait(2000); // zoom-out animation
    await page.mouse.click(300, 660); // empty area: clear the node selection
    await wait(400);

    // Background model parsing may still be running (fresh app start); wait for
    // it to finish so the scene inputs are processed without lag.
    console.log("Waiting for the app to be idle ...");
    await waitForQuiet(page);
    // Large containers get a quick layout first and are refined in idle moments
    // (LayoutRefineService); stay idle long enough for that to finish, so no container is
    // rearranged during the scene.
    await wait(15000);
    await dismissCoach(page);

    // ---- Scene starts here -------------------------------------------------
    const sceneStart = Date.now();
    await wait(1600); // hold the overview

    // Search for a node with Ctrl+F.
    await page.keyboard.press("Control+f");
    await page.waitForSelector(".search-dialog input");
    await wait(700);
    await page.keyboard.type(searchText, { delay: 90 });
    await wait(1400);

    // Click the search result: the diagram zooms to the node and selects it.
    const result = await rectOf(
        page,
        (fullName) =>
            [...document.querySelectorAll(".search-dialog__item")].find(
                (item) => item.querySelector(".search-dialog__full")?.textContent === fullName
            ),
        searchResultFullName
    );
    await clickRect(page, result, 0.3);
    await wait(4500); // the flight to the node
    await wait(1200); // hold: the node marked with the go-to brackets

    // Click the node to select it: its toolbar appears.
    const nodeRect = await rectOf(page, findNode, searchResultFullName);
    if (!nodeRect) throw new Error("The searched node is not on screen");
    await moveAndClick(page, nodeRect.x + nodeRect.w * 0.5, nodeRect.y + nodeRect.h * 0.4);
    await wait(1300); // hold: selected node with its toolbar

    // Open the Dependencies explorer from the node toolbar.
    await clickRect(page, await rectOf(page, findTestId, "node-dependencies"));
    await wait(2200);

    // Drill into the dependency tree, down to member level.
    await clickRect(page, await rectOf(page, findTreeChevron, "Models"));
    await wait(1800);
    await clickRect(page, await rectOf(page, findTreeChevron, "IModelMgr"));
    await wait(2600);

    // Close the explorer.
    await clickRect(page, await rectOf(page, findTestId, "explorer-close"));
    await wait(1200);

    // Click the stub of the line into the type: the lines from outside its container are drawn
    // end to end. Zoom out a little to see where they come from.
    const stubRect = await rectOf(page, findIncomingStub, searchResultFullName);
    if (stubRect) {
        await clickRect(page, stubRect);
        await wait(1200);
        await page.mouse.move(viewport.width / 2, viewport.height / 2, { steps: 20 });
        for (let step = 0; step < stubZoomOutSteps; step++) {
            await page.mouse.wheel(0, 100);
            await wait(450);
        }
        // Park the cursor off the type, so its hover card does not cover the lines.
        await parkCursor(page);
        await wait(2600); // hold: the stub's lines
        await page.mouse.move(viewport.width / 2, viewport.height / 2, { steps: 20 });
        for (let step = 0; step < stubZoomOutSteps; step++) {
            await page.mouse.wheel(0, -100);
            await wait(450);
        }
        await wait(300);
    } else {
        console.log("No incoming stub found; skipping the stub step");
    }

    // Clear the selection on an empty spot below the type: a selected type card draws the
    // lines of all its member rows, which hides the card.
    const typeRect = await rectOf(page, findNode, searchResultFullName);
    if (!typeRect) throw new Error("The searched type is not on screen");
    await page.keyboard.press("Escape");
    await wait(300);
    await page.keyboard.press("Escape");
    await moveAndClick(page, typeRect.x + typeRect.w / 2 - 70, typeRect.y + typeRect.h + 45);
    await wait(800);

    // Zoom in on the type with the wheel until it opens into its UML-like member card.
    const zoomAt = { x: typeRect.x + typeRect.w / 2, y: typeRect.y + typeRect.h / 2 };
    await page.mouse.move(zoomAt.x, zoomAt.y, { steps: 25 });
    await wait(400);
    for (let step = 0; step < typeCardWheelSteps; step++) {
        await page.mouse.wheel(0, -100);
        await wait(450);
    }
    await wait(2000); // let the card render

    // Hover the card's header: after a moment the node's tooltip appears.
    const cardRect = await rectOf(page, findNode, searchResultFullName);
    await page.mouse.move(cardRect.x + cardRect.w * 0.55, cardRect.y + 18, { steps: 25 });
    await wait(2800);
    // ...and a member row, for the member's own tooltip.
    const rowRect = await rectOf(page, findMemberRow, tooltipMemberName);
    if (rowRect) {
        await page.mouse.move(rowRect.x + Math.min(rowRect.w * 0.5, 120), rowRect.y + rowRect.h / 2, { steps: 20 });
        await wait(2600);
    }

    // Zoom back out to the overview.
    await fitToScreen(page, true);
    // Park the cursor off every node and line once the view has settled, so no tooltip shows
    // at the end.
    await page.mouse.move(1000, 705, { steps: 20 });
    await wait(1600); // zoom-out animation
    await parkCursor(page);
    await wait(1200); // final hold

    const sceneEnd = Date.now();
    // ---- Scene ends here ---------------------------------------------------

    await context.close();
    const videoPath = await page.video().path();
    await browser.close();

    const trimStart = Math.max(0, (sceneStart - videoStart) / 1000 - 0.2);
    const duration = (sceneEnd - sceneStart) / 1000;
    console.log(`Converting video to WebP (start ${trimStart.toFixed(1)}s, ${duration.toFixed(1)}s) ...`);

    // An animated WebP is shown like a gif by GitHub and the Marketplace, in full colour and at
    // less than half the size (a 128 colour gif of this demo at 800x450 was 10.8 MB).
    // img2webp builds it from the frames, not ffmpeg's libwebp_anim: that one cannot set key
    // frames, and without them the lossy differences between frames add up to faint coloured
    // blotches on the background after some 20 seconds.
    const framesDir = join(workDir, "frames");
    mkdirSync(framesDir);
    execFileSync("ffmpeg", [
        "-y", "-v", "error",
        "-i", videoPath,
        "-ss", trimStart.toString(),
        "-t", duration.toString(),
        "-vf", `fps=${demoFps},scale=${demoSize}:flags=lanczos`,
        join(framesDir, "%05d.png"),
    ]);
    const frames = readdirSync(framesDir).sort().map((name) => join(framesDir, name));
    const webpTmp = join(workDir, "demo.webp");
    execFileSync("img2webp", [
        "-loop", "0",
        "-sharp_yuv", // keeps the thin grey lines grey
        "-lossy", "-q", webpQuality.toString(), "-m", "4",
        "-kmin", "15", "-kmax", "30",
        "-d", Math.round(1000 / demoFps).toString(),
        ...frames,
        "-o", webpTmp,
    ], { stdio: "ignore" });

    copyFileSync(webpTmp, outFile);
    rmSync(workDir, { recursive: true, force: true });
    const sizeMb = (statSync(outFile).size / 1024 / 1024).toFixed(1);
    console.log(`Wrote ${outFile} (${sizeMb} MB)`);
}

await run();

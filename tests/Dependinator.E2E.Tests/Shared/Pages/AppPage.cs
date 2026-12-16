using System.Text.RegularExpressions;
using Microsoft.Playwright;
using static Microsoft.Playwright.Assertions;

namespace Dependinator.E2E.Tests.Shared.Pages;

// Page object for the main app — the diagram canvas plus the toolbar/menu (AppBar.razor).
// Wraps an IPage with stable data-testid locators and the common flows, so tests read as
// intent rather than selectors. Get one from E2ETestBase.App.
public sealed class AppPage
{
    private readonly IPage page;

    public AppPage(IPage page) => this.page = page;

    // Toolbar / menu hooks (see AppBar.razor data-testid attributes).
    public ILocator Menu => page.GetByTestId("appbar-menu");
    public ILocator SearchButton => page.GetByTestId("toolbar-search");

    // The canvas's place on the page: the frame around the svg, which a pan or zoom moves by a
    // CSS transform for a moment (GestureTransform), so the svg's own box can be off then.
    public ILocator Canvas => page.Locator("#canvasframe");

    public ILocator MenuItem(string testId) => page.GetByTestId(testId);

    // A rendered node label on the canvas (e.g. the demo root "Demo.sln"). Targets the
    // visible label element rather than GetByText, which also matches hidden <title>s.
    // (Node group SVG ids are generated, so the label is the stable handle to a node.)
    // The label's class depends on how the node currently renders — icon (iconName),
    // container header (nodeName), or member (memberName) — and zoom level decides which,
    // so match all three (see NodeSvg.cs).
    public ILocator NodeLabel(string text) => page.Locator(NodeLabelSelector, new() { HasText = text }).First;

    const string NodeLabelSelector =
        "#svgcanvas text.iconName, #svgcanvas text.nodeName, #svgcanvas text.memberName, #svgcanvas text.zoneName";

    // A member of the demo model's Demo.UI.Main class. Navigating to a member is what makes its
    // class open as a container (the zoom settles inside it): tests that need Main's
    // container-mode toolbar or its members on screen navigate here and then wait for
    // WaitForContainerNodeAsync("Main"). A demo-model fact (like "Demo.sln" and "ModelPaths"):
    // regenerating the model after a change to Main.razor may require picking another member.
    public const string InsideMain = "Demo.UI.Main.OnInitialized()";

    // A diagram node's group element, matched by its label. (Node SVG ids are generated, so
    // match on the group's data-name, NodeSvg.BuildHoverGroup: the node's long name, followed by
    // " (alias)" when the user set a display name.) An exact name, or the name and a space:
    // "Demo.Core" won't match the "Demo.Core.RootClass" group, and node groups only (".n" ids),
    // so "Demo.sln" won't match the "Demo.sln→Externals (…)" dependency line.
    public ILocator Node(string label) =>
        page.Locator($"#svgcanvas g.hoverable[id$='.n']:is([data-name={Css(label)}], [data-name^={Css(label + " ")}])");

    // A CSS attribute value: quoted, with quotes and backslashes escaped.
    static string Css(string value) => "\"" + value.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

    // The selected-node context toolbar (NodeToolbar.razor) — its menu activator is
    // present whenever a node is selected.
    public ILocator NodeToolbarMenu => page.GetByTestId("node-menu");

    // The selected-node toolbar's References/Dependencies buttons (NodeToolbar.razor).
    public ILocator NodeReferencesButton => page.GetByTestId("node-references");
    public ILocator NodeDependenciesButton => page.GetByTestId("node-dependencies");

    // Crossing ("cousin") lines drawn by RepLineService for a selected stub; absent in the
    // aggregated default view.
    public ILocator CousinLines => page.Locator("#svgcanvas polyline[marker-end='url(#arrow-cousin)']");

    // The crossing lines whose source's long name starts with the prefix ("Demo.UI.Main." for
    // the lines of Main's members): a line's group holds both its drawn polyline and the hover
    // group with the "Source→Target (n)" data-name.
    public ILocator CousinLinesFrom(string sourcePrefix) =>
        page.Locator(
            $"#svgcanvas g.line:has(polyline[marker-end='url(#arrow-cousin)']):has(g.hoverable[data-name^={Css(sourcePrefix)}])"
        );

    // The explorer subject's lines (Line.IsFocused): accent colored like the explorer's pair
    // lines, but dotted instead of dashed. Present only while the explorer shows lines.
    public ILocator FocusLines =>
        page.Locator("#svgcanvas polyline[marker-end='url(#arrow-direct)'][stroke-dasharray='2,4']");

    // A line's hover group by its data-name, "Source→Target (n)" with the nodes' long names
    // (LineSvg), containing the text.
    public ILocator LineTitle(string text) => page.Locator($"#svgcanvas g.hoverable[data-name*={Css(text)}]");

    // The SVG group of the dependency line between two nodes, matched by the start of its
    // data-name, "source→target (n)".
    public ILocator Line(string sourceName, string targetName) =>
        page.Locator($"#svgcanvas g.hoverable[data-name^={Css($"{sourceName}→{targetName} (")}]");

    // The selected-line toolbar (LineToolbar.razor), and the tags at the edge of the view that go
    // to a selected line's ends when they are out of view (LineEndTags.razor).
    public ILocator LineToolbar => page.GetByTestId("line-toolbar");
    public ILocator LineEndSourceTag => page.GetByTestId("line-end-tag-source");
    public ILocator LineEndTargetTag => page.GetByTestId("line-end-tag-target");

    // The expand arrows of the explorer tree rows (MudTreeViewItem), in document order.
    public ILocator ExplorerExpandButtons => page.Locator(".mud-treeview button.mud-treeview-item-expand-button");
    public ILocator ExplorerShowLinesButton => page.GetByTestId("explorer-show-lines");

    // The explorer's title bar (heading + subject name); clicking it restores a minimized
    // explorer. The minimize/restore button sits next to the close button.
    public ILocator ExplorerHeader => page.GetByTestId("explorer-header");
    public ILocator ExplorerMinimizeButton => page.GetByTestId("explorer-minimize");

    // The grow/shrink buttons, shown on the node toolbar only while edit mode is enabled.
    public ILocator NodeIncreaseSize => page.GetByTestId("node-increase-size");
    public ILocator NodeDecreaseSize => page.GetByTestId("node-decrease-size");

    // The node toolbar's color swatch dropdown (NodeToolbar.razor): icon tint while the node
    // shows as an icon, container background while it shows as a container. The testid sits on
    // the MudMenu root, so click its inner activator button.
    public ILocator NodeSetColorButton => page.GetByTestId("node-set-color").Locator("button");

    // A swatch row in the icon-tint dropdown, e.g. "Blue" or "Default".
    public ILocator IconColorItem(string color) => page.GetByTestId($"icon-color-item-{color}");

    // A swatch row in the container-color dropdown, e.g. "Blue" or "Default".
    public ILocator ColorItem(string color) => page.GetByTestId($"color-item-{color}");

    // The node toolbar's "Set icon" button (NodeToolbar.razor), opening IconSelectorDialog.
    public ILocator NodeSetIconButton => page.GetByTestId("node-set-icon");

    // A group tab in the icon selector dialog, e.g. "Azure" or "Aws" (IconSelectorDialog.razor).
    public ILocator IconDialogTab(string group) => page.GetByTestId($"icon-dialog-tab-{group}");

    // An icon row in the icon selector dialog, e.g. "Key-Vault".
    public ILocator IconDialogItem(string iconName) => page.GetByTestId($"icon-dialog-item-{iconName}");

    // The pinned "Default (node type icon)" row in the icon selector dialog.
    public ILocator IconDialogDefault => page.GetByTestId("icon-dialog-default");

    // A node icon's <use> reference on the canvas, e.g. "Solution" or "Solution--Blue".
    public ILocator NodeIconUse(string iconId) => page.Locator($"#svgcanvas use[href='#{iconId}']");

    // The toolbar edit-mode toggle (AppBar.razor); data-checked carries its state. Edit mode
    // is off by default and stored in the config, so tests that edit turn it on explicitly.
    public ILocator ToolbarEdit => page.GetByTestId("toolbar-edit");

    // Turns edit mode on (no-op if already on). A click landing while the toolbar re-renders
    // can be swallowed, so the state is read back and the click repeated.
    public async Task EnableEditModeAsync()
    {
        for (int attempt = 0; attempt < 5; attempt++)
        {
            if (await ToolbarEdit.GetAttributeAsync("data-checked") == "true")
                return;
            await ToolbarEdit.ClickAsync();
            await page.WaitForTimeoutAsync(250);
        }
        await Expect(ToolbarEdit).ToHaveAttributeAsync("data-checked", "true");
    }

    // Menu › Settings … (SettingsDialog): opens the dialog and waits for it. The menu item can
    // be re-rendered (detached) under the click, so the open is retried until the dialog shows;
    // a click on an item that is not there opens nothing, so a retry cannot open two dialogs.
    public async Task OpenSettingsAsync()
    {
        ILocator dialog = page.GetByTestId("settings-dialog");
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                await (await OpenMenuItemAsync("menu-settings")).ClickAsync(new() { Timeout = MenuAttemptTimeout });
                await dialog.WaitForAsync(new() { Timeout = MenuAttemptTimeout });
                return;
            }
            catch (Exception e) when (IsRetryable(e) && attempt < MenuAttempts)
            {
                if (await dialog.IsVisibleAsync())
                    return;
                await page.Keyboard.PressAsync("Escape"); // Close a menu left open
            }
        }
    }

    // Closes the dialog and waits until its overlay is gone too, since a fading overlay would
    // take the next click (e.g. reopening the menu).
    public async Task CloseSettingsAsync()
    {
        // Another dialog may stay open below (Settings opened from a review dialog's AI menu).
        ILocator containers = page.Locator(".mud-dialog-container");
        int open = await containers.CountAsync();
        await page.GetByTestId("settings-close").ClickAsync();
        await Expect(page.GetByTestId("settings-dialog")).ToHaveCountAsync(0);
        await Expect(containers).ToHaveCountAsync(Math.Max(0, open - 1));
    }

    // Asserts a Settings dialog checkbox or radio (data-checked), then closes the dialog again.
    public async Task ExpectSettingAsync(string testId, bool isChecked)
    {
        await OpenSettingsAsync();
        await Expect(page.GetByTestId(testId)).ToHaveAttributeAsync("data-checked", isChecked ? "true" : "false");
        await CloseSettingsAsync();
    }

    // Clicks a Settings dialog checkbox or radio and verifies its new state, then closes the
    // dialog. The click is not retried: clicking a checkbox twice would flip it back.
    public async Task ToggleSettingAsync(string testId, bool expectChecked)
    {
        await OpenSettingsAsync();
        ILocator setting = page.GetByTestId(testId);
        await setting.ClickAsync();
        await Expect(setting).ToHaveAttributeAsync("data-checked", expectChecked ? "true" : "false");
        await CloseSettingsAsync();
    }

    // Sets a Settings dialog checkbox to a state (no click when it already is), then closes it.
    public async Task SetSettingAsync(string testId, bool isChecked)
    {
        await OpenSettingsAsync();
        ILocator setting = page.GetByTestId(testId);
        string expected = isChecked ? "true" : "false";
        if (await setting.GetAttributeAsync("data-checked") != expected)
            await setting.ClickAsync();
        await Expect(setting).ToHaveAttributeAsync("data-checked", expected);
        await CloseSettingsAsync();
    }

    // Settings › AI (the AI section of SettingsDialog): turns on the experimental Claude Code
    // route through its warning, and makes a provider ("claude", "code", "chat") the default,
    // then closes the dialog.
    public async Task SetAiSettingsAsync(bool useClaudeCode = false, string? defaultProvider = null)
    {
        await OpenSettingsAsync();
        ILocator useCode = page.GetByTestId("ai-settings-use-claude-code");
        await Expect(useCode).ToBeVisibleAsync();
        if (useClaudeCode && await useCode.GetAttributeAsync("data-checked") != "true")
        {
            await useCode.ClickAsync();
            await page.GetByTestId("use-claude-code-confirm").ClickAsync();
            await Expect(useCode).ToHaveAttributeAsync("data-checked", "true");
        }
        if (defaultProvider is not null)
        {
            ILocator radio = page.GetByTestId($"ai-settings-default-{defaultProvider}");
            await radio.ClickAsync();
            await Expect(radio).ToHaveAttributeAsync("data-checked", "true");
        }
        await CloseSettingsAsync();
    }

    // The cloud sync/auth button (AppBar.razor). Clicking it while signed out starts login.
    public ILocator CloudButton => page.GetByTestId("toolbar-cloud");

    // A MudBlazor dialog (NodeProperties / MudMessageBox) rendered as role="dialog".
    public ILocator Dialog => page.GetByRole(AriaRole.Dialog);

    // The banner shown while a mode is armed (ModeBanner.razor: placing a note or node,
    // selecting an export area, dragging a link, arranging a container).
    public ILocator ModeBanner => page.GetByTestId("mode-banner");

    // The dependencies/references explorer tree (DependenciesTree.razor popover). The tree
    // renders nested .mud-treeview lists, so take the outermost (first) one.
    public ILocator DependenciesTree => page.Locator(".mud-treeview").First;

    // The explorer popover's header buttons (DependenciesTree.razor).
    public ILocator ExplorerReferencesButton => page.GetByTestId("explorer-references");
    public ILocator ExplorerDependenciesButton => page.GetByTestId("explorer-dependencies");
    public ILocator ExplorerCloseButton => page.GetByTestId("explorer-close");

    // Close the dependencies/references explorer, retrying until the tree is really gone: the
    // close button sits inside the popover, so a click landing while the popover re-renders is
    // swallowed and leaves it open.
    public async Task CloseExplorerAsync()
    {
        for (int attempt = 1; ; attempt++)
        {
            await ExplorerCloseButton.ClickAsync(new() { Timeout = MenuAttemptTimeout });
            try
            {
                await DependenciesTree.WaitForAsync(
                    new() { State = WaitForSelectorState.Hidden, Timeout = MenuAttemptTimeout }
                );
                return;
            }
            catch (Exception e) when (IsRetryable(e) && attempt < MenuAttempts) { }
        }
    }

    // Menu open/hover steps retry a few short attempts instead of one long wait: the flaky
    // failure mode is a swallowed click or hover. MudBlazor opens menus via a server roundtrip
    // behind a popover overlay, so a click is eaten when a previous popover is still closing, or
    // when the activator is re-rendered under the pointer (the node toolbar re-renders on every
    // canvas update, and its position follows the node). Only another click can recover from
    // that — a longer wait cannot, because nothing is pending.
    const int MenuAttempts = 3;
    const float MenuAttemptTimeout = 5_000;

    static bool IsRetryable(Exception e) => e is TimeoutException or PlaywrightException;

    // Click a MudBlazor menu activator until its popover really shows the expected item. Use
    // this for every menu/dropdown rather than a bare ClickAsync: Playwright reports a
    // swallowed click as successful, so the failure only surfaces later as the popover content
    // never appearing.
    public Task OpenMenuAsync(ILocator activator, ILocator expectedItem) =>
        OpenMenuAsync(activator, expectedItem, MenuAttempts);

    async Task OpenMenuAsync(ILocator activator, ILocator expectedItem, int attempts)
    {
        for (int attempt = 1; ; attempt++)
        {
            // Already showing — a previous step can leave the menu open, and clicking the
            // activator again would toggle it shut instead of opening it.
            if (await expectedItem.IsVisibleAsync())
                return;

            try
            {
                await activator.ClickAsync(new() { Timeout = MenuAttemptTimeout });
                await expectedItem.WaitForAsync(new() { Timeout = MenuAttemptTimeout });
                return;
            }
            catch (Exception e) when (IsRetryable(e) && attempt < attempts)
            {
                await ResetPopoversAsync();
            }
        }
    }

    // Click a button until what it opens shows. Blazor Server drops a click whose element is
    // re-rendered before the server handles it (a panel still loading its AI providers, say),
    // and Playwright reports that click as successful, so it surfaced only as a dialog that
    // never opened (TourTests "Show prompt", CI Nov 2026). A click that was handled but slow to
    // show is not repeated: each attempt looks for the result first.
    public Task ClickUntilVisibleAsync(ILocator button, ILocator expected) =>
        RepeatUntilVisibleAsync(
            async () =>
            {
                if (!await expected.First.IsVisibleAsync())
                    await button.ClickAsync(new() { Timeout = MenuAttemptTimeout });
            },
            expected.First
        );

    // Click an item of an app menu submenu until what it opens shows, with the submenu opened
    // anew for each attempt. The menu can close under the click (a re-render, as when a parse
    // that an earlier step started completes): the item is then detached, the click times out,
    // and only opening the menu again recovers (WholeWorkspaceModelTests "Choose Sources", CI
    // Dec 2026).
    public async Task ClickSubMenuItemUntilVisibleAsync(string parentTestId, string testId, ILocator expected)
    {
        for (int attempt = 1; ; attempt++)
        {
            try
            {
                if (!await expected.First.IsVisibleAsync())
                {
                    ILocator item = await OpenSubMenuItemAsync(parentTestId, testId);
                    await item.ClickAsync(new() { Timeout = MenuAttemptTimeout });
                }
                await expected.First.WaitForAsync(new() { Timeout = MenuAttemptTimeout });
                return;
            }
            catch (Exception e) when (IsRetryable(e) && attempt < MenuAttempts)
            {
                await ResetPopoversAsync();
            }
        }
    }

    // Press a key on an element until its effect shows, for the same reason: a keystroke whose
    // element re-renders before the server handles it is dropped (AskModelTests' Enter left the
    // question in its field, CI Nov 2026).
    public Task PressUntilVisibleAsync(ILocator target, string key, ILocator expected) =>
        RepeatUntilVisibleAsync(
            async () =>
            {
                if (!await expected.First.IsVisibleAsync())
                    await target.PressAsync(key, new() { Timeout = MenuAttemptTimeout });
            },
            expected.First
        );

    // Click a button that closes its own dialog until it is gone, for the same reason. A later
    // attempt clicks only while the button is still there, so a click that was handled but slow
    // to close the dialog is not repeated on a button that is going away.
    public async Task ClickUntilGoneAsync(ILocator button)
    {
        for (int attempt = 1; ; attempt++)
        {
            if (attempt > 1 && !await button.IsVisibleAsync())
                return;
            try
            {
                await button.ClickAsync(new() { Timeout = MenuAttemptTimeout });
                await button.WaitForAsync(new() { State = WaitForSelectorState.Hidden, Timeout = MenuAttemptTimeout });
                return;
            }
            catch (Exception e) when (IsRetryable(e) && attempt < MenuAttempts) { }
        }
    }

    // Dismiss any half-open popover and park the pointer off the toolbar before clicking again:
    // a popover still fading out swallows the next click, and a lingering tooltip popover can
    // cover the activator entirely.
    //
    // Escape only when a menu or dialog owns the keyboard: with none open the canvas gets the
    // key and clears the selection, which takes the node toolbar away, so every further attempt
    // to open a node menu waited for a toolbar that was gone (a CI flake).
    async Task ResetPopoversAsync()
    {
        if (await KeyboardOwners.CountAsync() > 0)
            await page.Keyboard.PressAsync("Escape");
        await page.Mouse.MoveAsync(0, 0);
    }

    // Close the open app menu (and any expanded submenu) with Escape, retrying until the
    // top-level menu is really gone: a keystroke landing during a popover re-render is lost
    // silently, and an open menu's overlay would swallow the next canvas gesture.
    public async Task CloseMenuAsync()
    {
        ILocator topLevelItem = MenuItem("menu-search");
        for (int attempt = 1; ; attempt++)
        {
            await page.Keyboard.PressAsync("Escape");
            try
            {
                await topLevelItem.WaitForAsync(
                    new() { State = WaitForSelectorState.Hidden, Timeout = MenuAttemptTimeout }
                );
                return;
            }
            catch (Exception e) when (IsRetryable(e) && attempt < MenuAttempts) { }
        }
    }

    // Open the app menu and return a menu-item locator by its data-testid.
    public async Task<ILocator> OpenMenuItemAsync(string testId)
    {
        ILocator item = MenuItem(testId);
        await OpenMenuAsync(Menu, item);
        return item;
    }

    // Open the app menu, hover the parent submenu to expand it, and return the nested
    // menu-item locator by its data-testid (nested MudMenu flyouts open on hover). The hover
    // retries too: the parent item can be re-rendered (detached) mid-hover, or the flyout can
    // fail to open when the hover races the menu's own opening render.
    public Task<ILocator> OpenSubMenuItemAsync(string parentTestId, string testId) =>
        OpenSubMenuItemAsync([parentTestId], testId);

    // Same for an item two levels down (e.g. View › Lines › External): hover the parent, then
    // the child submenu it reveals. A plain HoverAsync on the child has no retry, so a popover
    // re-render that detaches it (or closes the menu) waits out the full default timeout.
    public Task<ILocator> OpenSubMenuItemAsync(string parentTestId, string childTestId, string testId) =>
        OpenSubMenuItemAsync([parentTestId, childTestId], testId);

    async Task<ILocator> OpenSubMenuItemAsync(string[] parentTestIds, string testId)
    {
        ILocator item = MenuItem(testId);

        for (int attempt = 1; ; attempt++)
        {
            try
            {
                // Re-open the app menu on every attempt instead of only re-hovering: the menu
                // can close again right after it opened — a re-render, or a click that only
                // looked successful because the item was still visible while the previous
                // popover faded out — and re-hovering a parent that is gone never recovers.
                await OpenMenuAsync(Menu, MenuItem(parentTestIds[0]), attempts: 1);
                foreach (string parentTestId in parentTestIds)
                {
                    await MenuItem(parentTestId).HoverAsync(new() { Timeout = MenuAttemptTimeout });
                }
                await item.WaitForAsync(new() { Timeout = MenuAttemptTimeout });
                return item;
            }
            catch (Exception e) when (IsRetryable(e) && attempt < MenuAttempts)
            {
                await ResetPopoversAsync();
            }
        }
    }

    // Open a model that is not one of the workspace's (a demo, design or cloud model). The test
    // host has a workspace, like VS Code, so its Models menu lists only the workspace's models
    // and the others are opened from the Models dialog (Models › Other Models …).
    public async Task OpenOtherModelAsync(string name)
    {
        await (await OpenModelsDialogAsync())
            .Filter(new() { HasText = name })
            .GetByRole(AriaRole.Button)
            .First.ClickAsync();
        await page.GetByTestId("models-dialog").WaitForAsync(new() { State = WaitForSelectorState.Detached });
    }

    // Open the Models dialog and return its rows (one per model, in sections).
    public async Task<ILocator> OpenModelsDialogAsync()
    {
        await (await OpenSubMenuItemAsync("menu-models", "menu-manage-models")).ClickAsync();
        await page.GetByTestId("models-dialog").WaitForAsync();
        return page.GetByTestId("models-item");
    }

    // Assert on items in a submenu, reopening the submenu on each attempt. The submenu can close
    // again right after it opened (a re-render, e.g. the one a toggle's re-parse triggers when it
    // completes, or a menu click whose popover was still fading out when the menu was reopened),
    // and an assertion on the locator that OpenSubMenuItemAsync returned then polls an item that
    // never comes back ("element(s) not found"). The assertion gets the per-attempt timeout to
    // pass to its Expect calls. Leaves the submenu open.
    public Task ExpectSubMenuAsync(string parentTestId, string testId, Func<float, Task> assert) =>
        ExpectSubMenuAsync([parentTestId], testId, assert);

    async Task ExpectSubMenuAsync(string[] parentTestIds, string testId, Func<float, Task> assert)
    {
        for (int attempt = 1; ; attempt++)
        {
            await OpenSubMenuItemAsync(parentTestIds, testId);
            try
            {
                await assert(MenuAttemptTimeout);
                return;
            }
            catch (Exception e) when (IsRetryable(e) && attempt < MenuAttempts)
            {
                await ResetPopoversAsync();
            }
        }
    }

    // Assert a checkbox-style submenu item's state (its data-checked attribute), then close the
    // menu (see ExpectSubMenuAsync for why each attempt reopens the submenu).
    public Task ExpectSubMenuItemCheckedAsync(string parentTestId, string testId, bool isChecked) =>
        ExpectSubMenuItemCheckedAsync([parentTestId], testId, isChecked);

    async Task ExpectSubMenuItemCheckedAsync(string[] parentTestIds, string testId, bool isChecked)
    {
        string expected = isChecked ? "true" : "false";
        ILocator item = MenuItem(testId);
        await ExpectSubMenuAsync(parentTestIds, testId, timeout =>
            Expect(item).ToHaveAttributeAsync("data-checked", expected, new() { Timeout = timeout })
        );

        // Close the submenus level by level (a nested one first, then the parent's), so the
        // app menu's own close below does not spend a lost-Escape timeout per open level.
        await CloseSubMenuAsync(item);
        for (int level = parentTestIds.Length - 1; level > 0; level--)
        {
            // An Escape with no menu open reaches the canvas and clears its selection.
            if (await MenuItem(parentTestIds[level]).IsVisibleAsync())
                await CloseSubMenuAsync(MenuItem(parentTestIds[level]));
        }
        if (await MenuItem("menu-search").IsVisibleAsync())
            await CloseMenuAsync();
    }

    // Click a checkbox-style submenu item and verify its new state, leaving the menu closed. A
    // handled click closes the menu, and reopening it while the old popover still fades out finds
    // the fading item: the state check then polls an item that vanishes, under a menu that never
    // reopens. So the menu is let close first and the state read on a reopened submenu. The click
    // is not retried: clicking a toggle twice would flip it back.
    public Task ToggleSubMenuItemAsync(string parentTestId, string testId, bool expectChecked) =>
        ToggleSubMenuItemAsync([parentTestId], testId, expectChecked);

    // Same for an item two levels down (e.g. View › Lines › External).
    public Task ToggleSubMenuItemAsync(string parentTestId, string childTestId, string testId, bool expectChecked) =>
        ToggleSubMenuItemAsync([parentTestId, childTestId], testId, expectChecked);

    async Task ToggleSubMenuItemAsync(string[] parentTestIds, string testId, bool expectChecked)
    {
        await (await OpenSubMenuItemAsync(parentTestIds, testId)).ClickAsync();
        await Expect(MenuItem("menu-search")).ToBeHiddenAsync();
        await ExpectSubMenuItemCheckedAsync(parentTestIds, testId, expectChecked);
    }

    // Close an open submenu with Escape, repeated until the given item in it is gone. The first
    // Escape after a submenu opened is lost (every trace of the Settings tests showed it, on all
    // three browsers), so the item is polled briefly and Escape pressed again, rather than
    // waiting out a full menu attempt per lost keystroke the way CloseMenuAsync does.
    async Task CloseSubMenuAsync(ILocator itemInSubMenu)
    {
        const int attempts = 10;
        const float pollTimeout = 1_000;
        for (int attempt = 1; ; attempt++)
        {
            await page.Keyboard.PressAsync("Escape");
            try
            {
                await itemInSubMenu.WaitForAsync(new() { State = WaitForSelectorState.Hidden, Timeout = pollTimeout });
                return;
            }
            catch (Exception e) when (IsRetryable(e) && attempt < attempts) { }
        }
    }

    // Repeat a canvas gesture until it produces the expected UI. A pointer gesture landing while
    // the canvas re-renders is swallowed silently — nothing opens, and nothing reports an error
    // — so the only way to tell it actually arrived is to look for its result and gesture again.
    public async Task RepeatUntilVisibleAsync(Func<Task> gesture, ILocator expected)
    {
        for (int attempt = 1; ; attempt++)
        {
            await gesture();
            try
            {
                await expected.WaitForAsync(new() { Timeout = MenuAttemptTimeout });
                return;
            }
            catch (Exception e) when (IsRetryable(e) && attempt < MenuAttempts) { }
        }
    }

    // Clear the selection with Escape and verify it took (the node toolbar goes away). Waits for
    // the selection first: a selection lands on the server after the click, so an Escape pressed
    // before that cancels nothing and the toolbar shows up afterwards (a CI flake). A keystroke
    // landing while something animates can also be swallowed, so Escape is pressed again until
    // the toolbar is gone.
    public async Task DeselectAsync()
    {
        await Expect(NodeToolbarMenu).ToBeVisibleAsync();
        await PressEscapeUntilGoneAsync(NodeToolbarMenu);
    }

    // Cancel an armed mode with Escape and verify the banner is gone. Arming happens on the
    // server after the menu click that starts it, so wait for the banner first: an Escape sent
    // before the arming landed cancels nothing, and the mode is armed after all (a CI flake let
    // the export-area drag open the dialog).
    public async Task CancelModeAsync()
    {
        await Expect(ModeBanner).ToBeVisibleAsync();
        await PressEscapeUntilGoneAsync(ModeBanner);
    }

    public async Task PressEscapeUntilGoneAsync(ILocator target)
    {
        for (int attempt = 1; ; attempt++)
        {
            await page.Keyboard.PressAsync("Escape");
            try
            {
                await Expect(target).ToHaveCountAsync(0, new() { Timeout = MenuAttemptTimeout });
                return;
            }
            catch (PlaywrightException) when (attempt < MenuAttempts) { }
        }
    }

    // Click one of an explorer row's hover-revealed buttons (DependenciesTree.razor shows them
    // through .hover-element:hover). The row re-renders while the tree updates, and WebKit does
    // not recompute :hover for a replaced element until the pointer moves again, so a click that
    // still finds the button hidden nudges the pointer away, hovers the row again and retries.
    public async Task ClickRowHoverButtonAsync(ILocator row, string testId)
    {
        for (int attempt = 1; ; attempt++)
        {
            await row.HoverAsync();
            try
            {
                await row.GetByTestId(testId).ClickAsync(new() { Timeout = MenuAttemptTimeout });
                return;
            }
            catch (Exception e) when (IsRetryable(e) && attempt < MenuAttempts)
            {
                await page.Mouse.MoveAsync(0, 0);
            }
        }
    }

    // Open the selected node's context menu (NodeToolbar.razor) and return one of its items.
    public async Task<ILocator> OpenNodeMenuItemAsync(string testId)
    {
        ILocator item = MenuItem(testId);
        await OpenMenuAsync(NodeToolbarMenu, item);
        return item;
    }

    // Open the node menu and click one of its items. A click on an item inside a MudBlazor
    // popover is swallowed just like a click that opens one, so re-open and click again until
    // the popover closes, which is what a handled click does.
    public async Task ClickNodeMenuItemAsync(string testId)
    {
        for (int attempt = 1; ; attempt++)
        {
            ILocator item = await OpenNodeMenuItemAsync(testId);
            await item.ClickAsync(new() { Timeout = MenuAttemptTimeout });
            try
            {
                await item.WaitForAsync(new() { State = WaitForSelectorState.Hidden, Timeout = MenuAttemptTimeout });
                return;
            }
            catch (Exception e) when (IsRetryable(e) && attempt < MenuAttempts) { }
        }
    }

    // Open the node toolbar's colour dropdown and return a container-background swatch row.
    public async Task<ILocator> OpenColorItemAsync(string color)
    {
        ILocator item = ColorItem(color);
        await OpenMenuAsync(NodeSetColorButton, item);
        return item;
    }

    // Open the node toolbar's colour dropdown and return an icon-tint swatch row.
    public async Task<ILocator> OpenIconColorItemAsync(string color)
    {
        ILocator item = IconColorItem(color);
        await OpenMenuAsync(NodeSetColorButton, item);
        return item;
    }

    // Pick a swatch from the node toolbar's colour dropdown. A click on a row inside a
    // MudBlazor popover is swallowed just like a click that opens one — observed as the colour
    // simply not being applied — so re-open and click again until the popover closes, which is
    // what a handled pick does.
    public Task PickColorItemAsync(string color) => PickSwatchAsync(color, isIconTint: false);

    // The icon-tint equivalent of PickColorItemAsync (same dropdown, icon-mode contents).
    public Task PickIconColorItemAsync(string color) => PickSwatchAsync(color, isIconTint: true);

    async Task PickSwatchAsync(string color, bool isIconTint)
    {
        for (int attempt = 1; ; attempt++)
        {
            ILocator item = isIconTint ? await OpenIconColorItemAsync(color) : await OpenColorItemAsync(color);
            await item.ClickAsync(new() { Timeout = MenuAttemptTimeout });
            try
            {
                await item.WaitForAsync(new() { State = WaitForSelectorState.Hidden, Timeout = MenuAttemptTimeout });
                return;
            }
            catch (Exception e) when (IsRetryable(e) && attempt < MenuAttempts) { }
        }
    }

    // Open the icon selector dialog from the node toolbar's "Set icon" button. The dialog's
    // search field is the open marker — the pinned "Default" row is only offered for nodes
    // that can fall back to a type icon.
    public Task OpenIconSelectorAsync() => OpenMenuAsync(NodeSetIconButton, IconDialogSearch);

    // The icon selector dialog's search field (IconSelectorDialog.razor); present exactly
    // while the dialog is open.
    public ILocator IconDialogSearch => page.GetByTestId("icon-dialog-search");

    // Select a diagram node by its exact group label (the *full* node name, e.g.
    // "Demo.Core.RootClass"). We click via the mouse at the computed coordinates rather than
    // Locator.ClickAsync because the SVG canvas re-renders constantly (which fails
    // Playwright's stability check). Selecting a node shows its context toolbar
    // (NodeToolbarMenu). See also SelectNodeByVisibleNameAsync for the short on-screen name.
    public async Task SelectNodeByFullNameAsync(string label)
    {
        await ClickUntilSelectedAsync(async () =>
        {
            LocatorBoundingBoxResult box = await WaitForStableNodeBoxAsync(label);
            return [box.X + box.Width / 2, box.Y + box.Height / 2];
        });
    }

    // Candidate click points inside a container's header strip, as (fraction of width, pixels
    // down from its top edge). The header is the band no child covers, but it also carries the
    // node's icon and name, which are painted over the hover rect and carry no element id — a
    // click on either selects nothing — so the points spread across the strip instead of
    // targeting one spot.
    static readonly (float WidthFraction, float Y)[] ContainerClickPoints =
    [
        (0.6f, 14),
        (0.0f, 20),
        (0.8f, 8),
        (0.4f, 24),
    ];

    // Select a container node by clicking inside it, above its children. The click has to land
    // on the container's own hover rect: a container's area is covered by its children's rects,
    // and the app resolves a click through event.target.id (jsInterop.js), so a point over a
    // child selects that child instead. The toolbar then renders in icon mode, without the
    // container-only affordances, which otherwise only surfaces later as a missing button.
    // How tall the header strip is depends on the zoom, so try a few points and keep the one
    // that actually selected a container — the node toolbar marks that with data-container.
    public async Task SelectContainerNodeAsync(string label, float timeoutSeconds = 15)
    {
        for (int attempt = 0; ; attempt++)
        {
            LocatorBoundingBoxResult box = await WaitForStableNodeBoxAsync(label, timeoutSeconds);
            var (widthFraction, y) = ContainerClickPoints[attempt];

            // A zoomed-in container is wider than the window, so keep the point inside the part
            // of it that is actually on screen — Mouse.ClickAsync outside the viewport hits
            // nothing at all.
            float left = Math.Max(box.X, 0) + 20;
            float right = Math.Min(box.X + box.Width, page.ViewportSize?.Width ?? float.MaxValue) - 20;
            float x = Math.Clamp(left + (right - left) * widthFraction, left, Math.Max(left, right));
            await page.Mouse.ClickAsync(x, Math.Max(box.Y, 0) + y);

            try
            {
                await page.Locator("[data-testid='node-toolbar'][data-container='true']")
                    .WaitForAsync(new() { Timeout = MenuAttemptTimeout });
                return;
            }
            catch (Exception e) when (IsRetryable(e) && attempt + 1 < ContainerClickPoints.Length)
            {
                // Drop the wrong selection so the next click starts from a clean toolbar.
                await page.Keyboard.PressAsync("Escape");
            }
        }
    }

    // Wait until a node renders as an expanded container rather than as an icon. Which one it
    // is depends on the zoom the view settles at (NodeViewPolicy.IsContainerView), and the
    // container-only toolbar affordances — the edit pencil, the background-colour swatches —
    // exist only in container mode, so tests that need them must wait for it explicitly
    // instead of assuming the navigation zoomed in far enough.
    public Task WaitForContainerNodeAsync(string visibleName) =>
        Expect(ContainerHeader(visibleName)).ToBeVisibleAsync();

    // A container's header label (NodeSvg renders it with class nodeName; an icon uses
    // iconName and a member memberName instead).
    ILocator ContainerHeader(string visibleName) =>
        page.Locator("#svgcanvas text.nodeName").Filter(new() { HasTextString = visibleName }).First;

    // The canvas pans/zooms with animations (initial fit, navigation), so wait until the
    // node's bounds stop moving between two reads before clicking; a single read can compute
    // a click point where the node was a frame ago (same approach as
    // WaitForStableNodePointAsync below).
    Task<LocatorBoundingBoxResult> WaitForStableNodeBoxAsync(string label, float timeoutSeconds = 15) =>
        WaitForStableBoxAsync(Node(label), $"Node '{label}'", timeoutSeconds);

    // The bounds of an element on the canvas, once it is rendered and holds still (place and
    // size the same in two reads 100 ms apart). A single BoundingBoxAsync read returns null
    // while the canvas re-renders (the tile with the element is being replaced), and the place
    // it reports can be a frame old during a pan or zoom.
    public async Task<LocatorBoundingBoxResult> WaitForStableBoxAsync(
        ILocator locator,
        string what,
        float timeoutSeconds = 15
    )
    {
        var timeout = TimeSpan.FromSeconds(timeoutSeconds);
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        LocatorBoundingBoxResult? previous = null;

        while (stopwatch.Elapsed < timeout)
        {
            LocatorBoundingBoxResult? box = null;
            try
            {
                // A short timeout: the element can be detached between the count and the read,
                // and the read would then wait out Playwright's whole action timeout.
                if (await locator.CountAsync() > 0)
                    box = await locator.BoundingBoxAsync(new() { Timeout = 1_000 });
            }
            catch (Exception e) when (IsRetryable(e)) { }

            bool isStable =
                box is not null
                && previous is not null
                && Math.Abs(box.X - previous.X) < 1
                && Math.Abs(box.Y - previous.Y) < 1
                && Math.Abs(box.Width - previous.Width) < 1
                && Math.Abs(box.Height - previous.Height) < 1;
            if (isStable)
                return box!;

            previous = box;
            await Task.Delay(100);
        }

        throw new InvalidOperationException($"{what} did not render/stabilize within {timeout.TotalSeconds}s.");
    }

    // Select a line by clicking a point on it, retrying until the line toolbar shows (a click
    // landing while the canvas re-renders is swallowed silently). The point lies on the part of
    // the line that is inside the viewport: a line to a far-off node (a direct or explorer line
    // at a deep zoom) can extend far beyond the screen, so the midpoint of its bounds is no
    // use. Later attempts try other points along the visible part, in case the first one is
    // covered by a toolbar or the explorer popover.
    public async Task SelectLineAsync(ILocator line)
    {
        float[] fractions = [0.5f, 0.25f, 0.75f];
        for (int attempt = 1; ; attempt++)
        {
            (float x, float y) = await WaitForStableLinePointAsync(line, fractions[(attempt - 1) % fractions.Length]);
            await page.Mouse.ClickAsync(x, y);
            try
            {
                await LineToolbar.WaitForAsync(new() { Timeout = MenuAttemptTimeout });
                return;
            }
            catch (Exception e) when (IsRetryable(e) && attempt < MenuAttempts) { }
        }
    }

    // Double-click a line (edit mode: opens its label dialog), retrying until the given locator
    // (e.g. the dialog's field) shows, since a click during a re-render is swallowed.
    public async Task DoubleClickLineAsync(ILocator line, ILocator expected)
    {
        await RepeatUntilVisibleAsync(
            async () =>
            {
                (float x, float y) = await WaitForStableLinePointAsync(line, 0.5f);
                await page.Mouse.DblClickAsync(x, y);
            },
            expected
        );
    }

    // Hover a line at a point on its visible part, retrying until the browser reports its group
    // as hovered (a move landing while the canvas re-renders can leave no hover). Later attempts
    // try other points, as in SelectLineAsync, in case the first one is covered.
    public async Task HoverLineAsync(ILocator line)
    {
        float[] fractions = [0.5f, 0.25f, 0.75f];
        for (int attempt = 1; ; attempt++)
        {
            (float x, float y) = await WaitForStableLinePointAsync(line, fractions[(attempt - 1) % fractions.Length]);
            await page.Mouse.MoveAsync(x, y);
            for (int i = 0; i < 10; i++)
            {
                if (await line.EvaluateAsync<bool>("el => el.matches(':hover')"))
                    return;
                await Task.Delay(100);
            }
            if (attempt == MenuAttempts)
                throw new InvalidOperationException("The line did not show as hovered.");
            await page.Mouse.MoveAsync(1, 1);
        }
    }

    // The wide transparent hit polyline in a line's hover group, and the polyline that draws the
    // hover highlight (the class names are LineSvg.HitClass and LineSvg.HoverClass).
    public static ILocator LineHitTarget(ILocator line) => line.Locator("polyline.line-hit");

    public static ILocator LineHoverHighlight(ILocator line) => line.Locator("polyline.line-hover");

    // A screen point on the line's visible part, read until it stops moving between two reads:
    // the canvas pans/zooms with animations, and a re-render can momentarily detach the line's
    // SVG group (same approach as WaitForStableNodeBoxAsync).
    public async Task<(float X, float Y)> WaitForStableLinePointAsync(
        ILocator line,
        float fraction,
        float timeoutSeconds = 15
    )
    {
        var timeout = TimeSpan.FromSeconds(timeoutSeconds);
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        (float X, float Y)? previous = null;

        while (stopwatch.Elapsed < timeout)
        {
            (float X, float Y)? point = await TryGetVisibleLinePointAsync(line, fraction);

            bool isStable =
                point is not null
                && previous is not null
                && Math.Abs(point.Value.X - previous.Value.X) < 1
                && Math.Abs(point.Value.Y - previous.Value.Y) < 1;
            if (isStable)
                return point!.Value;

            previous = point;
            await Task.Delay(100);
        }

        throw new InvalidOperationException($"Line did not render/stabilize within {timeout.TotalSeconds}s.");
    }

    // The point at the given fraction of the first stretch of the line that crosses the
    // viewport (inset for the app bar and breadcrumb at the top). The line's hit polyline (the
    // wide transparent one in its group, see LineSvg) is mapped to screen coordinates with the
    // SVG's screen matrix; null while the line is not rendered or lies entirely off screen.
    async Task<(float X, float Y)?> TryGetVisibleLinePointAsync(ILocator line, float fraction)
    {
        float[] coordinates;
        try
        {
            coordinates = await LineHitTarget(line)
                .EvaluateAsync<float[]>(
                    """
                    el => {
                        const m = el.getScreenCTM();
                        const out = [];
                        for (let i = 0; i < el.points.numberOfItems; i++) {
                            const p = el.points.getItem(i);
                            out.push(m.a * p.x + m.c * p.y + m.e, m.b * p.x + m.d * p.y + m.f);
                        }
                        return out;
                    }
                    """,
                    null,
                    new() { Timeout = 1_000 }
                );
        }
        catch (Exception e) when (IsRetryable(e))
        {
            return null;
        }

        const float Margin = 20;
        const float ChromeHeight = 90;
        PageViewportSizeResult viewport = page.ViewportSize ?? new() { Width = 1280, Height = 720 };
        float left = Margin;
        float top = ChromeHeight;
        float right = viewport.Width - Margin;
        float bottom = viewport.Height - Margin;

        for (int i = 0; i + 3 < coordinates.Length; i += 2)
        {
            (float X, float Y)? point = ClipSegmentPoint(
                (coordinates[i], coordinates[i + 1]),
                (coordinates[i + 2], coordinates[i + 3]),
                left,
                top,
                right,
                bottom,
                fraction
            );
            if (point is not null)
                return point;
        }

        return null;
    }

    // Liang-Barsky clip of the segment a→b to the rectangle; returns the point at the given
    // fraction of the clipped part, or null when the segment misses the rectangle.
    static (float X, float Y)? ClipSegmentPoint(
        (float X, float Y) a,
        (float X, float Y) b,
        float left,
        float top,
        float right,
        float bottom,
        float fraction
    )
    {
        float dx = b.X - a.X;
        float dy = b.Y - a.Y;
        float t0 = 0;
        float t1 = 1;
        foreach (
            (float p, float q) in new[] { (-dx, a.X - left), (dx, right - a.X), (-dy, a.Y - top), (dy, bottom - a.Y) }
        )
        {
            if (p == 0)
            {
                if (q < 0)
                    return null; // Parallel to this edge and outside it
                continue;
            }
            float r = q / p;
            if (p < 0)
                t0 = Math.Max(t0, r);
            else
                t1 = Math.Min(t1, r);
        }
        if (t0 > t1)
            return null;

        float t = t0 + (t1 - t0) * fraction;
        return (a.X + dx * t, a.Y + dy * t);
    }

    // Select a diagram node by its visible (short) label — the text shown on the canvas,
    // e.g. "RootClass" rather than the full "Demo.Core.RootClass". The visible labels
    // (text.iconName) are rendered in a separate SVG layer from the interactive node groups
    // (g.hoverable, which carry the full name), so we find the label and click the nearest
    // node group's center (dependency lines, which also use g.hoverable, are excluded).
    //
    // Navigating to a node (NavigationService.ShowNodeAsync) animates pan/zoom over many
    // re-rendered tiles, and mid-animation the label can be momentarily absent (tile culling,
    // icon/container switch) or still moving, so poll until the click point exists and has
    // stopped moving between two reads instead of reading it once. The zoom the navigation
    // settles at decides whether the node renders as icon, container, or member, so the
    // label is matched by any of the three label classes (a CI flake showed "RootClass"
    // ending up as a container header, which the icon-only match never found).
    public async Task SelectNodeByVisibleNameAsync(string visibleName)
    {
        await ClickUntilSelectedAsync(() => WaitForStableNodePointAsync(visibleName));
    }

    // Shift+click a node by its visible label to add it to (or remove it from) the current
    // selection; the toolbar's "N selected" badge tells whether it took.
    public async Task ShiftClickNodeByVisibleNameAsync(string visibleName)
    {
        float[] point = await WaitForStableNodePointAsync(visibleName);
        await page.Keyboard.DownAsync("Shift");
        try
        {
            await page.Mouse.ClickAsync(point[0], point[1]);
        }
        finally
        {
            await page.Keyboard.UpAsync("Shift");
        }
    }

    public ILocator NodeSelectionCount => page.GetByTestId("node-selection-count");

    // Click a computed canvas point until a node toolbar actually shows. The canvas re-renders
    // continuously, so a click can land where the node was a frame ago and select nothing —
    // which surfaces much later as a missing toolbar button. Recompute the point on each
    // attempt rather than reusing a stale one.
    async Task ClickUntilSelectedAsync(Func<Task<float[]>> getPoint)
    {
        for (int attempt = 1; ; attempt++)
        {
            float[] point = await getPoint();
            await page.Mouse.ClickAsync(point[0], point[1]);
            try
            {
                await NodeToolbarMenu.WaitForAsync(new() { Timeout = MenuAttemptTimeout });
                return;
            }
            catch (Exception e) when (IsRetryable(e) && attempt < MenuAttempts) { }
        }
    }

    async Task<float[]> WaitForStableNodePointAsync(string visibleName, float timeoutSeconds = 15)
    {
        const string FindNodePointScript =
            @"(name) => {
            const selector = '#svgcanvas text.iconName, #svgcanvas text.nodeName, #svgcanvas text.memberName';
            const labels = [...document.querySelectorAll(selector)]
                .filter(t => (t.dataset.name ?? t.textContent).trim() === name); // A member row's name is data-name
            if (labels.length === 0) return null;
            const lr = labels[0].getBoundingClientRect();
            const lx = lr.x + lr.width / 2, ly = lr.y + lr.height / 2;
            let best = null, bestDist = Infinity;
            for (const g of document.querySelectorAll('#svgcanvas g.hoverable')) {
                if (!g.id.endsWith('.n')) continue; // Dependency lines end in '.l'
                const r = g.getBoundingClientRect();
                const cx = r.x + r.width / 2, cy = r.y + r.height / 2;
                const d = (cx - lx) ** 2 + (cy - ly) ** 2;
                if (d < bestDist) { bestDist = d; best = [cx, cy]; }
            }
            return best;
        }";

        var timeout = TimeSpan.FromSeconds(timeoutSeconds);
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        float[]? previous = null;
        bool wasEverFound = false;

        while (stopwatch.Elapsed < timeout)
        {
            float[]? point = await page.EvaluateAsync<float[]?>(FindNodePointScript, visibleName);
            wasEverFound |= point is not null;

            bool isStable =
                point is not null
                && previous is not null
                && Math.Abs(point[0] - previous[0]) < 1
                && Math.Abs(point[1] - previous[1]) < 1;
            if (isStable)
                return point!;

            previous = point;
            await Task.Delay(100);
        }

        throw new InvalidOperationException(
            wasEverFound
                ? $"Node with visible label '{visibleName}' did not stop moving within {timeout.TotalSeconds}s."
                : $"No node with visible label '{visibleName}' is rendered on the canvas."
        );
    }

    // Navigate to the main page app and wait until the initial model has loaded and rendered (the
    // app sets data-app-ready=true on the body once CanvasService finishes loading).
    // Prefer this over Page.GotoAsync + ad-hoc waits to avoid timing flakiness.
    public Task GotoMainPageAsync() => GotoAsync("/");

    // Navigate to the app and wait until the initial model has loaded and rendered (the
    // app sets data-app-ready=true on the body once CanvasService finishes loading).
    // Prefer this over Page.GotoAsync + ad-hoc waits to avoid timing flakiness.
    public async Task GotoAsync(string path)
    {
        await page.GotoAsync(path);
        await WaitForReadyAsync();
    }

    // Wait until the model and its view are stored (e.g. before a reload). The app marks
    // <body data-save-pending> while a save is debounced (0.5 s) or being written; a fixed sleep
    // was too short on a loaded runner, where writing the model took 2 s. The mark can reach the
    // browser just after the change it saves, so give it a moment to turn on first: a save
    // waits 0.5 s before it writes, so if the mark never shows within 2 s, it already finished.
    public async Task WaitForSavedAsync()
    {
        ILocator body = page.Locator("body");
        try
        {
            await Expect(body).ToHaveAttributeAsync("data-save-pending", "true", new() { Timeout = 2_000 });
        }
        catch (PlaywrightException) { }
        await Expect(body).Not.ToHaveAttributeAsync("data-save-pending", "true", new() { Timeout = 30_000 });
    }

    public Task WaitForReadyAsync() =>
        Expect(page.Locator("body")).ToHaveAttributeAsync("data-app-ready", "true", new() { Timeout = 30_000 });

    // Wait for the parsed model to actually render before interacting with model-dependent
    // UI: app-ready fires before parsing completes, and e.g. a search query typed mid-parse
    // can race the model (a CI flake showed the "Parsing" overlay still up when a test
    // filled the search field, and the parse-completion re-render wiped the fill). The
    // demo root label "Demo.sln" rendering on the canvas marks the parse as done (tests
    // run against the embedded demo model, see ./scripts/e2e).
    public Task WaitForModelRenderedAsync() => Expect(NodeLabel("Demo.sln")).ToBeVisibleAsync();

    // Open the node search dialog via the app menu; returns its page object.
    // Waits for the parsed model first — see WaitForModelRenderedAsync.
    public async Task<SearchDialog> OpenSearchViaMenuAsync()
    {
        await WaitForModelRenderedAsync();
        await (await OpenMenuItemAsync("menu-search")).ClickAsync();
        return new SearchDialog(this, page);
    }

    // Fill a server-bound (MudTextField) input and verify the value stuck. A Blazor render
    // landing just after the fill can echo a stale value back into the input, truncating the
    // text (observed flake: a note description "Guiding note" saved as "Gui"). Give any
    // in-flight render a moment to land, then refill if it overwrote the value.
    public async Task FillReliablyAsync(ILocator input, string value)
    {
        for (int attempt = 1; attempt <= 3; attempt++)
        {
            await input.FillAsync(value);
            await page.WaitForTimeoutAsync(250);
            if (await input.InputValueAsync() == value)
                return;
        }

        // All attempts were overwritten — fail with Playwright's descriptive assertion.
        await Expect(input).ToHaveValueAsync(value);
    }

    // Open the node search dialog via the Ctrl+F hotkey; returns its page object.
    // Waits for the parsed model first — see WaitForModelRenderedAsync. The app's keyboard
    // listener (jsInterop.js listenToKeyboard) ignores shortcuts while a dialog or a menu
    // popover is open, and a just-clicked menu item's popover is still fading out for a moment
    // (a CI run lost the hotkey 260 ms after a menu click), so wait for those to be gone, then
    // verify the dialog opened and press again if the keystroke was dropped anyway.
    public async Task<SearchDialog> OpenSearchViaHotkeyAsync(bool isFromInitialView = true)
    {
        if (isFromInitialView)
            await WaitForModelRenderedAsync();
        await Expect(KeyboardOwners).ToHaveCountAsync(0);
        SearchDialog search = new(this, page);
        for (int attempt = 1; ; attempt++)
        {
            await page.Keyboard.PressAsync("Control+f");
            try
            {
                await Expect(search.Field).ToBeVisibleAsync(new() { Timeout = MenuAttemptTimeout });
                return search;
            }
            catch (PlaywrightException) when (attempt < MenuAttempts) { }
        }
    }

    // The elements that own the keyboard while present (the same selector jsInterop.js uses
    // to ignore canvas shortcuts): an open dialog, or an open menu/list popover.
    ILocator KeyboardOwners =>
        page.Locator(".mud-dialog-container, .mud-popover-open .mud-list, .mud-popover-open .mud-menu-list");

    // A go to's highlight (NodeSvg.HighlightSvg): a navigation marks the node it showed instead of
    // selecting it, until the user's next press or key.
    public ILocator NodeHighlight => page.GetByTestId("node-highlight");

    // Navigate to a node by its exact full name through the search dialog (which closes on
    // Enter and highlights the node once the pan/zoom animation lands), then select it, as the
    // callers act on it through its node toolbar. Waits for the highlight first: a click before the
    // view landed hit whatever was under the pointer then, and a test that went on before a
    // navigation landed had its own state changed by it a moment later (the most common CI flake
    // of Oct-Nov 2026, HiddenNodesTests, when a navigation still selected its node).
    public async Task NavigateToNodeAsync(string fullName)
    {
        await NavigateToNodeWithoutSelectingAsync(fullName);
        await SelectNodeByFullNameAsync(fullName);
    }

    // Navigate to a node by its exact full name and wait for its highlight, leaving the selection
    // as it was. isFromInitialView: false for a second navigation, as the wait for the rendered
    // model looks for the solution's label at the initial view.
    public async Task NavigateToNodeWithoutSelectingAsync(string fullName, bool isFromInitialView = true)
    {
        SearchDialog search = await OpenSearchViaHotkeyAsync(isFromInitialView);
        await search.NavigateToAsync(fullName);
        await Expect(NodeHighlight).ToBeVisibleAsync();
    }

    // Stub Clerk sign-in without the real Clerk (E2ETestBase keeps it away): stub window.Clerk
    // so that once signed in, clerkGetToken() returns a JWT minted by TestAuthToken, which
    // the local Functions host validates against the test JWKS (see ./scripts/e2e -s). Call this
    // BEFORE GotoAsync. Used by signed-in [SyncFact] UI flows.
    //
    // The stub starts signed OUT and only signs in when the app calls Clerk.openSignIn()
    // (i.e. when a test clicks the cloud button). If the stub reported a user from page
    // load, the app's background sync refresh would authenticate on its own before the
    // click — racing the test, auto-syncing the demo model into the user's cloud storage,
    // and sometimes flagging a sync conflict so the click opened a modal conflict dialog
    // whose overlay then blocked the toolbar (flaky timeout).
    public async Task StubClerkSignInAsync(string sub = "e2e-test-user", string email = "e2e@dependinator.test")
    {
        // The real Clerk CDN script, which would overwrite this stub, is kept away by E2ETestBase.
        string token = TestAuthToken.Create(sub, email);
        await page.AddInitScriptAsync(
            $$"""
            window.Clerk = {
                loaded: true,
                user: null,
                session: null,
                listeners: [],
                load: async () => {},
                addListener: (fn) => { window.Clerk.listeners.push(fn); return () => {}; },
                openSignIn: () => {
                    window.Clerk.user = { id: {{System.Text.Json.JsonSerializer.Serialize(sub)}} };
                    window.Clerk.session = { getToken: async () => {{System.Text.Json.JsonSerializer.Serialize(
                token
            )}} };
                    // clerkSignIn (jsInterop.js) resolves via this listener (or its 1s poll).
                    window.Clerk.listeners.forEach((fn) => fn({ user: window.Clerk.user, session: window.Clerk.session }));
                },
                closeSignIn: () => {},
                signOut: async () => { window.Clerk.user = null; window.Clerk.session = null; },
            };
            """
        );
    }
}

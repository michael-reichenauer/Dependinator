using System.Text.Json;
using Dependinator.E2E.Tests.Shared;
using Microsoft.Playwright;
using Xunit.Abstractions;

namespace Dependinator.E2E.Tests.Ui;

// A long press is the touch screen's hover and right-click in one (addLongPressListener in
// jsInterop.js, InteractionService): a finger held still opens the context menu of what it is on,
// with that item's hover card beside it; a tap opens nothing, and dragging the held finger away
// closes the menu and goes on as the drag it is. The fingers are Chromium's own touch events
// (the DevTools protocol): the other browsers have no way to hold a finger down, so the tests
// only run on Chromium.
public class LongPressTests(ITestOutputHelper output) : E2ETestBase(output)
{
    const int HoldMs = 800; // Longer than the long press's 500 ms

    static bool IsChromium => (Environment.GetEnvironmentVariable("BROWSER") ?? "chromium") == "chromium";

    ILocator Menu => Page.GetByTestId("canvas-context-menu");
    ILocator Card => Page.GetByTestId("context-menu-card");

    [E2EFact]
    public async Task HoldingAFingerOnANode_ShouldOpenItsMenuWithItsCard()
    {
        if (!IsChromium)
            return;
        await App.GotoMainPageAsync();
        ICDPSession touch = await Context.NewCDPSessionAsync(Page);
        (double x, double y) = await CenterOfAsync(App.Node("Externals"));

        // A tap is no long press: it selects the node.
        await TouchAsync(touch, "touchStart", (x, y));
        await TouchAsync(touch, "touchEnd");
        await Page.WaitForTimeoutAsync(HoldMs);
        await Expect(Menu).ToHaveCountAsync(0);
        await App.DeselectAsync();

        // A resting finger drifts a little: that is still a long press, on the node it is on.
        await TouchAsync(touch, "touchStart", (x, y));
        await TouchAsync(touch, "touchMove", (x + 3, y + 2));
        await Expect(Menu).ToBeVisibleAsync();
        await Expect(Page.GetByTestId("context-menu-about")).ToBeVisibleAsync();
        await Expect(Card).ToBeVisibleAsync();
        await Expect(Card).ToContainTextAsync("Externals");
        await Expect(Card).ToContainTextAsync("used by");

        // And drifting under the open menu moves nothing and keeps the menu.
        await TouchAsync(touch, "touchMove", (x + 6, y + 4));
        await Page.WaitForTimeoutAsync(300);
        await Expect(Menu).ToBeVisibleAsync();

        // Lifting the finger leaves the menu open and is no click on what is under it.
        await TouchAsync(touch, "touchEnd");
        await Page.WaitForTimeoutAsync(400);
        await Expect(Menu).ToBeVisibleAsync();
        await Expect(Card).ToBeVisibleAsync();
        await Expect(Page.GetByTestId("node-toolbar")).ToHaveCountAsync(0);

        await Page.GetByTestId("context-menu-about").ClickAsync();
        await Expect(Menu).ToHaveCountAsync(0);
        await Expect(Page.GetByTestId("about-node-name")).ToBeVisibleAsync();
    }

    // The card beside the menu has the hover card's chips: a tap on "used by" closes the menu
    // and opens the node's references.
    [E2EFact]
    public async Task TappingAChipOfTheMenusCard_ShouldShowWhatItCounts()
    {
        if (!IsChromium)
            return;
        await App.GotoMainPageAsync();
        ICDPSession touch = await Context.NewCDPSessionAsync(Page);
        (double x, double y) = await CenterOfAsync(App.Node("Externals"));

        await TouchAsync(touch, "touchStart", (x, y));
        await Expect(Card).ToBeVisibleAsync();
        await TouchAsync(touch, "touchEnd");

        (double chipX, double chipY) = await CenterOfAsync(Card.Locator("[data-tip-action=usedby]"));
        await TouchAsync(touch, "touchStart", (chipX, chipY));
        await TouchAsync(touch, "touchEnd");
        await Expect(Menu).ToHaveCountAsync(0);
        await Expect(App.ExplorerHeader).ToContainTextAsync("References");
    }

    // A stub's card beside its menu has the "show lines" chip: a tap closes the menu and draws
    // the stub's lines, as a tap on the stub does.
    [E2EFact]
    public async Task TappingShowLinesOfAStubsMenuCard_ShouldDrawItsLines()
    {
        if (!IsChromium)
            return;
        await App.GotoMainPageAsync();
        await App.NavigateToNodeWithoutSelectingAsync("Demo.Core.CloudSync");
        ICDPSession touch = await Context.NewCDPSessionAsync(Page);
        ILocator stub = App.Line("Demo.Core", "Demo.Core.CloudSync");
        (float x, float y) = await App.WaitForStableLinePointAsync(stub, 0.5f);

        await TouchAsync(touch, "touchStart", (x, y));
        await Expect(Card).ToBeVisibleAsync();
        await TouchAsync(touch, "touchEnd");
        await Expect(Card).ToContainTextAsync("Used by");
        await Expect(App.CousinLines).ToHaveCountAsync(0);

        (double chipX, double chipY) = await CenterOfAsync(Card.Locator("[data-tip-action=showlines]"));
        await TouchAsync(touch, "touchStart", (chipX, chipY));
        await TouchAsync(touch, "touchEnd");
        await Expect(Menu).ToHaveCountAsync(0);
        await Expect(App.CousinLines).Not.ToHaveCountAsync(0);
    }

    [E2EFact]
    public async Task HoldingAFingerOnTheCanvas_ShouldOpenTheCanvasMenu_AndDraggingItAwayShouldPan()
    {
        if (!IsChromium)
            return;
        await App.GotoMainPageAsync();
        ICDPSession touch = await Context.NewCDPSessionAsync(Page);
        LocatorBoundingBoxResult canvas = await App.Canvas.BoundingBoxAsync()
            ?? throw new InvalidOperationException("Canvas is not rendered.");
        double x = canvas.X + 150;
        double y = canvas.Y + canvas.Height - 130;
        (double nodeX, _) = await CenterOfAsync(App.Node("Externals"));

        // Two fingers held still are a pinch, not a long press.
        await TouchAsync(touch, "touchStart", (x, y));
        await TouchAsync(touch, "touchStart", (x, y), (x + 100, y));
        await Page.WaitForTimeoutAsync(HoldMs);
        await Expect(Menu).ToHaveCountAsync(0);
        await TouchAsync(touch, "touchEnd");

        await TouchAsync(touch, "touchStart", (x, y));
        await Expect(Menu).ToBeVisibleAsync();
        await Expect(Page.GetByTestId("context-menu-fit")).ToBeVisibleAsync();
        await Expect(Card).ToHaveCountAsync(0); // The canvas has no hover card

        // The finger goes on as a drag: the menu closes and the view follows.
        for (int i = 1; i <= 10; i++)
        {
            await TouchAsync(touch, "touchMove", (x + i * 12, y));
            await Page.WaitForTimeoutAsync(30);
        }
        await Expect(Menu).ToHaveCountAsync(0);
        await TouchAsync(touch, "touchEnd");
        // The view comes to rest a moment after the last step (it is moved by a transform until then).
        double moved = 0;
        for (int i = 0; i < 50 && moved <= 80; i++)
        {
            await Page.WaitForTimeoutAsync(100);
            moved = (await CenterOfAsync(App.Node("Externals"))).X - nodeX;
        }
        Xunit.Assert.True(moved > 80, $"The view followed the finger by {moved} px, of 120.");
    }

    // The "+" link handle of a node shows on hover, which a finger has not: the node a finger
    // pressed keeps it instead (initTouchHover in jsInterop.js), also under and after the menu.
    [E2EFact]
    public async Task HoldingAFingerOnANode_ShouldShowItsLinkHandle_ToDragAfterTheMenu()
    {
        if (!IsChromium)
            return;
        await App.GotoMainPageAsync();
        await App.EnableEditModeAsync();
        ICDPSession touch = await Context.NewCDPSessionAsync(Page);
        LocatorBoundingBoxResult canvas = await App.Canvas.BoundingBoxAsync()
            ?? throw new InvalidOperationException("Canvas is not rendered.");
        (double emptyX, double emptyY) = (canvas.X + 150, canvas.Y + canvas.Height - 130);
        (double x, double y) = await CenterOfAsync(App.Node("Externals"));
        ILocator handle = App.Node("Externals").Locator("g.linkhandle circle");
        await Expect(handle).ToBeHiddenAsync();

        await TouchAsync(touch, "touchStart", (x, y));
        await Expect(Menu).ToBeVisibleAsync();
        await TouchAsync(touch, "touchEnd");

        // A tap beside the menu closes it and leaves the handle.
        await TouchAsync(touch, "touchStart", (emptyX, emptyY));
        await TouchAsync(touch, "touchEnd");
        await Expect(Menu).ToHaveCountAsync(0);
        await Expect(handle).ToBeVisibleAsync();

        // Dragging the handle draws a link; dropped on the empty canvas it asks for a new node.
        (double handleX, double handleY) = await CenterOfAsync(handle);
        await TouchAsync(touch, "touchStart", (handleX, handleY));
        for (int i = 1; i <= 10; i++)
        {
            await TouchAsync(
                touch,
                "touchMove",
                (handleX + (emptyX - handleX) * i / 10, handleY + (emptyY - handleY) * i / 10)
            );
            await Page.WaitForTimeoutAsync(30);
        }
        await Expect(Page.Locator(".link-drag-overlay")).ToBeVisibleAsync();
        await Expect(Menu).ToHaveCountAsync(0); // Holding the handle is no long press
        await TouchAsync(touch, "touchEnd");
        await Expect(App.IconDialogSearch).ToBeFocusedAsync();
        await App.PressEscapeUntilGoneAsync(App.IconDialogSearch);

        // A finger somewhere else ends it.
        await Expect(handle).ToBeVisibleAsync();
        await TouchAsync(touch, "touchStart", (emptyX, emptyY));
        await TouchAsync(touch, "touchEnd");
        await Expect(handle).ToBeHiddenAsync();
    }

    async Task<(double X, double Y)> CenterOfAsync(ILocator locator)
    {
        LocatorBoundingBoxResult box = await locator.BoundingBoxAsync()
            ?? throw new InvalidOperationException("The item is not rendered.");
        return (box.X + box.Width / 2, box.Y + box.Height / 2);
    }

    // The fingers now on the screen (none for touchEnd), as Chromium's Input.dispatchTouchEvent takes them.
    static Task<JsonElement?> TouchAsync(ICDPSession session, string type, params (double X, double Y)[] fingers) =>
        session.SendAsync(
            "Input.dispatchTouchEvent",
            new Dictionary<string, object>
            {
                ["type"] = type,
                ["touchPoints"] = fingers
                    .Select(
                        (finger, id) =>
                            new Dictionary<string, object>
                            {
                                ["x"] = finger.X,
                                ["y"] = finger.Y,
                                ["id"] = id,
                            }
                    )
                    .ToArray(),
            }
        );
}

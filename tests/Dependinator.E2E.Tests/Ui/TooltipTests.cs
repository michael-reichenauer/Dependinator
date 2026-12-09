using Dependinator.E2E.Tests.Shared;
using Dependinator.E2E.Tests.Shared.Pages;
using Microsoft.Playwright;
using Xunit.Abstractions;

namespace Dependinator.E2E.Tests.Ui;

// The hover card of a node or line (TooltipService, initTooltips in jsInterop.js): the tiles carry
// no tooltip, and the card is built only when the mouse rests on an item; a key hides it. A stub's
// card lists the places its lines go to and says that a click shows them. A node's card can be
// entered, to click its "uses", "used by" and "contains" chips.
public class TooltipTests(ITestOutputHelper output) : E2ETestBase(output)
{
    ILocator Card => Page.GetByTestId("diagram-tooltip");

    [E2EFact]
    public async Task RestingOnALineOrNode_ShouldShowItsCard()
    {
        await App.GotoMainPageAsync();
        await App.NavigateToNodeAsync(AppPage.InsideMain);
        await App.WaitForContainerNodeAsync("Main");
        await App.DeselectAsync();
        await Expect(Page.Locator("#svgcanvas g.hoverable > title")).ToHaveCountAsync(0);

        ILocator line = App.Line("Demo.UI.Main", "Demo.UI.Shared");
        await App.HoverLineAsync(line);
        await Expect(Card).ToBeVisibleAsync();
        await Expect(Card).ToContainTextAsync("Main→Shared");
        await Expect(Card).ToContainTextAsync("link");

        // A key hides it (a press too, but that would select the line and open its links).
        await Page.Keyboard.PressAsync("Shift");
        await Expect(Card).ToBeHiddenAsync();

        LocatorBoundingBoxResult box = await App.WaitForStableBoxAsync(App.Node(AppPage.InsideMain), "The node");
        await Page.Mouse.MoveAsync(box.X + box.Width / 2 - 2, box.Y + box.Height / 2);
        await Page.Mouse.MoveAsync(box.X + box.Width / 2, box.Y + box.Height / 2);
        await Expect(Card).ToBeVisibleAsync();
        await Expect(Card).ToContainTextAsync("Method in Demo.UI.Main");
    }

    // A node's card stays while the pointer goes to it, and its "used by" chip opens the node's
    // references, as the node toolbar's button does.
    [E2EFact]
    public async Task ClickingAChipOfANodesCard_ShouldShowWhatItCounts()
    {
        await App.GotoMainPageAsync();
        LocatorBoundingBoxResult box = await App.WaitForStableBoxAsync(App.Node("Externals"), "The node");
        (float x, float y) = (box.X + box.Width / 2, box.Y + box.Height / 2);
        await Page.Mouse.MoveAsync(x - 2, y);
        await Page.Mouse.MoveAsync(x, y);
        await Expect(Card).ToBeVisibleAsync();

        // The way to the chip leaves the node and crosses the canvas: the card waits.
        ILocator chip = Card.Locator("[data-tip-action=usedby]");
        LocatorBoundingBoxResult chipBox = await chip.BoundingBoxAsync()
            ?? throw new InvalidOperationException("The chip is not rendered.");
        await Page.Mouse.MoveAsync(chipBox.X + chipBox.Width / 2, chipBox.Y + chipBox.Height / 2, new() { Steps = 10 });
        await Page.WaitForTimeoutAsync(1000); // Longer than the card waits, and than a new card takes
        await Expect(Card).ToBeVisibleAsync();
        await Expect(Card).ToContainTextAsync("Externals");

        await Page.Mouse.DownAsync();
        await Page.Mouse.UpAsync();
        await Expect(Card).ToBeHiddenAsync();
        await Expect(App.ExplorerHeader).ToContainTextAsync("References");
        await Expect(Page.GetByTestId("node-toolbar")).ToBeVisibleAsync();
        await App.CloseExplorerAsync();

        // Leaving the card without going back to its node hides it after a moment.
        await App.DeselectAsync();
        await Page.Mouse.MoveAsync(x - 2, y);
        await Page.Mouse.MoveAsync(x, y);
        await Expect(Card).ToBeVisibleAsync();
        LocatorBoundingBoxResult cardBox = await Card.BoundingBoxAsync()
            ?? throw new InvalidOperationException("The card is not rendered.");
        await Page.Mouse.MoveAsync(cardBox.X + 20, cardBox.Y + 10, new() { Steps = 5 });
        await Page.Mouse.MoveAsync(
            cardBox.X + cardBox.Width + 60,
            cardBox.Y + cardBox.Height + 60,
            new() { Steps = 5 }
        );
        await Expect(Card).ToBeHiddenAsync();
    }

    [E2EFact]
    public async Task RestingOnAStub_ShouldListItsPlaces_AndSayThatAClickShowsItsLines()
    {
        await App.GotoMainPageAsync();

        // Demo.Core.CloudSync is used from other assemblies (Demo.Lsp, Demo.Web and Demo.UI), so
        // it has a stub into it: the line between its container's edge and itself, drawn short.
        await App.NavigateToNodeWithoutSelectingAsync("Demo.Core.CloudSync");
        ILocator stub = App.Line("Demo.Core", "Demo.Core.CloudSync");
        await Expect(stub.Locator("xpath=..").Locator("circle.line-stub-ring")).ToHaveCountAsync(1);

        await App.HoverLineAsync(stub);
        await Expect(Card).ToBeVisibleAsync();
        await Expect(Card).ToContainTextAsync("outside Core→CloudSync");
        await Expect(Card).ToContainTextAsync("Used by");
        await Expect(Card).ToContainTextAsync("Demo.UI (dll)");
        await Expect(Card).ToContainTextAsync("Click to show these lines");
    }
}

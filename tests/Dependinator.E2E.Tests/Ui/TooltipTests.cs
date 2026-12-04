using Dependinator.E2E.Tests.Shared;
using Dependinator.E2E.Tests.Shared.Pages;
using Microsoft.Playwright;
using Xunit.Abstractions;

namespace Dependinator.E2E.Tests.Ui;

// The hover card of a node or line (TooltipService, initTooltips in jsInterop.js): the tiles carry
// no tooltip, and the card is built only when the mouse rests on an item; a key hides it. A stub's
// card lists the places its lines go to and says that a click shows them.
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

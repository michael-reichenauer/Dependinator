using Dependinator.UI.Diagrams.Interaction;
using Dependinator.UI.Shared.Types;

namespace Dependinator.UI.Tests.Diagrams.Interaction;

// Where a long press's hover card stands against its context menu (MenuCardPlacement): beside
// the menu on the side it opens to, on the other side when that one is too narrow, and above or
// below the menu when neither side has room.
public class MenuCardPlacementTests
{
    const double IPadWidth = 1180;
    const double IPadUprightWidth = 820;
    const double PhoneWidth = 390;

    [Theory]
    [InlineData(150, IPadWidth, false, "Right")] // Room on the side the menu opens to
    [InlineData(700, IPadWidth, false, "Left")] // The menu takes the room on the right
    [InlineData(1100, IPadWidth, true, "Left")] // A menu opening left has the card further left
    [InlineData(700, IPadUprightWidth, true, "Left")]
    [InlineData(250, IPadUprightWidth, false, "Above")] // Neither side fits
    [InlineData(200, PhoneWidth, false, "Above")]
    public void GetSide_ShouldPickTheSideWithRoom(double x, double screenWidth, bool isOpeningLeft, string expected)
    {
        var side = MenuCardPlacement.GetSide(new Pos(x, 400), screenWidth, isOpeningLeft, isOpeningUp: false);

        Assert.Equal(expected, side.ToString());
    }

    [Fact]
    public void GetSide_ShouldGoBelowTheMenu_WhenTheFingerIsNearTheTopOfANarrowScreen()
    {
        var nearTop = new Pos(200, MenuCardPlacement.MinRoomAbove - 1);

        Assert.Equal(MenuCardPlacement.Side.Below, MenuCardPlacement.GetSide(nearTop, PhoneWidth, false, false));
        // A menu that opens upwards is above the finger already: the card goes above the menu.
        Assert.Equal(MenuCardPlacement.Side.Above, MenuCardPlacement.GetSide(nearTop, PhoneWidth, false, true));
    }

    [Fact]
    public void GetStyle_ShouldStandBesideTheMenu_LevelWithTheFinger()
    {
        Assert.Equal(
            "left:calc(100% + 8px);top:0;",
            MenuCardPlacement.GetStyle(new Pos(150, 200), IPadWidth, isOpeningLeft: false, isOpeningUp: false)
        );
        Assert.Equal(
            "right:calc(100% + 8px);bottom:0;",
            MenuCardPlacement.GetStyle(new Pos(1100, 700), IPadWidth, isOpeningLeft: true, isOpeningUp: true)
        );
    }

    [Fact]
    public void GetStyle_ShouldKeepTheCardOnANarrowScreen()
    {
        // The card is up to 320 px wide: starting at the finger (x 200) it would end at 520 on a
        // 390 px screen, so it starts 138 px left of the menu, 8 px from the screen's right edge.
        Assert.Equal(
            "bottom:calc(100% + 8px);left:-138px;",
            MenuCardPlacement.GetStyle(new Pos(200, 400), PhoneWidth, isOpeningLeft: false, isOpeningUp: false)
        );
        // A menu opening left ends at the finger (x 300); the card needs 328 px from the left edge.
        Assert.Equal(
            "bottom:calc(100% + 8px);right:-28px;",
            MenuCardPlacement.GetStyle(new Pos(300, 400), PhoneWidth, isOpeningLeft: true, isOpeningUp: false)
        );
    }
}

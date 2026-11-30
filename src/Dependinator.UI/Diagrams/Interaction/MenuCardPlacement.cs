using System.Globalization;
using Dependinator.UI.Shared.Types;

namespace Dependinator.UI.Diagrams.Interaction;

// Where the hover card of a long press stands against the context menu it came with
// (ContextMenu.razor). The menu is where the finger is, so the card goes beside it, level with
// the finger and clear of the hand: on the side the menu opens to when it fits there, else on
// the other side. On a screen too narrow for both side by side (a phone, an iPad held upright
// with the finger near its left edge) it goes above the finger, or below the menu when the
// finger is near the top. The sizes are the largest the menu and the card get, not measured:
// the card is placed in the same render as the menu.
static class MenuCardPlacement
{
    internal const double MenuMaxWidth = 280;
    internal const double CardMaxWidth = 320; // .dep-tooltip's max-width
    const double Gap = 8;
    const double ScreenMargin = 8;

    // Above the finger only with this much room there (px), about a card with a description.
    internal const double MinRoomAbove = 280;

    internal enum Side
    {
        Right,
        Left,
        Above,
        Below,
    }

    // pos: the finger, where the menu's corner is; isOpeningLeft/isOpeningUp: the menu's
    // right/bottom edge is at pos (ContextMenu.razor opens it away from a near screen edge).
    public static Side GetSide(Pos pos, double screenWidth, bool isOpeningLeft, bool isOpeningUp)
    {
        var cardSpace = Gap + CardMaxWidth + ScreenMargin;
        var isRightFree = (isOpeningLeft ? pos.X : pos.X + MenuMaxWidth) + cardSpace <= screenWidth;
        var isLeftFree = (isOpeningLeft ? pos.X - MenuMaxWidth : pos.X) - cardSpace >= 0;
        if (isOpeningLeft ? isLeftFree : isRightFree)
            return isOpeningLeft ? Side.Left : Side.Right;
        if (isOpeningLeft ? isRightFree : isLeftFree)
            return isOpeningLeft ? Side.Right : Side.Left;
        return isOpeningUp || pos.Y >= MinRoomAbove ? Side.Above : Side.Below;
    }

    // The card's CSS position inside the menu's box (it is position: absolute there).
    public static string GetStyle(Pos pos, double screenWidth, bool isOpeningLeft, bool isOpeningUp)
    {
        var beside = Px(Gap);
        var level = isOpeningUp ? "bottom:0;" : "top:0;";
        switch (GetSide(pos, screenWidth, isOpeningLeft, isOpeningUp))
        {
            case Side.Right:
                return $"left:calc(100% + {beside});{level}";
            case Side.Left:
                return $"right:calc(100% + {beside});{level}";
            case Side.Above:
                return $"bottom:calc(100% + {beside});{Horizontal(pos, screenWidth, isOpeningLeft)}";
            default:
                return $"top:calc(100% + {beside});{Horizontal(pos, screenWidth, isOpeningLeft)}";
        }
    }

    // Above or below the menu the card starts at the finger like the menu, moved in from the
    // screen's edge as far as its largest width needs.
    static string Horizontal(Pos pos, double screenWidth, bool isOpeningLeft)
    {
        var room = CardMaxWidth + ScreenMargin;
        if (isOpeningLeft)
        {
            var rightEdge = Math.Min(Math.Max(pos.X, room), Math.Max(room, screenWidth - ScreenMargin));
            return $"right:{Px(pos.X - rightEdge)};";
        }
        var leftEdge = Math.Max(Math.Min(pos.X, screenWidth - room), ScreenMargin);
        return $"left:{Px(leftEdge - pos.X)};";
    }

    static string Px(double value) => string.Create(CultureInfo.InvariantCulture, $"{value:0.##}px");
}

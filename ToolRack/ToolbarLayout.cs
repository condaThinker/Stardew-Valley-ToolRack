using System.Collections.Generic;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using StardewValley;
using StardewValley.Menus;

namespace ToolRack;

/// <summary>纵向工具栏的布局与绘制（贴在背包窗口左侧外面）。</summary>
internal static class ToolbarLayout
{
    public const int SlotSize = 64;
    public const int Step = 68;            // 64 + 4 间距
    public const int RowsPerColumn = 9;    // 每列 9 个，两列共 18 个（与 ToolRackState.MaxStashed 一致）
    public const int Columns = 2;
    public const int Padding = 8;
    public const int ScreenMargin = 4;

    private static readonly Color PanelColor = new Color(44, 20, 70) * 0.88f;
    private static readonly Color BorderColor = new Color(196, 142, 255) * 0.95f;
    private static readonly Color HoverColor = new Color(196, 142, 255) * 0.35f;

    private static (int x0, int y0) Anchor(InventoryPage page)
    {
        int x0 = page.xPositionOnScreen - 12 - SlotSize;
        if (x0 < ScreenMargin) x0 = ScreenMargin;
        int y0 = page.yPositionOnScreen + 40;
        return (x0, y0);
    }

    /// <summary>工具栏里每个条目所在矩形（顺序与 Stashed 一致；放不下的返回空列表截断）。</summary>
    public static List<Rectangle> GetEntryRects(InventoryPage page, int count)
    {
        var rects = new List<Rectangle>();
        if (page == null || count <= 0) return rects;
        var (x0, y0) = Anchor(page);
        int max = RowsPerColumn * Columns;
        for (int i = 0; i < count && i < max; i++)
        {
            int col = i / RowsPerColumn;
            int row = i % RowsPerColumn;
            int x = x0 - col * Step;
            if (x < ScreenMargin) break;
            int y = y0 + row * Step;
            rects.Add(new Rectangle(x, y, SlotSize, SlotSize));
        }
        return rects;
    }

    /// <summary>整个工具栏面板（含内边距）的矩形；没有条目时返回空矩形。</summary>
    public static Rectangle GetPanelRect(InventoryPage page, int count)
    {
        var rects = GetEntryRects(page, count);
        if (rects.Count == 0) return Rectangle.Empty;
        int left = int.MaxValue, top = int.MaxValue, right = int.MinValue, bottom = int.MinValue;
        foreach (var r in rects)
        {
            left = System.Math.Min(left, r.Left);
            top = System.Math.Min(top, r.Top);
            right = System.Math.Max(right, r.Right);
            bottom = System.Math.Max(bottom, r.Bottom);
        }
        return new Rectangle(left - Padding, top - Padding, right - left + Padding * 2, bottom - top + Padding * 2);
    }

    public static void Draw(SpriteBatch b, InventoryPage page, ToolRackState st)
    {
        var rects = GetEntryRects(page, st.Stashed.Count);
        if (rects.Count == 0) return;

        Rectangle panel = GetPanelRect(page, rects.Count);
        b.Draw(Game1.staminaRect, panel, PanelColor);
        // 2px 紫色描边
        b.Draw(Game1.staminaRect, new Rectangle(panel.X, panel.Y, panel.Width, 2), BorderColor);
        b.Draw(Game1.staminaRect, new Rectangle(panel.X, panel.Bottom - 2, panel.Width, 2), BorderColor);
        b.Draw(Game1.staminaRect, new Rectangle(panel.X, panel.Y, 2, panel.Height), BorderColor);
        b.Draw(Game1.staminaRect, new Rectangle(panel.Right - 2, panel.Y, 2, panel.Height), BorderColor);

        for (int i = 0; i < rects.Count && i < st.Stashed.Count; i++)
        {
            Rectangle r = rects[i];
            Vector2 loc = new(r.X, r.Y);
            bool hover = st.HoverIndex == i;

            if (hover) b.Draw(Game1.staminaRect, r, HoverColor);

            b.Draw(Game1.menuTexture, loc, Game1.getSourceRectForStandardTileSheet(Game1.menuTexture, 10), Color.White, 0f, Vector2.Zero, 1f, SpriteEffects.None, 0.86f);
            st.Stashed[i].drawInMenu(b, loc, hover ? 1.08f : 1f, 1f, 0.87f, StackDrawType.Hide, Color.White, true);
        }
    }
}

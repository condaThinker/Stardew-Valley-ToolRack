using System;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using StardewModdingAPI;
using StardewValley;
using StardewValley.Menus;

namespace ToolRack.Patches;

/// <summary>
/// 所有显示玩家背包的界面（背包页、箱子、商店……）都会调用 InventoryMenu.draw。
/// 这里做两件事：把当前工具所在的格子画成紫色工具格；展开工具栏时把纵向工具栏画出来。
/// </summary>
internal static class InventoryMenuPatches
{
    private static readonly Color PurpleSlotTint = new(196, 142, 255);

    public static void Apply(Harmony harmony)
    {
        try
        {
            var draw = AccessTools.Method(typeof(InventoryMenu), "draw", new[] { typeof(SpriteBatch), typeof(int), typeof(int), typeof(int) });
            if (draw == null)
            {
                ModEntry.Instance.Monitor.Log("找不到 InventoryMenu.draw(SpriteBatch,int,int,int)，紫色工具格与工具栏不会显示。", LogLevel.Error);
                return;
            }
            harmony.Patch(draw, postfix: new HarmonyMethod(typeof(InventoryMenuPatches), nameof(DrawPostfix)));
        }
        catch (Exception ex)
        {
            ModEntry.Instance.Monitor.Log($"打 InventoryMenu.draw 补丁失败：{ex}", LogLevel.Error);
        }
    }

    private static void DrawPostfix(InventoryMenu __instance, SpriteBatch b, int red, int green, int blue)
    {
        try
        {
            DrawPostfixCore(__instance, b, red, green, blue);
        }
        catch (Exception ex)
        {
            ModEntry.Instance.Monitor.Log($"绘制工具格/工具栏出错：{ex}", LogLevel.Error);
        }
    }

    private static void DrawPostfixCore(InventoryMenu __instance, SpriteBatch b, int red, int green, int blue)
    {
        var st = ModEntry.State;
        if (!ModEntry.Config.Enabled || st == null || st.LoadFailed) return;
        if (Game1.player == null) return;
        if (!ReferenceEquals(__instance.actualInventory, Game1.player.Items)) return;
        if (__instance.inventory == null || __instance.inventory.Count == 0) return;

        // 1) 当前工具所在的格子：紫色工具格（位置跟随工具，允许玩家随意交换、Tab 换行）
        int activeIndex = st.FindActiveSlot(Game1.player);
        if (activeIndex >= 0 && activeIndex < __instance.inventory.Count && __instance.drawSlots)
        {
            ClickableComponent cc = __instance.inventory[activeIndex];
            Vector2 loc = new(cc.bounds.X, cc.bounds.Y);
            Texture2D tex = red == -1 ? Game1.menuTexture : Game1.uncoloredMenuTexture;

            b.Draw(tex, loc, Game1.getSourceRectForStandardTileSheet(Game1.menuTexture, 10), PurpleSlotTint, 0f, Vector2.Zero, 1f, SpriteEffects.None, 0.5f);

            if (!Game1.options.gamepadControls && __instance.playerInventory && activeIndex < ToolRackState.HotbarColumns)
            {
                string text = activeIndex switch
                {
                    11 => "=",
                    10 => "-",
                    9 => "0",
                    _ => (activeIndex + 1).ToString(),
                };
                Vector2 size = Game1.tinyFont.MeasureString(text);
                b.DrawString(Game1.tinyFont, text, loc + new Vector2(32f - size.X / 2f, 0f - size.Y), Game1.player.CurrentToolIndex == activeIndex ? Color.Red : Color.DimGray);
            }

            Item active = st.Active!;
            bool highlight = __instance.highlightMethod(active);
            active.drawInMenu(b, loc, cc.scale, highlight ? 1f : 0.25f, 0.865f, StackDrawType.Draw, Color.White, highlight);
        }

        // 2) 展开的纵向工具栏（只在背包页展开时画）
        if (st.UiOpen && st.UiPage != null && st.Stashed.Count > 0 && ReferenceEquals(__instance, st.UiPage.inventory))
        {
            ToolbarLayout.Draw(b, st.UiPage, st);
        }
    }
}

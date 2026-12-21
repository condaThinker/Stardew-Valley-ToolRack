using System;
using HarmonyLib;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using StardewModdingAPI;
using StardewValley;
using StardewValley.Menus;

namespace ToolRack.Patches;

/// <summary>背包页（GameMenu 的物品页）里的交互：点工具格展开/收起工具栏，点条目切换工具。</summary>
internal static class InventoryPagePatches
{
    public static void Apply(Harmony harmony)
    {
        try
        {
            var leftClick = AccessTools.Method(typeof(InventoryPage), nameof(InventoryPage.receiveLeftClick));
            if (leftClick != null)
                harmony.Patch(leftClick, prefix: new HarmonyMethod(typeof(InventoryPagePatches), nameof(LeftClickPrefix)));
            else
                ModEntry.Instance.Monitor.Log("找不到 InventoryPage.receiveLeftClick。", LogLevel.Error);
        }
        catch (Exception ex)
        {
            ModEntry.Instance.Monitor.Log($"打 InventoryPage.receiveLeftClick 补丁失败：{ex}", LogLevel.Error);
        }

        try
        {
            var hover = AccessTools.Method(typeof(InventoryPage), nameof(InventoryPage.performHoverAction));
            if (hover != null)
                harmony.Patch(hover, postfix: new HarmonyMethod(typeof(InventoryPagePatches), nameof(HoverPostfix)));
        }
        catch (Exception ex)
        {
            ModEntry.Instance.Monitor.Log($"打 InventoryPage.performHoverAction 补丁失败：{ex}", LogLevel.Error);
        }
    }

    /// <summary>返回 false 表示吞掉这次点击，不再交给原版背包页。</summary>
    private static bool LeftClickPrefix(InventoryPage __instance, int x, int y, bool playSound)
    {
        try
        {
            return LeftClickPrefixCore(__instance, x, y, playSound);
        }
        catch (Exception ex)
        {
            ModEntry.Instance.Monitor.Log($"点击处理出错（已跳过本次拦截）：{ex}", LogLevel.Error);
            return true;
        }
    }

    private static bool LeftClickPrefixCore(InventoryPage __instance, int x, int y, bool playSound)
    {
        var st = ModEntry.State;
        if (!ModEntry.Config.Enabled || st == null || st.LoadFailed || st.Active == null) return true;

        // 换了一个新的背包页实例（重新打开了背包）：UI 状态归零
        if (!ReferenceEquals(st.UiPage, __instance))
        {
            st.UiPage = __instance;
            st.UiOpen = false;
            st.HoverIndex = -1;
        }

        var player = Game1.player;
        var inv = __instance.inventory;
        if (player == null || inv?.inventory == null || inv.inventory.Count == 0) return true;

        bool holding = player.CursorSlotItem != null;

        // 1) 工具栏展开时：点到条目 = 切换工具；点到面板空白 = 吞掉（避免原版把面板当“背包外”）
        if (st.UiOpen)
        {
            var rects = ToolbarLayout.GetEntryRects(__instance, st.Stashed.Count);
            for (int i = 0; i < rects.Count && i < st.Stashed.Count; i++)
            {
                if (!rects[i].Contains(x, y)) continue;
                if (!holding)
                {
                    st.SwitchTo(player, st.Stashed[i]);
                }
                else
                {
                    Game1.playSound("cancel");
                }
                st.UiOpen = false;
                st.HoverIndex = -1;
                return false;
            }

            Rectangle panel = ToolbarLayout.GetPanelRect(__instance, st.Stashed.Count);
            if (!panel.IsEmpty && panel.Contains(x, y))
                return false;

            // 点了别处：收起工具栏，但这次点击继续交给原版处理
            st.UiOpen = false;
            st.HoverIndex = -1;
        }

        // 2) 点到紫色工具格（当前工具所在格子，位置不固定）
        int activeIndex = st.FindActiveSlot(player);
        if (activeIndex < 0 || activeIndex >= inv.inventory.Count) return true;
        Rectangle slotRect = inv.inventory[activeIndex].bounds;
        if (slotRect.Contains(x, y))
        {
            if (holding) return true;  // 手里拿着东西：走原版交换逻辑，可以把工具换到手上、物品换进工具格

            if (Game1.oldKBState.IsKeyDown(Keys.LeftShift))
            {
                // Shift+左键：直接把当前工具拿到鼠标上（之后可以放到别的格子、丢到地上、放进箱子、送垃圾桶）
                Item? picked = Utility.removeItemFromInventory(activeIndex, player.Items);
                if (picked != null)
                {
                    picked.onDetachedFromParent();
                    player.CursorSlotItem = picked;
                    if (playSound) Game1.playSound("dwop");
                }
                st.UiOpen = false;
                st.HoverIndex = -1;
                return false;
            }

            if (st.Stashed.Count == 0)
            {
                // 只有一把工具，没有别的可切：按原版方式拿起即可
                return true;
            }

            st.UiOpen = true;
            st.HoverIndex = -1;
            if (playSound) Game1.playSound("toolSwap");
            return false;
        }

        return true;
    }

    private static void HoverPostfix(InventoryPage __instance, int x, int y)
    {
        try
        {
            HoverPostfixCore(__instance, x, y);
        }
        catch (Exception ex)
        {
            ModEntry.Instance.Monitor.Log($"悬停处理出错：{ex}", LogLevel.Error);
        }
    }

    private static void HoverPostfixCore(InventoryPage __instance, int x, int y)
    {
        var st = ModEntry.State;
        if (!ModEntry.Config.Enabled || st == null || st.LoadFailed)
            return;

        if (!st.UiOpen || !ReferenceEquals(st.UiPage, __instance))
        {
            st.HoverIndex = -1;
            return;
        }

        st.HoverIndex = -1;
        var rects = ToolbarLayout.GetEntryRects(__instance, st.Stashed.Count);
        for (int i = 0; i < rects.Count && i < st.Stashed.Count; i++)
        {
            if (!rects[i].Contains(x, y)) continue;
            st.HoverIndex = i;
            Tool tool = st.Stashed[i];
            __instance.hoveredItem = tool;
            __instance.hoverTitle = tool.DisplayName;
            __instance.hoverText = tool.getDescription();
            __instance.hoverAmount = -1;
            break;
        }
    }
}

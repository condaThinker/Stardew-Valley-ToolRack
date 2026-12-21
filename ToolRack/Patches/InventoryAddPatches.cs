using System;
using HarmonyLib;
using StardewModdingAPI;
using StardewValley;
using StardewValley.Tools;

namespace ToolRack.Patches;

/// <summary>
/// 两处与“背包满时工具怎么进来”有关的小补丁：
/// 1) Farmer.addItemToInventory(Item)：背包没有任何空格、但进来的是一把可收纳的工具时，直接把它收进工具栏（不占格子）。
///    例如背包塞满时从 Clint 处取回升级好的工具、或领取带工具的邮件附件。
/// 2) Farmer.freeSpotsInInventory()：Clint 交还升级工具的对话只在 freeSpotsInInventory() > 0 时才肯把工具给玩家；
///    当升级好的工具正等着领取、而背包已满时临时回报 1 个空位，真正交到手里时由上面的补丁收进工具栏。
/// </summary>
internal static class InventoryAddPatches
{
    private static int _errorLogs;

    public static void Apply(Harmony harmony)
    {
        try
        {
            var add = AccessTools.Method(typeof(Farmer), nameof(Farmer.addItemToInventory), new[] { typeof(Item) });
            if (add != null)
                harmony.Patch(add, prefix: new HarmonyMethod(typeof(InventoryAddPatches), nameof(AddItemToInventoryPrefix)));
            else
                ModEntry.Instance.Monitor.Log("找不到 Farmer.addItemToInventory(Item)。", LogLevel.Warn);
        }
        catch (Exception ex)
        {
            ModEntry.Instance.Monitor.Log($"打 Farmer.addItemToInventory 补丁失败：{ex}", LogLevel.Error);
        }

        try
        {
            var free = AccessTools.Method(typeof(Farmer), nameof(Farmer.freeSpotsInInventory), Type.EmptyTypes);
            if (free != null)
                harmony.Patch(free, postfix: new HarmonyMethod(typeof(InventoryAddPatches), nameof(FreeSpotsPostfix)));
            else
                ModEntry.Instance.Monitor.Log("找不到 Farmer.freeSpotsInInventory()。", LogLevel.Warn);
        }
        catch (Exception ex)
        {
            ModEntry.Instance.Monitor.Log($"打 Farmer.freeSpotsInInventory 补丁失败：{ex}", LogLevel.Error);
        }
    }

    private static void LogThrottled(string message)
    {
        if (_errorLogs++ < 5) ModEntry.Instance?.Monitor.Log(message, LogLevel.Error);
    }

    private static bool AddItemToInventoryPrefix(Farmer __instance, Item item, ref Item? __result)
    {
        try
        {
            var st = ModEntry.State;
            if (!ModEntry.Config.Enabled || st == null || st.LoadFailed) return true;
            if (item is not Tool tool || !RackRules.IsRackable(tool)) return true;
            if (!ReferenceEquals(__instance, Game1.player)) return true;
            if (st.HasFreeSlot(__instance)) return true;      // 有空位：走原版，下一帧 Reconcile 自动收进工具栏

            if (!st.AbsorbDirect(__instance, tool)) return true;

            try { __instance.OnItemReceived(item, item.Stack, null); } catch { /* 统计/成就类回调，失败不影响收纳 */ }
            __result = null;                                  // null = 已全部收下
            return false;
        }
        catch (Exception ex)
        {
            LogThrottled("addItemToInventory 补丁出错：" + ex);
            return true;
        }
    }

    private static void FreeSpotsPostfix(Farmer __instance, ref int __result)
    {
        try
        {
            if (__result != 0) return;
            var st = ModEntry.State;
            if (!ModEntry.Config.Enabled || st == null || st.LoadFailed) return;
            if (!ReferenceEquals(__instance, Game1.player)) return;
            if (__instance.daysLeftForToolUpgrade.Value <= 0 && __instance.toolBeingUpgraded.Value is Tool t && RackRules.IsRackable(t))
            {
                //  Clint 正等着把升级好的工具还给玩家：让它放行，交到手里时由 AddItemToInventoryPrefix 收进工具栏
                __result = 1;
            }
        }
        catch (Exception ex)
        {
            LogThrottled("freeSpotsInInventory 补丁出错：" + ex);
        }
    }
}

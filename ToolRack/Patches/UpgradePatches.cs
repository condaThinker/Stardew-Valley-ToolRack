using System;
using System.Collections.Generic;
using HarmonyLib;
using StardewModdingAPI;
using StardewValley;
using StardewValley.GameData.Tools;
using StardewValley.Internal;
using StardewValley.Tools;

namespace ToolRack.Patches;

/// <summary>
/// 让 Clint 铁匠铺也能给“收在工具栏里、不在背包里”的工具升级。
///  - 补丁 1：ShopBuilder.GetToolUpgradeData —— 原版只在玩家背包里找 RequireToolId；找不到时再到工具栏里找，
///    这样升级列表会像工具在背包里一样出现。
///  - 补丁 2：Tool.actionWhenPurchased("ClintUpgrade") —— 原版从背包移除旧工具并复制附魔；如果要升级的工具在工具栏里，
///    就从工具栏移除并照原版流程完成升级。
/// </summary>
internal static class UpgradePatches
{
    public static void Apply(Harmony harmony)
    {
        try
        {
            var getUpgrade = AccessTools.Method(typeof(ShopBuilder), nameof(ShopBuilder.GetToolUpgradeData), new[] { typeof(ToolData), typeof(Farmer) });
            if (getUpgrade != null)
                harmony.Patch(getUpgrade, postfix: new HarmonyMethod(typeof(UpgradePatches), nameof(GetToolUpgradeDataPostfix)));
            else
                ModEntry.Instance.Monitor.Log("找不到 ShopBuilder.GetToolUpgradeData，工具栏里的工具暂时无法在 Clint 处升级。", LogLevel.Error);
        }
        catch (Exception ex)
        {
            ModEntry.Instance.Monitor.Log($"打 ShopBuilder.GetToolUpgradeData 补丁失败：{ex}", LogLevel.Error);
        }

        try
        {
            var action = AccessTools.Method(typeof(Tool), nameof(Tool.actionWhenPurchased), new[] { typeof(string) });
            if (action != null)
                harmony.Patch(action, prefix: new HarmonyMethod(typeof(UpgradePatches), nameof(ActionWhenPurchasedPrefix)));
            else
                ModEntry.Instance.Monitor.Log("找不到 Tool.actionWhenPurchased。", LogLevel.Error);
        }
        catch (Exception ex)
        {
            ModEntry.Instance.Monitor.Log($"打 Tool.actionWhenPurchased 补丁失败：{ex}", LogLevel.Error);
        }
    }

    /// <summary>和原版 ShopBuilder.GetToolUpgradeConventionalTradeItem 相同的对照表（原方法是 private）。</summary>
    private static string ConventionalTradeItemId(int level) => level switch
    {
        1 => "334",
        2 => "335",
        3 => "336",
        4 => "337",
        _ => "334",
    };

    private static void GetToolUpgradeDataPostfix(ToolData tool, Farmer player, ref ToolUpgradeData __result)
    {
        if (__result != null) return;

        var st = ModEntry.State;
        if (!ModEntry.Config.Enabled || st == null || st.LoadFailed || st.Stashed.Count == 0) return;
        if (tool == null || player == null || !ReferenceEquals(player, Game1.player)) return;

        // 按原版的顺序重建候选升级项
        var candidates = new List<ToolUpgradeData>();
        if (tool.ConventionalUpgradeFrom != null)
        {
            candidates.Add(new ToolUpgradeData
            {
                RequireToolId = tool.ConventionalUpgradeFrom,
                Price = ShopBuilder.GetToolUpgradeConventionalPrice(tool.UpgradeLevel),
                TradeItemId = ConventionalTradeItemId(tool.UpgradeLevel),
                TradeItemAmount = 5,
            });
        }
        if (tool.UpgradeFrom != null) candidates.AddRange(tool.UpgradeFrom);

        foreach (var upgrade in candidates)
        {
            if (upgrade?.RequireToolId == null) continue;   // 不需要前置工具的条目原版已经处理过了
            if (upgrade.Condition != null && !GameStateQuery.CheckConditions(upgrade.Condition, player.currentLocation, player)) continue;
            if (st.FindStashedByToolId(upgrade.RequireToolId) != null)
            {
                __result = upgrade;
                return;
            }
        }
    }

    private static bool ActionWhenPurchasedPrefix(Tool __instance, string shopId, ref bool __result)
    {
        var st = ModEntry.State;
        if (!ModEntry.Config.Enabled || st == null || st.LoadFailed) return true;
        if (shopId != "ClintUpgrade") return true;

        var player = Game1.player;
        if (player == null || player.toolBeingUpgraded.Value != null) return true;
        if (!(__instance is Axe || __instance is Pickaxe || __instance is Hoe || __instance is WateringCan || __instance is Pan)) return true;

        string? requireToolId = ShopBuilder.GetToolUpgradeData(__instance.GetToolData(), player)?.RequireToolId;
        if (requireToolId == null) return true;

        // 背包里能找到旧工具（当前工具）：交给原版逻辑
        if (player.Items.ContainsId(requireToolId)) return true;

        Tool? old = st.FindStashedByToolId(requireToolId);
        if (old == null) return true;

        // 先把旧工具从工具栏数据里安全移除；写盘失败就不改，交回原版（原版会找不到然后无事发生）
        if (!st.RemoveStashed(player, old)) return true;

        // 以下照抄原版 Tool.actionWhenPurchased 的流程
        __instance.UpgradeFrom(old);
        player.toolBeingUpgraded.Value = (Tool)__instance.getOne();
        player.daysLeftForToolUpgrade.Value = 2;
        Game1.playSound("parry");
        Game1.exitActiveMenu();
        Game1.DrawDialogue(Game1.getCharacterFromName("Clint"), "Strings\\StringsFromCSFiles:Tool.cs.14317");
        __result = true;
        return false;
    }
}

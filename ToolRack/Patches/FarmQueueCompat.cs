using System;
using System.Reflection;
using HarmonyLib;
using Microsoft.Xna.Framework;
using StardewModdingAPI;
using StardewValley;
using StardewValley.Tools;

namespace ToolRack.Patches;

/// <summary>
/// FarmQueue（农场行为队列，作者 MLD，测试版本 0.6.1）兼容补丁。
/// FarmQueue 找工具的方式是直接遍历 player.Items；被收进工具栏的工具不在 Items 里，
/// 所以这里用反射按名字给它的几个方法打补丁，让它在“背包 + 工具栏”里一起找工具、并能切换到工具栏里的工具。
/// 找不到对应方法（没装 FarmQueue 或版本变了）时只记录日志、什么都不做，不会影响本模组其它功能。
/// </summary>
internal static class FarmQueueCompat
{
    private static int _errorLogs;

    public static void Apply(Harmony harmony)
    {
        var debrisPlan = AccessTools.TypeByName("FarmQueue.DebrisPlan");
        var tillQueue = AccessTools.TypeByName("FarmQueue.TillQueue");
        var animalQueue = AccessTools.TypeByName("FarmQueue.AnimalQueue");
        if (debrisPlan == null && tillQueue == null && animalQueue == null)
        {
            Log("未检测到 FarmQueue，跳过兼容补丁。", LogLevel.Trace);
            return;
        }

        int applied = 0, failed = 0;

        // 清理杂物：找某类工具（0=镰刀 1=斧头 2=镐）
        if (debrisPlan != null)
        {
            applied += TryPatch(harmony, SafeMethod(debrisPlan, "FindTool", typeof(Farmer), typeof(int)),
                prefix: nameof(FindToolPrefix), postfix: null, ref failed, "FarmQueue.DebrisPlan.FindTool");
        }

        // 清理杂物：实际切换到某把工具
        if (tillQueue != null)
        {
            applied += TryPatch(harmony, SafeMethod(tillQueue, "SwitchToolFor", typeof(Farmer), typeof(Vector2), typeof(Item)),
                prefix: nameof(SwitchToolForPrefix), postfix: null, ref failed, "FarmQueue.TillQueue.SwitchToolFor");
        }

        if (animalQueue != null)
        {
            // 动物队列：找能对这只动物用的工具（剪刀 / 挤奶桶）
            applied += TryPatch(harmony, SafeMethod(animalQueue, "HarvestToolFor", typeof(FarmAnimal)),
                prefix: null, postfix: nameof(HarvestToolForPostfix), ref failed, "FarmQueue.AnimalQueue.HarvestToolFor");

            // 动物队列：切换到指定工具
            applied += TryPatch(harmony, SafeMethod(animalQueue, "SelfSwitchToTool", typeof(Farmer), typeof(Tool)),
                prefix: nameof(SelfSwitchToToolPrefix), postfix: null, ref failed, "FarmQueue.AnimalQueue.SelfSwitchToTool");

            // 动物队列：检查背包里有没有能用的工具
            applied += TryPatch(harmony, SafeMethod(animalQueue, "BagToolReadyFor", typeof(FarmAnimal), typeof(Tool).MakeByRefType()),
                prefix: null, postfix: nameof(BagToolReadyForPostfix), ref failed, "FarmQueue.AnimalQueue.BagToolReadyFor");

            // 动物队列：背包里有没有剪刀 / 挤奶桶
            applied += TryPatch(harmony, SafeMethod(animalQueue, "HasHarvestToolInInventory"),
                prefix: nameof(HasHarvestToolInInventoryPrefix), postfix: null, ref failed, "FarmQueue.AnimalQueue.HasHarvestToolInInventory");
        }

        if (failed > 0)
            Log($"FarmQueue 兼容补丁：成功 {applied} 个，失败 {failed} 个（不影响其它功能）。", LogLevel.Warn);
        else if (applied > 0)
            Log($"FarmQueue 兼容补丁已应用（{applied} 个）。", LogLevel.Trace);
    }

    private static void Log(string message, LogLevel level)
    {
        if (ModEntry.Instance != null) ModEntry.Instance.Monitor.Log(message, level);
    }

    private static void LogThrottled(string message)
    {
        if (_errorLogs++ < 5) Log(message, LogLevel.Error);
    }

    private static MethodInfo? SafeMethod(Type? type, string name, params Type[] parameterTypes)
    {
        if (type == null) return null;
        try
        {
            return AccessTools.Method(type, name, parameterTypes);
        }
        catch
        {
            return null;
        }
    }

    private static int TryPatch(Harmony harmony, MethodInfo? target, string? prefix, string? postfix, ref int failed, string label)
    {
        if (target == null)
        {
            failed++;
            Log($"FarmQueue 兼容：找不到 {label}，已跳过。", LogLevel.Warn);
            return 0;
        }
        try
        {
            harmony.Patch(target,
                prefix: prefix != null ? new HarmonyMethod(typeof(FarmQueueCompat), prefix) : null,
                postfix: postfix != null ? new HarmonyMethod(typeof(FarmQueueCompat), postfix) : null);
            return 1;
        }
        catch (Exception ex)
        {
            failed++;
            Log($"FarmQueue 兼容：给 {label} 打补丁失败：{ex.Message}", LogLevel.Warn);
            return 0;
        }
    }

    private static bool IsUsable()
    {
        var st = ModEntry.State;
        return ModEntry.Config.Enabled && st != null && !st.LoadFailed;
    }

    // ------------------------------------------------------------------ 清理杂物（DebrisPlan / TillQueue）

    private static int KindOf(Item? item)
    {
        if (item is not Tool tool) return -1;
        if (tool is MeleeWeapon && tool.isScythe()) return 0;
        if (tool is Axe) return 1;
        if (tool is Pickaxe) return 2;
        return -1;
    }

    private static bool FindToolPrefix(Farmer player, int kind, ref Item __result)
    {
        try
        {
            if (!IsUsable() || player == null || !ReferenceEquals(player, Game1.player)) return true;
            foreach (var t in ModEntry.State!.Stashed)
            {
                if (KindOf(t) == kind)
                {
                    __result = t;
                    return false;
                }
            }
            return true;
        }
        catch (Exception ex)
        {
            LogThrottled("FarmQueue 兼容 FindTool 出错：" + ex);
            return true;
        }
    }

    private static bool SwitchToolForPrefix(Farmer player, Item tool)
    {
        try
        {
            if (!IsUsable() || player == null || !ReferenceEquals(player, Game1.player) || tool is not Tool t) return true;
            var st = ModEntry.State!;
            if (!st.ContainsStashed(t)) return true;
            if (!st.SwapInForExternal(player, t)) return true;

            // 工具在第二/三行时先像 Tab 一样换行，把它带到快捷栏第一行，原方法才能找到它并选中
            if (!st.BringActiveToHotbar(player)) return true;

            // FarmQueue 原方法第一行是“如果手里已经是这把工具就直接返回”，返回就跳过了 StartItem 等状态更新。
            // 把选中格临时挪到别的格子，让原方法完整走完（它会重新找到工具并把 CurrentToolIndex 设为工具所在格）。
            if (ReferenceEquals(player.CurrentItem, t) || player.CurrentToolIndex == st.ActiveSlot)
            {
                if (player.Items.Count <= 1) return false;
                player.CurrentToolIndex = st.ActiveSlot == 0 ? 1 : 0;
            }
            return true;
        }
        catch (Exception ex)
        {
            LogThrottled("FarmQueue 兼容 SwitchToolFor 出错：" + ex);
            return true;
        }
    }

    // ------------------------------------------------------------------ 动物（AnimalQueue）

    private static bool IsReadyFor(FarmAnimal animal, Tool tool)
    {
        try
        {
            return animal != null && animal.currentProduce.Value != null && animal.isAdult() && animal.CanGetProduceWithTool(tool);
        }
        catch
        {
            return false;
        }
    }

    private static void HarvestToolForPostfix(FarmAnimal animal, ref Tool __result)
    {
        try
        {
            if (__result != null || !IsUsable()) return;
            foreach (var t in ModEntry.State!.Stashed)
            {
                if (IsReadyFor(animal, t))
                {
                    __result = t;
                    return;
                }
            }
        }
        catch (Exception ex)
        {
            LogThrottled("FarmQueue 兼容 HarvestToolFor 出错：" + ex);
        }
    }

    private static bool SelfSwitchToToolPrefix(Farmer player, Tool tool)
    {
        try
        {
            if (!IsUsable() || player == null || !ReferenceEquals(player, Game1.player) || tool == null) return true;
            var st = ModEntry.State!;
            if (!st.ContainsStashed(tool)) return true;
            if (!st.SwapInForExternal(player, tool)) return true;

            // 工具在第二/三行时先换行到快捷栏第一行
            if (!st.BringActiveToHotbar(player)) return true;

            // 原方法第一行是“手里已经是这把工具就直接返回”，那样不会设置 ExpectedItem；先挪开选中格让它完整走完
            if (ReferenceEquals(player.CurrentItem, tool) || player.CurrentToolIndex == st.ActiveSlot)
            {
                if (player.Items.Count <= 1) return false;
                player.CurrentToolIndex = st.ActiveSlot == 0 ? 1 : 0;
            }
            return true;
        }
        catch (Exception ex)
        {
            LogThrottled("FarmQueue 兼容 SelfSwitchToTool 出错：" + ex);
            return true;
        }
    }

    private static void BagToolReadyForPostfix(FarmAnimal animal, ref Tool tool, ref bool __result)
    {
        try
        {
            if (__result || !IsUsable()) return;
            foreach (var t in ModEntry.State!.Stashed)
            {
                if (IsReadyFor(animal, t))
                {
                    tool = t;
                    __result = true;
                    return;
                }
            }
        }
        catch (Exception ex)
        {
            LogThrottled("FarmQueue 兼容 BagToolReadyFor 出错：" + ex);
        }
    }

    private static bool HasHarvestToolInInventoryPrefix(ref bool __result)
    {
        try
        {
            if (!IsUsable()) return true;
            foreach (var t in ModEntry.State!.Stashed)
            {
                if (t is Shears || t is MilkPail)
                {
                    __result = true;
                    return false;
                }
            }
            return true;
        }
        catch (Exception ex)
        {
            LogThrottled("FarmQueue 兼容 HasHarvestToolInInventory 出错：" + ex);
            return true;
        }
    }
}

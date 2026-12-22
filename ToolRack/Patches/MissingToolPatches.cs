using System;
using System.Collections.Generic;
using HarmonyLib;
using StardewModdingAPI;
using StardewValley;
using StardewValley.Tools;

namespace ToolRack.Patches;

/// <summary>
/// 原版在每天开始和读档时调用 Game1.fixProblems()：扫描所有玩家背包、正在升级的工具、地面掉落、箱子/存储和
/// 失物招领处，如果某种初始工具（斧头、镐、锄头、水壶、镰刀）数量不足，就认为玩家丢了工具，
/// 给玩家寄 foundLostTools 信并把新工具放进镇长家的失物招领处（team.returnedDonations）。
/// 收在工具栏里的工具不在 player.Items 也不在箱子里，原版扫描看不到它们，于是会误判丢失并补发复制品。
///
/// 这里在 fixProblems() 执行期间，当它调用 Utility.iterateChestsAndStorage(action) 扫描存储物品时，
/// 把工具栏里收纳的工具也交给同一个 action（也就是原版的 checkIsMissingTool 回调），让原版把它们算作已拥有。
/// 不修改玩家背包、箱子或存档数据，只影响这一次“丢失工具检测”。
/// </summary>
internal static class MissingToolPatches
{
    private static bool _inFixProblems;
    private static int _errorLogs;

    public static void Apply(Harmony harmony)
    {
        try
        {
            var fix = AccessTools.Method(typeof(Game1), nameof(Game1.fixProblems), Type.EmptyTypes);
            if (fix != null)
            {
                harmony.Patch(fix,
                    prefix: new HarmonyMethod(typeof(MissingToolPatches), nameof(FixProblemsPrefix)),
                    postfix: new HarmonyMethod(typeof(MissingToolPatches), nameof(FixProblemsPostfix)),
                    finalizer: new HarmonyMethod(typeof(MissingToolPatches), nameof(FixProblemsFinalizer)));
            }
            else
            {
                ModEntry.Instance.Monitor.Log("找不到 Game1.fixProblems()，丢失工具误判补丁未生效。", LogLevel.Warn);
            }
        }
        catch (Exception ex)
        {
            ModEntry.Instance.Monitor.Log($"打 Game1.fixProblems 补丁失败：{ex}", LogLevel.Error);
        }

        try
        {
            var iterate = AccessTools.Method(typeof(Utility), nameof(Utility.iterateChestsAndStorage), new[] { typeof(Action<Item>) });
            if (iterate != null)
            {
                harmony.Patch(iterate, prefix: new HarmonyMethod(typeof(MissingToolPatches), nameof(IterateChestsAndStoragePrefix)));
            }
            else
            {
                ModEntry.Instance.Monitor.Log("找不到 Utility.iterateChestsAndStorage(Action<Item>)，丢失工具误判补丁未生效。", LogLevel.Warn);
            }
        }
        catch (Exception ex)
        {
            ModEntry.Instance.Monitor.Log($"打 Utility.iterateChestsAndStorage 补丁失败：{ex}", LogLevel.Error);
        }
    }

    private static void FixProblemsPrefix()
    {
        _inFixProblems = true;
    }

    private static void FixProblemsPostfix()
    {
        _inFixProblems = false;
    }

    private static void FixProblemsFinalizer()
    {
        // 原方法抛异常时 postfix 不会执行，这里保证标志一定复位
        _inFixProblems = false;
    }

    private static void IterateChestsAndStoragePrefix(Action<Item> action)
    {
        if (!_inFixProblems || action == null) return;
        try
        {
            List<Tool>? stashed = GetStashedTools();
            if (stashed == null || stashed.Count == 0) return;

            foreach (Tool tool in stashed)
            {
                if (tool != null) action(tool);
            }
        }
        catch (Exception ex)
        {
            if (_errorLogs++ < 5)
                ModEntry.Instance.Monitor.Log($"丢失工具检测补丁出错（已跳过本次）：{ex}", LogLevel.Error);
        }
    }

    private static List<Tool>? GetStashedTools()
    {
        var st = ModEntry.State;
        if (st != null && !st.LoadFailed) return st.Stashed;

        // 读档过程中的 fixProblems() 可能早于 SMAPI 的 SaveLoaded 事件（此时 State 还没建立）：
        // 临时从存档的 modData 里读一份工具栏列表，只用于这次检测。
        var player = Game1.player;
        if (player == null) return null;
        if (!player.modData.TryGetValue(ToolRackState.ModDataKey, out string raw) || string.IsNullOrWhiteSpace(raw))
            return null;

        var loaded = ToolRackState.Load(player);
        return loaded.LoadFailed ? null : loaded.Stashed;
    }
}

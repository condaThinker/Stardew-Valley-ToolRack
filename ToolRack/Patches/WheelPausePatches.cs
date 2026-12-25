using System;
using System.Reflection;
using HarmonyLib;
using Microsoft.Xna.Framework;
using StardewModdingAPI;
using StardewValley;

namespace ToolRack.Patches;

/// <summary>
/// 工具轮盘打开期间的单人暂停：
///  - 和打开背包一样，单人时时间暂停（shouldTimePass 返回 false），NPC、机器等按暂停处理；
///  - 同时跳过本帧的玩家操控输入（移动、使用工具、切换快捷栏），避免边选工具边走路或用出工具；
///  - 原版打开背包时 Farmer.MovePosition 会直接 return，角色因此立刻停下；轮盘不是真正的菜单，
///    所以这里补一个 MovePosition 补丁，轮盘打开时拦住本地玩家的位移，否则残留的 movementDirections
///    会让角色继续顺着打开轮盘前的方向走。
///  - 多人联机（含本地分屏）时不暂停时间，与原版打开背包 / 箱子行为保持一致；只屏蔽本地玩家输入与位移。
/// </summary>
internal static class WheelPausePatches
{
    public static void Apply(Harmony harmony)
    {
        try
        {
            var shouldTimePass = AccessTools.Method(typeof(Game1), nameof(Game1.shouldTimePass), new[] { typeof(bool) });
            if (shouldTimePass != null)
                harmony.Patch(shouldTimePass, prefix: new HarmonyMethod(typeof(WheelPausePatches), nameof(ShouldTimePassPrefix)));
            else
                ModEntry.Instance.Monitor.Log("找不到 Game1.shouldTimePass，工具轮盘打开时无法暂停时间。", LogLevel.Warn);
        }
        catch (Exception ex)
        {
            ModEntry.Instance.Monitor.Log($"打 Game1.shouldTimePass 补丁失败：{ex}", LogLevel.Error);
        }

        try
        {
            var updateControlInput = AccessTools.Method(typeof(Game1), "UpdateControlInput", new[] { typeof(GameTime) });
            if (updateControlInput != null)
                harmony.Patch(updateControlInput, prefix: new HarmonyMethod(typeof(WheelPausePatches), nameof(UpdateControlInputPrefix)));
            else
                ModEntry.Instance.Monitor.Log("找不到 Game1.UpdateControlInput，工具轮盘打开时无法屏蔽玩家操控。", LogLevel.Warn);
        }
        catch (Exception ex)
        {
            ModEntry.Instance.Monitor.Log($"打 Game1.UpdateControlInput 补丁失败：{ex}", LogLevel.Error);
        }

        try
        {
            // Farmer.MovePosition(GameTime, xTile.Dimensions.Rectangle, GameLocation)
            Type? rectType = Type.GetType("xTile.Dimensions.Rectangle, xTile");
            MethodInfo? movePosition = rectType != null
                ? AccessTools.Method(typeof(Farmer), "MovePosition", new[] { typeof(GameTime), rectType, typeof(GameLocation) })
                : null;
            if (movePosition != null)
                harmony.Patch(movePosition, prefix: new HarmonyMethod(typeof(WheelPausePatches), nameof(FarmerMovePositionPrefix)));
            else
                ModEntry.Instance.Monitor.Log("找不到 Farmer.MovePosition，工具轮盘打开时无法拦住玩家移动。", LogLevel.Warn);
        }
        catch (Exception ex)
        {
            ModEntry.Instance.Monitor.Log($"打 Farmer.MovePosition 补丁失败：{ex}", LogLevel.Error);
        }
    }

    /// <summary>单人且轮盘打开时返回 false，时间不推进；多人时不拦截，按原版联机规则继续走。</summary>
    private static bool ShouldTimePassPrefix(ref bool __result)
    {
        if (!ToolWheel.IsOpen || Game1.IsMultiplayer) return true;
        __result = false;
        return false;
    }

    /// <summary>轮盘打开时跳过玩家操控（移动、使用工具、快捷栏选择等），鼠标轮盘逻辑在 UpdateTicked 里独立运行。</summary>
    private static bool UpdateControlInputPrefix()
    {
        return !ToolWheel.IsOpen;
    }

    /// <summary>
    /// 轮盘打开时拦住本地玩家的实际位移，复刻原版打开背包时 MovePosition 直接 return 的效果。
    /// 只跳过本地玩家，其他玩家 / NPC 的 MovePosition 照常运行；同时清掉移动方向，避免关闭轮盘后残留方向带着走。
    /// </summary>
    private static bool FarmerMovePositionPrefix(Farmer __instance)
    {
        if (!ToolWheel.IsOpen || !ReferenceEquals(__instance, Game1.player)) return true;
        __instance.movementDirections.Clear();
        return false;
    }
}

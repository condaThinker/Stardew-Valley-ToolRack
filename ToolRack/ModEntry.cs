using System;
using HarmonyLib;
using StardewModdingAPI;
using StardewModdingAPI.Events;
using StardewValley;

namespace ToolRack;

public sealed class ModEntry : Mod
{
    internal static ModEntry Instance = null!;
    internal static ModConfig Config = null!;
    internal static ToolRackState? State;

    /// <summary>模组是否在正常工作（开关打开、存档已加载、工具栏数据没有损坏）。</summary>
    internal static bool Active => Config.Enabled && State != null && !State.LoadFailed;

    internal Harmony Harmony = null!;

    public override void Entry(IModHelper helper)
    {
        Instance = this;
        Config = helper.ReadConfig<ModConfig>();

        helper.Events.GameLoop.GameLaunched += (_, _) => OnGameLaunched();
        helper.Events.GameLoop.SaveLoaded += (_, _) => OnSaveLoaded();
        helper.Events.GameLoop.Saving += (_, _) => OnSaving();
        helper.Events.GameLoop.ReturnedToTitle += (_, _) => OnReturnedToTitle();
        helper.Events.GameLoop.UpdateTicked += (_, _) => OnUpdateTicked();
        helper.Events.Display.RenderedHud += (_, e) => ToolWheel.Draw(e.SpriteBatch);
        helper.Events.Input.ButtonPressed += (_, e) => ToolWheel.OnButtonPressed(e);
        helper.Events.Input.ButtonReleased += (_, e) => ToolWheel.OnButtonReleased(e);

        Harmony = new Harmony(ModManifest.UniqueID);
        Patches.InventoryMenuPatches.Apply(Harmony);
        Patches.InventoryPagePatches.Apply(Harmony);
        Patches.InventoryAddPatches.Apply(Harmony);
        Patches.UpgradePatches.Apply(Harmony);
        Patches.MissingToolPatches.Apply(Harmony);

        helper.ConsoleCommands.Add("tr_status", "查看工具栏当前状态。", OnCommandStatus);
        helper.ConsoleCommands.Add("tr_toggle", "开关 Tool Rack：tr_toggle [on|off]。", OnCommandToggle);
        helper.ConsoleCommands.Add("tr_restore", "关闭模组并把所有收纳的工具归还背包（必要时把背包末尾物品送去失物招领处）。", OnCommandRestore);
    }

    private void OnGameLaunched()
    {
        try
        {
            // 探测到 FarmQueue 就自动打兼容补丁；没装时只记一条 Trace 日志
            Patches.FarmQueueCompat.Apply(Harmony);
        }
        catch (Exception ex)
        {
            Monitor.Log($"加载 FarmQueue 兼容补丁失败：{ex}", LogLevel.Error);
        }

        Integrations.GmcmIntegration.Register(this);
    }

    private void OnSaveLoaded()
    {
        ToolWheel.Reset(true);
        var player = Game1.player;
        if (player == null) return;

        State = ToolRackState.Load(player);
        if (State.LoadFailed) return;

        if (!Config.Enabled)
        {
            // 上次存档时模组还开着、这次配置已关闭：把工具还回去
            if (State.HasPersistedData)
            {
                int lost = State.RestoreToInventory(player);
                Monitor.Log($"模组当前为关闭状态，已归还工具栏里的工具；挪去失物招领处的物品数：{lost}。", LogLevel.Info);
            }
            State = null;
            return;
        }

        State.Reconcile(player);
        State.Persist(player);
    }

    private void OnReturnedToTitle()
    {
        ToolWheel.Reset(true);
        State = null;
    }

    private void OnSaving()
    {
        ToolWheel.Reset(true);
        if (State == null || State.LoadFailed || Game1.player == null) return;
        if (!Config.Enabled) return;
        State.Reconcile(Game1.player);
        State.Persist(Game1.player);
    }

    private void OnUpdateTicked()
    {
        if (!Context.IsWorldReady || Game1.player == null) return;

        // 配置被外部改掉（GMCM 的“重置”按钮不会走 SetEnabled）：这里兜底处理关闭
        if (!Config.Enabled)
        {
            ToolWheel.Reset(true);
            if (State != null) DoDisableRestore();
            return;
        }

        if (State == null)
        {
            State = ToolRackState.Load(Game1.player);
            if (State.LoadFailed) return;
        }

        try
        {
            State.Reconcile(Game1.player);
        }
        catch (Exception ex)
        {
            LogThrottled("对齐背包与工具栏时出错：" + ex);
        }

        // 快捷键：单击选中当前工具格 / 长按打开工具轮盘
        ToolWheel.Update();
    }

    private int _errorLogs;

    private void LogThrottled(string message)
    {
        if (_errorLogs++ < 5) Monitor.Log(message, LogLevel.Error);
    }

    // ------------------------------------------------------------------ 开关

    /// <summary>打开/关闭模组（GMCM 开关、控制台命令都走这里）。</summary>
    internal void SetEnabled(bool enabled)
    {
        if (Config.Enabled == enabled) return;
        Config.Enabled = enabled;
        Helper.WriteConfig(Config);

        if (!enabled)
        {
            DoDisableRestore();
        }
        // 重新打开：下一帧的 Reconcile 会自动把背包里的工具重新收进工具栏
    }

    /// <summary>关闭模组时归还工具：放不下的溢出物品送去镇长家的失物招领处。</summary>
    private void DoDisableRestore()
    {
        ToolWheel.Reset(true);
        var player = Game1.player;
        if (State != null && !State.LoadFailed && player != null && Context.IsWorldReady)
        {
            int lost = State.RestoreToInventory(player);
            if (lost > 0)
            {
                string msg = Helper.Translation.Get("hud.restore-evicted", new { count = lost }).ToString();
                Game1.addHUDMessage(new HUDMessage(msg));
            }
        }
        State = null;
    }

    // ------------------------------------------------------------------ 控制台命令

    private void OnCommandStatus(string command, string[] args)
    {
        if (State == null)
        {
            Monitor.Log($"config.Enabled={Config.Enabled}，当前没有已加载的工具栏状态。", LogLevel.Info);
            return;
        }
        Monitor.Log($"config.Enabled={Config.Enabled}，当前工具：{(State.Active != null ? State.Active.DisplayName : "无")}，工具栏：{State.Stashed.Count} 把，LoadFailed={State.LoadFailed}", LogLevel.Info);
        foreach (var t in State.Stashed)
            Monitor.Log("  - " + t.DisplayName + " (" + t.QualifiedItemId + ")", LogLevel.Info);
    }

    private void OnCommandToggle(string command, string[] args)
    {
        bool target = Config.Enabled;
        if (args.Length > 0)
        {
            string a = args[0].Trim().ToLowerInvariant();
            if (a is "on" or "true" or "1" or "开") target = true;
            else if (a is "off" or "false" or "0" or "关") target = false;
            else
            {
                Monitor.Log("用法：tr_toggle [on|off]", LogLevel.Info);
                return;
            }
        }
        else
        {
            target = !Config.Enabled;
        }
        SetEnabled(target);
        Monitor.Log($"Tool Rack 已{(Config.Enabled ? "开启" : "关闭")}。", LogLevel.Info);
    }

    private void OnCommandRestore(string command, string[] args)
    {
        SetEnabled(false);
        Monitor.Log("已关闭 Tool Rack 并把所有收纳的工具归还背包。重新开启请用 tr_toggle on 或在 GMCM 里打开。", LogLevel.Info);
    }
}

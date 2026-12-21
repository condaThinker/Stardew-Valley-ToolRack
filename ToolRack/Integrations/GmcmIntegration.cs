using System;
using StardewModdingAPI;
using StardewModdingAPI.Utilities;

namespace ToolRack.Integrations;

/// <summary>Generic Mod Config Menu（spacechase0.GenericModConfigMenu）公开 API 的最小副本。</summary>
public interface IGenericModConfigMenuApi
{
    void Register(IManifest mod, Action reset, Action save, bool titleScreenOnly = false);

    void AddBoolOption(IManifest mod, Func<bool> getValue, Action<bool> setValue, Func<string> name, Func<string>? tooltip = null, string? fieldId = null);

    void AddKeybindList(IManifest mod, Func<KeybindList> getValue, Action<KeybindList> setValue, Func<string> name, Func<string>? tooltip = null, string? fieldId = null);
}

internal static class GmcmIntegration
{
    public static void Register(ModEntry mod)
    {
        try
        {
            var api = mod.Helper.ModRegistry.GetApi<IGenericModConfigMenuApi>("spacechase0.GenericModConfigMenu");
            if (api == null) return;

            var cfg = ModEntry.Config;
            var tr = mod.Helper.Translation;
            IManifest manifest = mod.ModManifest;

            api.Register(
                mod: manifest,
                reset: () =>
                {
                    cfg.Enabled = true;
                    cfg.SwitchKey = KeybindList.Parse("R");
                },
                save: () => mod.Helper.WriteConfig(cfg));

            api.AddBoolOption(manifest, () => cfg.Enabled, value => mod.SetEnabled(value),
                () => tr.Get("gmcm.enabled.name").ToString(),
                () => tr.Get("gmcm.enabled.tooltip").ToString());

            api.AddKeybindList(manifest, () => cfg.SwitchKey, value => cfg.SwitchKey = value,
                () => tr.Get("gmcm.key.name").ToString(),
                () => tr.Get("gmcm.key.tooltip").ToString());
        }
        catch (Exception ex)
        {
            mod.Monitor.Log($"注册 GMCM 配置失败（不影响使用，可直接改 config.json）：{ex.Message}", LogLevel.Warn);
        }
    }
}

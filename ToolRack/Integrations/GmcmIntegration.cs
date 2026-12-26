using System;
using System.Linq;
using StardewModdingAPI;
using StardewModdingAPI.Utilities;

namespace ToolRack.Integrations;

/// <summary>Generic Mod Config Menu（spacechase0.GenericModConfigMenu）公开 API 的最小副本。</summary>
public interface IGenericModConfigMenuApi
{
    void Register(IManifest mod, Action reset, Action save, bool titleScreenOnly = false);

    void AddSectionTitle(IManifest mod, Func<string> text, Func<string>? tooltip = null);

    void AddBoolOption(IManifest mod, Func<bool> getValue, Action<bool> setValue, Func<string> name, Func<string>? tooltip = null, string? fieldId = null);

    void AddTextOption(IManifest mod, Func<string> getValue, Action<string> setValue, Func<string> name, Func<string>? tooltip = null, string[]? allowedValues = null, Func<string, string>? formatAllowedValue = null, string? fieldId = null);

    void AddKeybindList(IManifest mod, Func<KeybindList> getValue, Action<KeybindList> setValue, Func<string> name, Func<string>? tooltip = null, string? fieldId = null);
}

internal static class GmcmIntegration
{
    /// <summary>下拉框里代表“当前不是常用单键，由按键绑定页处理”的特殊值。</summary>
    internal const string CustomKeyChoice = "custom";

    /// <summary>模组设置页下拉框直接可选的单键（避开原版常用的 E / M / J 等键）。</summary>
    internal static readonly string[] KeyChoices = { "R", "T", "G", "H", "F", "B", "N", "V", "C", "X", "Z", "K", "L", "U", "Y" };

    private static readonly string[] DropdownChoices = KeyChoices.Concat(new[] { CustomKeyChoice }).ToArray();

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

            // GMCM 1.16 会把 KeybindList 类型选项收进独立的“按键绑定”页，模组自己的设置页里看不到；
            // 这里再加一个下拉框，直接摆在模组设置页上，方便换常用单键。完整自定义仍走按键绑定页。
            api.AddSectionTitle(manifest,
                () => tr.Get("gmcm.section.keys").ToString());

            api.AddTextOption(
                mod: manifest,
                getValue: () => DescribeKeyChoice(cfg),
                setValue: value => ApplyKeyChoice(cfg, value),
                name: () => tr.Get("gmcm.key.name").ToString(),
                tooltip: () => tr.Get("gmcm.key.tooltip").ToString(),
                allowedValues: DropdownChoices,
                formatAllowedValue: value => FormatKeyChoice(value, tr),
                fieldId: "switch-key-choice");

            api.AddKeybindList(manifest, () => cfg.SwitchKey, value => cfg.SwitchKey = value,
                () => tr.Get("gmcm.key.name").ToString(),
                () => tr.Get("gmcm.key.tooltip").ToString(),
                fieldId: "switch-key");
        }
        catch (Exception ex)
        {
            mod.Monitor.Log($"注册 GMCM 配置失败（不影响使用，可直接改 config.json）：{ex.Message}", LogLevel.Warn);
        }
    }

    /// <summary>下拉框当前选中值：只有“单个按键且在常用列表里”才返回该键名，其余统一显示为自定义。</summary>
    internal static string DescribeKeyChoice(ModConfig cfg)
    {
        KeybindList? binds = cfg.SwitchKey;
        if (binds != null && binds.Keybinds.Length == 1 && binds.Keybinds[0].Buttons.Length == 1)
        {
            string key = binds.Keybinds[0].Buttons[0].ToString();
            if (Array.IndexOf(KeyChoices, key) >= 0) return key;
        }
        return CustomKeyChoice;
    }

    /// <summary>下拉框选中后写回配置。选“自定义”时保持原绑定不变，避免误把玩家在按键绑定页设好的键清掉。</summary>
    internal static void ApplyKeyChoice(ModConfig cfg, string value)
    {
        if (string.IsNullOrEmpty(value) || value == CustomKeyChoice) return;
        if (Array.IndexOf(KeyChoices, value) < 0) return;

        KeybindList parsed = KeybindList.Parse(value);
        if (parsed.IsBound) cfg.SwitchKey = parsed;
    }

    private static string FormatKeyChoice(string value, ITranslationHelper tr)
    {
        if (value == CustomKeyChoice) return tr.Get("gmcm.key.custom").ToString();
        if (value == "R") return tr.Get("gmcm.key.default", new { key = value }).ToString();
        return value;
    }
}

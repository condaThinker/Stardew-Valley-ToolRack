using StardewModdingAPI;
using StardewModdingAPI.Utilities;

namespace ToolRack;

/// <summary>模组配置，保存在模组目录的 config.json，也可在 Generic Mod Config Menu 里改。</summary>
public sealed class ModConfig
{
    /// <summary>总开关。关闭时工具栏里的工具会立刻安全放回背包（放不下的溢出物品送去镇长家的失物招领处）。</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>快速切换键：按一次就把当前工具换成工具栏里的下一把。</summary>
    public KeybindList SwitchKey { get; set; } = KeybindList.Parse("R");
}

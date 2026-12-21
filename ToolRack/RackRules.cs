using StardewValley;
using StardewValley.Tools;

namespace ToolRack;

/// <summary>判断什么算“可以收纳的工具”。</summary>
internal static class RackRules
{
    /// <summary>
    /// 只收工具：斧头、镐、锄头、水壶、镰刀、鱼竿、淘金盘、剪刀、挤奶桶以及其它模组加的 Tool 子类。
    /// 不收：剑/匕首/棍棒等武器、弹弓、回程魔杖、垃圾桶（GenericTool）、炸弹（本来就不是 Tool）和任何普通物品。
    /// 镰刀在 1.6 里是 MeleeWeapon，但它是工具，单独放行。
    /// </summary>
    public static bool IsRackable(Item? item)
    {
        if (item is not Tool tool) return false;

        if (tool is Slingshot) return false;   // 弹弓：武器类
        if (tool is Wand) return false;        // 回程魔杖
        if (tool is GenericTool) return false; // 垃圾桶等通用工具
        if (tool is Lantern || tool is Raft || tool is ErrorTool) return false;

        if (tool is MeleeWeapon) return tool.isScythe(); // 只放行镰刀

        return true;
    }

    /// <summary>物品 ID 比较：同时兼容带类型前缀（(T)xxx）和不带前缀的写法。</summary>
    public static bool MatchesId(Item? item, string? id)
    {
        if (item == null || string.IsNullOrEmpty(id)) return false;
        if (item.ItemId == id || item.QualifiedItemId == id) return true;
        string? qualified = ItemRegistry.QualifyItemId(id);
        return qualified != null && item.QualifiedItemId == qualified;
    }
}

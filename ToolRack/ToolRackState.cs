using System;
using System.Collections.Generic;
using System.Globalization;
using StardewModdingAPI;
using StardewValley;
using StardewValley.Menus;
using StardewValley.Tools;

namespace ToolRack;

/// <summary>
/// 一个玩家的工具栏状态。
/// 约定：
///  - 当前工具（Active）就是背包里的一把工具，可以在任意格子（ActiveSlot）；工具在哪个格子，哪个格子就是紫色工具格。
///    工具可以被正常拖动、和其他物品交换位置，也会跟着原版 Tab 换行一起移动到别的行。
///  - 其余被收纳的工具放在 Stashed 里，不在 player.Items 中；只有 Stashed 会写进 modData。
///  - 轮盘顺序由“Stashed + Active 插在 ActiveOrderIndex 处”组成，记作组合顺序。
///    切换工具只改变哪一把是 Active，不改变工具在轮盘上的位置；拖动交换只改变轮盘顺序，不改变当前工具。
///  - 任何工具进入背包（箱子取出、邮件、购买、升级归来）都会被 Reconcile 收进工具栏。
///  - 任何工具离开背包（放进箱子、丢地上、交给 Clint 升级）就会被移出工具栏，下一把自动补位到它空出来的格子。
/// </summary>
internal sealed class ToolRackState
{
    public const int HotbarColumns = 12;              // 快捷栏第一行的列数：Tab 换行也是按 12 格轮换
    public const int MaxStashed = 18;                 // 工具栏容量 = 2 列 × 9 行
    public const string ModDataKey = "WorkBuddy.ToolRack/rack";
    public const string OrderDataKey = "WorkBuddy.ToolRack/order";

    /// <summary>工具栏里收纳的工具（不含当前工具）。</summary>
    public readonly List<Tool> Stashed = new();

    /// <summary>当前工具；没有工具时为 null。它平时就在 player.Items[ActiveSlot] 里。</summary>
    public Tool? Active;

    /// <summary>当前工具上一次所在的格子；-1 表示还没定位。仅作缓存与“下一把工具优先补到这里”的参考。</summary>
    public int ActiveSlot = -1;

    /// <summary>当前工具在“轮盘组合顺序”里的位置（0..Stashed.Count）。当前工具不在背包时保留它离开前的位置，用来稳定补位。</summary>
    public int ActiveOrderIndex;

    /// <summary>modData 里的旧数据读不出来时置位：此时拒绝任何覆盖写，避免把玩家数据洗掉。</summary>
    public bool LoadFailed;

    // ---- 仅界面使用的临时状态 ----
    public InventoryPage? UiPage;
    public bool UiOpen;
    public int HoverIndex = -1;

    private string _persisted = "";
    private string _persistedOrder = "";
    private bool _dirty;
    private bool _synced;   // 第一次对齐（刚读档 / 刚重新开启模组）时，背包里原有的多余工具按顺序收进工具栏，不抢“当前工具”的位置

    public bool HasPersistedData => _persisted.Length > 0 || Stashed.Count > 0;

    // ------------------------------------------------------------------ 读写

    public static ToolRackState Load(Farmer player)
    {
        var st = new ToolRackState();
        if (player.modData.TryGetValue(OrderDataKey, out string orderRaw) && !string.IsNullOrWhiteSpace(orderRaw))
            st._persistedOrder = orderRaw;

        if (player.modData.TryGetValue(ModDataKey, out string raw) && !string.IsNullOrWhiteSpace(raw))
        {
            st._persisted = raw;
            var list = RackSerializer.TryDeserialize(raw, out string? error);
            if (list == null)
            {
                st.LoadFailed = true;
                ModEntry.Instance.Monitor.Log($"读取已收纳工具失败（存档里的数据原样保留，不做改动）：{error}", LogLevel.Error);
            }
            else
            {
                foreach (var tool in list)
                {
                    if (tool != null && RackRules.IsRackable(tool) && st.Stashed.Count < MaxStashed)
                        st.Stashed.Add(tool);
                }
            }
        }

        if (int.TryParse(st._persistedOrder, NumberStyles.Integer, CultureInfo.InvariantCulture, out int order))
            st.ActiveOrderIndex = order;
        st.ActiveOrderIndex = Math.Clamp(st.ActiveOrderIndex, 0, st.Stashed.Count);
        return st;
    }

    /// <summary>把 Stashed 写进 modData（有变化才写）。</summary>
    public bool Persist(Farmer player)
    {
        if (!_dirty) return true;
        if (LoadFailed) return false;
        return WriteStashed(player, new List<Tool>(Stashed), ActiveOrderIndex);
    }

    private bool WriteStashed(Farmer player, List<Tool> list, int activeOrderIndex)
    {
        string xml = "";
        if (list.Count > 0)
        {
            xml = RackSerializer.TrySerialize(list, out string? error) ?? "";
            if (xml.Length == 0)
            {
                ModEntry.Instance.Monitor.Log($"序列化工具栏数据失败，本次不改写存档数据：{error}", LogLevel.Error);
                return false;
            }
        }

        activeOrderIndex = Math.Clamp(activeOrderIndex, 0, list.Count);

        if (xml != _persisted)
        {
            if (xml.Length == 0)
            {
                if (player.modData.ContainsKey(ModDataKey)) player.modData.Remove(ModDataKey);
            }
            else
            {
                player.modData[ModDataKey] = xml;
            }
            _persisted = xml;
        }

        string orderStr = list.Count > 0 ? activeOrderIndex.ToString(CultureInfo.InvariantCulture) : "";
        if (orderStr != _persistedOrder)
        {
            if (orderStr.Length == 0)
            {
                if (player.modData.ContainsKey(OrderDataKey)) player.modData.Remove(OrderDataKey);
            }
            else
            {
                player.modData[OrderDataKey] = orderStr;
            }
            _persistedOrder = orderStr;
        }

        Stashed.Clear();
        Stashed.AddRange(list);
        ActiveOrderIndex = list.Count > 0 ? activeOrderIndex : 0;
        _dirty = false;
        return true;
    }

    // ------------------------------------------------------------------ 轮盘顺序

    /// <summary>轮盘上按位置排列的全部工具：Stashed 里在 ActiveOrderIndex 处插入当前工具。</summary>
    public List<Tool> GetWheelTools()
    {
        var list = new List<Tool>(Stashed.Count + (Active != null ? 1 : 0));
        int insertAt = Math.Clamp(ActiveOrderIndex, 0, Stashed.Count);
        if (Active == null)
        {
            list.AddRange(Stashed);
            return list;
        }
        for (int i = 0; i <= Stashed.Count; i++)
        {
            if (i == insertAt) list.Add(Active);
            if (i < Stashed.Count) list.Add(Stashed[i]);
        }
        return list;
    }

    public int WheelIndexOf(Tool? tool)
    {
        if (tool == null) return -1;
        var order = GetWheelTools();
        for (int i = 0; i < order.Count; i++)
        {
            if (ReferenceEquals(order[i], tool)) return i;
        }
        return -1;
    }

    // ------------------------------------------------------------------ 对齐状态

    /// <summary>当前工具实际所在的背包格子；不在背包里（例如正拿在鼠标上）返回 -1。</summary>
    public int FindActiveSlot(Farmer player)
    {
        if (player == null || Active == null) return -1;
        return IndexOfRef(player.Items, Active);
    }

    /// <summary>把“背包里的工具”和“工具栏数据”对齐。幂等，可以每帧调用。</summary>
    public void Reconcile(Farmer player)
    {
        if (player == null || LoadFailed) return;

        var items = player.Items;
        while (items.Count < player.MaxItems) items.Add(null);
        if (items.Count == 0) return;

        bool changed = false;

        // 0) 当前工具是否还是一把可收纳的工具
        if (Active != null && !RackRules.IsRackable(Active))
        {
            Active = null;
            ActiveSlot = -1;
            ActiveOrderIndex = 0;
            changed = true;
        }

        // 1) 同步当前工具的位置：允许玩家随意拖动、与其他物品交换，也允许原版 Tab 换行（整行轮换）
        if (Active != null)
        {
            int at = IndexOfRef(items, Active);
            if (at >= 0)
            {
                if (at != ActiveSlot)
                {
                    ActiveSlot = at;
                    changed = true;
                }
            }
            else if (!ReferenceEquals(player.CursorSlotItem, Active))
            {
                // 既不在背包也不在鼠标上：放进箱子 / 丢到地上 / 送垃圾桶 / 交给 Clint 升级
                // ActiveSlot 与 ActiveOrderIndex 保留原值，下一步优先用这个空位、这个轮盘位置补下一把工具
                Active = null;
                changed = true;
            }
        }

        // 2) 没有当前工具：先从背包里挑一把工具（优先当前选中的格子），背包里没有工具时再从工具栏补位
        if (Active == null)
        {
            int pick = -1;
            int sel = player.CurrentToolIndex;
            if (sel >= 0 && sel < items.Count && items[sel] is Tool selected && RackRules.IsRackable(selected))
            {
                pick = sel;
            }
            else
            {
                for (int k = 0; k < items.Count; k++)
                {
                    if (items[k] is Tool tk && RackRules.IsRackable(tk))
                    {
                        pick = k;
                        break;
                    }
                }
            }

            if (pick >= 0)
            {
                Active = (Tool)items[pick];
                ActiveSlot = pick;
                ActiveOrderIndex = Math.Clamp(ActiveOrderIndex, 0, Stashed.Count);
                changed = true;
            }
            else if (Stashed.Count > 0)
            {
                int slot = FindFillSlot(player, items);
                if (slot >= 0)
                {
                    // 用离开位置对应的那把补位，其余工具在轮盘上的位置保持不动
                    int k = Math.Clamp(ActiveOrderIndex, 0, Stashed.Count - 1);
                    Tool next = Stashed[k];
                    items[slot] = next;
                    Stashed.RemoveAt(k);
                    Active = next;
                    ActiveSlot = slot;
                    ActiveOrderIndex = k;
                    _dirty = true;
                    changed = true;
                }
                // 背包没有空格：先不装备，工具留在工具栏，等有空位下一帧再补上
            }
        }

        // 3) 背包里出现了额外的工具：
        //    - 第一次对齐（启用模组 / 读档）：当前工具不动，其余工具按位置顺序收进工具栏；
        //    - 之后的运行中（从箱子取出、邮件寄来、升级归来）：新工具顶替当前工具格成为当前工具，旧工具进工具栏。
        if (!player.UsingTool && Active != null && IndexOfRef(items, Active) >= 0)
        {
            for (int k = 0; k < items.Count; k++)
            {
                if (ReferenceEquals(items[k], Active)) continue;
                if (items[k] is not Tool tk || !RackRules.IsRackable(tk)) continue;
                if (Stashed.Count >= MaxStashed) continue;                 // 工具栏满：留在背包不动
                if (!ReferenceEquals(items[ActiveSlot], Active)) break;    // 状态异常，交给下一帧

                if (!_synced)
                {
                    // 初始同步：只收进工具栏，不改变当前工具
                    var candidate0 = new List<Tool>(Stashed) { tk };
                    if (RackSerializer.TrySerialize(candidate0, out _) is not { Length: > 0 }) continue;
                    Stashed.Add(tk);
                    items[k] = null;
                    _dirty = true;
                    changed = true;
                    continue;
                }

                // 运行中新拿到的工具：先预检序列化，序列化不了的工具就留在背包里，不冒险。
                // 旧工具留在它原来的轮盘位置（插回 Stashed 的同位置），新工具排在轮盘末尾，其他工具位置不动。
                int insertAt = Math.Clamp(ActiveOrderIndex, 0, Stashed.Count);
                var nextStashed = new List<Tool>(Stashed);
                nextStashed.Insert(insertAt, Active);
                if (RackSerializer.TrySerialize(nextStashed, out _) is not { Length: > 0 }) continue;

                int activeAt = ActiveSlot;
                Tool old = Active;
                Stashed.Insert(insertAt, old);
                ActiveOrderIndex = Stashed.Count;   // 新工具放在轮盘末尾
                items[activeAt] = tk;               // 新工具占住原来工具格
                items[k] = null;                    // 旧工具只留在 Stashed 里
                Active = tk;
                _dirty = true;
                changed = true;
            }
        }

        _synced = true;
        if (_dirty || changed) Persist(player);
    }

    /// <summary>背包（0..MaxItems-1）里还有没有空格。</summary>
    public bool HasFreeSlot(Farmer player)
    {
        var items = player.Items;
        int max = Math.Min(player.MaxItems, items.Count);
        for (int i = 0; i < max; i++)
        {
            if (items[i] == null) return true;
        }
        return false;
    }

    /// <summary>
    /// 背包已满、一把新工具硬要进来时（例如 Clint 交还升级好的工具）：不占格子，直接收进工具栏。
    /// 成功返回 true。
    /// </summary>
    public bool AbsorbDirect(Farmer player, Tool tool)
    {
        if (LoadFailed || player == null || tool == null || !RackRules.IsRackable(tool)) return false;
        if (Stashed.Count >= MaxStashed) return false;

        // 背包里有当前工具：新工具顶替它成为当前工具，旧工具留在原轮盘位置，新工具排到轮盘末尾
        if (Active != null)
        {
            int at = IndexOfRef(player.Items, Active);
            if (at >= 0)
            {
                var next = new List<Tool>(Stashed);
                next.Insert(Math.Clamp(ActiveOrderIndex, 0, next.Count), Active);
                if (!WriteStashed(player, next, next.Count)) return false;
                player.Items[at] = tool;
                Active = tool;
                ActiveSlot = at;
                return true;
            }
        }

        // 没有当前工具（或当前工具正拿在鼠标上）：直接收进工具栏，等有空位时由 Reconcile 补上
        var list = new List<Tool>(Stashed) { tool };
        return WriteStashed(player, list, Math.Clamp(ActiveOrderIndex, 0, list.Count));
    }

    // ------------------------------------------------------------------ 切换

    /// <summary>用外部模组指定的工具替换当前工具（不改 CurrentToolIndex、不放音效，由调用方处理）。</summary>
    public bool SwapInForExternal(Farmer player, Tool tool)
    {
        if (Active == null || player == null || tool == null || !RackRules.IsRackable(tool)) return false;
        int idx = WheelIndexOf(tool);
        if (idx < 0) return false;
        return SwitchToWheelIndex(player, idx, selectSlot: false, playSound: false);
    }

    /// <summary>
    /// 如果当前工具在第二/三行（ActiveSlot &gt;= 12），就按原版 Tab 右移一行的方法轮换，直到它进入快捷栏第一行。
    /// 成功回到第一行返回 true。
    /// </summary>
    public bool BringActiveToHotbar(Farmer player)
    {
        if (player == null || Active == null) return false;
        var items = player.Items;
        int at = IndexOfRef(items, Active);
        if (at < 0) return false;

        int guard = 0;
        while (at >= HotbarColumns && items.Count > HotbarColumns && guard++ < 16)
        {
            // 和 Farmer.shiftToolbar(right: true) 一样：把最前面 12 格挪到末尾
            IList<Item> head = items.GetRange(0, HotbarColumns);
            items.RemoveRange(0, HotbarColumns);
            items.AddRange(head);
            at -= HotbarColumns;
        }

        ActiveSlot = at;
        return at < HotbarColumns;
    }

    /// <summary>
    /// 单击快捷键：
    ///  - 快捷栏当前没选中工具格：把选中格切到当前工具所在的格子（工具在第二/三行时先把那一行换到快捷栏）；
    ///  - 已经选中工具格：和点工具栏条目一样，切换到轮盘顺序里的下一把工具。
    /// </summary>
    public bool SelectActiveSlot(Farmer player)
    {
        if (player == null || Active == null) return false;
        if (IndexOfRef(player.Items, Active) < 0) return false;

        bool movedRow = false;
        int at = ActiveSlot;
        if (at < 0 || at >= HotbarColumns || !ReferenceEquals(player.Items[at], Active))
        {
            BringActiveToHotbar(player);
            at = ActiveSlot;
            movedRow = true;
        }
        if (at < 0 || at >= HotbarColumns) return false;

        if (player.CurrentToolIndex == at)
        {
            // 已经在工具格上：这一次按键用来切换工具（刚把工具所在行换到快捷栏时不算，留给下一次点按）
            if (movedRow)
            {
                Game1.playSound("toolSwap");
                return true;
            }

            var order = GetWheelTools();
            if (order.Count <= 1) return false;
            int cur = WheelIndexOf(Active);
            if (cur < 0) return false;
            int next = (cur + 1) % order.Count;
            return SwitchToWheelIndex(player, next, selectSlot: true, playSound: true);
        }

        player.CurrentToolIndex = at;
        Game1.playSound("toolSwap");
        return true;
    }

    /// <summary>切换到轮盘组合顺序里第 wheelIndex 个工具。轮盘上所有工具的位置保持不变。</summary>
    public bool SwitchToWheelIndex(Farmer player, int wheelIndex, bool selectSlot = true, bool playSound = true)
    {
        if (player == null || Active == null) return false;
        var order = GetWheelTools();
        if (wheelIndex < 0 || wheelIndex >= order.Count) return false;

        Tool target = order[wheelIndex];
        if (ReferenceEquals(target, Active)) return false;

        int at = IndexOfRef(player.Items, Active);
        if (at < 0) return false;   // 当前工具不在背包里（在鼠标上或已离开），不切换

        var nextStashed = new List<Tool>(order.Count - 1);
        for (int i = 0; i < order.Count; i++)
        {
            if (i != wheelIndex) nextStashed.Add(order[i]);
        }

        if (!WriteStashed(player, nextStashed, wheelIndex)) return false;

        player.Items[at] = target;
        Active = target;
        ActiveSlot = at;

        if (selectSlot)
        {
            BringActiveToHotbar(player);
            if (ActiveSlot >= 0 && ActiveSlot < HotbarColumns)
                player.CurrentToolIndex = ActiveSlot;
        }
        if (playSound) Game1.playSound("toolSwap");
        return true;
    }

    /// <summary>切换到工具栏里的某把工具（鼠标点工具栏、或快捷键用）。</summary>
    public bool SwitchTo(Farmer player, Tool tool, bool selectSlot = true, bool playSound = true)
    {
        if (Active == null || tool == null || ReferenceEquals(Active, tool)) return false;
        int idx = WheelIndexOf(tool);
        if (idx < 0) return false;
        return SwitchToWheelIndex(player, idx, selectSlot, playSound);
    }

    /// <summary>拖动轮盘上的工具：交换两个位置。不改变当前工具，只改变轮盘排列并持久化。</summary>
    public bool SwapWheelSlots(Farmer player, int fromIndex, int toIndex)
    {
        if (player == null) return false;
        var order = GetWheelTools();
        if (fromIndex < 0 || toIndex < 0 || fromIndex >= order.Count || toIndex >= order.Count) return false;
        if (fromIndex == toIndex) return false;

        int activeIdx = Active != null ? Math.Clamp(ActiveOrderIndex, 0, order.Count - 1) : -1;
        Tool tmp = order[fromIndex];
        order[fromIndex] = order[toIndex];
        order[toIndex] = tmp;

        int newActiveIdx = activeIdx;
        if (Active != null)
        {
            if (activeIdx == fromIndex) newActiveIdx = toIndex;
            else if (activeIdx == toIndex) newActiveIdx = fromIndex;
        }

        var nextStashed = new List<Tool>(order.Count - (Active != null ? 1 : 0));
        for (int i = 0; i < order.Count; i++)
        {
            if (Active != null && i == newActiveIdx) continue;
            nextStashed.Add(order[i]);
        }
        int orderForActive = Active != null ? newActiveIdx : Math.Clamp(ActiveOrderIndex, 0, nextStashed.Count);
        return WriteStashed(player, nextStashed, orderForActive);
    }

    /// <summary>工具栏里是否有这把工具。</summary>
    public bool ContainsStashed(Tool tool) => Stashed.FindIndex(t => ReferenceEquals(t, tool)) >= 0;

    /// <summary>按物品 ID 在工具栏里找工具。</summary>
    public Tool? FindStashedByToolId(string? toolId)
    {
        if (string.IsNullOrEmpty(toolId)) return null;
        foreach (var t in Stashed)
        {
            if (RackRules.MatchesId(t, toolId)) return t;
        }
        return null;
    }

    /// <summary>把一把工具从工具栏永久移除（例如交给 Clint 升级）。写盘失败时不做任何改动。</summary>
    public bool RemoveStashed(Farmer player, Tool tool)
    {
        int idx = Stashed.FindIndex(t => ReferenceEquals(t, tool));
        if (idx < 0) return false;
        var remaining = new List<Tool>(Stashed);
        remaining.RemoveAt(idx);
        int newOrder = ActiveOrderIndex;
        if (idx < newOrder) newOrder--;
        newOrder = Math.Clamp(newOrder, 0, remaining.Count);
        return WriteStashed(player, remaining, newOrder);
    }

    // ------------------------------------------------------------------ 关闭模组时的归还

    /// <summary>
    /// 把工具栏里的工具全部放回背包，并清掉 modData 里的工具栏数据。
    /// 背包放不下时，从背包末尾往前把普通物品挪到镇长家的失物招领处（Lewis 的 Lost and Found），给工具腾格子。
    /// 返回值：被挪去失物招领处的物品数量；-1 表示数据读取失败、什么都没做。
    /// </summary>
    public int RestoreToInventory(Farmer player)
    {
        UiOpen = false;
        UiPage = null;
        HoverIndex = -1;
        if (LoadFailed || player == null) return -1;

        var items = player.Items;
        while (items.Count < player.MaxItems) items.Add(null);

        var tools = new List<Tool>(Stashed);
        Stashed.Clear();
        Active = null;
        ActiveSlot = -1;
        ActiveOrderIndex = 0;
        _dirty = false;

        int evicted = 0;
        foreach (var tool in tools)
        {
            int free = FindFreeSlot(items, 0, player.MaxItems);
            if (free >= 0)
            {
                items[free] = tool;
                continue;
            }

            // 背包满了：从最后一格往前找一个普通物品挪走（不搬工具，也不搬当前工具）
            int victim = -1;
            for (int k = Math.Min(player.MaxItems, items.Count) - 1; k >= 0; k--)
            {
                Item? it = items[k];
                if (it != null && !RackRules.IsRackable(it))
                {
                    victim = k;
                    break;
                }
            }

            if (victim >= 0)
            {
                Item moved = items[victim];
                items[victim] = tool;
                SendToLostAndFound(moved);
            }
            else
            {
                // 理论上到不了这里（背包至少 12 格）：兜底也不让工具消失
                SendToLostAndFound(tool);
            }
            evicted++;
        }

        if (player.modData.ContainsKey(ModDataKey)) player.modData.Remove(ModDataKey);
        if (player.modData.ContainsKey(OrderDataKey)) player.modData.Remove(OrderDataKey);
        _persisted = "";
        _persistedOrder = "";
        return evicted;
    }

    private static void SendToLostAndFound(Item item)
    {
        if (item == null) return;
        try
        {
            var team = Game1.player.team;
            team.returnedDonations.Add(item);
            team.newLostAndFoundItems.Value = true;
        }
        catch (Exception ex)
        {
            ModEntry.Instance.Monitor.Log($"送入失物招领处失败，改为掉在脚下：{ex.Message}", LogLevel.Warn);
            try
            {
                Game1.createItemDebris(item, Game1.player.getStandingPosition(), Game1.player.FacingDirection);
            }
            catch (Exception ex2)
            {
                ModEntry.Instance.Monitor.Log($"物品掉落也失败：{ex2}", LogLevel.Error);
            }
        }
    }

    // ------------------------------------------------------------------ 小工具

    private int FindFillSlot(Farmer player, IList<Item> items)
    {
        int max = Math.Min(player.MaxItems, items.Count);
        // 优先补回当前工具原来占的格子，位置看起来更稳定
        if (ActiveSlot >= 0 && ActiveSlot < max && items[ActiveSlot] == null) return ActiveSlot;
        return FindFreeSlot(items, 0, max);
    }

    private static int IndexOfRef(IList<Item> items, Item target)
    {
        for (int i = 0; i < items.Count; i++)
        {
            if (ReferenceEquals(items[i], target)) return i;
        }
        return -1;
    }

    private static int FindFreeSlot(IList<Item> items, int start, int endExclusive)
    {
        int end = Math.Min(endExclusive, items.Count);
        for (int i = start; i < end; i++)
        {
            if (items[i] == null) return i;
        }
        return -1;
    }
}

using System;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;
using StardewModdingAPI;
using StardewModdingAPI.Events;
using StardewValley;
using StardewValley.Tools;

namespace ToolRack;

/// <summary>
/// 长按快捷键（默认 R）触发的工具轮盘：
///  - 单击：选中当前工具格（把快捷栏选中格切到工具所在的格子）。
///  - 长按：鼠标瞬移到屏幕中心并弹出轮盘，鼠标从中心滑出即可轮选工具，悬停时有放大、光圈动画和选择音效；
///    松开快捷键切换到选中的工具。
///  - 长按期间按住左键可以把一个工具拖到另一个位置交换，调整轮盘顺序（会保存到存档）。
///  - 结束或取消后鼠标回到按下前的物理位置；轮盘打开时左/右键事件会被拦截，不会误用工具。
///  - v1.4 美术：浅黄色纸面罗盘 + 木框金边 + 卷轴木杆，槽位是手绘木质格子；当前工具用槽位内圈选中红细框标记。
/// </summary>
internal static class ToolWheel
{
    public const int HoldDelayMs = 160;
    public const int SlotSize = 64;
    private const float DeadZoneMax = 48f;
    private const float MinRadius = 148f;
    private const float DiscPadding = 50f;
    private const float HoverAnimMs = 150f;

    /// <summary>槽位格子在游戏里的显示缩放（原版格子 64px，罗盘上按 48/164 的视觉比例缩到 0.85）。</summary>
    internal const float SlotVisualScale = 0.85f;

    /// <summary>槽位中心到圆心的距离与外圈半径的比例（预览图 108 / 172）。</summary>
    internal const float SlotRingRatio = 108f / 172f;

    private const float HubRatio = 43f / 172f;
    private const float PointerRatio = 64f / 172f;
    private const float StudRingRatio = 160.5f / 172f;

    // 配色取自「方案 B：浅黄纸面罗盘」预览图
    private static readonly Color Outline = new(47, 26, 12);
    private static readonly Color WoodBase = new(154, 98, 56);
    private static readonly Color WoodLight = new(213, 156, 101);
    private static readonly Color GoldRim = new(217, 162, 87);
    private static readonly Color GoldBright = new(255, 226, 158);
    private static readonly Color PaperLine = new(199, 161, 85);
    private static readonly Color StitchColor = new(183, 140, 74);
    private static readonly Color PaperSpot = new(220, 192, 111);
    private static readonly Color ScrollText = new(74, 43, 20);
    private static readonly Color ScrollTextShadow = new(205, 179, 119);

    private static readonly Color SlotWood = new(195, 138, 83);
    private static readonly Color SlotWoodActive = new(207, 150, 92);
    private static readonly Color SlotTop = new(241, 196, 143);
    private static readonly Color SlotTopActive = new(248, 210, 160);
    private static readonly Color SlotLeft = new(231, 183, 128);
    private static readonly Color SlotLeftActive = new(239, 197, 144);
    private static readonly Color SlotBottom = new(138, 88, 52);
    private static readonly Color SlotRight = new(149, 97, 59);
    private static readonly Color SlotRecess = new(167, 108, 63);
    private static readonly Color SlotRecessShade = new(126, 78, 44);
    private static readonly Color SlotRecessShade2 = new(137, 87, 51);
    private static readonly Color SlotRecessLight = new(201, 144, 91);
    private static readonly Color SlotRecessLight2 = new(189, 132, 80);
    private static readonly Color ActiveRed = new(184, 64, 44);
    private static readonly Color ActiveRedLight = new(224, 112, 78);

    private static readonly Color FrameGold = new(233, 185, 109);
    private static readonly Color FrameGoldHi = new(255, 241, 196);
    private static readonly Color FrameGoldLeft = new(255, 232, 178);
    private static readonly Color FrameGoldBottom = new(168, 117, 61);
    private static readonly Color FrameGoldRight = new(185, 133, 71);

    private static readonly Color RodWood = new(165, 106, 62);
    private static readonly Color RodHighlight = new(224, 167, 114);
    private static readonly Color RodKnobHi = new(255, 232, 179);

    private static readonly Color ScrollPaper = new(249, 233, 176);
    private static readonly Color ScrollTop = new(239, 215, 149);
    private static readonly Color ScrollLeft = new(240, 217, 151);
    private static readonly Color ScrollRight = new(227, 198, 124);
    private static readonly Color ScrollSpot = new(230, 208, 148);

    private static readonly Color HintWood = new(125, 75, 41);
    private static readonly Color HintHighlight = new(185, 128, 77);
    private static readonly Color HintShade = new(91, 54, 29);
    private static readonly Color HintText = new(255, 236, 205);

    private static readonly Color StudColor = new(217, 164, 92);
    private static readonly Color StudHighlight = new(255, 231, 176);

    private static readonly float[] Sides = { -1f, 1f };

    // 纸面上的淡色斑点（预览图坐标，乘比例后画到游戏里）
    private static readonly Vector3[] PaperSpots =
    {
        new(-92f, -70f, 7f), new(64f, -96f, 5f), new(104f, 38f, 8f), new(-58f, 104f, 6f),
        new(-116f, 26f, 4f), new(12f, -122f, 4f), new(88f, 84f, 5f), new(-24f, 88f, 3f),
    };

    private enum Phase { Idle, Holding, Open }

    private static Phase _phase = Phase.Idle;
    private static double _pressedAtMs;
    private static bool _openTried;
    private static Point _savedRaw;
    private static Vector2 _center;
    private static int _uiWidth;
    private static int _uiHeight;

    private static int _hoverIndex = -1;
    private static double _hoverChangedAtMs;
    private static double _lastHoverSoundAt = -1000;

    // 拖动重排
    private static bool _dragging;
    private static int _dragIndex = -1;
    private static int _dragTarget = -1;
    private static bool _mouseWasDown;

    private static int _errorLogs;

    // 程序绘制的圆形 / 纸面 / 光晕 / 指针贴图（不依赖外部素材）
    private static GraphicsDevice? _texDevice;
    private static Texture2D? _discTex;
    private static Texture2D? _ringHairTex;
    private static Texture2D? _stepDiscTex;
    private static Texture2D? _paperTex;
    private static Texture2D? _glowTex;
    private static Texture2D? _arrowTex;

    public static bool IsOpen => _phase == Phase.Open;

    private static double NowMs
    {
        get
        {
            try
            {
                if (Game1.currentGameTime != null) return Game1.currentGameTime.TotalGameTime.TotalMilliseconds;
            }
            catch
            {
                // 游戏尚未初始化时忽略
            }
            return Environment.TickCount64;
        }
    }

    // ------------------------------------------------------------------ 输入

    /// <summary>轮盘/长按期间拦截鼠标左右键，避免误触使用当前工具。</summary>
    public static void OnButtonPressed(ButtonPressedEventArgs e)
    {
        if (_phase == Phase.Idle) return;
        if (e.Button == SButton.MouseLeft || e.Button == SButton.MouseRight)
            ModEntry.Instance.Helper.Input.Suppress(e.Button);
    }

    /// <summary>直接读系统鼠标左键状态：轮盘期间 SMAPI 会屏蔽左键，不能依赖它的事件标志。</summary>
    private static bool IsLeftMouseDown()
    {
        try
        {
            return Mouse.GetState().LeftButton == ButtonState.Pressed;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>每帧（UpdateTicked）调用。</summary>
    public static void Update()
    {
        try
        {
            UpdateCore();
        }
        catch (Exception ex)
        {
            if (_errorLogs++ < 5) ModEntry.Instance?.Monitor.Log($"工具轮盘更新出错（已取消）：{ex}", LogLevel.Error);
            Reset(true);
        }
    }

    private static void UpdateCore()
    {
        var st = ModEntry.State;
        Farmer? player = Game1.player;
        if (!Context.IsWorldReady || player == null || !ModEntry.Config.Enabled || st == null || st.LoadFailed || !Context.IsPlayerFree)
        {
            if (_phase != Phase.Idle) Reset(true);
            return;
        }

        double now = NowMs;
        bool down = ModEntry.Config.SwitchKey.IsDown();

        if (_phase == Phase.Idle)
        {
            if (ModEntry.Config.SwitchKey.JustPressed())
            {
                _phase = Phase.Holding;
                _pressedAtMs = now;
                _openTried = false;
            }
            return;
        }

        if (_phase == Phase.Holding)
        {
            if (!down)
            {
                _phase = Phase.Idle;
                st!.SelectActiveSlot(player);
                return;
            }
            if (!_openTried && now - _pressedAtMs >= HoldDelayMs)
            {
                _openTried = true;
                TryOpenWheel(st!, player);
            }
            return;
        }

        // 轮盘已打开
        if (!down)
        {
            CloseWheel(st!, player, confirm: true);
            return;
        }
        UpdateOpen(st!, player, now);
    }

    private static bool TryOpenWheel(ToolRackState st, Farmer player)
    {
        if (st.Active == null || st.Stashed.Count == 0) return false;
        var order = st.GetWheelTools();
        if (order.Count < 2) return false;

        float uiScale = Game1.options != null ? Game1.options.uiScale : 1f;
        if (uiScale <= 0f) uiScale = 1f;
        var vp = Game1.graphics.GraphicsDevice.Viewport;
        _uiWidth = (int)MathF.Round(vp.Width / uiScale);
        _uiHeight = (int)MathF.Round(vp.Height / uiScale);
        if (_uiWidth <= 0 || _uiHeight <= 0) return false;

        _center = new Vector2(_uiWidth / 2f, _uiHeight / 2f);
        _savedRaw = Game1.getMousePositionRaw();
        Game1.setMousePosition((int)MathF.Round(_center.X), (int)MathF.Round(_center.Y), true);

        _hoverIndex = -1;
        _hoverChangedAtMs = NowMs;
        _dragging = false;
        _dragIndex = -1;
        _dragTarget = -1;
        _mouseWasDown = IsLeftMouseDown();
        _phase = Phase.Open;
        StopLocalPlayer(player);
        Game1.playSound("toolSwap");
        return true;
    }

    /// <summary>停下本地玩家：清空移动方向并收住脚步/骑乘动画，避免轮盘弹出后角色顺着原方向继续走。</summary>
    private static void StopLocalPlayer(Farmer player)
    {
        try
        {
            player.Halt();
            player.movementDirections.Clear();
        }
        catch
        {
            // 场景切换等极端情况下玩家状态可能不完整，忽略
        }
    }

    private static void UpdateOpen(ToolRackState st, Farmer player, double now)
    {
        var order = st.GetWheelTools();
        int n = order.Count;
        if (n == 0 || st.Active == null)
        {
            Reset(true);
            return;
        }

        float radius = RadiusFor(n, _uiWidth, _uiHeight);
        float deadZone = DeadZoneFor(radius);
        Vector2 mouse = new(Game1.getMouseX(true), Game1.getMouseY(true));
        Vector2 delta = mouse - _center;
        int hit = HitTest(n, delta, delta.Length(), deadZone);

        bool mouseDown = IsLeftMouseDown();
        bool justPressed = mouseDown && !_mouseWasDown;

        if (!_dragging)
        {
            if (justPressed && hit >= 0)
            {
                _dragging = true;
                _dragIndex = hit;
                _dragTarget = hit;
                Game1.playSound("pickUpItem");
            }
        }
        else
        {
            _dragTarget = hit;
            if (!mouseDown)
            {
                int from = _dragIndex;
                int to = _dragTarget;
                _dragging = false;
                _dragIndex = -1;
                _dragTarget = -1;

                bool swapped = from >= 0 && to >= 0 && to != from && st.SwapWheelSlots(player, from, to);
                Game1.playSound(swapped ? "stoneStep" : "cancel");
            }
        }

        int newHover = _dragging ? _dragTarget : hit;
        SetHover(newHover, now);
        _mouseWasDown = mouseDown;
    }

    private static void SetHover(int index, double now)
    {
        if (index == _hoverIndex) return;
        _hoverIndex = index;
        _hoverChangedAtMs = now;
        if (index >= 0 && now - _lastHoverSoundAt >= 45)
        {
            _lastHoverSoundAt = now;
            Game1.playSound("dwop");
        }
    }

    private static void CloseWheel(ToolRackState st, Farmer player, bool confirm)
    {
        bool wasDragging = _dragging;
        int chosen = -1;
        bool wasCurrent = false;

        if (confirm && !_dragging && _hoverIndex >= 0)
        {
            var order = st.GetWheelTools();
            if (_hoverIndex < order.Count)
            {
                if (ReferenceEquals(order[_hoverIndex], st.Active)) wasCurrent = true;
                else chosen = _hoverIndex;
            }
        }

        ResetState(restoreMouse: true);

        if (!confirm) return;
        if (wasDragging)
        {
            Game1.playSound("cancel");
            return;
        }
        if (chosen >= 0 && st.SwitchToWheelIndex(player, chosen, selectSlot: true, playSound: true))
            return;

        _ = wasCurrent;
        Game1.playSound("cancel");
    }

    /// <summary>取消轮盘/长按并恢复鼠标位置（读档、回标题、关闭模组、打开菜单等场合调用）。</summary>
    public static void Reset(bool restoreMouse = true)
    {
        ResetState(restoreMouse);
    }

    private static void ResetState(bool restoreMouse)
    {
        bool wasOpen = _phase == Phase.Open;
        _phase = Phase.Idle;
        _openTried = false;
        _hoverIndex = -1;
        _dragging = false;
        _dragIndex = -1;
        _dragTarget = -1;
        _mouseWasDown = false;

        if (wasOpen)
        {
            if (restoreMouse)
            {
                try
                {
                    Game1.setMousePositionRaw(_savedRaw.X, _savedRaw.Y);
                }
                catch (Exception ex)
                {
                    if (_errorLogs++ < 5) ModEntry.Instance?.Monitor.Log($"恢复鼠标位置失败：{ex.Message}", LogLevel.Trace);
                }
            }

            // 轮盘期间玩家操控被暂停，恢复前把旧输入状态对齐到当前，避免恢复那一帧误判按键/鼠标按下或松开
            try
            {
                Game1.oldKBState = Game1.input.GetKeyboardState();
                Game1.oldMouseState = Game1.input.GetMouseState();
            }
            catch
            {
                // 输入状态不可用时忽略
            }
        }
    }

    // ------------------------------------------------------------------ 几何

    private static float DesiredRadius(int count)
    {
        return MathF.Max(MinRadius, count * (SlotSize + 10f) / (2f * MathF.PI) + 18f);
    }

    internal static float RadiusFor(int count, int uiWidth, int uiHeight)
    {
        float desired = DesiredRadius(count);
        float max = MathF.Max(72f, MathF.Min(uiWidth, uiHeight) * 0.5f - 84f);
        return MathF.Min(desired, max);
    }

    private static float SlotScaleFor(int count, int uiWidth, int uiHeight)
    {
        float desired = DesiredRadius(count);
        float radius = RadiusFor(count, uiWidth, uiHeight);
        return desired <= 0f ? 1f : Math.Clamp(radius / desired, 0.55f, 1f);
    }

    private static float DeadZoneFor(float radius)
    {
        return MathF.Min(DeadZoneMax, radius * 0.38f);
    }

    /// <summary>轮盘中心徽章的视觉半径（预览图 43 / 172 外圈）。</summary>
    internal static float HubRadius(float discRadius)
    {
        return discRadius * HubRatio;
    }

    /// <summary>指向悬停条目的金色指针离中心的距离（预览图 64 / 172 外圈）。</summary>
    internal static float PointerRadius(float discRadius)
    {
        return discRadius * PointerRatio;
    }

    private static float EntryAngle(int index, int count)
    {
        return -MathF.PI / 2f + index * (2f * MathF.PI / count);
    }

    private static Vector2 Direction(float angle)
    {
        return new Vector2(MathF.Cos(angle), MathF.Sin(angle));
    }

    internal static int HitTest(int count, Vector2 delta, float distance, float deadZone)
    {
        if (count <= 0) return -1;
        if (count == 1) return 0;
        if (distance < deadZone) return -1;
        float angle = MathF.Atan2(delta.Y, delta.X);
        float step = 2f * MathF.PI / count;
        float rel = angle + MathF.PI / 2f;
        rel %= 2f * MathF.PI;
        if (rel < 0f) rel += 2f * MathF.PI;
        int idx = (int)MathF.Round(rel / step);
        return ((idx % count) + count) % count;
    }

    // ------------------------------------------------------------------ 绘制

    /// <summary>在 Display.RenderedHud 里调用。</summary>
    public static void Draw(SpriteBatch b)
    {
        if (_phase != Phase.Open) return;
        try
        {
            DrawCore(b);
        }
        catch (Exception ex)
        {
            if (_errorLogs++ < 5) ModEntry.Instance?.Monitor.Log($"绘制工具轮盘出错：{ex}", LogLevel.Error);
        }
    }

    private static void DrawCore(SpriteBatch b)
    {
        var st = ModEntry.State;
        if (st == null || st.LoadFailed || st.Active == null || _uiWidth <= 0 || _uiHeight <= 0) return;
        var order = st.GetWheelTools();
        int n = order.Count;
        if (n == 0) return;

        EnsureTextures();
        if (_discTex == null || _ringHairTex == null || _stepDiscTex == null
            || _paperTex == null || _glowTex == null || _arrowTex == null)
            return;

        double now = NowMs;
        float radius = RadiusFor(n, _uiWidth, _uiHeight);
        float slotScale = SlotScaleFor(n, _uiWidth, _uiHeight);
        float discR = radius + DiscPadding * slotScale;
        Vector2 c = _center;
        float k = discR / 172f;                    // 预览图 -> 游戏内尺寸比例
        float faceR = discR - 23f * k;             // 浅黄纸面半径（预览图 149 / 172）
        float slotRing = discR * SlotRingRatio;    // 槽位环半径（预览图 108 / 172）
        float tileScale = slotScale * SlotVisualScale;
        float baseTile = SlotSize * tileScale;

        // 1) 轻微压暗背景，把注意力集中到轮盘
        b.Draw(Game1.staminaRect, new Rectangle(0, 0, _uiWidth, _uiHeight), new Color(12, 8, 4) * 0.30f);

        // 2) 外圈：投影 / 像素台阶深棕轮廓 / 木框倒角 / 金边 / 深色内线
        DrawStepped(b, c + new Vector2(0f, 7f * slotScale), discR + 2f * slotScale, Color.Black * 0.42f);
        DrawStepped(b, c, discR, Outline);
        DrawStepped(b, c, discR - 4f * k, WoodBase);
        DrawStepped(b, c + new Vector2(-1.6f * k, -2.4f * k), discR - 7f * k, WoodLight);
        DrawStepped(b, c + new Vector2(0f, 1f * k), discR - 8f * k, WoodBase);
        DrawStepped(b, c, discR - 15f * k, Outline);
        DrawStepped(b, c, discR - 17.5f * k, GoldRim);
        DrawStepped(b, c, discR - 20.5f * k, new Color(107, 67, 38));

        // 3) 浅黄纸面（接近背包格底色，左上略亮、右下偏深黄）
        DrawCircle(b, _paperTex, c, faceR, Color.White);

        // 纸面边缘、缝线虚线圈与内圈淡线
        DrawCircle(b, _ringHairTex, c, faceR - 1.5f * k, PaperLine * 0.6f);
        DrawDashedRing(b, c, faceR * (142.5f / 149f), 1.6f * k, StitchColor * 0.8f, 64);
        DrawCircle(b, _ringHairTex, c, faceR * (138f / 149f), new Color(210, 180, 107) * 0.6f);

        // 纸面淡斑点
        foreach (var spot in PaperSpots)
        {
            Vector2 p = c + new Vector2(spot.X * k, spot.Y * k);
            DrawCircle(b, _discTex, p, spot.Z * k, PaperSpot * 0.30f);
        }

        float hubR = HubRadius(discR);

        // 4) 罗盘分隔线 / 小菱形刻度 / 外沿金色铆钉（都落在两条槽位之间的角度上）
        if (n <= 12)
        {
            for (int i = 0; i < n; i++)
            {
                float a = EntryAngle(i, n) + MathF.PI / n;
                Vector2 dir = Direction(a);
                Vector2 p0 = c + dir * (hubR + 10f * k);
                Vector2 p1 = c + dir * (faceR - 14f * k);
                DrawLine(b, p0, p1, 1.8f * slotScale, new Color(160, 122, 75) * 0.55f);

                if (n <= 10)
                {
                    Vector2 dp = c + dir * (faceR * (128f / 149f));
                    b.Draw(Game1.staminaRect, dp, null, new Color(176, 127, 74) * 0.7f,
                        MathF.PI / 4f, new Vector2(0.5f, 0.5f), new Vector2(5f * k, 5f * k), SpriteEffects.None, 0f);
                }
            }
        }

        for (int i = 0; i < n; i++)
        {
            float a = EntryAngle(i, n) + MathF.PI / n;
            Vector2 sp = c + Direction(a) * (discR * StudRingRatio);
            DrawCircle(b, _discTex, sp, 5.2f * k, Outline);
            DrawCircle(b, _discTex, sp, 3.5f * k, StudColor);
            DrawCircle(b, _discTex, sp + new Vector2(-1f * k, -1f * k), 1.3f * k, StudHighlight);
        }

        // 5) 悬停动画参数
        float hoverAnimT = Math.Clamp((float)((now - _hoverChangedAtMs) / HoverAnimMs), 0f, 1f);
        float hoverAnim = EaseOutBack(hoverAnimT);
        float hoverEase = EaseOut(hoverAnimT);
        float idlePulse = 0.5f + 0.5f * MathF.Sin((float)((now % 1400) / 1400.0 * (2.0 * Math.PI)));
        float hoverBoost = 0.06f * hoverAnim + 0.012f * idlePulse;
        float hoverShift = 9f * slotScale * hoverEase;

        // 悬停光晕（画在所有槽位之前，避免盖住其他格子）
        bool hoverIsDragSource = _dragging && _hoverIndex == _dragIndex;
        if (_hoverIndex >= 0 && _hoverIndex < n && !hoverIsDragSource)
        {
            Vector2 hc = c + Direction(EntryAngle(_hoverIndex, n)) * (slotRing + hoverShift);
            DrawCircle(b, _glowTex, hc, baseTile * 1.18f, new Color(255, 243, 189) * (0.55f + 0.25f * idlePulse));
        }

        // 6) 轮盘槽位
        for (int i = 0; i < n; i++)
        {
            Tool tool = order[i];
            if (tool == null) continue;

            bool isDragSource = _dragging && i == _dragIndex;
            bool isDragTarget = _dragging && i == _dragTarget && i != _dragIndex;
            bool hovered = _hoverIndex == i && !isDragSource;
            bool isActive = ReferenceEquals(tool, st.Active);

            float ang = EntryAngle(i, n);
            Vector2 dir = Direction(ang);
            float scale = tileScale * (1f + (hovered ? hoverBoost : 0f));
            Vector2 center = c + dir * (slotRing + (hovered ? hoverShift : 0f));
            float tileSize = SlotSize * scale;

            if (hovered || isDragTarget)
            {
                float frameAlpha = isDragTarget && !hovered ? 0.72f + 0.25f * idlePulse : 1f;
                DrawSlotFrame(b, center, tileSize, frameAlpha);
            }

            float alpha = isDragSource ? 0.32f : 1f;
            DrawSlotTile(b, center, tileSize, isActive && !isDragSource, alpha);

            if (isDragSource)
            {
                // 拖动时原位置留一个暗淡的虚位，指针/图标由拖动副本跟随鼠标
                continue;
            }

            // 工具图标（drawInMenu 以 location + (32,32) 为圆心，因此中心始终对齐格子）
            tool.drawInMenu(b, center - new Vector2(32f, 32f), scale, 1f, 0.9f, StackDrawType.Hide, Color.White, true);
        }

        // 7) 拖动中的图标跟随鼠标
        if (_dragging && _dragIndex >= 0 && _dragIndex < n)
        {
            Tool dragTool = order[_dragIndex];
            Vector2 cursor = new(Game1.getMouseX(true), Game1.getMouseY(true));
            float gs = tileScale * 1.06f * (1f + 0.03f * idlePulse);
            float ghostSize = SlotSize * gs;

            DrawCircle(b, _discTex, cursor + new Vector2(0f, 4f * slotScale), ghostSize * 0.72f, Color.Black * 0.32f);
            DrawSlotFrame(b, cursor, ghostSize, 1f);
            DrawSlotTile(b, cursor, ghostSize, false, 0.97f);
            dragTool.drawInMenu(b, cursor - new Vector2(32f, 32f), gs, 1f, 0.95f, StackDrawType.Hide, Color.White, true);
        }

        // 8) 中心徽章：木框金边 + 浅黄纸面 + 虚线缝圈 + 当前/悬停工具预览
        DrawCircle(b, _discTex, c + new Vector2(0f, 4f * k), 42f * k, new Color(95, 66, 38) * 0.30f);
        DrawStepped(b, c, 43f * k, Outline);
        DrawStepped(b, c, 40f * k, GoldRim);
        DrawStepped(b, c + new Vector2(-1f * k, -1.5f * k), 38.5f * k, new Color(255, 227, 170));
        DrawStepped(b, c + new Vector2(0f, 0.8f * k), 38f * k, GoldRim);
        DrawStepped(b, c, 35f * k, Outline);
        DrawCircle(b, _paperTex, c, 32.5f * k, Color.White);
        DrawDashedRing(b, c, 28f * k, 1.4f * k, new Color(180, 138, 76) * 0.85f, 22);

        Tool? preview = _hoverIndex >= 0 && _hoverIndex < n ? order[_hoverIndex] : st.Active;
        if (preview != null)
        {
            float previewScale = slotScale * 0.72f * (1f + 0.06f * hoverEase * (_hoverIndex >= 0 ? 1f : 0f));
            preview.drawInMenu(b, c - new Vector2(32f, 32f), previewScale, 0.96f, 0.92f, StackDrawType.Hide, Color.White, true);
        }

        // 9) 指向悬停条目的金色小指针（上下轻晃）
        if (!_dragging && _hoverIndex >= 0 && _hoverIndex < n)
        {
            float a = EntryAngle(_hoverIndex, n);
            float bob = MathF.Sin((float)((now % 1300) / 1300.0 * (2.0 * Math.PI))) * 2.2f * slotScale;
            Vector2 pp = c + Direction(a) * (PointerRadius(discR) + bob);
            float arrowScale = 0.5f * slotScale * k;
            b.Draw(_arrowTex, pp, null, Color.White, a + MathF.PI / 2f, new Vector2(24f, 24f),
                arrowScale, SpriteEffects.None, 0f);
        }

        // 10) 文本：工具名（卷轴）+ 操作提示（深木条）
        string title;
        if (_dragging && _dragIndex >= 0 && _dragIndex < n)
        {
            string a = order[_dragIndex]?.DisplayName ?? "";
            string b2 = _dragTarget >= 0 && _dragTarget < n && _dragTarget != _dragIndex ? order[_dragTarget]?.DisplayName ?? "" : "-";
            title = a + "  >  " + b2;
        }
        else if (_hoverIndex >= 0 && _hoverIndex < n)
        {
            title = order[_hoverIndex]?.DisplayName ?? "";
        }
        else
        {
            title = st.Active?.DisplayName ?? "";
        }

        string hint = _dragging
            ? T("wheel.hint.drag")
            : (_hoverIndex >= 0 ? T("wheel.hint.release") : T("wheel.hint.move"));

        DrawBanner(b, c, discR, k, title, hint);
    }

    // ------------------------------------------------------------------ 槽位与文字牌

    private static Rectangle RectAt(float x, float y, float w, float h)
    {
        return new Rectangle(
            (int)MathF.Round(x),
            (int)MathF.Round(y),
            Math.Max(1, (int)MathF.Round(w)),
            Math.Max(1, (int)MathF.Round(h)));
    }

    /// <summary>以 center 为原点、按 48px 槽位单位 u 摆放矩形。</summary>
    private static Rectangle RelRect(Vector2 center, float u, float x, float y, float w, float h)
    {
        return RectAt(center.X + x * u, center.Y + y * u, w * u, h * u);
    }

    private static void Fill(SpriteBatch b, Rectangle rect, Color color)
    {
        b.Draw(Game1.staminaRect, rect, color);
    }

    /// <summary>悬停 / 拖动目标的金色粗框（比槽位大一圈，画在槽位下面）。</summary>
    private static void DrawSlotFrame(SpriteBatch b, Vector2 center, float tileSize, float alpha)
    {
        float u = tileSize / 48f;
        Fill(b, RelRect(center, u, -31f, -31f, 62f, 62f), Outline * alpha);
        Fill(b, RelRect(center, u, -28f, -28f, 56f, 56f), FrameGold * alpha);
        Fill(b, RelRect(center, u, -28f, -28f, 56f, 4f), FrameGoldHi * alpha);
        Fill(b, RelRect(center, u, -28f, -28f, 4f, 56f), FrameGoldLeft * alpha);
        Fill(b, RelRect(center, u, -28f, 24f, 56f, 4f), FrameGoldBottom * alpha);
        Fill(b, RelRect(center, u, 24f, -28f, 4f, 56f), FrameGoldRight * alpha);
    }

    /// <summary>手绘木质格子：深棕轮廓、受光/背光倒角、内凹图标槽；当前工具加一条选中红细内框。</summary>
    private static void DrawSlotTile(SpriteBatch b, Vector2 center, float tileSize, bool active, float alpha)
    {
        float u = tileSize / 48f;

        // 投影
        Fill(b, RelRect(center, u, -21f, -20f, 48f, 48f), Color.Black * (0.45f * alpha));

        // 外框与木面
        Fill(b, RelRect(center, u, -24f, -24f, 48f, 48f), Outline * alpha);
        Fill(b, RelRect(center, u, -21f, -21f, 42f, 42f), (active ? SlotWoodActive : SlotWood) * alpha);
        Fill(b, RelRect(center, u, -21f, -21f, 42f, 4f), (active ? SlotTopActive : SlotTop) * alpha);
        Fill(b, RelRect(center, u, -21f, -21f, 4f, 42f), (active ? SlotLeftActive : SlotLeft) * alpha);
        Fill(b, RelRect(center, u, -21f, 17f, 42f, 4f), SlotBottom * alpha);
        Fill(b, RelRect(center, u, 17f, -21f, 4f, 42f), SlotRight * alpha);

        // 内凹图标槽
        Fill(b, RelRect(center, u, -14f, -14f, 28f, 28f), SlotRecess * alpha);
        Fill(b, RelRect(center, u, -14f, -14f, 28f, 3f), SlotRecessShade * (0.85f * alpha));
        Fill(b, RelRect(center, u, -14f, -14f, 2.5f, 28f), SlotRecessShade2 * (0.6f * alpha));
        Fill(b, RelRect(center, u, -14f, 11f, 28f, 3f), SlotRecessLight * (0.75f * alpha));
        Fill(b, RelRect(center, u, 11.5f, -14f, 2.5f, 28f), SlotRecessLight2 * (0.6f * alpha));

        if (active)
        {
            // 当前工具：不再用紫色小圆点，改成槽位木面上的一圈原版选中红细框（和快捷栏红色数字呼应）
            Color red = ActiveRed * alpha;
            Fill(b, RelRect(center, u, -18.2f, -18.2f, 36.4f, 2.4f), red);
            Fill(b, RelRect(center, u, -18.2f, 15.8f, 36.4f, 2.4f), red);
            Fill(b, RelRect(center, u, -18.2f, -18.2f, 2.4f, 36.4f), red);
            Fill(b, RelRect(center, u, 15.8f, -18.2f, 2.4f, 36.4f), red);
            Fill(b, RelRect(center, u, -17f, -18.2f, 34f, 0.9f), ActiveRedLight * (0.65f * alpha));
        }
    }

    /// <summary>挂在下方的卷轴 + 深木提示条（方案 B）；文字宽度超出时会把牌子加宽，太长则自动缩字。</summary>
    private static void DrawBanner(SpriteBatch b, Vector2 c, float discR, float k, string title, string hint)
    {
        Texture2D discTex = _discTex!;

        // 名称牌（浅黄纸卷）
        float titleScale = 0.95f;
        float titleBaseW = Game1.smallFont.MeasureString(title).X;
        float maxScrollW = MathF.Max(140f, _uiWidth - 24f * k);
        float scrollW = MathF.Max(228f * k, titleBaseW * titleScale + 64f * k);
        if (scrollW > maxScrollW)
        {
            scrollW = maxScrollW;
            float fit = (scrollW - 44f * k) / MathF.Max(1f, titleBaseW);
            titleScale = MathF.Max(0.55f, MathF.Min(titleScale, fit));
        }
        Vector2 titleSize = Game1.smallFont.MeasureString(title) * titleScale;

        // 提示牌（深木底浅字）
        float maxHintW = MathF.Max(150f, _uiWidth - 20f * k);
        float hintScale = 0.74f;
        float hintBaseW = Game1.smallFont.MeasureString(hint).X;
        float hintW = MathF.Max(304f * k, hintBaseW * hintScale + 44f * k);
        if (hintW > maxHintW)
        {
            hintW = maxHintW;
            float fit = (hintW - 30f * k) / MathF.Max(1f, hintBaseW);
            hintScale = MathF.Max(0.5f, MathF.Min(hintScale, fit));
        }
        Vector2 hintSize = Game1.smallFont.MeasureString(hint) * hintScale;

        // 位置：卷轴压住外圈下沿一点，和预览图一致；底部留 14k 安全边距，屏幕矮时整体上移
        float maxBodyTop = _uiHeight - 14f * k - 92f * k;
        float bodyTop = MathF.Min(c.Y + discR - 8f * k, maxBodyTop);

        // 木杆
        float rodW = scrollW + 24f * k;
        float rodH = 12f * k;
        float rodX = c.X - rodW / 2f;
        float rodY = bodyTop - 8f * k;
        Fill(b, RectAt(rodX, rodY, rodW, rodH), Outline);
        Fill(b, RectAt(rodX + 4f * k, rodY + 3f * k, rodW - 8f * k, 6f * k), RodWood);
        Fill(b, RectAt(rodX + 4f * k, rodY + 3f * k, rodW - 8f * k, 1.8f * k), RodHighlight);
        foreach (float side in Sides)
        {
            Vector2 knob = new(c.X + side * (rodW / 2f - 8f * k), rodY + 6f * k);
            DrawCircle(b, discTex, knob, 5f * k, Outline);
            DrawCircle(b, discTex, knob, 3.2f * k, GoldRim);
            DrawCircle(b, discTex, knob + new Vector2(-1f * k, -1f * k), 1.2f * k, RodKnobHi);
        }

        // 卷面投影与轮廓
        Fill(b, RectAt(c.X - scrollW / 2f + 2f * k, bodyTop + 6f * k, scrollW, 52f * k), Color.Black * 0.38f);
        Fill(b, RectAt(c.X - scrollW / 2f, bodyTop, scrollW, 52f * k), Outline);

        // 浅黄纸面
        float paperX = c.X - scrollW / 2f + 3f * k;
        float paperY = bodyTop + 3f * k;
        float paperW = scrollW - 6f * k;
        float paperH = 44f * k;
        Fill(b, RectAt(paperX, paperY, paperW, paperH), ScrollPaper);
        Fill(b, RectAt(paperX, paperY, paperW, 3.4f * k), ScrollTop);
        Fill(b, RectAt(paperX, paperY, 3f * k, paperH), ScrollLeft);
        Fill(b, RectAt(paperX + paperW - 3f * k, paperY, 3f * k, paperH), ScrollRight);

        // 纸面小斑点
        DrawCircle(b, discTex, new Vector2(paperX + paperW * 0.20f, paperY + paperH * 0.58f), 2.6f * k, ScrollSpot * 0.75f);
        DrawCircle(b, discTex, new Vector2(paperX + paperW * 0.78f, paperY + paperH * 0.72f), 2.1f * k, ScrollSpot * 0.65f);
        DrawCircle(b, discTex, new Vector2(paperX + paperW * 0.62f, paperY + paperH * 0.25f), 1.8f * k, ScrollSpot * 0.65f);

        // 工具名（深棕字 + 浅色压印影）
        float titleX = c.X - titleSize.X / 2f;
        float titleY = paperY + (paperH - titleSize.Y) / 2f;
        b.DrawString(Game1.smallFont, title, new Vector2(titleX + 1.2f * k, titleY + 1.6f * k),
            ScrollTextShadow, 0f, Vector2.Zero, titleScale, SpriteEffects.None, 0f);
        b.DrawString(Game1.smallFont, title, new Vector2(titleX, titleY),
            ScrollText, 0f, Vector2.Zero, titleScale, SpriteEffects.None, 0f);

        // 提示条
        float hintTop = bodyTop + 64f * k;
        Fill(b, RectAt(c.X - hintW / 2f, hintTop + 3f * k, hintW, 28f * k), Color.Black * 0.38f);
        Fill(b, RectAt(c.X - hintW / 2f, hintTop, hintW, 28f * k), Outline);
        float hx = c.X - hintW / 2f + 3f * k;
        float hy = hintTop + 3f * k;
        float hw = hintW - 6f * k;
        float hh = 22f * k;
        Fill(b, RectAt(hx, hy, hw, hh), HintWood);
        Fill(b, RectAt(hx, hy, hw, 2.6f * k), HintHighlight);
        Fill(b, RectAt(hx, hy + hh - 3f * k, hw, 3f * k), HintShade);

        float hintX = c.X - hintSize.X / 2f;
        float hintY = hy + (hh - hintSize.Y) / 2f;
        b.DrawString(Game1.smallFont, hint, new Vector2(hintX, hintY),
            HintText, 0f, Vector2.Zero, hintScale, SpriteEffects.None, 0f);
    }

    // ------------------------------------------------------------------ 绘制辅助

    private static void DrawStepped(SpriteBatch b, Vector2 center, float radius, Color color)
    {
        if (_stepDiscTex != null) DrawCircle(b, _stepDiscTex, center, radius, color);
    }

    private static void DrawDashedRing(SpriteBatch b, Vector2 center, float radius, float thickness, Color color, int dashes)
    {
        if (radius <= 1f || dashes <= 0) return;
        float step = 2f * MathF.PI / dashes;
        for (int i = 0; i < dashes; i++)
        {
            float a0 = i * step;
            float a1 = a0 + step * 0.45f;
            Vector2 p0 = center + new Vector2(MathF.Cos(a0), MathF.Sin(a0)) * radius;
            Vector2 p1 = center + new Vector2(MathF.Cos(a1), MathF.Sin(a1)) * radius;
            DrawLine(b, p0, p1, thickness, color);
        }
    }

    private static string T(string key)
    {
        try
        {
            return ModEntry.Instance.Helper.Translation.Get(key).ToString();
        }
        catch
        {
            return key;
        }
    }

    private static float EaseOut(float t)
    {
        t = Math.Clamp(t, 0f, 1f);
        float inv = 1f - t;
        return 1f - inv * inv * inv;
    }

    private static float EaseOutBack(float t)
    {
        t = Math.Clamp(t, 0f, 1f);
        const float c1 = 1.70158f;
        const float c3 = c1 + 1f;
        float u = t - 1f;
        return 1f + c3 * u * u * u + c1 * u * u;
    }

    private static void DrawCircle(SpriteBatch b, Texture2D tex, Vector2 center, float radius, Color color)
    {
        if (radius <= 0.5f) return;
        var rect = new Rectangle(
            (int)MathF.Round(center.X - radius),
            (int)MathF.Round(center.Y - radius),
            Math.Max(1, (int)MathF.Round(radius * 2f)),
            Math.Max(1, (int)MathF.Round(radius * 2f)));
        b.Draw(tex, rect, color);
    }

    private static void DrawLine(SpriteBatch b, Vector2 from, Vector2 to, float thickness, Color color)
    {
        Vector2 d = to - from;
        float len = d.Length();
        if (len < 0.5f) return;
        b.Draw(Game1.staminaRect, from, null, color, MathF.Atan2(d.Y, d.X), Vector2.Zero,
            new Vector2(len, thickness), SpriteEffects.None, 0f);
    }

    // ------------------------------------------------------------------ 贴图

    private static void EnsureTextures()
    {
        var gd = Game1.graphics.GraphicsDevice;
        if (_discTex != null && _ringHairTex != null && _stepDiscTex != null
            && _paperTex != null && _glowTex != null && _arrowTex != null
            && ReferenceEquals(_texDevice, gd))
            return;

        try { _discTex?.Dispose(); } catch { }
        try { _ringHairTex?.Dispose(); } catch { }
        try { _stepDiscTex?.Dispose(); } catch { }
        try { _paperTex?.Dispose(); } catch { }
        try { _glowTex?.Dispose(); } catch { }
        try { _arrowTex?.Dispose(); } catch { }

        _texDevice = gd;
        _discTex = CreateCircleTexture(gd, 256, 0f);
        _ringHairTex = CreateCircleTexture(gd, 256, 0.988f);
        _stepDiscTex = CreateSteppedMaskTexture(gd, 256, 3);
        _paperTex = CreatePaperTexture(gd, 256, 3);
        _glowTex = CreateGlowTexture(gd, 128);
        _arrowTex = CreateArrowTexture(gd, 48);
    }

    private static Texture2D CreateCircleTexture(GraphicsDevice gd, int size, float innerFraction)
    {
        var data = new Color[size * size];
        float c = (size - 1) / 2f;
        float outer = size / 2f - 1.5f;
        float inner = outer * Math.Clamp(innerFraction, 0f, 0.995f);
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                float dx = x - c, dy = y - c;
                float d = MathF.Sqrt(dx * dx + dy * dy);
                float aOuter = Math.Clamp(outer - d + 0.5f, 0f, 1f);
                float aInner = inner <= 0f ? 1f : Math.Clamp(d - inner + 0.5f, 0f, 1f);
                float a = MathF.Min(aOuter, aInner);
                byte v = (byte)MathF.Round(Math.Clamp(a, 0f, 1f) * 255f);
                // 预乘 Alpha 的白色贴图：配合 SpriteBatch 的 AlphaBlend，用颜色 tint 上色
                data[y * size + x] = new Color(v, v, v, v);
            }
        }
        var tex = new Texture2D(gd, size, size, false, SurfaceFormat.Color);
        tex.SetData(data);
        return tex;
    }

    /// <summary>像素台阶圆：按 block×block 的小方块判断是否在圆内，得到星露谷 UI 那种台阶描边。</summary>
    private static Texture2D CreateSteppedMaskTexture(GraphicsDevice gd, int size, int block)
    {
        var data = new Color[size * size];
        float c = (size - 1) / 2f;
        float outer = size / 2f - 2f;
        float outerSq = outer * outer;
        for (int by = 0; by < size; by += block)
        {
            int yEnd = Math.Min(by + block, size);
            for (int bx = 0; bx < size; bx += block)
            {
                float cx = bx + (block - 1) / 2f;
                float cy = by + (block - 1) / 2f;
                float dx = cx - c, dy = cy - c;
                if (dx * dx + dy * dy > outerSq) continue;
                int xEnd = Math.Min(bx + block, size);
                for (int y = by; y < yEnd; y++)
                    for (int x = bx; x < xEnd; x++)
                        data[y * size + x] = Color.White;
            }
        }
        var tex = new Texture2D(gd, size, size, false, SurfaceFormat.Color);
        tex.SetData(data);
        return tex;
    }

    /// <summary>浅黄纸面（背包格底色）：左上偏亮 #fbf2c6，中间 #f6e5a6，右下 #eed78a，台阶边缘。</summary>
    private static Texture2D CreatePaperTexture(GraphicsDevice gd, int size, int block)
    {
        float c = (size - 1) / 2f;
        float outer = size / 2f - 2f;
        float outerSq = outer * outer;
        var mask = new bool[size * size];
        for (int by = 0; by < size; by += block)
        {
            int yEnd = Math.Min(by + block, size);
            for (int bx = 0; bx < size; bx += block)
            {
                float cx = bx + (block - 1) / 2f;
                float cy = by + (block - 1) / 2f;
                float dx = cx - c, dy = cy - c;
                if (dx * dx + dy * dy > outerSq) continue;
                int xEnd = Math.Min(bx + block, size);
                for (int y = by; y < yEnd; y++)
                    for (int x = bx; x < xEnd; x++)
                        mask[y * size + x] = true;
            }
        }

        Color c0 = new(251, 242, 198); // #fbf2c6
        Color c1 = new(246, 229, 166); // #f6e5a6
        Color c2 = new(238, 215, 138); // #eed78a
        float fx = c - 0.16f * outer, fy = c - 0.28f * outer;
        float maxD = outer * 1.55f;

        var data = new Color[size * size];
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                if (!mask[y * size + x]) continue;
                float dx = x - fx, dy = y - fy;
                float t = Math.Clamp(MathF.Sqrt(dx * dx + dy * dy) / maxD, 0f, 1f);
                Color col = t < 0.55f ? LerpColor(c0, c1, t / 0.55f) : LerpColor(c1, c2, (t - 0.55f) / 0.45f);
                data[y * size + x] = new Color(col.R, col.G, col.B, (byte)255);
            }
        }
        var tex = new Texture2D(gd, size, size, false, SurfaceFormat.Color);
        tex.SetData(data);
        return tex;
    }

    private static Texture2D CreateGlowTexture(GraphicsDevice gd, int size)
    {
        var data = new Color[size * size];
        float c = (size - 1) / 2f;
        float outer = size / 2f - 1f;
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                float dx = x - c, dy = y - c;
                float d = Math.Clamp(MathF.Sqrt(dx * dx + dy * dy) / outer, 0f, 1f);
                float a = 1f - d;
                a *= a;
                byte v = (byte)MathF.Round(a * 255f);
                data[y * size + x] = new Color(v, v, v, v);
            }
        }
        var tex = new Texture2D(gd, size, size, false, SurfaceFormat.Color);
        tex.SetData(data);
        return tex;
    }

    /// <summary>悬停指针：深棕描边 + 奶金内芯的像素小三角，尖端朝上（绘制时按槽位角度旋转）。</summary>
    private static Texture2D CreateArrowTexture(GraphicsDevice gd, int size)
    {
        var data = new Color[size * size];
        Vector2 tip = new(24f, 4f), left = new(5f, 43f), right = new(43f, 43f);
        Vector2 itip = new(24f, 14f), ileft = new(14f, 37f), iright = new(34f, 37f);
        Color edge = new(47, 26, 12);
        Color fill = new(255, 230, 166);
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                Vector2 p = new(x + 0.5f, y + 0.5f);
                if (!InTriangle(p, tip, left, right)) continue;
                data[y * size + x] = InTriangle(p, itip, ileft, iright)
                    ? new Color(fill.R, fill.G, fill.B, (byte)255)
                    : new Color(edge.R, edge.G, edge.B, (byte)255);
            }
        }
        var tex = new Texture2D(gd, size, size, false, SurfaceFormat.Color);
        tex.SetData(data);
        return tex;
    }

    private static bool InTriangle(Vector2 p, Vector2 a, Vector2 b, Vector2 c)
    {
        float d1 = Cross(p - a, b - a);
        float d2 = Cross(p - b, c - b);
        float d3 = Cross(p - c, a - c);
        bool hasNeg = d1 < 0f || d2 < 0f || d3 < 0f;
        bool hasPos = d1 > 0f || d2 > 0f || d3 > 0f;
        return !(hasNeg && hasPos);
    }

    private static float Cross(Vector2 p, Vector2 q)
    {
        return p.X * q.Y - p.Y * q.X;
    }

    private static Color LerpColor(Color a, Color b, float t)
    {
        t = Math.Clamp(t, 0f, 1f);
        return new Color(
            (byte)MathF.Round(a.R + (b.R - a.R) * t),
            (byte)MathF.Round(a.G + (b.G - a.G) * t),
            (byte)MathF.Round(a.B + (b.B - a.B) * t));
    }
}

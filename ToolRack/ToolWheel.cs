using System;
using System.Collections.Generic;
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
///  - 长按：鼠标瞬移到屏幕中心并弹出轮盘，鼠标从中心滑出即可轮选工具，悬停时有放大/光圈动画和选择音效；
///    松开快捷键切换到选中的工具。
///  - 长按期间按住左键可以把一个工具拖到另一个位置交换，调整轮盘顺序（会保存到存档）。
///  - 结束或取消后鼠标回到按下前的物理位置；轮盘打开时左/右键事件会被拦截，不会误用工具。
/// </summary>
internal static class ToolWheel
{
    public const int HoldDelayMs = 160;
    public const int SlotSize = 64;
    private const float DeadZoneMax = 48f;
    private const float MinRadius = 148f;
    private const float DiscPadding = 50f;
    private const float HoverAnimMs = 150f;

    // 星露谷原版 UI 的木质 / 羊皮纸 / 金色配色（轮盘整体走这个色调，紫色只留给“当前工具”的小圆点）
    private static readonly Color WoodOuter = new(92, 58, 34);
    private static readonly Color WoodFace = new(150, 105, 62);
    private static readonly Color WoodHub = new(84, 53, 30);
    private static readonly Color WoodEdge = new(60, 37, 21);
    private static readonly Color GoldRim = new(224, 180, 104);
    private static readonly Color GoldBright = new(255, 226, 158);
    private static readonly Color CreamText = new(255, 248, 226);
    private static readonly Color HintText = new(244, 220, 176);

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

    // 程序绘制的圆形贴图（不依赖外部素材）
    private static GraphicsDevice? _texDevice;
    private static Texture2D? _discTex;
    private static Texture2D? _ringThinTex;
    private static Texture2D? _ringThickTex;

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

    private static float EntryAngle(int index, int count)
    {
        return -MathF.PI / 2f + index * (2f * MathF.PI / count);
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
        if (_discTex == null || _ringThinTex == null || _ringThickTex == null) return;

        double now = NowMs;
        float radius = RadiusFor(n, _uiWidth, _uiHeight);
        float slotScale = SlotScaleFor(n, _uiWidth, _uiHeight);
        float deadZone = DeadZoneFor(radius);
        float discR = radius + DiscPadding * slotScale;
        Vector2 c = _center;

        // 1) 轻微压暗背景，把注意力集中到轮盘
        b.Draw(Game1.staminaRect, new Rectangle(0, 0, _uiWidth, _uiHeight), new Color(12, 8, 4) * 0.30f);

        // 2) 木质轮盘底盘：投影、深色外沿、木面、金边
        DrawCircle(b, _discTex, c + new Vector2(0f, 5f * slotScale), discR + 3f * slotScale, Color.Black * 0.30f);
        DrawCircle(b, _discTex, c, discR, WoodOuter * 0.97f);
        DrawCircle(b, _ringThinTex, c, discR, WoodEdge * 0.95f);
        DrawCircle(b, _discTex, c, discR - 7f * slotScale, WoodFace * 0.95f);
        DrawCircle(b, _ringThinTex, c, discR - 7f * slotScale, WoodEdge * 0.55f);
        DrawCircle(b, _ringThinTex, c, discR * 0.78f, WoodEdge * 0.18f);
        DrawCircle(b, _ringThinTex, c, discR * 0.60f, WoodEdge * 0.14f);
        DrawCircle(b, _ringThinTex, c, deadZone + 3f * slotScale, GoldRim * 0.35f);

        // 3) 指向当前悬停条目的光带
        if (_hoverIndex >= 0 && _hoverIndex < n)
        {
            float ang = EntryAngle(_hoverIndex, n);
            Vector2 target = c + new Vector2(MathF.Cos(ang), MathF.Sin(ang)) * radius;
            float linePulse = 0.50f + 0.22f * MathF.Sin((float)(now % 1000) / 140f);
            DrawLine(b, c, target, 4f * slotScale, GoldBright * linePulse);
        }

        float hoverAnimT = Math.Clamp((float)((now - _hoverChangedAtMs) / HoverAnimMs), 0f, 1f);
        float hoverAnim = EaseOutBack(hoverAnimT);
        float hoverEase = EaseOut(hoverAnimT);
        float idlePulse = 0.5f + 0.5f * MathF.Sin((float)((now % 1400) / 1400.0 * (2.0 * Math.PI)));
        float tileBase = SlotSize * slotScale;
        Rectangle menuSlotSrc = Game1.getSourceRectForStandardTileSheet(Game1.menuTexture, 10);

        // 4) 轮盘条目
        for (int i = 0; i < n; i++)
        {
            Tool tool = order[i];
            if (tool == null) continue;

            bool isDragSource = _dragging && i == _dragIndex;
            bool isDragTarget = _dragging && i == _dragTarget && i != _dragIndex;
            bool hovered = _hoverIndex == i && !isDragSource;
            bool isActive = ReferenceEquals(tool, st.Active);

            float ang = EntryAngle(i, n);
            Vector2 dir = new( MathF.Cos(ang), MathF.Sin(ang) );
            Vector2 baseCenter = c + dir * radius;

            float boost = 0f;
            float shift = 0f;
            if (hovered)
            {
                boost = 0.18f * hoverAnim + 0.012f * idlePulse;
                shift = 10f * slotScale * hoverEase;
            }
            Vector2 center = baseCenter + dir * shift;
            float scale = slotScale * (1f + boost);
            float tileSize = SlotSize * scale;

            if (hovered)
            {
                float glowR = tileBase * 0.68f + (5f + 4f * idlePulse) * slotScale;
                DrawCircle(b, _discTex, center, glowR, GoldBright * (0.26f + 0.12f * idlePulse));
                DrawCircle(b, _ringThickTex, center, tileBase * 0.62f + 2f * slotScale, CreamText * 0.92f);
                DrawCircle(b, _ringThickTex, center, tileBase * 0.70f, GoldBright * (0.55f + 0.25f * idlePulse));
            }

            if (isDragTarget)
            {
                DrawCircle(b, _discTex, center, tileBase * 0.72f, GoldBright * (0.20f + 0.12f * idlePulse));
                DrawCircle(b, _ringThickTex, center, tileBase * 0.78f + 2f * idlePulse * slotScale, CreamText * 0.9f);
            }

            // 格子底（原版背包格子贴图；不再染成紫色，保持原版木质格子观感）
            Rectangle tileRect = CenteredRect(center, tileSize);
            float tileAlpha = isDragSource ? 0.30f : 1f;
            Color tileColor = isActive ? new Color(255, 248, 228) : Color.White;
            tileColor *= tileAlpha;
            b.Draw(Game1.menuTexture, tileRect, menuSlotSrc, tileColor);

            if (isDragSource)
            {
                // 拖动时原位置留一个暗淡的虚位
                DrawCircle(b, _ringThinTex, center, tileBase * 0.55f, GoldRim * (0.35f + 0.20f * idlePulse));
                continue;
            }

            // 工具图标（drawInMenu 以 location + (32,32) 为圆心，因此中心始终对齐格子）
            tool.drawInMenu(b, center - new Vector2(32f, 32f), scale, 1f, 0.9f, StackDrawType.Hide, Color.White, true);

            // 当前工具：细金边 + 右上角紫色小圆点（与背包里的紫色工具格呼应）
            if (isActive)
            {
                DrawCircle(b, _ringThinTex, center, tileBase * 0.56f, GoldBright * 0.9f);
                Vector2 dot = center + new Vector2(tileSize * 0.32f, -tileSize * 0.32f);
                DrawCircle(b, _discTex, dot, 8f * slotScale, new Color(54, 26, 72) * 0.9f);
                DrawCircle(b, _discTex, dot, 5.5f * slotScale, new Color(176, 124, 226));
            }
        }

        // 5) 拖动中的图标跟随鼠标
        if (_dragging && _dragIndex >= 0 && _dragIndex < n)
        {
            Tool dragTool = order[_dragIndex];
            Vector2 cursor = new(Game1.getMouseX(true), Game1.getMouseY(true));
            float gs = slotScale * 1.1f * (1f + 0.03f * idlePulse);
            float ghostSize = SlotSize * gs;
            DrawCircle(b, _discTex, cursor, ghostSize * 0.64f, Color.Black * 0.35f);
            DrawCircle(b, _discTex, cursor, ghostSize * 0.60f, WoodOuter * 0.9f);
            DrawCircle(b, _ringThickTex, cursor, ghostSize * 0.58f, GoldBright * 0.9f);
            b.Draw(Game1.menuTexture, CenteredRect(cursor, ghostSize), menuSlotSrc, Color.White * 0.98f);
            dragTool.drawInMenu(b, cursor - new Vector2(32f, 32f), gs, 1f, 0.95f, StackDrawType.Hide, Color.White, true);
        }

        // 6) 中心预览：木色圆台 + 金边
        Tool? preview = _hoverIndex >= 0 && _hoverIndex < n ? order[_hoverIndex] : st.Active;
        float hubR = deadZone;
        DrawCircle(b, _discTex, c, hubR + 3f * slotScale, WoodOuter * 0.96f);
        DrawCircle(b, _discTex, c, hubR, WoodHub * 0.94f);
        DrawCircle(b, _ringThinTex, c, hubR, GoldRim * 0.9f);
        if (preview != null)
        {
            float previewScale = slotScale * 0.88f * (1f + 0.06f * hoverEase * (_hoverIndex >= 0 ? 1f : 0f));
            preview.drawInMenu(b, c - new Vector2(32f, 32f), previewScale, 0.96f, 0.92f, StackDrawType.Hide, Color.White, true);
        }

        // 7) 文本：当前指向的工具名 + 操作提示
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

        float titleScale = 0.9f;
        float hintScale = 0.78f;
        Vector2 titleSize = Game1.smallFont.MeasureString(title) * titleScale;
        float textY = c.Y + discR + 6f;
        float maxTextY = _uiHeight - 50f;
        if (textY > maxTextY) textY = maxTextY;
        Utility.drawTextWithShadow(b, title, Game1.smallFont,
            new Vector2(c.X - titleSize.X / 2f, textY), CreamText * 0.98f, titleScale);
        Vector2 hintSize = Game1.smallFont.MeasureString(hint) * hintScale;
        Utility.drawTextWithShadow(b, hint, Game1.smallFont,
            new Vector2(c.X - hintSize.X / 2f, textY + titleSize.Y + 1f), HintText * 0.94f, hintScale);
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

    private static Rectangle CenteredRect(Vector2 center, float size)
    {
        int s = Math.Max(1, (int)MathF.Round(size));
        return new Rectangle((int)MathF.Round(center.X - s / 2f), (int)MathF.Round(center.Y - s / 2f), s, s);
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

    // ------------------------------------------------------------------ 圆形贴图

    private static void EnsureTextures()
    {
        var gd = Game1.graphics.GraphicsDevice;
        if (_discTex != null && ReferenceEquals(_texDevice, gd)) return;

        try { _discTex?.Dispose(); } catch { /* 忽略旧设备上的贴图 */ }
        try { _ringThinTex?.Dispose(); } catch { }
        try { _ringThickTex?.Dispose(); } catch { }

        _texDevice = gd;
        _discTex = CreateCircleTexture(gd, 256, 0f);
        _ringThinTex = CreateCircleTexture(gd, 256, 0.962f);
        _ringThickTex = CreateCircleTexture(gd, 256, 0.84f);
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
}

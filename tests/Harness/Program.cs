using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Microsoft.Xna.Framework;
using StardewModdingAPI;
using StardewModdingAPI.Utilities;
using StardewValley;
using StardewValley.Menus;
using StardewValley.Tools;
using ToolRack;
using ToolRack.Integrations;

namespace Harness;

internal static class Program
{
    private const string GameDir = @"E:\SteamLibrary\steamapps\common\Stardew Valley";
    private const string FarmQueueDir = @"E:\SteamLibrary\steamapps\common\Stardew Valley\Mods\FarmQueue 0.6.1 54145 0.6.1 2026-12-03T10-56Z z2r1EHL71\FarmQueue";

    private static int _fail;

    private static void Main()
    {
        AppDomain.CurrentDomain.AssemblyResolve += (_, e) =>
        {
            string name = new AssemblyName(e.Name).Name + ".dll";
            foreach (string dir in new[] { GameDir, Path.Combine(GameDir, "smapi-internal"), FarmQueueDir })
            {
                string p = Path.Combine(dir, name);
                if (File.Exists(p)) return Assembly.LoadFrom(p);
            }
            return null;
        };
        Run();
    }

    private static void Check(bool ok, string what)
    {
        Console.WriteLine((ok ? "[ OK ] " : "[FAIL] ") + what);
        if (!ok) _fail++;
    }

    private static void Run()
    {
        // ---------- 1. 工具识别 ----------
        Console.WriteLine("== RackRules.IsRackable ==");
        TryCheckRackable("Pickaxe", () => new Pickaxe(), true);
        TryCheckRackable("Axe", () => new Axe(), true);
        TryCheckRackable("Hoe", () => new Hoe(), true);
        TryCheckRackable("WateringCan", () => new WateringCan(), true);
        TryCheckRackable("FishingRod", () => new FishingRod(), true);
        TryCheckRackable("Shears", () => new Shears(), true);
        TryCheckRackable("MilkPail", () => new MilkPail(), true);
        TryCheckRackable("Pan", () => new Pan(), true);
        TryCheckRackable("Wand(ReturnScepter)", () => new Wand(), false);
        Check(!RackRules.IsRackable(null), "null not rackable");
        try
        {
            var obj = new StardewValley.Object();
            Check(!RackRules.IsRackable(obj), "plain Object not rackable");
        }
        catch (Exception ex) { Console.WriteLine("[SKIP] plain Object: " + ex.GetType().Name + " (item registry not initialized outside game)"); }

        // 镰刀：MeleeWeapon 且 isScythe() == true
        try
        {
            var sword = new MeleeWeapon();
            Check(!RackRules.IsRackable(sword), "bare MeleeWeapon not rackable");
        }
        catch (Exception ex) { Console.WriteLine("[SKIP] bare MeleeWeapon: " + ex.GetType().Name); }

        // ---------- 2. XML 序列化往返 ----------
        Console.WriteLine("== RackSerializer round trip ==");
        try
        {
            var pick = new Pickaxe { UpgradeLevel = 2 };
            var axe = new Axe { UpgradeLevel = 1 };
            var can = new WateringCan();
            try { can.WaterLeft = 37; } catch (Exception ex) { Console.WriteLine("   set WaterLeft failed: " + ex.Message); }
            var rod = new FishingRod();
            var hoe = new Hoe();
            var shears = new Shears();
            var list = new List<Tool> { pick, axe, can, rod, hoe, shears };

            string xml = RackSerializer.TrySerialize(list, out string err);
            Check(xml != null, "serialize 6 tools" + (err != null ? " err=" + err : ""));
            if (xml != null)
            {
                Console.WriteLine("   xml length=" + xml.Length);
                Console.WriteLine("   head: " + xml.Substring(0, Math.Min(300, xml.Length)));
                var back = RackSerializer.TryDeserialize(xml, out string err2);
                Check(back != null && back.Count == list.Count, "deserialize count" + (err2 != null ? " err=" + err2 : ""));
                if (back != null && back.Count == list.Count)
                {
                    Check(back[0] is Pickaxe p0 && p0.UpgradeLevel == 2, "pickaxe type & upgradeLevel");
                    Check(back[1] is Axe a1 && a1.UpgradeLevel == 1, "axe type & upgradeLevel");
                    Check(back[2] is WateringCan w2 && w2.WaterLeft == 37, "watering can type & water");
                    Check(back[3] is FishingRod, "fishing rod type");
                    Check(back[4] is Hoe, "hoe type");
                    Check(back[5] is Shears, "shears type");
                }

                // 10 把工具的体量
                var many = new List<Tool>();
                for (int i = 0; i < 10; i++) many.Add(new Pickaxe { UpgradeLevel = i % 5 });
                string xml10 = RackSerializer.TrySerialize(many, out _);
                Console.WriteLine("   10 tools xml length=" + (xml10?.Length ?? -1));
                Check(xml10 != null && RackSerializer.TryDeserialize(xml10, out _)?.Count == 10, "10 tools round trip");
            }
        }
        catch (Exception ex)
        {
            Check(false, "serialize test exception: " + ex);
        }

        // ---------- 2b. GMCM 换键下拉 ----------
        Console.WriteLine("== GMCM keybind choice ==");
        try
        {
            var choiceCfg = new ModConfig();
            Check(GmcmIntegration.DescribeKeyChoice(choiceCfg) == "R", "default key choice = R");
            GmcmIntegration.ApplyKeyChoice(choiceCfg, "T");
            Check(choiceCfg.SwitchKey.IsBound && GmcmIntegration.DescribeKeyChoice(choiceCfg) == "T", "choose T writes keybind");
            GmcmIntegration.ApplyKeyChoice(choiceCfg, GmcmIntegration.CustomKeyChoice);
            Check(GmcmIntegration.DescribeKeyChoice(choiceCfg) == "T", "choosing custom keeps existing key");
            GmcmIntegration.ApplyKeyChoice(choiceCfg, "NotAKey");
            Check(GmcmIntegration.DescribeKeyChoice(choiceCfg) == "T", "unknown choice ignored");
            choiceCfg.SwitchKey = new KeybindList(new Keybind(SButton.LeftShift, SButton.G));
            Check(GmcmIntegration.DescribeKeyChoice(choiceCfg) == GmcmIntegration.CustomKeyChoice, "combo shows as custom");
            Check(GmcmIntegration.DescribeKeyChoice(new ModConfig { SwitchKey = KeybindList.Parse("F") }) == "F", "F is a listed choice");
            Check(typeof(IGenericModConfigMenuApi).GetMethod("AddTextOption") != null, "GMCM API stub has AddTextOption");
            Check(typeof(IGenericModConfigMenuApi).GetMethod("AddSectionTitle") != null, "GMCM API stub has AddSectionTitle");
            Check(typeof(IGenericModConfigMenuApi).GetMethod("AddKeybindList") != null, "GMCM API stub keeps AddKeybindList");
        }
        catch (Exception ex)
        {
            Check(false, "GMCM choice test exception: " + ex);
        }

        // ---------- 3. 补丁目标方法（反射查找；Harmony 本身无法在游戏外自检） ----------
        Console.WriteLine("== patch targets: game ==");
        CheckMethod(typeof(InventoryMenu), "draw", new[] { typeof(Microsoft.Xna.Framework.Graphics.SpriteBatch), typeof(int), typeof(int), typeof(int) },
            new[] { "b", "red", "green", "blue" });
        CheckMethod(typeof(InventoryPage), "receiveLeftClick", new[] { typeof(int), typeof(int), typeof(bool) },
            new[] { "x", "y", "playSound" });
        CheckMethod(typeof(InventoryPage), "performHoverAction", new[] { typeof(int), typeof(int) },
            new[] { "x", "y" });
        CheckMethod(typeof(StardewValley.Internal.ShopBuilder), "GetToolUpgradeData",
            new[] { typeof(StardewValley.GameData.Tools.ToolData), typeof(Farmer) },
            new[] { "tool", "player" });
        CheckMethod(typeof(Tool), "actionWhenPurchased", new[] { typeof(string) }, new[] { "shopId" });
        CheckMethod(typeof(Farmer), "addItemToInventory", new[] { typeof(Item) }, new[] { "item" });
        CheckMethod(typeof(Farmer), "freeSpotsInInventory", Array.Empty<Type>(), Array.Empty<string>());
        CheckMethod(typeof(Farmer), "OnItemReceived", new[] { typeof(Item), typeof(int), typeof(Item), typeof(bool) }, new[] { "item" });
        CheckMethod(typeof(Game1), "fixProblems", Array.Empty<Type>(), Array.Empty<string>());
        CheckMethod(typeof(Utility), "iterateChestsAndStorage", new[] { typeof(Action<Item>) }, new[] { "action" });

        Console.WriteLine("== patch target methods exist on ToolRack patch classes ==");
        CheckPatchMethod(typeof(ToolRack.Patches.InventoryMenuPatches), "DrawPostfix");
        CheckPatchMethod(typeof(ToolRack.Patches.InventoryPagePatches), "LeftClickPrefix");
        CheckPatchMethod(typeof(ToolRack.Patches.InventoryPagePatches), "HoverPostfix");
        CheckPatchMethod(typeof(ToolRack.Patches.UpgradePatches), "GetToolUpgradeDataPostfix");
        CheckPatchMethod(typeof(ToolRack.Patches.UpgradePatches), "ActionWhenPurchasedPrefix");
        CheckPatchMethod(typeof(ToolRack.Patches.FarmQueueCompat), "FindToolPrefix");
        CheckPatchMethod(typeof(ToolRack.Patches.FarmQueueCompat), "SwitchToolForPrefix");
        CheckPatchMethod(typeof(ToolRack.Patches.FarmQueueCompat), "HarvestToolForPostfix");
        CheckPatchMethod(typeof(ToolRack.Patches.FarmQueueCompat), "SelfSwitchToToolPrefix");
        CheckPatchMethod(typeof(ToolRack.Patches.FarmQueueCompat), "BagToolReadyForPostfix");
        CheckPatchMethod(typeof(ToolRack.Patches.FarmQueueCompat), "HasHarvestToolInInventoryPrefix");
        CheckPatchMethod(typeof(ToolRack.Patches.InventoryAddPatches), "AddItemToInventoryPrefix");
        CheckPatchMethod(typeof(ToolRack.Patches.InventoryAddPatches), "FreeSpotsPostfix");
        CheckPatchMethod(typeof(ToolRack.Patches.MissingToolPatches), "FixProblemsPrefix");
        CheckPatchMethod(typeof(ToolRack.Patches.MissingToolPatches), "FixProblemsPostfix");
        CheckPatchMethod(typeof(ToolRack.Patches.MissingToolPatches), "FixProblemsFinalizer");
        CheckPatchMethod(typeof(ToolRack.Patches.MissingToolPatches), "IterateChestsAndStoragePrefix");
        CheckPatchMethod(typeof(ToolRack.Patches.WheelPausePatches), "ShouldTimePassPrefix");
        CheckPatchMethod(typeof(ToolRack.Patches.WheelPausePatches), "UpdateControlInputPrefix");
        CheckPatchMethod(typeof(ToolRack.Patches.WheelPausePatches), "FarmerMovePositionPrefix");

        // ---------- 3b. 工具轮盘与轮盘顺序 ----------
        Console.WriteLine("== tool wheel ==");
        Check(typeof(ToolWheel).GetMethod("Update", BindingFlags.Static | BindingFlags.Public) != null, "ToolWheel.Update()");
        Check(typeof(ToolWheel).GetMethod("Draw", BindingFlags.Static | BindingFlags.Public, null, new[] { typeof(Microsoft.Xna.Framework.Graphics.SpriteBatch) }, null) != null, "ToolWheel.Draw(SpriteBatch)");
        Check(typeof(ToolWheel).GetMethod("OnButtonPressed", BindingFlags.Static | BindingFlags.Public, null, new[] { typeof(StardewModdingAPI.Events.ButtonPressedEventArgs) }, null) != null, "ToolWheel.OnButtonPressed(ButtonPressedEventArgs)");
        Check(typeof(ToolWheel).GetMethod("Reset", BindingFlags.Static | BindingFlags.Public, null, new[] { typeof(bool) }, null) != null, "ToolWheel.Reset(bool)");
        Check(ToolWheel.HitTest(4, new Vector2(0, -100), 100, 48) == 0, "wheel hit test: top = 0");
        Check(ToolWheel.HitTest(4, new Vector2(100, 0), 100, 48) == 1, "wheel hit test: right = 1");
        Check(ToolWheel.HitTest(4, new Vector2(0, 100), 100, 48) == 2, "wheel hit test: bottom = 2");
        Check(ToolWheel.HitTest(4, new Vector2(-100, 0), 100, 48) == 3, "wheel hit test: left = 3");
        Check(ToolWheel.HitTest(4, new Vector2(10, 10), 14.14f, 48) == -1, "wheel hit test: dead zone = -1");
        Check(ToolWheel.HitTest(3, new Vector2(0, -100), 100, 48) == 0, "wheel hit test: 3 entries top = 0");
        Check(ToolWheel.RadiusFor(19, 1920, 1080) >= 200f, "wheel radius for 19 tools grows");
        Check(MathF.Abs(ToolWheel.SlotVisualScale - 0.85f) < 0.0001f, "wheel B slot visual scale = 0.85");
        Check(MathF.Abs(ToolWheel.SlotRingRatio - 108f / 172f) < 0.0001f, "wheel B slot ring ratio = 108/172");
        Check(MathF.Abs(ToolWheel.HubRadius(172f) - 43f) < 0.01f, "wheel B hub radius = 43 at 172");
        Check(MathF.Abs(ToolWheel.PointerRadius(172f) - 64f) < 0.01f, "wheel B pointer radius = 64 at 172");
        Check(typeof(ToolWheel).GetMethod("DrawBanner", BindingFlags.Static | BindingFlags.NonPublic) != null, "wheel B banner renderer");
        Check(typeof(ToolWheel).GetMethod("DrawSlotTile", BindingFlags.Static | BindingFlags.NonPublic) != null, "wheel B slot renderer");
        Check(typeof(ToolWheel).GetMethod("CreatePaperTexture", BindingFlags.Static | BindingFlags.NonPublic) != null, "wheel B paper texture");
        Check(typeof(ToolWheel).GetMethod("CreateArrowTexture", BindingFlags.Static | BindingFlags.NonPublic) != null, "wheel B pointer texture");
        CheckMethod(typeof(ToolRackState), "GetWheelTools", Type.EmptyTypes, Array.Empty<string>());
        CheckMethod(typeof(ToolRackState), "WheelIndexOf", new[] { typeof(Tool) }, new[] { "tool" });
        CheckMethod(typeof(ToolRackState), "SelectActiveSlot", new[] { typeof(Farmer) }, new[] { "player" });
        CheckMethod(typeof(ToolRackState), "SwitchToWheelIndex", new[] { typeof(Farmer), typeof(int), typeof(bool), typeof(bool) }, new[] { "player", "wheelIndex", "selectSlot", "playSound" });
        CheckMethod(typeof(ToolRackState), "SwapWheelSlots", new[] { typeof(Farmer), typeof(int), typeof(int) }, new[] { "player", "fromIndex", "toIndex" });
        Check(typeof(ToolRackState).GetField("OrderDataKey") != null, "ToolRackState.OrderDataKey");
        Check(typeof(Game1).GetMethod("shouldTimePass", new[] { typeof(bool) }) != null, "Game1.shouldTimePass(bool)");
        Check(typeof(Game1).GetMethod("UpdateControlInput", BindingFlags.Instance | BindingFlags.NonPublic, null, new[] { typeof(Microsoft.Xna.Framework.GameTime) }, null) != null, "Game1.UpdateControlInput(GameTime)");
        Type? xtileRect = Type.GetType("xTile.Dimensions.Rectangle, xTile");
        Check(xtileRect != null && typeof(Farmer).GetMethod("MovePosition", new[] { typeof(Microsoft.Xna.Framework.GameTime), xtileRect, typeof(GameLocation) }) != null, "Farmer.MovePosition(GameTime, xTile.Dimensions.Rectangle, GameLocation)");
        Check(typeof(Game1).GetMethod("getMouseX", new[] { typeof(bool) }) != null, "Game1.getMouseX(bool)");
        Check(typeof(Game1).GetMethod("getMouseY", new[] { typeof(bool) }) != null, "Game1.getMouseY(bool)");
        Check(typeof(Game1).GetMethod("getMousePositionRaw", Type.EmptyTypes) != null, "Game1.getMousePositionRaw()");
        Check(typeof(Game1).GetMethod("setMousePositionRaw", new[] { typeof(int), typeof(int) }) != null, "Game1.setMousePositionRaw(int,int)");
        Check(typeof(Game1).GetMethod("setMousePosition", new[] { typeof(int), typeof(int), typeof(bool) }) != null, "Game1.setMousePosition(int,int,bool)");
        Check(typeof(Game1).GetMethod("playSound", new[] { typeof(string), typeof(int?) }) != null, "Game1.playSound(string,int?)");
        Check(typeof(Utility).GetMethods().Any(m => m.Name == "drawTextWithShadow" && m.GetParameters().Length >= 5 && m.GetParameters()[1].ParameterType == typeof(string)), "Utility.drawTextWithShadow(string, ...)");

        // ---------- 4. FarmQueue 目标方法 ----------
        Console.WriteLine("== FarmQueue targets ==");
        try
        {
            var fqAssembly = Assembly.LoadFrom(Path.Combine(FarmQueueDir, "FarmQueue.dll"));
            Console.WriteLine("   loaded FarmQueue assembly: " + fqAssembly.GetName().Name);
        }
        catch (Exception ex)
        {
            Console.WriteLine("   load FarmQueue failed: " + ex.GetType().Name + ": " + ex.Message);
        }
        Type debrisPlan = AccessTools.TypeByName("FarmQueue.DebrisPlan");
        Type tillQueue = AccessTools.TypeByName("FarmQueue.TillQueue");
        Type animalQueue = AccessTools.TypeByName("FarmQueue.AnimalQueue");
        Check(debrisPlan != null, "FarmQueue.DebrisPlan found");
        Check(tillQueue != null, "FarmQueue.TillQueue found");
        Check(animalQueue != null, "FarmQueue.AnimalQueue found");

        CheckMethod(debrisPlan, "FindTool", new[] { typeof(Farmer), typeof(int) }, new[] { "player", "kind" });
        CheckMethod(tillQueue, "SwitchToolFor", new[] { typeof(Farmer), typeof(Vector2), typeof(Item) }, new[] { "player", "tile", "tool" });
        CheckMethod(animalQueue, "HarvestToolFor", new[] { typeof(FarmAnimal) }, new[] { "animal" });
        CheckMethod(animalQueue, "SelfSwitchToTool", new[] { typeof(Farmer), typeof(Tool) }, new[] { "player", "tool" });
        CheckMethod(animalQueue, "BagToolReadyFor", new[] { typeof(FarmAnimal), typeof(Tool).MakeByRefType() }, new[] { "animal", "tool" });
        CheckMethod(animalQueue, "HasHarvestToolInInventory", Array.Empty<Type>(), Array.Empty<string>());

        // ---------- 5. FarmQueue 用到的游戏 API ----------
        Console.WriteLine("== game APIs used by FarmQueueCompat ==");
        CheckMethod(typeof(FarmAnimal), "CanGetProduceWithTool", new[] { typeof(Tool) }, new[] { "tool" });
        CheckMethod(typeof(StardewValley.Farmer), "freeSpotsInInventory", Array.Empty<Type>(), Array.Empty<string>());
        Console.WriteLine("   FarmAnimal.currentProduce field: " + (typeof(FarmAnimal).GetField("currentProduce") != null || typeof(FarmAnimal).GetProperty("currentProduce") != null));

        // ---------- 6. 其它用到的游戏 API ----------
        Console.WriteLine("== other game APIs ==");
        Check(typeof(Farmer).GetProperty("modData") != null, "Farmer.modData");
        Check(typeof(StardewValley.Inventories.Inventory).GetMethod("ContainsId", new[] { typeof(string) }) != null, "Inventory.ContainsId(string)");
        Check(typeof(StardewValley.FarmerTeam).GetField("returnedDonations") != null, "FarmerTeam.returnedDonations");
        Check(typeof(StardewValley.FarmerTeam).GetField("newLostAndFoundItems") != null, "FarmerTeam.newLostAndFoundItems");
        Check(typeof(StardewValley.Farmer).GetField("toolBeingUpgraded") != null, "Farmer.toolBeingUpgraded");
        Check(typeof(StardewValley.Farmer).GetField("daysLeftForToolUpgrade") != null, "Farmer.daysLeftForToolUpgrade");
        var debris = typeof(Game1).GetMethods().Where(m => m.Name == "createItemDebris").Select(m => string.Join(",", m.GetParameters().Select(p => p.ParameterType.Name))).ToArray();
        Check(debris.Any(s => s.StartsWith("Item,Vector2,Int32")), "Game1.createItemDebris overloads: " + string.Join(" | ", debris));
        Check(typeof(Item).GetProperty("ItemId") != null && typeof(Item).GetProperty("QualifiedItemId") != null, "Item.ItemId / QualifiedItemId");
        var addHud = typeof(Game1).GetMethods().Where(m => m.Name == "addHUDMessage").Select(m => string.Join(",", m.GetParameters().Select(p => p.ParameterType.Name))).ToArray();
        Console.WriteLine("   Game1.addHUDMessage overloads: " + string.Join(" | ", addHud));

        Console.WriteLine(_fail == 0 ? "ALL OK" : $"{_fail} FAILURE(S)");
    }

    private static void TryCheckRackable(string label, Func<Tool> factory, bool expected)
    {
        try
        {
            Tool t = factory();
            bool actual = RackRules.IsRackable(t);
            Check(actual == expected, $"{label}: rackable={actual} (expected {expected})");
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[SKIP] {label}: create failed {ex.GetType().Name}: {ex.Message}");
        }
    }

    private static void CheckMethod(Type type, string name, Type[] args, string[] expectedParamNames)
    {
        try
        {
            var m = type != null ? AccessTools.Method(type, name, args) : null;
            if (m == null) { Check(false, $"{type?.Name}.{name} not found"); return; }
            string names = string.Join(",", m.GetParameters().Select(p => p.Name));
            bool ok = expectedParamNames.All(e => m.GetParameters().Any(p => p.Name == e));
            Check(ok, $"{type.Name}.{name}({names})");
        }
        catch (Exception ex)
        {
            Check(false, $"{type?.Name}.{name} lookup threw {ex.GetType().Name}: {ex.Message}");
        }
    }

    private static void CheckPatchMethod(Type type, string name)
    {
        var m = type.GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
        Check(m != null, $"{type.Name}.{name}({(m != null ? string.Join(", ", m.GetParameters().Select(p => p.ParameterType.Name + " " + p.Name)) : "")})");
    }
}

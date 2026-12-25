// Local check of Patches' crafting: the new files, what each school is offered, and a craft with too few and
// enough Golden Patchlings. Run from ImlightManager:
//   dotnet run --project Trio/PatchesGear/Check.csproj -c Release -- Source/tools/patches-gear/items.csv
using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.Loader;
using Akka.Actor;
using Imcodec.MessageLayer.Generated;
using Imcodec.ObjectProperty;
using Imcodec.ObjectProperty.TypeCache;
using Imcodec.Cryptography;
using Imcodec.Types;
using Imcodec.Wad;
using Imlight.Common;
using Imlight.CoreLib.Game.Crafting;
using Imlight.CoreLib.Game.World;
using Imlight.CoreLib.Game.Zone.Core;
using Imlight.CoreLib.Shared.Behaviors;
using Imlight.CoreLib.Shared.Resources;
using Imlight.CoreLib.WizardData.Models.Player;
using ActorSystem = Akka.Actor.ActorSystem;

const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
var server = Path.GetFullPath("Server");
var rows = File.ReadAllLines(args[0]).Skip(1).Select(l => l.Split(',', 6)).ToList();
// shop, school, tab, level, item, count, price, name
var extras = File.ReadAllLines(Path.Combine(Path.GetDirectoryName(args[0])!, "extras.csv")).Skip(1).Select(l => l.Split(',', 8)).ToList();
Directory.SetCurrentDirectory("Trio/PatchesGear");
AssemblyLoadContext.Default.Resolving += (c, n) => File.Exists(Path.Combine(server, n.Name + ".dll")) ? c.LoadFromAssemblyPath(Path.Combine(server, n.Name + ".dll")) : null;
// The server's own settings, with this folder's data and nothing fetched.
var own = new Dictionary<string, string> {
    ["SpiralDBDisableRemote"] = "true", ["SpiralDBAutoFetch"] = "false",
    ["SpiralDBLocalPath"] = Path.Combine(server, "spiraldb-cache"), ["SpiralDBExtraPath"] = Path.Combine(server, "spiraldb-extra"),
};
File.WriteAllLines("local.ini", File.ReadLines(Path.Combine(server, "Config", "Imlight.ini")).Where(l => !own.ContainsKey(l.Split('=')[0].Trim()))
    .SelectMany(l => l.Trim() == "[Database]" ? new[] { l }.Concat(own.Select(o => $"{o.Key} = {o.Value}")) : [l]));
Environment.SetEnvironmentVariable("IMLIGHT_LOG_PATH", Path.GetFullPath("test.log"));
Run();

void Run() {
    void Must(bool ok, string what) { Console.WriteLine((ok ? "PASS " : "FAIL ") + what); if (!ok) Environment.Exit(1); }
    ConfigurationManager.Initialize(Path.GetFullPath("local.ini"));
    using var root = File.OpenRead(Directory.GetFiles(Path.Combine(server, "wad-files"), "Root*.wad").First());
    typeof(RootArchiveLoader).GetField("s_rootWad", Any)!.SetValue(null, ArchiveParser.Parse(root));
    typeof(RootArchiveLoader).GetProperty("IsLoaded", Any)!.SetValue(null, true);
    var db = Imlight.CoreLib.WizardData.Databases.PlayerDatabase.Instance;
    // A database of its own, empty and thrown away: never the server's.
    var data = Directory.CreateTempSubdirectory("patches-gear-check").FullName;
    var raven = Raven.Embedded.EmbeddedServer.Instance;
    raven.StartServer(new Raven.Embedded.ServerOptions { ServerDirectory = Path.Combine(server, "RavenDBServer"), DataDirectory = data,
        LogsPath = Path.Combine(data, "Logs"), ServerUrl = "http://127.0.0.1:0", FrameworkVersion = Environment.Version.ToString() });
    db.GetType().BaseType!.GetField("_store", Any)!.SetValue(db, raven.GetDocumentStore(new Raven.Embedded.DatabaseOptions(
        new Raven.Client.ServerWide.DatabaseRecord { DatabaseName = "check" }) { Conventions = Imlight.CoreLib.WizardData.RavenSystemTextJsonBridge.Apply(new Raven.Client.Documents.Conventions.DocumentConventions()) }));
    _ = new Imlight.Director.ResourceContainer();

    var ids = CoreObjectFactory.TemplateManifest.m_serializedTemplates.Where(t => t is not null).Select(t => t.m_id).ToList();
    var added = PatchesGear.Templates.ToList();
    Must(added.Count == rows.Count + extras.Count + 1 && added.All(t => ids.Count(i => i == t.m_id) == 1), $"{added.Count} new templates, each number used once in the server's template list");
    var reagent = CoreObjectFactory.GetCoreTemplate(PatchesGear.REAGENT) as ReagentItemTemplate;
    Must(reagent is not null && reagent.m_templateID == PatchesGear.REAGENT && Locale.GetEnglishName(reagent.m_displayName) == "Golden Patchling"
        && Locale.GetEnglishName(reagent.m_description).StartsWith("A tiny golden monkey") && ((string) reagent.m_imageName).Contains("Monkey_Gold"),
        $"the reagent: {(string) reagent?.m_objectName}, {(string) reagent?.m_imageName}, {string.Join(' ', reagent?.m_adjectiveList ?? [])}");

    // The game shows recipes and tabs in the order of the recipes' numbers, so by number they must follow items.csv, low levels first.
    var names = new Dictionary<string[], string>();
    foreach (var school in rows.GroupBy(r => r[1])) {
        var byNumber = added.Where(t => t.m_filename.ToString().Contains($"/Recipe-Patches-{school.Key}-")).OrderBy(t => t.m_id).Select(t => Path.GetFileNameWithoutExtension(t.m_filename)).ToList();
        foreach (var (row, name) in school.OrderBy(r => int.Parse(r[0])).Zip(byNumber)) names[row] = name;
    }
    Must(names.Count == rows.Count && names.All(n => n.Value.StartsWith($"Recipe-Patches-{n.Key[1]}-{int.Parse(n.Key[0]):000}-{n.Key[2]}-")), "the game's order of recipes and tabs rises with the level, for every school");

    var tabs = new Dictionary<string, int>();
    foreach (var row in rows) {
        var name = names[row];
        var found = Crafting.TryFind(name, out var id, out var recipe);
        var item = CoreObjectFactory.GetCoreTemplate(uint.Parse(row[3])) as WizItemTemplate;
        var right = found && id == StringHash.Compute(name) && recipe.m_itemID.Full == ulong.Parse(row[3]) && (string) recipe.m_school == row[1]
            && recipe.m_ingredients is [{ } one] && one.m_itemID.Full == PatchesGear.REAGENT && one.m_quantity == int.Parse(row[4])
            && item is not null && (string) item.m_displayName == (string) recipe.m_displayKey && Locale.GetEnglishName(recipe.m_displayKey) != "";
        if (!right) Must(false, $"{name}: found {found}, item {recipe?.m_itemID.Full}, school {(string) recipe?.m_school}, name {(string) recipe?.m_displayKey} / {(string) item?.m_displayName}");
        var tab = (string) recipe.m_categoryKey;
        tabs[$"{row[0]} {tab}"] = tabs.GetValueOrDefault($"{row[0]} {tab}") + 1;
    }
    Must(tabs.Count == rows.Select(r => r[0]).Distinct().Count(), $"all {rows.Count} recipes make the listed item for the listed price; tabs: {string.Join(", ", tabs.Select(t => $"{t.Key} ({t.Value})"))}");
    Must(PatchesGear.Texts.Count(t => t[0] == "Crafting" && tabs.Keys.Any(k => k.EndsWith(' ' + t[1]) && t[2].StartsWith($"Level {k.Split(' ')[0]}: "))) == tabs.Count, "every tab has its title with its level");

    // Jewels, pins, reagents and spellements: the same, by tab and then level.
    var extraNames = new Dictionary<string[], string>();
    var extraTabs = new SortedDictionary<string, int>();
    foreach (var shop in extras.GroupBy(r => $"{r[0]}-{r[1]}")) {
        var byNumber = added.Where(t => t.m_filename.ToString().Contains($"/Recipe-Patches-{shop.Key}-")).OrderBy(t => t.m_id).Select(t => Path.GetFileNameWithoutExtension(t.m_filename)).ToList();
        Must(byNumber.Count == shop.Count(), $"{shop.Key}: {byNumber.Count} recipes");
        foreach (var (row, name) in shop.OrderBy(r => int.Parse(r[2])).ThenBy(r => int.Parse(r[3])).Zip(byNumber)) {
            extraNames[row] = name;
            var item = CoreObjectFactory.GetCoreTemplate(uint.Parse(row[4])) as WizItemTemplate;
            var words = Crafting.TryFind(name, out var id, out var recipe) ? Locale.GetEnglishName(recipe.m_displayKey) : "";
            var tab = PatchesGear.Texts.Single(t => t[1] == (string) recipe.m_categoryKey)[2];
            if (id != StringHash.Compute(name) || recipe.m_itemID.Full != ulong.Parse(row[4]) || (string) recipe.m_school != (row[1] == "All" ? "" : row[1])
                || recipe.m_ingredients is not [{ } one] || one.m_itemID.Full != PatchesGear.REAGENT || one.m_quantity != int.Parse(row[6]) || PatchesGear.MakesOf(name) != (row[0] != "Jewels" ? int.Parse(row[5]) : null)
                || words != (row[5] == "1" ? Locale.GetEnglishName(item!.m_displayName) : $"{row[7]} ({row[5]})") || (string) recipe.m_categoryKey != $"GearSet_Patches_{row[0][0]}{row[2]}"
                || (row[0] == "Jewels") != Imlight.CoreLib.Shared.Items.JewelSockets.IsJewel(item)) Must(false, $"{name}: {words}, {tab}");
            if (row[0] != "Jewels" && !(item!.m_adjectiveList ?? []).Any(a => (string) a == "FLAG_NoAuction")) Must(false, $"{row[7]}: the Bazaar sells it");
            extraTabs[$"{row[0]} {row[2]} {tab}"] = extraTabs.GetValueOrDefault($"{row[0]} {row[2]} {tab}") + 1;
        }
    }
    Must(true, $"all {extras.Count} jewel, pin, reagent and spellement recipes are right; tabs: {string.Join(", ", extraTabs.Select(t => $"{t.Key} ({t.Value})"))}");

    Must(CustomNpcs.Load().Count(n => n.IsCrafter) == 1 && CustomNpcs.For("CustomNpc_9001") is { IsCrafter: true, Zone: "WizardCity/WC_Hub" }
        && CustomNpcs.NameFor("CustomNpc_9001") == "Patches the Sock Unicorn", "Patches is on the list of the zone's own NPCs");

    using var system = ActorSystem.Create("PatchesGear", Akka.Configuration.ConfigurationFactory.ParseString("akka.loglevel=ERROR"));
    // Patches in the zone, as the zone makes him. A creature nobody gives a path is deleted within 10 seconds.
    var npc = PatchesGear.Npc;
    var look = CoreObjectFactory.GetCoreTemplate((uint) npc.TemplateID);
    var body = CoreObjectFactory.FinalizeCoreObject(npc.TemplateID);
    var zone = (Zone) System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(Zone));
    // The zone's own empty lists, which only a zone actor sets up.
    foreach (var field in typeof(Zone).GetFields(BindingFlags.Instance | BindingFlags.NonPublic).Where(f => f.FieldType.IsGenericType && f.FieldType.GetConstructor([]) is not null)) {
        field.SetValue(zone, Activator.CreateInstance(field.FieldType));
    }
    typeof(Zone).GetProperty("ZoneData", Any)!.SetValue(zone, new WizZoneData { m_zoneName = npc.Zone, m_farClip = 10000 });
    typeof(Zone).GetField("<ScriptState>k__BackingField", Any)!.SetValue(zone, new ZoneScriptState(null));
    var info = new CoreObjectInfo { m_templateID = npc.TemplateID, m_zoneTag = npc.Tag, m_fScale = 1, m_startState = "", m_location = new(npc.X, npc.Y, npc.Z) };
    var zoneActor = system.ActorOf(Props.Create(() => new Host(new ConcurrentQueue<object>())));
    var patches = system.ActorOf(Props.Create(() => new Placed(body, look, info, zoneActor, zone)));
    patches.Ask<Imlight.CoreLib.Shared.Packets.ZONE_102_PROTOCOL.MSG_ZONEOBJECTLOADRESULTS>(new Imlight.CoreLib.Shared.Packets.ZONE_102_PROTOCOL.MSG_ZONEOBJECTLOADBEGIN(), TimeSpan.FromSeconds(10)).Wait();
    var craft = Placed.Last!.GetComponentOfType<Imlight.CoreLib.Game.Zone.Components.InteractCraftingStationComponent>();
    Must(craft is not null && craft.GetServiceOptions(null).Select(o => (string) o.m_displayKey).SequenceEqual(["GUI_Crafting", "GUI_ShopOptionJewel", "GUI_ShopOptionReagent", "Crafting_Spellement"]) && craft.GetServiceOptions(null).Select(o => (string) o.m_iconKey).SequenceEqual(["RateMyStitch", "EnergyShop", "Crafting", "TreasureShop"]) && Locale.GetEnglishName("Crafting_Spellement") == "Spellements" && Placed.Last.GetComponentsOfType<Imlight.CoreLib.Game.Zone.Components.NpcComponent>() is [{ IsMonster: false }],
        "Patches offers crafting, jewels, reagents and spellements, and starts no battle");
    Thread.Sleep(15000);
    Must(!Placed.Gone, "Patches still stands there after 15 seconds");

    foreach (var school in rows.Select(r => r[1]).Distinct()) {
        var got = new ConcurrentQueue<object>();
        var session = system.ActorOf(Props.Create(() => new Host(got)));
        var w = Wizard.NewBot(1234UL + (ulong) (school[0] * 7 + school.Length), Enum.Parse<MagicSchool>(school), new WizardCharacterBehavior(), 0, 100);
        // The server gives an item only to a wizard it can save.
        Must(Imlight.CoreLib.WizardData.Collections.WizardCollection.AddCharacter(w), $"{school}: a level 100 test wizard");
        Crafting.OpenStation(session, w, PatchesGear.StationFor(w, 1, PatchesGear.Shop.Gear));
        SpinWait.SpinUntil(() => got.OfType<WIZARD_12_PROTOCOL.MSG_ALCHEMYSTATION>().Any(), 3000);
        var sent = got.OfType<WIZARD_12_PROTOCOL.MSG_ALCHEMYSTATION>().Single();
        new ObjectSerializer(Versionable: true, Behaviors: SerializerFlags.None).Deserialize<RecipeTypeList>(sent.AllowedRecipes, 4, out var list);
        var mine = rows.Where(r => r[1] == school).ToList();
        Must(list.m_recipeList.Count == mine.Count && list.m_recipeList.All(r => ((string) r).Contains($"-{school}-")) && !list.m_noCategories && list.m_noCooldown,
            $"  {mine.Count} recipes sent to the game, only this school's, in tabs");

        foreach (var pick in mine) {
            var recipeName = names[pick];
            var price = int.Parse(pick[4]);
            int Have() => w.AlchemyBehavior.Reagents.Where(r => r.m_templateID == PatchesGear.REAGENT).Sum(r => (int) r.m_quantity);
            int Items() => w.InventoryBehavior.Items.Concat(w.StorageBehavior.Items).Count(i => i.m_templateID == ulong.Parse(pick[3]));
            var before = Items();
            // Two are left from the craft before: more than one short of the cheapest item.
            w.AlchemyBehavior.RemoveReagents(w.AlchemyBehavior.GetReagent(PatchesGear.REAGENT)?.m_globalID ?? 0, Have(), out _);
            if (price > 1) w.AddReagents(PatchesGear.REAGENT, price - 1, out _);
            var poor = Crafting.Craft(session, w, null, recipeName, 1);
            if (poor.Error != CraftError.MissingIngredients || Have() != price - 1 || Items() != before) Must(false, $"{recipeName}, one short: {poor.Error} {poor.Message}");
            w.AddReagents(PatchesGear.REAGENT, 3, out _);
            var made = Crafting.Craft(session, w, null, recipeName, 1);
            if (made.Error != CraftError.None || Have() != 2 || Items() != before + 1) Must(false, $"{recipeName}: {made.Error} {made.Message}, {Have()} left, {Items()} made");
        }
        Must(true, "  each one made for its price, and refused when one Golden Patchling short");

        // The menu's other options, through Patches himself.
        foreach (var shop in new[] { PatchesGear.Shop.Jewels, PatchesGear.Shop.Reagents, PatchesGear.Shop.Spellements }) {
            craft!.OnServiceInteraction(session, w, null, (uint) shop);
            var offered = extras.Where(r => r[0] == shop.ToString() && (r[1] == school || r[1] == "All")).ToList();
            Must(offered.Count > 0 && Crafting.OpenedBy(w.CharId).Recipes.Order().SequenceEqual(offered.Select(r => extraNames[r]).Order()), $"  {shop}: {offered.Count} recipes, only this school's");
            foreach (var pick in offered) {
                var (made, price, id) = (int.Parse(pick[5]), int.Parse(pick[6]), ulong.Parse(pick[4]));
                int Bag(ulong item) => w.AlchemyBehavior.Reagents.Where(r => r.m_templateID == item).Sum(r => (int) r.m_quantity);
                int Have() => shop != PatchesGear.Shop.Jewels ? Bag(id) : w.InventoryBehavior.Items.Concat(w.StorageBehavior.Items).Count(i => i.m_templateID == id);
                void Pay(int coins) {
                    if (Bag(PatchesGear.REAGENT) is > 0 and var old) w.AlchemyBehavior.RemoveReagents(w.AlchemyBehavior.GetReagent(PatchesGear.REAGENT).m_globalID, old, out _);
                    if (coins > 0) w.AddReagents(PatchesGear.REAGENT, coins, out _);
                }
                // Room for what is made: a test wizard has no account, so no shared bank once the backpack and the bank are full.
                w.InventoryBehavior.Items.Clear();
                w.StorageBehavior.Items.Clear();
                var before = Have();
                Pay(price - 1);
                if (Crafting.Craft(session, w, null, extraNames[pick], 1).Error != CraftError.MissingIngredients || Have() != before) Must(false, $"{pick[7]}, one short");
                Pay(price * 2 + 1);
                if (Crafting.Craft(session, w, null, extraNames[pick], 2).Error != CraftError.None || Have() != before + 2 * made || Bag(PatchesGear.REAGENT) != 1) Must(false, $"{pick[7]}: {Have() - before} made, {Bag(PatchesGear.REAGENT)} left");
                if (shop != PatchesGear.Shop.Jewels) {
                    // Only whole packs that fit in the stack of 999 are made and paid for, then none.
                    Pay(990);
                    var fit = (999 - Have()) / made;
                    var tried = Math.Min(99, 990 / price);
                    if (tried <= fit) continue;
                    if (Crafting.Craft(session, w, null, extraNames[pick], tried).Error != CraftError.None || Bag(PatchesGear.REAGENT) != 990 - fit * price || Have() != before + (2 + fit) * made) Must(false, $"{pick[7]}, a full bag: {Have()} held, {Bag(PatchesGear.REAGENT)} left");
                    if (Crafting.Craft(session, w, null, extraNames[pick], 1).Error != CraftError.NothingMade || Bag(PatchesGear.REAGENT) != 990 - fit * price) Must(false, $"{pick[7]}, no room: paid anyway");
                }
            }
            Must(true, $"  {shop}: each one made for its price in the right number, and none lost to a full bag");
            if (shop != PatchesGear.Shop.Spellements) continue;
            // What was bought upgrades every spell on the list, along one path to its end.
            var groups = Enumerable.Range(0, Imlight.CoreLib.Game.Spells.TieredSpells.Groups.Count).ToDictionary(g => Imlight.CoreLib.Game.Spells.TieredSpells.ShardOf(g));
            foreach (var pick in offered) {
                var shard = uint.Parse(pick[4]);
                var known = Imlight.CoreLib.Game.Spells.TieredSpells.TemplateIdOf(Imlight.CoreLib.Game.Spells.TieredSpells.Groups[groups[shard]].m_tierOneSpell);
                w.LearnSpell(Imlight.CoreLib.Game.Spells.SpellFactory.GetSpell(known));
                var tiers = 0;
                while (Imlight.CoreLib.Game.Spells.TieredSpells.NextTiers((TieredSpellTemplate) CoreObjectFactory.GetCoreTemplate(known)) is [var next, ..]) {
                    int Held() => Imlight.CoreLib.Game.Spells.TieredSpells.ShardCount(w, shard);
                    if (Held() < next.Cost) w.AddReagents(shard, next.Cost - Held(), out _);
                    var held = Held();
                    if (!Imlight.CoreLib.Game.Spells.TieredSpells.TryUpgrade(session, w, known, next.TemplateId, out var said) || Held() != held - next.Cost) Must(false, $"{pick[7]}: {said}");
                    (known, tiers) = (next.TemplateId, tiers + 1);
                }
                if (tiers == 0) Must(false, $"{pick[7]} has nothing to upgrade");
            }
            Must(true, "  Spellements: every spell on the list was upgraded with them to the end of a path");
        }
    }
    // Earning them: once per battle, less far below the wizard's level, once per quest, and never past a full bag.
    var defeated = (ulong[] ids, int level, double roll) => PatchlingRewards.ForBattle(ids, level, roll);
    ulong[] Creatures(Func<NPCBehaviorTemplate, bool> want) => [.. Directory.GetFiles(Path.Combine(server, "spiraldb-extra", "NpcDropTable"))
        .Select(f => ulong.TryParse(Path.GetFileNameWithoutExtension(f), out var id) ? id : 0).Where(id => id > 0
            && (CoreObjectFactory.GetCoreTemplate(id) as GameObjectTemplate)?.m_behaviors?.OfType<NPCBehaviorTemplate>().FirstOrDefault() is { } n && want(n)).Take(3)];
    var weakBoss = Creatures(n => n.IsBoss() && n.m_nLevel == 5 && n.m_nStartingHealth < 2000);
    var lateBoss = Creatures(n => n.IsBoss() && n.m_nLevel == 25);
    var weak = Creatures(n => !n.IsBoss() && n.m_nLevel == 5 && n.m_nStartingHealth < 2000);
    Must(weakBoss.Length == 3 && lateBoss.Length == 3 && weak.Length == 3, "creatures to beat");
    Must(defeated(weakBoss, 10, 99) == 4 && defeated(lateBoss, 190, 99) == 4, "a boss gives 4, three of them in one battle too");
    Must(defeated(weakBoss, 190, 0) == 1 && defeated(weak, 190, 0) == 0, "at level 190 a starter boss gives 1, starter creatures nothing");
    Must(defeated(weak, 10, 49.9) == 1 && defeated(weak, 10, 50) == 0 && defeated([], 10, 0) == 0 && defeated(null!, 10, 0) == 0, "half of the ordinary battles give 1, no creatures nothing");
    Must(defeated([.. weakBoss, .. lateBoss], 190, 99) == 4, "the best boss of a battle counts");
    var hero = Wizard.NewBot(99UL, MagicSchool.Fire, new WizardCharacterBehavior(), 0, 100);
    int Coins() => hero.AlchemyBehavior.GetReagent(PatchesGear.REAGENT)?.m_quantity ?? 0;
    Must(PatchlingRewards.ForQuest(hero, "WC-TEST-1", false) == 1 && PatchlingRewards.ForQuest(hero, "WC-TEST-1", false) == 0, "a quest pays once");
    hero.QuestBehavior.RemoveAllQuestRegistryEntries("WC-TEST-1");
    Must(PatchlingRewards.ForQuest(hero, "WC-TEST-1", false) == 0 && PatchlingRewards.ForQuest(hero, "WC-TEST-2", true) == 0, "a quest started over, or done earlier, pays nothing");
    var told = new ConcurrentQueue<object>();
    var player = system.ActorOf(Props.Create(() => new Host(told)));
    Must(PatchlingRewards.Give(player, hero, 4) is null && Coins() == 4, "4 land in the bag, with no doubling");
    Thread.Sleep(300);
    Must(told.Any(m => m is WIZARD_12_PROTOCOL.MSG_LOOT), "and in the loot popup");
    Must(PatchlingRewards.Give(player, hero, 0) is null && Coins() == 4, "0 gives nothing");
    PatchlingRewards.Give(player, hero, 993);
    Must(PatchlingRewards.Give(player, hero, 10) is { } full && full.Contains(" 8 did not fit") && Coins() == 999, "a full bag says how many did not fit");
    Must(PatchlingRewards.Give(player, hero, 1) is not null && Coins() == 999, "and stays at 999");
    raven.Dispose();
    Directory.Delete(data, true);
    Console.WriteLine("ALL PASSED");
    Environment.Exit(0);
}

sealed class Host(ConcurrentQueue<object> got) : UntypedActor {
    protected override void OnReceive(object message) => got.Enqueue(message);
}

sealed class Placed(CoreObject body, CoreTemplate look, CoreObjectInfo info, IActorRef zoneRef, Zone zone) : ZoneEntity(body, look, info, zoneRef, zone) {
    public static Placed? Last;
    public static volatile bool Gone;
    protected override void PreStart() { Last = this; base.PreStart(); }
    protected override void PostStop() { Gone = true; base.PostStop(); }
}

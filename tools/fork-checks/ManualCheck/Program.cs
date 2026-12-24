// Local check of .trio manual: whose move each click becomes, and what the player's game is sent.
// Run from ImlightManager: dotnet run --project Trio/ManualCheck/Check.csproj -c Release -- <Imlight.Bots.dll>
using System.Collections.Concurrent;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using Akka.Actor;
using Imcodec.MessageLayer.Generated;
using Imcodec.ObjectProperty;
using Imcodec.ObjectProperty.TypeCache;
using Imcodec.Wad;
using Imlight.Common;
using Imlight.CoreLib.Game;
using Imlight.CoreLib.Game.Combat;
using Imlight.CoreLib.Game.Commands;
using Imlight.CoreLib.Game.Spells;
using Imlight.CoreLib.Game.Zone.Components;
using Imlight.CoreLib.Game.Zone.Core;
using Imlight.CoreLib.Shared.Behaviors;
using Imlight.CoreLib.Shared.Items;
using Imlight.CoreLib.Shared.Packets;
using Imlight.CoreLib.Shared.Resources;
using Imlight.CoreLib.WizardData.Models.Player;
using ActorSystem = Akka.Actor.ActorSystem;
using Action = System.Action;

const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
var server = Path.GetFullPath("Server");
var bots = Path.GetFullPath(args[0]);
Directory.SetCurrentDirectory("Trio/ManualCheck");
AssemblyLoadContext.Default.Resolving += (c, n) => File.Exists(Path.Combine(server, n.Name + ".dll")) ? c.LoadFromAssemblyPath(Path.Combine(server, n.Name + ".dll")) : null;
File.WriteAllText("local.ini", "[Logging]\nLogLevel=ERROR\n[Database]\nSpiralDBExtraPath=" + Path.Combine(server, "spiraldb-extra") + "\n[Locale]\nLanguage=en-US\n");
Environment.SetEnvironmentVariable("IMLIGHT_LOG_PATH", Path.GetFullPath("test.log"));
ConfigurationManager.Initialize(Path.GetFullPath("local.ini"));
using var root = File.OpenRead(Directory.GetFiles(Path.Combine(server, "wad-files"), "Root*.wad").First());
typeof(RootArchiveLoader).GetField("s_rootWad", Any)!.SetValue(null, ArchiveParser.Parse(root));
typeof(RootArchiveLoader).GetProperty("IsLoaded", Any)!.SetValue(null, true);
var db = Imlight.CoreLib.WizardData.Databases.PlayerDatabase.Instance;
db.GetType().BaseType!.GetField("_store", Any)!.SetValue(db, new Raven.Client.Documents.DocumentStore());
_ = new Imlight.Director.ResourceContainer();
var dll = AssemblyLoadContext.Default.LoadFromAssemblyPath(bots);
var side = (BotSide) Activator.CreateInstance(dll.GetTypes().Single(t => t.Name == "BotsSide"))!;

void Set(object o, string name, object value) {
    if (o.GetType().GetField(name, Any) is { } f) f.SetValue(o, value); else o.GetType().GetProperty(name, Any)!.SetValue(o, value);
}
void Must(bool ok, string what) { Console.WriteLine((ok ? "PASS " : "FAIL ") + what); if (!ok) Environment.Exit(1); }

using var system = ActorSystem.Create("ManualCheck", Akka.Configuration.ConfigurationFactory.ParseString("akka.loglevel=ERROR"));
AgentBridge.Actors = system;
BotDoor.Install(side, "check");
var got = new ConcurrentQueue<object>();
var host = system.ActorOf(Props.Create(() => new Host(null)));
var session = system.ActorOf(Props.Create(() => new Host(got)));
var zone = system.ActorOf(Props.Create(() => new Host(null)));
var entity = (ZoneEntity) RuntimeHelpers.GetUninitializedObject(typeof(ZoneEntity));
Set(entity, "ZoneRef", zone);
Set(entity, "ActiveGameObject", new WizClientObject { m_globalID = 50005UL });
var d = new CombatDuelComponent(entity);
var self = new ComponentActorRef((IInternalActorRef) host, d);
d.AttachTo(self);
Set(d, "_ref", self);
Set(d, "_tutorialDirector", new TutorialDuelDirector(d, "WizardCity/WC_Hub"));
Set(d, "Duel", new Duel { m_duelID = 50005UL, m_roundNum = 2, m_flatParticipantList = [], m_duelPhase = kDuelPhase.kPhase_Planning });
var circles = Enumerable.Range(0, 8).Select(i => new CombatDuelSubCircle(d, 1, 0, default, i) { SlotType = i < 4 ? CombatSlotType.Creature : CombatSlotType.Player }).ToArray();
Set(d, "SubCircles", circles);
var w = Wizard.NewBot(1234, MagicSchool.Ice, new WizardCharacterBehavior(), 0, 100);
w.Zone = "WizardCity/WC_Hub";
var me = circles[4];
var obj = WizardObjectLoader.GetPlayerGameObject(w);
Set(me, "ParticipantObject", obj);
Set(me, "ParticipantActor", session);
Set(me, "ParticipantGameStats", w.GameStats);
d._isActive = true;
CombatDuelComponent.s_playerBattles[w.GameObjectID] = (d, DateTime.UtcNow);

async Task<string> Command(params object[] words) {
    var before = got.OfType<EXTENDEDBASE_2_PROTOCOL.MSG_SERVERMESSAGE>().Count();
    var cmd = side.Commands().Single(c => c.GetType().Name == "CommandTrio");
    if (!cmd.Execute("trio", new CommandContext { Character = w, CharacterObject = obj, ZoneActor = zone, SessionActor = session }, words)) throw new Exception("rejected");
    for (var i = 0; i < 800 && got.OfType<EXTENDEDBASE_2_PROTOCOL.MSG_SERVERMESSAGE>().Count() == before; i++) await Task.Delay(20);
    return got.OfType<EXTENDEDBASE_2_PROTOCOL.MSG_SERVERMESSAGE>().Last().Message.ToString();
}
async Task InDuel(Action act) {
    var done = new TaskCompletionSource();
    host.Tell(new Do(d, act, done));
    await done.Task.WaitAsync(TimeSpan.FromSeconds(15));
    await Task.Delay(60);
}
async Task Until(Func<bool> ready) { for (var i = 0; i < 400 && !ready(); i++) await Task.Delay(20); }
Task Click(CombatMoveType type, int card = 0, uint target = uint.MaxValue) => InDuel(() => d.ReceiveCombatMove(new COMBAT_106_PROTOCOL.MSG_ACTORCOMBATMOVE {
    Actor = session, MoveType = (byte) type, SpellSelection = (byte) card, SpellTarget = target,
    RawSpellTarget = target < 32 ? 1u << (int) target : target, ShadowPactTarget = -1 }));

Must((await Command("manual")).Contains("call your helpers first"), "manual without helpers is refused");
Must((await Command("life", "storm")).Contains("level 100"), "two helpers join");
var life = circles[5];
var storm = circles[6];
Must(life.Occupied && storm.Occupied, "helpers are seated");
Set(circles[0], "ParticipantObject", new WizClientObject { m_globalID = 9000UL, m_templateID = 2 });
Set(circles[0], "ParticipantGameStats", Wizard.NewBot(9000, MagicSchool.Fire, new WizardCharacterBehavior(), 0, 50).GameStats);
var resolver = new Imlight.CoreLib.Game.Combat.CombatResolver(d.Duel, circles);
Set(d, "CombatResolver", resolver);

void Round() {
    resolver.Reset();
    d.Duel.m_roundNum++;
    d._awaitingCombatMoves = true;
    d._planningStartedAt = DateTime.UtcNow;
    foreach (var c in circles.Where(c => c.Occupied)) {
        c.AddedToDuel = true;
        Set(c, "CombatParticipant", new CombatParticipant { m_primaryMagicSchoolID = (int) c.ParticipantGameStats.m_schoolID, m_pipCount = new PipCount { m_genericPips = 4 } });
        c._combatDeck = new CombatDeck([], [], 7);
    }
    me.CombatParticipant.m_pipCount.m_genericPips = 1;
    me.CombatParticipant.m_pipCount.m_powerPips = 1;
    me.CombatParticipant.m_pipCount.m_icePips = 1;
    life.CombatParticipant.m_pipCount.m_genericPips = 1;
    life.CombatParticipant.m_pipCount.m_powerPips = 2;
    void Hand(CombatDuelSubCircle c, params string[] names) => Set(c._combatDeck, "LastGivenHand", names.Select(n => SpellFactory.GetSpell(n) ?? throw new Exception(n)).ToList());
    Hand(me, "Frost Beetle", "Tower Shield");
    Hand(life, "Forest Lord", "Colossal", "Seraph", "Sprite", "Imp");
    Hand(storm, "Thunder Snake");
    resolver.AddCombatMove(CombatMoveType.Pass, circles[0], null, null);
    got.Clear();
    side.PlanningBegins(d);
}
List<Spell> LastHand() {
    var m = got.OfType<DOODLEDOUG_MESSAGES_51_PROTOCOL.MSG_COMBATHAND>().Last();
    if ((ulong) m.ParticipantID != me.ParticipantObject.m_globalID.Full) throw new Exception("hand under another wizard's id");
    var s = new ObjectSerializer(false, SerializerFlags.None);
    if (!s.Deserialize<Hand>(m.HandData, (PropertyFlags) 5, out var hand)) throw new Exception("hand unreadable");
    return hand.m_spellList;
}
uint Id(string n) => (uint) SpellFactory.GetSpell(n).m_templateID;
bool Mine() => LastHand().Any(s => s.m_templateID == Id("Frost Beetle"));
T Read<T>(Imcodec.IO.ByteString data) where T : PropertyClass {
    var s = new ObjectSerializer(false, SerializerFlags.None);
    return s.Deserialize<T>(data, (PropertyFlags) 5, out var value) ? value : throw new Exception("unreadable " + typeof(T).Name);
}
PipCount Pips() => got.OfType<DOODLEDOUG_MESSAGES_51_PROTOCOL.MSG_COMBATPIPS>().LastOrDefault() is not { } sent ? me.CombatParticipant.m_pipCount : Read<CombatPipListObj>(sent.PipData).m_pipList.Single(p => p.m_partID == (ulong) me.ParticipantObject.m_globalID).m_pips;
WizGameStats Stats() => Read<WizGameStats>(got.OfType<DOODLEDOUG_MESSAGES_51_PROTOCOL.MSG_COMBATSTATS>().Last(m => (ulong) m.PartID == me.ParticipantObject.m_globalID.Full).StatsData);
// The game's own rule for its "you gained a pip" notice, read from its MSG_CombatPips handler (r815541).
int Notices() {
    var last = me.CombatParticipant.m_pipCount;
    var notices = 0;
    foreach (var m in got.OfType<DOODLEDOUG_MESSAGES_51_PROTOCOL.MSG_COMBATPIPS>()) {
        var now = Read<CombatPipListObj>(m.PipData).m_pipList.Single(p => p.m_partID == (ulong) me.ParticipantObject.m_globalID).m_pips;
        if (Notice(last, now)) notices++;
        last = now;
    }
    return notices;
}
bool Notice(PipCount a, PipCount b) => b.m_genericPips - a.m_genericPips > 1 || b.m_powerPips > a.m_powerPips || b.m_shadowPips > a.m_shadowPips
    || b.m_icePips > a.m_icePips || b.m_lifePips > a.m_lifePips || b.m_mythPips > a.m_mythPips || b.m_firePips > a.m_firePips
    || b.m_stormPips > a.m_stormPips || b.m_deathPips > a.m_deathPips || b.m_balancePips > a.m_balancePips;
// What the game offers: real cost against the shown pips, ice being the player's own school and life the helper's.
bool Offered(Spell s, PipCount p) {
    var twice = s.m_magicSchoolID == (uint) MagicSchool.Ice || s.m_magicSchoolID == (uint) MagicSchool.Life ? 2 : 1;
    var ice = p.m_icePips * (s.m_magicSchoolID == (uint) MagicSchool.Ice ? 2 : 1);
    var life = p.m_lifePips * (s.m_magicSchoolID == (uint) MagicSchool.Life ? 2 : 1);
    return p.m_genericPips + p.m_powerPips * twice + ice + life >= s.m_pipCost.m_spellRank;
}
int Hands() => got.Count(m => m is DOODLEDOUG_MESSAGES_51_PROTOCOL.MSG_COMBATHAND);
int Pickers() => got.Count(m => m is DOODLEDOUG_MESSAGES_51_PROTOCOL.MSG_SHOWCOMBATUI);
uint? Queued(CombatDuelSubCircle c) => resolver.GetQueuedAction(c) is { } q ? (uint) (q.Spell?.m_templateID ?? 0) : null;

await InDuel(Round);
await Click(CombatMoveType.Pass);
await Until(() => Queued(life) is not null && Queued(storm) is not null);
Must(Queued(life) is not null && Queued(storm) is not null && Pickers() == 0, "without manual the AI picks for both");

Must((await Command("manual")).Contains("pick your own move"), "manual turns on");
await InDuel(Round);
await Task.Delay(400);
Must(Queued(life) is null && Hands() == 0, "nothing is shown before the player's own pick");
await Click(CombatMoveType.Attack, 0, 0);
await Until(() => Queued(storm) is not null);
await Task.Delay(300);
Must(Queued(me) == Id("Frost Beetle"), "the player's spell is theirs");
Must(Pickers() == 1 && LastHand().Count == 5, "the helper's five cards and the picker come up");
Must(Queued(storm) is not null && Queued(life) is null && d._awaitingCombatMoves, "the other helper keeps its AI and the round waits");
Must(Stats() is { m_lifeMastery: 1, m_iceMastery: 0 } && Pips() is { m_powerPips: 1, m_icePips: 1 }, "the helper's masteries go out, the player's own power and school pips stay on screen");
Must(me.CombatParticipant.m_pipCount.m_genericPips == 1 && me.ClientGameStats.m_lifeMastery == 0, "the player's real pips and masteries are untouched");
var shownNormal = Pips().m_genericPips;
await InDuel(() => d.SendCombatPips());
await Task.Delay(500);
Must(Pips().m_genericPips == shownNormal && Notices() == 0, "after everyone's pips go out, the shown ones come up again without a notice");
Must(LastHand().All(c => Offered(c, Pips()) == life.HasPipsForSpell(c)), "the game offers exactly the cards the helper can pay for: " + string.Join(",", LastHand().Select(c => c.m_pipCost.m_spellRank + (Offered(c, Pips()) ? "+" : "-"))));
await InDuel(() => {
    var random = new Random(1);
    var (own, his) = (me.CombatParticipant.m_pipCount, life.CombatParticipant.m_pipCount);
    int blocked = 0, spare = 0, loud = 0, cards = 0;
    for (var i = 0; i < 20000; i++) {
        me.CombatParticipant.m_pipCount = new PipCount { m_genericPips = (byte) random.Next(4), m_powerPips = (byte) random.Next(4), m_icePips = (byte) random.Next(2) };
        life.CombatParticipant.m_pipCount = new PipCount { m_genericPips = (byte) random.Next(3), m_powerPips = (byte) random.Next(4), m_lifePips = (byte) random.Next(2) };
        var shown = me.PipsToPickFor(life);
        var real = me.CombatParticipant.m_pipCount;
        if (Notice(real with { m_genericPips = shown.m_genericPips }, shown) || Notice(shown with { m_genericPips = real.m_genericPips }, real)) loud++;
        foreach (var c in life.GetCurrentHand().m_spellList) {
            cards++;
            if (life.HasPipsForSpell(c) && !Offered(c, shown)) blocked++;
            if (!life.HasPipsForSpell(c) && Offered(c, shown)) spare++;
        }
    }
    (me.CombatParticipant.m_pipCount, life.CombatParticipant.m_pipCount) = (own, his);
    Console.WriteLine($"20000 pip layouts, {cards} cards: {blocked} blocked wrongly, {spare} offered though too dear, {loud} with a notice");
    if (blocked + loud > 0) throw new Exception("wrong pips shown");
});
Must(SpellFactory.GetSpell("Forest Lord").m_pipCost.m_spellRank == life._combatDeck.LastGivenHand[0].m_pipCost.m_spellRank, "the helper's real costs stay");
await Click(CombatMoveType.ChangeMind);
Must(Queued(me) == Id("Frost Beetle"), "the game's own Unready does not drop the player's spell");
await Click(CombatMoveType.Attack, 0);
Must(Queued(life) is null && Pickers() == 2 && !Mine(), "a spell the helper can't pay for is refused and the picker reopens");
await Click(CombatMoveType.Discard, 3);
Must(LastHand().Count == 4 && me.HandCount == 2 && Queued(life) is null, "a discard leaves the helper's hand, not the player's");
await Click(CombatMoveType.Attack, 1, 3);
Must(LastHand().Count == 3 && LastHand()[2].m_enchantment == Id("Colossal") && Queued(life) is null, "an enchantment goes onto the helper's card and the pick is still to come");
await Click(CombatMoveType.Attack, 9);
Must(Queued(life) is null && d._awaitingCombatMoves, "an empty hand slot does not pass the helper's turn");
await Click(CombatMoveType.Attack, LastHand().FindIndex(s => s.m_templateID == Id("Imp")), 0);
Must(Queued(life) == Id("Imp") && resolver.GetQueuedAction(life).SelectedTarget == circles[0], "the pick is queued as the helper's, on the chosen enemy");
Must(Pips() is { m_genericPips: 1, m_powerPips: 1, m_icePips: 1 } && Notices() == 0 && Stats().m_lifeMastery == 0, "the player's pips and masteries are back before the round");
Must(Queued(me) == Id("Frost Beetle") && Mine() && !d._awaitingCombatMoves, "the player's hand is back and the round may start");

await InDuel(Round);
await Click(CombatMoveType.Pass);
await Click(CombatMoveType.Pass);
Console.WriteLine($"after two passes: player {Queued(me)}, helper {Queued(life)}, AI helper {Queued(storm)?.ToString() ?? "still thinking"}, waiting {d._awaitingCombatMoves}");
Must(Queued(me) == 0 && Queued(life) == 0 && Mine(), "the second pass is the helper's");
await Until(() => !d._awaitingCombatMoves);
Must(Queued(storm) is not null && !d._awaitingCombatMoves, "the round starts once the AI helper has picked too");

await InDuel(Round);
await Click(CombatMoveType.Pass);
await InDuel(() => d._planningStartedAt = DateTime.UtcNow);
Must(!Mine(), "helper's hand is up before the time runs out");
var think = dll.GetTypes().Single(t => t.Name == "BotThink");
await InDuel(() => side.DuelMessage(d, Activator.CreateInstance(think, Any, null, [d.Duel.m_roundNum, true], null)));
Must(Queued(life) is not null && Mine() && Pips().m_genericPips == 1 && Notices() == 0 && got.OfType<EXTENDEDBASE_2_PROTOCOL.MSG_SERVERMESSAGE>().Any(m => m.Message.ToString().Contains("time is up")), "at the last call the AI picks and the player's hand comes back");

await InDuel(Round);
await InDuel(() => {
    me.CombatParticipant.m_pipCount.m_genericPips = 0;
    life.CombatParticipant.m_pipCount.m_powerPips = 4;
    d._planningStartedAt = DateTime.UtcNow.AddSeconds(-25);
});
await Click(CombatMoveType.Pass);
Must(Pips().m_genericPips > 1 && Notices() == 0, $"a poor player gets {Pips().m_genericPips} normal pips for the helper's cards, one at a time, without a notice");
Must(LastHand().All(c => Offered(c, Pips()) || !life.HasPipsForSpell(c)), "every card the helper can pay for can be clicked");
await InDuel(() => d.SendCombatPips());
await Task.Delay(500);
Must(Pips().m_genericPips > 1, "they come up again after everyone's pips");
var left = d.PlanningSeconds - (DateTime.UtcNow - d._planningStartedAt).TotalSeconds;
Must(left is > 18 and <= 20, $"a late pick still leaves time for the helper ({left:0.0} s)");
Must((await Command("auto")).Contains("themselves"), "auto turns it off");
await Until(() => Queued(life) is not null);
Must(Mine() && Queued(life) is not null, "auto hands the card picker back and the AI picks");

await Command("manual");
await InDuel(Round);
await Click(CombatMoveType.Pass);
Must(!Mine(), "helper's hand is up before leave");
await Command("leave");
Must(Mine() && !life.Occupied, "leave gives the player's hand back");

// Own decks from the editor: read at each summon, held exactly as written, and played by the AI.
var decksFile = Path.GetFullPath("trio-decks.json");
dll.GetTypes().Single(t => t.Name == "TrioSpells").GetField("OwnDecksPath", Any)!.SetValue(null, decksFile);
async Task<CombatDuelSubCircle> Summon(string json, params string[] words) {
    File.WriteAllText(decksFile, json);
    var said = await Command(words);
    return circles.FirstOrDefault(c => c.Occupied && c.SlotIndex > 4) ?? throw new Exception(said);
}
bool AreaTactics(CombatDuelSubCircle c) {
    var active = (System.Collections.IDictionary) dll.GetTypes().Single(t => t.Name == "TrioBody").GetField("Active", Any)!.GetValue(null)!;
    return (bool) ((System.Runtime.CompilerServices.ITuple) active[c.ParticipantObject.m_globalID.Full]!)[6]!;
}
string Cards(CombatDuelSubCircle c) => string.Join(",", c._combatDeck.AllCards.GroupBy(x => x.Id).OrderBy(g => g.Key).Select(g => g.Key + "x" + g.Sum(x => x.Copies)));
string Deck(params (string Name, int Copies)[] of) => string.Join(",", of.OrderBy(x => Id(x.Name)).Select(x => Id(x.Name) + "x" + x.Copies));
string Json(string key, params (string Name, int Copies)[] of) => $"{{\"{key}\":{{" + string.Join(",", of.Select(x => $"\"{Id(x.Name)}\":{x.Copies}")) + ",\"1\":5}}";
(string, int)[] single = [("Thunder Snake", 4), ("Kraken", 5), ("Stormblade", 1)];
var helper = await Summon(Json("Storm 60", single), "storm", "60");
Must(Cards(helper) == Deck(single) && !AreaTactics(helper), "an own deck is exactly the cards written, without the unknown one or gear cards: " + Cards(helper));
var ownDeck = helper._combatDeck;
var plays = 0;
for (var i = 0; i < 4; i++) {
    await InDuel(() => {
        resolver.Reset();
        d.Duel.m_roundNum++;
        d._awaitingCombatMoves = true;
        d._planningStartedAt = DateTime.UtcNow;
        helper.AddedToDuel = true;
        Set(helper, "CombatParticipant", new CombatParticipant { m_primaryMagicSchoolID = (int) helper.ParticipantGameStats.m_schoolID, m_pipCount = new PipCount { m_genericPips = 6 } });
        ownDeck.Reshuffle();
        helper.GetCurrentHand();
        Set(ownDeck, "LastGivenHand", new[] { "Thunder Snake", "Kraken", "Stormblade" }.Skip(i % 2).Take(2).Select(n => SpellFactory.GetSpell(n)).ToList());
        resolver.AddCombatMove(CombatMoveType.Pass, circles[0], null, null);
        side.PlanningBegins(d);
    });
    await Click(CombatMoveType.Pass);
    await Until(() => Queued(helper) is not null);
    if (Queued(helper) is > 0) plays++;
}
Must(plays == 4, $"the AI plays a deck of single-target hits ({plays} of 4 rounds)");
await Command("leave");
(string, int)[] area = [("Tempest", 6), ("Storm Lord", 2)];
helper = await Summon(Json("Storm 60", area), "storm", "60");
Must(Cards(helper) == Deck(area) && AreaTactics(helper), "a changed file counts at the next summon, and all-area hits keep the area tactics");
await Command("leave");
helper = await Summon(Json("Storm 100", area), "storm", "60");
var builtIn = Cards(helper);
Must(builtIn != Deck(area) && helper._combatDeck.AllCards.Sum(c => c.Copies) == 11 && AreaTactics(helper), "another level keeps its built-in deck: " + builtIn);
await Command("leave");
foreach (var bad in new[] { "{broken", "{}", "{\"Storm 60\":{}}", "{\"Storm 60\":null}", "null", $"{{\"Storm 60\":{{\"{Id("Tempest")}\":65}}}}" }) {
    helper = await Summon(bad, "storm", "60");
    Must(Cards(helper) == builtIn, "an unusable file gives the built-in deck: " + bad);
    await Command("leave");
}
File.Delete(decksFile);

// Pins of other schools: only .jewel add takes them, and your own school's pin of the same name still comes first.
var entries = File.ReadLines(Path.Combine(server, "id-lookup", "ids.csv")).Skip(1).Select(l => l.Split(',')).Where(c => c.Length == 6 && c[1] == "Item")
    .Select(c => new IdCatalogEntry(ulong.Parse(c[0]), IdCatalogKind.Item, c[2], c[3], int.Parse(c[4]), c[5])).ToList();
typeof(IdCatalog).GetField("s_entries", Any)!.SetValue(null, entries);
WizItemTemplate Template(ulong id) => (WizItemTemplate) CoreObjectFactory.GetCoreTemplate(id);
WizClientObjectItem Wear(JewelSocketType shape, out int socket) {
    foreach (var id in new ulong[] { 1617596, 1617617, 1696609, 1696616, 1548931, 1592356, 1690625, 1548924, 1338355, 455071 }.Concat(entries.Where(e => e.Path.Contains("Equipment")).Select(e => e.Id))) {
        socket = JewelSockets.GetSockets(Template(id)).FindIndex(x => x?.m_socketType == shape);
        if (socket >= 0) return new WizClientObjectItem { m_templateID = id, m_globalID = 70007UL, m_inactiveBehaviors = [] };
    }
    throw new Exception("no item with a socket " + shape);
}
var sword = Wear(JewelSocketType.SOCKETTYPE_PINSQUARESWORD, out var swordSocket);
var foreign = entries.First(e => e.Name == "Ice Punishing Pin (50)" && e.School == "Storm");
Must(JewelSockets.CheckSocket(w, sword, Template(foreign.Id), swordSocket) == "Only Storm wizards can use that jewel.", "the game window and the helpers still refuse another school's pin");
Must(JewelSockets.CheckSocket(w, sword, Template(foreign.Id), swordSocket, true) is null, "the command takes another school's pin");
var tooHigh = entries.First(e => e.Name == "Fire Punishing Pin (140)" && e.School == "Storm");
Must(JewelSockets.CheckSocket(w, sword, Template(tooHigh.Id), swordSocket, true)?.StartsWith("You must be level 140") == true, "a pin's level still counts");
var schoolJewel = entries.Where(e => e.Path.Contains("/Jewels/") && !e.Path.Contains("/Pin/") && e.School is "Storm" or "Fire").Select(e => Template(e.Id))
    .First(t => t?.m_equipRequirements?.m_requirements?.OfType<ReqSchoolOfFocus>().Any(r => !r.m_applyNOT) == true
        && t.m_equipRequirements.m_requirements.OfType<ReqMagicLevel>().All(r => r.m_numericValue <= 100)
        && JewelSockets.GetShape(t) is JewelSocketType.SOCKETTYPE_CIRCLE or JewelSocketType.SOCKETTYPE_SQUARE or JewelSocketType.SOCKETTYPE_TRIANGLE or JewelSocketType.SOCKETTYPE_TEAR);
var jewelItem = Wear(JewelSockets.GetShape(schoolJewel)!.Value, out var jewelSocket);
Must(JewelSockets.CheckSocket(w, jewelItem, schoolJewel, jewelSocket, true)?.StartsWith("Only ") == true, "an ordinary school jewel keeps its school");
uint Added(string name) {
    sword.m_inactiveBehaviors.Clear();
    w.EquipmentBehavior.EquippedItems = [sword];
    var jewel = typeof(IdCatalog).Assembly.GetTypes().Single(t => t.Name == "CommandJewelProtocol");
    var command = Activator.CreateInstance(jewel, true)!;
    Set(command, "Context", new CommandContext { Character = w, CharacterObject = obj, ZoneActor = zone, SessionActor = session });
    // The check has no database, so saving throws after the pin is in.
    try { jewel.GetMethod("AddCommand", Any)!.Invoke(command, [name]); } catch (TargetInvocationException) { }
    return JewelSockets.GetPairs(sword).SingleOrDefault()?.m_jewelTemplateID ?? 0;
}
Must(Added(foreign.Id.ToString()) == foreign.Id, ".jewel add with an ID puts in another school's pin");
Must(Added("Storm Punishing Pin (50)") == entries.Single(e => e.Name == "Storm Punishing Pin (50)" && e.School == "Ice").Id, ".jewel add with a shared name picks your own school's pin");
Must(Added("Ice Punishing Pin (50)") is var own && entries.Single(e => e.Id == own).Name == "Ice Punishing Pin (50)", ".jewel add gives a pin of your own school's damage, which no school has");

// Walking monsters: a game sent one mid-leg is told where it walks, and the path keeps the order of the game files.
var walkerEntity = (ZoneEntity) RuntimeHelpers.GetUninitializedObject(typeof(ZoneEntity));
var walkerZone = (Zone) RuntimeHelpers.GetUninitializedObject(typeof(Zone));
typeof(Zone).GetField("<ScriptState>k__BackingField", Any)!.SetValue(walkerZone, new ZoneScriptState(null));
Set(walkerEntity, "ZoneRef", zone);
Set(walkerEntity, "Zone", walkerZone);
Set(walkerEntity, "ActiveGameObject", new WizClientObject { m_globalID = 60006UL, m_nMobileID = 77, m_location = new(0, 0, 0) });
typeof(ZoneEntity).GetField("<PlayerSpots>k__BackingField", Any)!.SetValue(walkerEntity, new ConcurrentDictionary<ulong, Imcodec.Math.Vector3>());
var path = new PathMovementComponent(walkerEntity);
var render = new RenderComponent(walkerEntity);
Set(walkerEntity, "Components", new Dictionary<ZoneEntityComponent, IActorRef> { [path] = zone, [render] = zone });
NodeObject Node(ulong id, float x, float y) => new() { m_id = id, m_location = new(x, y, 0) };
var fileOrder = new List<NodeObject> { Node(97, 0, 0), Node(101, -4000, 0), Node(100, -4000, -4000) };
void Call(object o, string name, params object[] a) => o.GetType().GetMethod(name, Any)!.Invoke(o, a);
object[] Sent() { got.Clear(); Call(render, "SendObjectTo", session); Thread.Sleep(300); return [.. got.Where(m => m is GAME_5_PROTOCOL.MSG_NEWOBJECT or GAME_5_PROTOCOL.MSG_SERVERMOVE)]; }
Call(path, "ReceivePathDetails", new ZONE_102_PROTOCOL.MSG_PATHDETAILS { NodeObjects = fileOrder });
Must(((List<NodeObject>) typeof(PathMovementComponent).GetField("_nodes", Any)!.GetValue(path)).Select(n => n.m_id.Full).SequenceEqual([97UL, 101UL, 100UL]), "the path keeps the order of the game files");
Must(Sent() is [GAME_5_PROTOCOL.MSG_NEWOBJECT], "a monster that stands is sent without a walk");
Set(path, "_currentNode", fileOrder[1]);
Set(path, "_movementSpeed", 200f);
Set(path, "_movementScale", 1f);
Set(path, "_lastMoveTime", DateTime.Now.AddSeconds(-5));
Must(Sent() is [GAME_5_PROTOCOL.MSG_NEWOBJECT, GAME_5_PROTOCOL.MSG_SERVERMOVE { MobileID: 77 } walk] && (short) walk.LocationX * 4 == -4000 && walk.LocationY == 0,
    "a monster seen mid-leg comes first, then where it walks to");
path.Stop();
Must(Sent() is [GAME_5_PROTOCOL.MSG_NEWOBJECT], "a monster in a battle is not sent walking");
// The helpers' button: up by itself when the cards are first chosen, for the player alone.
int Buttons() { Thread.Sleep(200); return got.OfType<GAME_5_PROTOCOL.MSG_START_CLIENT_PROCESS>().Count(m => m.JobID == Imlight.CoreLib.Game.Services.MinigameService.TRIO_BUTTON_PROCESS); }
async Task<int> Planning(ulong duel) {
    d.Duel.m_duelID = duel;
    got.Clear();
    await InDuel(() => side.PlanningBegins(d));
    return Buttons();
}
d.BotState = null;
Must(await Planning(50006UL) == 1, "the button comes up by itself in a new battle");
Must(await Planning(50006UL) == 0, "it is not started again the next round");
Set(me, "ParticipantObject", null);
Must(await Planning(50006UL) == 0, "no button without a player");
Set(me, "ParticipantObject", obj);
Must(await Planning(50006UL) == 1, "a player who left and came back gets it again");
Console.WriteLine("ALL PASS");
Environment.Exit(0);

internal sealed record Do(CombatDuelComponent Duel, Action Act, TaskCompletionSource Done);

internal sealed class Host : ReceiveActor, IWithTimers {
    public ITimerScheduler Timers { get; set; }
    private ushort _next = 3;
    public Host(ConcurrentQueue<object> log) {
        CombatDuelComponent duel = null;
        Receive<Do>(m => {
            duel = m.Duel;
            duel.Timers = Timers;
            try { m.Act(); m.Done.SetResult(); } catch (Exception e) { m.Done.SetException(e); }
        });
        Receive<BotDoorMessage>(m => { if (duel is not null) BotDoor.Side.DuelMessage(duel, m.Payload); });
        Receive<ComponentMessage>(m => {
            if (m.Message is BotDoorMessage b) {
                duel = (CombatDuelComponent) m.Component;
                duel.Timers = Timers;
                BotDoor.Side.DuelMessage(duel, b.Payload);
            }
        });
        Receive<ZONE_102_PROTOCOL.MSG_GETRESERVEDMOBILEID>(_ => Sender.Tell(new ZONE_102_PROTOCOL.MSG_GETRESERVEDMOBILEIDRSP { MobileID = ++_next }));
        Receive<object>(m => m.GetType().Name == "ShownPipsDue", m => typeof(CombatDuelComponent)
            .GetMethod("ReceiveShownPipsDue", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(duel, [m]));
        ReceiveAny(m => log?.Enqueue(m));
    }
}

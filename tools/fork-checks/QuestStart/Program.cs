// Local check: what starts each quest (its giver, its dungeon or encounter, by itself, or nothing).
// Run from ImlightManager: dotnet run --project Trio/QuestStart/Check.csproj -c Release -- <list.txt>
using System.Reflection;
using System.Text.RegularExpressions;
using Imcodec.ObjectProperty.TypeCache;
using Imcodec.Wad;
using Imlight.Common;
using Imlight.CoreLib.Game.Madlibs;
using Imlight.CoreLib.Game.Services;
using Imlight.CoreLib.Game.Tools;
using Imlight.CoreLib.Shared.Behaviors;
using Imlight.CoreLib.Shared.Resources;
using Imlight.CoreLib.WizardData;
using Imlight.CoreLib.WizardData.Collections;
using Imlight.CoreLib.WizardData.Models.Player;

const BindingFlags Any = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
var server = Path.GetFullPath("Server");
var list = Path.GetFullPath(args[0]);
System.Runtime.Loader.AssemblyLoadContext.Default.Resolving += (c, n) => File.Exists(Path.Combine(server, n.Name + ".dll")) ? c.LoadFromAssemblyPath(Path.Combine(server, n.Name + ".dll")) : null;
Directory.SetCurrentDirectory("Trio/QuestStart");
// The server's own settings, with this folder's data and nothing fetched.
var own = new Dictionary<string, string> {
    ["SpiralDBDisableRemote"] = "true", ["SpiralDBAutoFetch"] = "false",
    ["SpiralDBLocalPath"] = Path.Combine(server, "spiraldb-cache"), ["SpiralDBExtraPath"] = Path.Combine(server, "spiraldb-extra"),
};
File.WriteAllLines("local.ini", File.ReadLines(Path.Combine(server, "Config", "Imlight.ini")).Where(l => !own.ContainsKey(l.Split('=')[0].Trim()))
    .SelectMany(l => l.Trim() == "[Database]" ? new[] { l }.Concat(own.Select(o => $"{o.Key} = {o.Value}")) : [l]));
Environment.SetEnvironmentVariable("IMLIGHT_LOG_PATH", Path.GetFullPath("test.log"));
ConfigurationManager.Initialize(Path.GetFullPath("local.ini"));
using var root = File.OpenRead(Directory.GetFiles(Path.Combine(server, "wad-files"), "Root*.wad").First());
typeof(RootArchiveLoader).GetField("s_rootWad", Any)!.SetValue(null, ArchiveParser.Parse(root));
typeof(RootArchiveLoader).GetProperty("IsLoaded", Any)!.SetValue(null, true);
_ = new Imlight.Director.ResourceContainer();
SpiralDB.Load();

bool Ask(string name, QuestTemplate q) => (bool) typeof(QuestService).GetMethod(name, Any)!.Invoke(null, [q])!;
var places = (Dictionary<ulong, List<string>>) typeof(QuestChecker).GetMethod("ReadNpcZones", Any)!.Invoke(null, null)!;
var quests = QuestTemplateCollection.GetAllQuests().OrderBy(q => (string) q.m_questName, StringComparer.Ordinal).ToList();
string How(QuestTemplate q) {
    var giver = QuestMadlibs.GiverTemplateOf(q);
    return DungeonQuestIndex.IsDungeonQuest(q.m_questName) ? "dungeon"
        : Ask("IsEncounter", q) ? "encounter"
        : giver != 0 ? $"giver {giver} {(places.ContainsKey(giver) ? "" : "NOT-PLACED ")}needs[{string.Join(",", QuestGuide.NeededQuests(q.m_requirements))}]{(q.m_requirements?.m_requirements is { Count: > 0 } ? "" : " NONE")}"
        : q.m_clientTags?.Any(t => (string) t == "ImlightAutoStart") == true || Ask("IsGiverlessChainQuest", q) ? $"itself needs[{string.Join(",", QuestGuide.NeededQuests(q.m_requirements))}]" : "NOTHING";
}
var how = quests.ToDictionary(q => (string) q.m_questName, How);
File.WriteAllLines(list, how.Select(h => h.Key + "\t" + h.Value));

var ok = true;
void Must(bool good, string what) { Console.WriteLine((good ? "PASS " : "FAIL ") + what); ok &= good; }
Must(how["CL-MAIN-C01-001"].StartsWith("giver ") && how["CL-MAIN-C01-001"].Contains("needs[WC-MAIN-C01-013]"), "Deeper and Deeper has a giver and follows Door to the Stars");
Must(how["AZ-THREE-C04-001"] == "itself needs[AZ-THREE-C03-001]", "King of Fang and Claw starts by itself after the quest before it");
var stuck = how.Where(h => Regex.IsMatch(h.Key, "^(CL|ZF|AV|AZ|KR|AQ)-") && h.Value == "NOTHING").Select(h => h.Key).ToList();
Must(stuck.Count == 0, $"Celestia to Aquila: every quest can start (stuck: {string.Join(", ", stuck.Take(20))})");
Must(how["WC-MAIN-C01-003"] == "NOTHING", "An old version of a Wizard City quest is still not offered");
// No database: a bot's wizard is never saved.
var db = Imlight.CoreLib.WizardData.Databases.PlayerDatabase.Instance;
db.GetType().BaseType!.GetField("_store", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(db, new Raven.Client.Documents.DocumentStore());
// Zoom's StartQuest: the story before Celestia counts as done, and nothing of it is offered again.
var zoom = Wizard.NewBot(Imlight.CoreLib.Game.BotPlayers.BotIds.CharIdOf(1), MagicSchool.Storm, new WizardCharacterBehavior(), 0, 190);
var celestia = QuestTemplateCollection.GetQuestByName("CL-MAIN-C01-001");
Must(!MapService.IsOfferedTo(celestia, zoom), "Celestia's first quest is closed to a wizard with no story done");
var start = Assembly.LoadFrom(Path.Combine(server, "bots", "Imlight.Bots.dll")).GetType("Imlight.CoreLib.Game.Ultimus.ZoomStart")!;
var marked = (int) start.GetMethod("StoryBefore", Any)!.Invoke(null, [zoom, celestia])!;
Must(marked > 100 && MapService.IsOfferedTo(celestia, zoom), $"Marking the {marked} quests before it opens it");
var wrong = quests.Where(q => zoom.HasCompletedQuest(q.m_questName) && !Regex.IsMatch(q.m_questName, "^(WC(?!-PrePL)|KT|MB|MS|DS|QT|GH|PA)-")).Select(q => (string) q.m_questName).ToList();
Must(wrong.Count == 0, $"Nothing of Celestia or a later world is marked done ({string.Join(", ", wrong.Take(20))})");
var back = QuestService.QuestFinderGivers().Where(g => QuestStory.IsStory(g.Quest) && MapService.IsOfferedTo(g.Quest, zoom)
    && Regex.IsMatch(QuestGuide.GiverZone(g.Quest), "^(WizardCity|Krokotopia|Marleybone|MooShu|DragonSpire)/")).Select(g => (string) g.Quest.m_questName).ToList();
Must(back.Count == 0, $"No story quest of an earlier world is offered any more ({string.Join(", ", back)})");
zoom.QuestBehavior.AddQuest(new QuestInstance(celestia, zoom.CharId));
Must(zoom.QuestBehavior.CurrentQuestInstances.Single().IsGoalActive(celestia.m_startGoals[0]), "He holds it on its first step");
// The holidays: the days they are on, and what the game's own Wizard City shows with each one.
bool On(string setting, string day) => (bool) typeof(GlobalRegistryCollection).GetMethod("HolidayIsOn", Any)!.Invoke(null, ["Christmas", setting, DateTime.Parse(day)])!;
Must(On("12-01..01-05", "2026-12-01") && On("12-01..01-05", "2026-12-31 23:59") && On("12-01..01-05", "2027-01-05 23:59")
    && !On("12-01..01-05", "2026-11-30 23:59") && !On("12-01..01-05", "2027-01-06"), "A holiday over the New Year is on from its first day through its last");
Must(On("10-01..11-02", "2026-10-31") && !On("10-01..11-02", "2026-12-25") && On("on", "2026-07-01") && !On("OFF", "2026-12-25"), "A holiday within a year, On and Off");
Must(!On("1-12..5-1", "2026-12-25") && !On("12-32..01-05", "2026-12-25") && !On("yes", "2026-12-25"), "A setting that is no holiday setting is off");
var maps = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "KingsIsle Entertainment", "Wizard101", "Data", "GameData");
int Shown(string map, string tag, string holiday, string setting) {
    File.WriteAllText("holiday.ini", $"[Holidays]\n{holiday} = {setting}\n");
    ConfigurationManager.Initialize(Path.GetFullPath("holiday.ini"));
    using var file = File.OpenRead(Path.Combine(maps, map + ".wad"));
    new Imcodec.ObjectProperty.BindSerializer().Deserialize<WizZoneData>(ArchiveParser.Parse(file).OpenFile("gamedata.bin")!.Value.ToArray(), 1, out var data);
    return data.m_objectList.Count(o => o is not null && Regex.IsMatch(o.m_zoneTag.ToString(), tag) && (o.m_spawnRequirements is not { } needs
        || Imlight.CoreLib.Game.Requirements.RequirementDispatcher.EvaluateRequirements(needs,
            new Imlight.CoreLib.Game.Requirements.Contexts.ZoneRequirementContext(needs, null, null, zoom))));
}
foreach (var (map, tag, holiday, count) in new[] {
    ("WizardCity-WC_Hub", "^CH_", "Christmas", 26), ("WizardCity-WC_Shop_Area", "^WC-ChristmasShop", "Christmas", 1),
    ("WizardCity-WC_Hub", "^HO", "Halloween", 19), ("WizardCity-WC_Shop_Area", "^WC-OCT", "Halloween", 1), ("WizardCity-WC_Hub", "BDay|^Bday", "WizardDay", 10),
    ("WizardCity-WC_Hub", "^LunarNewYear", "LunarNewYear", 1), ("WizardCity-WC_Shop_Area", "^WC-FEB", "Vallentines", 1),
    ("WizardCity-WC_Shop_Area", "^WC-MAR", "StPatricks", 1), ("WizardCity-WC_Shop_Area", "^WC-APR", "Easter", 1), ("WizardCity-WC_Ravenwood", "^Krampus_Door", "Krampus", 1),
}) {
    var (on, off) = (Shown(map, tag, holiday, "On"), Shown(map, tag, holiday, "Off"));
    Must(on == count && off == 0, $"{holiday} in {map}: {on} shown when on (of {count}), {off} when off");
}
Environment.Exit(ok ? 0 : 1);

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
using Imlight.CoreLib.Shared.Resources;
using Imlight.CoreLib.WizardData;
using Imlight.CoreLib.WizardData.Collections;

const BindingFlags Any = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
var server = Path.GetFullPath("Server");
var list = Path.GetFullPath(args[0]);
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
Environment.Exit(ok ? 0 : 1);

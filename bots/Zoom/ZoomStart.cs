using System;
using System.IO;
using System.Linq;
using Imcodec.ObjectProperty.TypeCache;
using Imlight.Common;
using Imlight.CoreLib.Game.BotShared;
using Imlight.CoreLib.Game.Requirements.Contexts;
using Imlight.CoreLib.Game.Services;
using Imlight.CoreLib.Game.Tools;
using Imlight.CoreLib.WizardData.Collections;
using Imlight.CoreLib.WizardData.Models.Player;

namespace Imlight.CoreLib.Game.Ultimus;

/// <summary>
/// Where Zoom starts scouting: [Zoom] StartQuest, a quest's code. The story before it counts as done for him alone, and he
/// holds that quest when he logs in. Once per code and wizard (logs/zoom/started-at.txt), so a restart
/// does not send him back; another code moves him again.
/// </summary>
internal static class ZoomStart {

    internal const string STARTED_FILE = "started-at.txt";

    /// <summary>Moves Zoom to his start quest (he must be logged out).</summary>
    internal static void AtQuest(ulong charId) {
        var code = ConfigurationManager.GetValue("Zoom.StartQuest", "").Trim();
        var marker = Path.Combine(UltimusSeat.Zoom.Folder, STARTED_FILE);
        var moved = $"{code} {charId}";
        try {
            if (code.Length == 0 || (File.Exists(marker) && File.ReadLines(marker).FirstOrDefault() == moved)) {
                return;
            }

            if (QuestTemplateCollection.GetQuestByName(code) is not { } template) {
                Logger.Warning("Zoom: StartQuest {0} is not a quest on this server, so he stays where he is.", Logger.Args(code));
                return;
            }

            if (WizardCollection.GetCharacter(charId) is not { QuestBehavior: { } story } wizard) {
                Logger.Warning("Zoom: his wizard {0} was not found to move to {1}.", Logger.Args(charId, code));
                return;
            }

            foreach (var name in story.CurrentQuestInstances.Where(q => q is not null).Select(q => q.QuestName).ToList()) {
                wizard.RemoveQuest(name);
            }

            var done = StoryBefore(wizard, template);
            // From its first step, also when he scouted it before.
            story.RemoveAllQuestRegistryEntries(code);
            if (!wizard.AddQuest(new QuestInstance(template, charId))) {
                return;
            }

            Directory.CreateDirectory(UltimusSeat.Zoom.Folder);
            File.WriteAllLines(marker, [moved, $"Moved at {DateTime.Now:yyyy-MM-dd HH:mm}; {done} earlier quest(s) count as done."]);
            Logger.Information("Zoom: starts at {0} ({1}); {2} earlier quest(s) count as done.",
                Logger.Args(QuestGuide.QuestTitle(template), code, done));
        }
        catch (Exception e) {
            Logger.Warning("Zoom: could not be moved to {0}: {1}", Logger.Args(code, e.Message));
        }
    }

    /// <summary>
    /// The quests <paramref name="start"/> needs, as .toquest marks them, then the rest of the story of the worlds before its
    /// own: left open, he would go back to it when the next quest never comes, and never mark that down as broken. A quest
    /// that waits on one not done yet (Merle Ambrose sends a wizard to later worlds too) stays open. Returns how many.
    /// </summary>
    internal static int StoryBefore(Wizard wizard, QuestTemplate start) {
        var done = QuestService.MarkEarlierQuestsDone(wizard, start);
        var world = World(start);
        var open = QuestTemplateCollection.GetAllQuests().Where(q => q is not null && World(q) > 0 && World(q) < world && BotStory.Plays(q)
            && !wizard.HasCompletedQuest(q.m_questName)).ToList();
        while (open.Where(q => Ready(wizard, q)).ToList() is { Count: > 0 } ready) {
            foreach (var quest in ready) {
                wizard.QuestBehavior.SetQuestRegistryValue(quest.m_questName, "Complete", 1);
                open.Remove(quest);
                done++;
            }
        }

        return done;
    }

    // The server's own check too, which knows "any one of these quests" (Tree Talk, after Khrysalis); a dungeon's own quest
    // would fail it for not standing in the dungeon.
    private static bool Ready(Wizard wizard, QuestTemplate quest)
        => QuestGuide.NeededQuests(quest.m_requirements).All(wizard.HasCompletedQuest)
           && (DungeonQuestIndex.IsDungeonQuest(quest.m_questName) || QuestService.FastForwardMeets(quest.m_requirements,
               new QuestRequirementContext(quest.m_requirements, null, null, wizard, quest.m_questName), true, 0));

    // The place in the main worlds of who gives a quest or, for a dungeon's own, of its dungeon; 0 for any other.
    private static int World(QuestTemplate quest) {
        var zone = QuestGuide.GiverZone(quest);
        return MainWorlds.Number((string.IsNullOrEmpty(zone) ? BotStory.InZone(quest) : zone).Split('/')[0]);
    }

}

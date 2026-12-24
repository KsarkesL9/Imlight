using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Imcodec.ObjectProperty.TypeCache;
using Imlight.Common;

namespace Imlight.CoreLib.WizardData;

/// <summary>
/// The quests of Celestia, Zafaria, Avalon, Azteca, Khrysalis and Aquila are written the old way, so nothing started
/// them: the giver's lines are kept as "QuestInfo" where the server looks for "Prep" (Deeper and Deeper had no giver),
/// and the quest before is the entry "WC-MAIN-C01-013_Complete" instead of the quest's own "Complete" entry, so a quest
/// told by a portrait (King of Fang and Claw) did not start by itself either. Both names are the same wizard entry.
/// Only these worlds: elsewhere such quests are old versions of ones the game replaced (Unicorn's Folly).
/// </summary>
internal static partial class QuestOldOffers {

    [GeneratedRegex("^(CL|ZF|AV|AZ|KR|AQ)-", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex WorldRegex();

    private const string DONE = "_Complete";

    /// <summary>Gives those quests their giver and names the quests before them. Runs once after SpiralDB loads, before <see cref="QuestChainOrder"/>.</summary>
    internal static void ApplyAll(IReadOnlyList<QuestTemplate> quests) {
        var offers = 0;
        foreach (var quest in quests) {
            if (quest?.m_questName is null || !WorldRegex().IsMatch((string) quest.m_questName)) {
                continue;
            }

            NameQuestBefore(quest.m_requirements);

            var dialogs = (quest.m_dialogList as ActorDialogList)?.m_dialogs;
            if (dialogs is null || dialogs.Any(d => (string) d?.m_dialogTag == "Prep")
                || dialogs.FirstOrDefault(d => (string) d?.m_dialogTag == "QuestInfo") is not { m_dialogEntries.Count: > 0 } info) {
                continue;
            }

            dialogs.Add(new ActorDialog {
                m_dialogTag = "Prep",
                m_dialogEntries = info.m_dialogEntries,
                m_madlibs = info.m_madlibs,
            });
            offers++;
        }

        Logger.Information("Quest offers: {0} quests from Celestia to Aquila now have their giver's lines (they were kept as QuestInfo only).",
            Logger.Args(offers));
    }

    private static void NameQuestBefore(Requirement requirement) {
        switch (requirement) {
            case ReqHasEntry { m_isQuestRegistry: false } entry when (string) entry.m_entryName is { } name && name.EndsWith(DONE):
                entry.m_isQuestRegistry = true;
                entry.m_questName = name[..^DONE.Length];
                entry.m_entryName = "Complete";
                break;
            case RequirementList list:
                list.m_requirements?.ForEach(NameQuestBefore);
                break;
        }
    }

}

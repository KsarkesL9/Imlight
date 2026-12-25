/*
 * Golden Patchlings for playing: won battles, quests finished for the first time and the Daily Assignment give the
 * reagent Patches takes (PatchesGear). The amounts are in Imlight.ini [Patchlings], read live; 0 turns one off.
 */

using System;
using System.Collections.Generic;
using System.Linq;
using Akka.Actor;
using Imcodec.ObjectProperty.TypeCache;
using Imlight.Common;
using Imlight.CoreLib.Game.Combat;
using Imlight.CoreLib.Game.DropTables;
using Imlight.CoreLib.Shared.Behaviors;
using Imlight.CoreLib.Shared.Resources;
using Imlight.CoreLib.WizardData.Models.Player;
using Imlight.CoreLib.WizardData.Models.World;

namespace Imlight.CoreLib.Game.Crafting;

internal static class PatchlingRewards {

    private const string PAID_PREFIX = "Patchlings_";

    private static int Setting(string key, int defaultValue)
        => Math.Clamp(ConfigurationManager.GetValue($"Patchlings.{key}", defaultValue), 0, ServerAlchemyBehavior.MaxStack);

    internal static int DailyAmount => Setting("DailyAmount", 10);

    /// <summary>What a won battle gives, once however many creatures it had, so called-in helpers add nothing.</summary>
    /// <param name="defeated">The beaten creatures: template ids or customs' keys.</param>
    /// <param name="wizardLevel">The wizard's level: far weaker creatures give 1 for a boss and nothing otherwise.</param>
    /// <param name="roll">0 to 100, against the chance of a battle without a boss.</param>
    internal static int ForBattle(IEnumerable<ulong> defeated, int wizardLevel, double roll) {
        var creatures = (defeated ?? []).Select(key => (CoreObjectFactory.GetCoreTemplate(Customs.BaseOf(key)) as GameObjectTemplate)
            ?.m_behaviors?.OfType<NPCBehaviorTemplate>().FirstOrDefault()).Where(npc => npc is not null).ToList();
        // Creature levels go to about 20 where wizards' go to 200; some late bosses have a low one but much health.
        bool Worthy(NPCBehaviorTemplate npc) => npc.m_nLevel >= wizardLevel / 10 || npc.m_nStartingHealth >= wizardLevel * 100;

        var boss = Setting("BossAmount", 4);
        if (creatures.Any(npc => npc.IsBoss() && Worthy(npc))) {
            return boss;
        }

        var usual = creatures.Any(Worthy) && roll < Setting("BattleChance", 50) ? 1 : 0;

        return creatures.Any(npc => npc.IsBoss()) ? Math.Max(usual, Math.Min(1, boss)) : usual;
    }

    /// <summary>What finishing a quest gives: only the first time a character finishes it, however it starts over later.</summary>
    /// <param name="doneBefore">Whether the character had finished it already, before this was kept.</param>
    internal static int ForQuest(Wizard wizard, string questName, bool doneBefore) {
        var amount = Setting("QuestAmount", 1);
        if (amount == 0 || wizard.HasRegistryValue(PAID_PREFIX + questName)) {
            return 0;
        }

        // Kept before it is given: a failed save costs one, never pays twice.
        return wizard.SetRegistryValue(PAID_PREFIX + questName, 1) && !doneBefore ? amount : 0;
    }

    /// <summary>Gives them, with the game's loot popup.</summary>
    /// <returns>What to tell the player when the bag had no room for all of them, else null.</returns>
    internal static string Give(IActorRef session, Wizard wizard, int amount) {
        if (wizard is null || amount <= 0) {
            return null;
        }

        var room = ServerAlchemyBehavior.MaxStack - (wizard.AlchemyBehavior.GetReagent(PatchesGear.REAGENT)?.m_quantity ?? 0);
        var given = Math.Min(amount, room);
        if (given > 0) {
            var loot = new DropTableResult();
            loot.Items.Add(new DropItemResult { ItemId = PatchesGear.REAGENT.ToString(), ItemName = "Golden Patchling", Quantity = given });
            LootGranter.GrantAndDisplay(session, wizard, loot);
        }

        return given < amount
            ? $"You can hold {ServerAlchemyBehavior.MaxStack} Golden Patchlings, so {amount - given} did not fit. Trade some with Patches in The Commons."
            : null;
    }

}

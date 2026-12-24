/*
 * Imlight
 * Copyright (C) 2026 Niduus
 *
 * This program is free software: you can redistribute it and/or modify
 * it under the terms of the GNU Affero General Public License as published by
 * the Free Software Foundation, either version 3 of the License, or
 * (at your option) any later version.
 *
 * This program is distributed in the hope that it will be useful,
 * but WITHOUT ANY WARRANTY; without even the implied warranty of
 * MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE. See the
 * GNU Affero General Public License for more details.
 *
 * You should have received a copy of the GNU Affero General Public License
 * along with this program. If not, see <http://www.gnu.org/licenses/>.
 *
 * ========================================================================
 * COMBAT COMPANIONS
 * ========================================================================
 * PURPOSE:
 * Build the utility part of a helper's deck and prepare its hand.
 * USAGE EXAMPLE:
 * .trio during a PvE battle
 * NOTE:
 * Applies only to temporary companions.
 * TODO:
 *
 * Created by: KsarkesL9 with Codex (GPT-6)
 * Version: KALI 1.0
 * Last Updated: 12/16/2026
 */

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Imcodec.ObjectProperty.TypeCache;
using Imlight.Common;
using Imlight.CoreLib.Game.BotShared;
using Imlight.CoreLib.Game.Combat;
using Imlight.CoreLib.Shared.Behaviors;
using Imlight.CoreLib.Shared.Resources;
using Card = Imlight.CoreLib.Game.Combat.RewrittenAI.Card;
using Imlight.CoreLib.Game.Spells;
using Imlight.CoreLib.Game.World;

namespace Imlight.CoreLib.Game.BotPlayers;

internal static class TrioSpells {
    // Pet Dragonblade, +30% for one hit. Keep the original card, cost and stacking rules.
    internal const uint Dragonblade = 912758508;
    private static readonly string[] DamageEnchants = ["Strong", "Giant", "Monstrous", "Gargantuan", "Colossal", "Epic"];
    private static readonly Lazy<Dictionary<string, int>> Levels = new(() => VanillaTrainers.All
        .SelectMany(t => t.Spells).Where(s => s.Kind == "School")
        .GroupBy(s => s.Name).ToDictionary(g => g.Key, g => (int)g.Min(s => s.Rank)));

    private static bool Learned(string name, int level) => Levels.Value.TryGetValue(name, out var from) && level >= from;

    internal static void Complete(Dictionary<uint, int> deck, string school, int level, BotStyle style, BotCards.Situation fight, int capacity) {
        if (deck.Count == 0) {
            return;
        }

        void Include(string name, int copies = 1, int? schoolQuest = null, uint templateId = 0) {
            if (name is null || !(schoolQuest is { } from ? level >= from : Learned(name, level)) ||
                (templateId == 0 ? SpellFactory.GetSpell(name) : SpellFactory.GetSpell(templateId)) is not { } spell ||
                BotCards.IsDevSpell(spell.m_templateID) ||
                CoreObjectFactory.GetCoreTemplate(spell.m_templateID) is not SpellTemplate { m_Treasure: false } template ||
                (!CombatEnchantments.IsEnchantment(template) && BotCards.CardOf(spell.m_templateID) is null)) {
                return;
            }
            if (templateId == Dragonblade && RewrittenAI.Read(spell) is not
                { Name: "Dragonblade - Pet", Blade: true, Hit: false, BladePercent: 30, BladeForTeammate: true }) {
                return;
            }

            var n = deck.GetValueOrDefault(spell.m_templateID);
            while (n < copies) {
                if (deck.Values.Sum() >= capacity) {
                    var spare = deck.Where(p => p.Key != spell.m_templateID && p.Value > 1).OrderByDescending(p => p.Value).FirstOrDefault();
                    if (spare.Value <= 1) {
                        break;
                    }
                    deck[spare.Key]--;
                }
                deck[spell.m_templateID] = ++n;
            }
        }

        if (school == "Life") {
            Include("Minor Blessing", 1, 1);
            Include("Sprite", 2);
            Include("Satyr", 2);
        }
        if (school == "Ice") {
            Include("Tower Shield", 2, 1);
            Include("Legion Shield", 1, 40);
        }
        Include(school + "blade", 3, 3);
        Include("Dragonblade - Pet", 2, 20, Dragonblade);
        if (school == "Balance") {
            Include("Bladestorm", 1, 30);
        }
        if (school != "Balance") {
            Include(school + " Prism", 1, 12);
            if (fight.Enemies > 1) {
                Include("Mass " + school + " Prism");
            }
        }
        if (school == "Storm") {
            Include("Cleanse Charm", 1, 20);
        }
        if (school == "Myth") {
            Include("Pierce", 1, 20);
            Include("Shatter", 1, 40);
        }
        if (fight.Boss || style is BotStyle.Backup or BotStyle.Tank) {
            Include("Feint");
        }
        Include(DamageEnchants.LastOrDefault(n => Learned(n, level)), style == BotStyle.Hitter ? 3 : 2);
        Include("Amplify");
        Include(Learned("Brace", level) ? "Brace" : "Fortify");
        if (style == BotStyle.Healer) {
            Include("Mend");
        }
    }

    // The player's own decks, a hand-written file: {"Storm 60": {"<card ID>": <copies>}}, for the levels 60, 100 and 190.
    internal static string OwnDecksPath = Path.Combine(AppContext.BaseDirectory, "Config", "trio-decks.json");
    internal const int MaxOwnDeck = 64;

    /// <summary>The player's own deck, read at each summon so a saved change needs no restart. Null: the built-in one.</summary>
    internal static Dictionary<uint, int> OwnDeck(string school, int level) {
        try {
            if (!File.Exists(OwnDecksPath) || JsonSerializer.Deserialize<Dictionary<string, Dictionary<uint, int>>>(
                    File.ReadAllText(OwnDecksPath))?.GetValueOrDefault($"{school} {level}") is not { } saved) {
                return null;
            }
            var deck = saved.Where(c => c.Value > 0 && CoreObjectFactory.GetCoreTemplate(c.Key) is SpellTemplate &&
                SpellFactory.CanGoInDeck(c.Key) && !BotCards.IsDevSpell(c.Key)).ToDictionary();
            if (deck.Count < saved.Count) {
                Logger.Warning("Trio | {0} {1}: left out {2} cards of the own deck that a helper cannot use.",
                    Logger.Args(school, level, saved.Count - deck.Count));
            }
            if (deck.Count > 0 && deck.Values.Sum(n => (long) n) <= MaxOwnDeck) {
                return deck;
            }
            Logger.Warning("Trio | {0} {1}: the own deck is empty or over {2} cards; the built-in one is used.",
                Logger.Args(school, level, MaxOwnDeck));
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) {
            Logger.Error("Trio | {0} could not be read; the built-in decks are used: {1}", Logger.Args(OwnDecksPath, ex.Message));
        }
        return null;
    }

    /// <summary>The area tactics throw single-target hits away, so they only suit a deck whose every hit is an area one.</summary>
    internal static bool AreaOnly(IEnumerable<uint> deck) {
        var hits = deck.Select(id => RewrittenAI.Read(SpellFactory.GetSpell(id))).Where(c => c is { Hit: true }).ToList();
        return hits.Count > 0 && hits.All(c => c.HitsAll);
    }

    internal static Dictionary<uint, int> AreaDeck(string school, int level, BotCards.Situation fight) {
        var deck = new Dictionary<uint, int>();
        void Add(string name, int copies = 1) {
            var spell = name == "Dragonblade - Pet" ? SpellFactory.GetSpell(Dragonblade) : SpellFactory.GetSpell(name);
            if (spell is null || BotCards.IsDevSpell(spell.m_templateID) ||
                !SpellFactory.CanGoInDeck(spell.m_templateID) ||
                CoreObjectFactory.GetCoreTemplate(spell.m_templateID) is not SpellTemplate { m_Treasure: false, m_PvP: false, m_battlegroundsOnly: false } template ||
                template.m_levelRestriction > level) {
                throw new InvalidOperationException($"Unavailable trio card: {name} at {level}");
            }
            deck.Add(spell.m_templateID, copies);
        }
        // Player spells only for attacks. Tempest has no tiers, and Ship has a named base template.
        string Tier(string spell) => level switch {
            60 => spell == "Ship of Fools" ? "Ship of Fools - T01 - Base" : spell,
            100 => spell + " - T03 - A",
            190 => spell + " - T05 - A",
            _ => throw new ArgumentOutOfRangeException(nameof(level))
        };
        var (fast, heavy) = school switch {
            "Storm" => ("Tempest", "Storm Lord"),
            "Fire" => (Tier("Meteor Strike"), "Fire Dragon"),
            "Ice" => (Tier("Blizzard"), "Frost Giant"),
            "Myth" => (Tier("Humongofrog"), "Orthrus"),
            "Balance" => (Tier("Sandstorm"), "Power Nova"),
            "Death" => (Tier("Ship of Fools"), "Scarecrow"),
            "Life" => (Tier("Ratatoskr's Spin"), "Forest Lord"),
            _ => throw new ArgumentOutOfRangeException(nameof(school))
        };
        // Life and Death keep two seven-pip hits even at 190 in case the school pip is late.
        var fastCopies = level == 190 && school is not ("Life" or "Death") ? 3 : 2;
        Add(fast, fastCopies);
        Add(Tier(heavy), 4 - fastCopies);
        if (school == "Life") {
            Add("Satyr");
            Add("Minor Blessing");
        }
        if (fight.Boss) Add("Reshuffle");
        if (school != "Balance" && school == fight.EnemySchool) {
            Add((level >= 100 && fight.Enemies > 1 ? "Mass " : "") + school + " Prism");
        }
        Add(school + "blade");
        Add("Feint");
        Add(level switch { 60 => "Gargantuan", 100 => "Colossal", 190 => "Epic",
            _ => throw new ArgumentOutOfRangeException(nameof(level)) }, 3);
        if (level >= 100) Add("Sharpened Blade");
        // Life reserves both heals even in a mirror-school boss fight.
        if (deck.Values.Sum() < 14) Add("Dragonblade - Pet");
        if (level >= 100 && deck.Values.Sum() < 14) Add("Potent Trap");
        if (level >= 100 && deck.Values.Sum() < 13) {
            deck[SpellFactory.GetSpell("Sharpened Blade").m_templateID]++;
        }
        return deck;
    }

    internal static int EnchantFor(CombatDuelSubCircle me, int index, int level) {
        if (me.GetSpellFromLastHand((byte)index) is not { m_enchantment: 0 } hit ||
            RewrittenAI.Read(hit) is not { } card || CoreObjectFactory.GetCoreTemplate(hit.m_templateID) is not SpellTemplate target) {
            return -1;
        }
        var utility = card.Hit ? null : card.Blade ? "Sharpened Blade" : card.Name == "Feint" ? "Potent Trap" : null;
        if (!card.Hit && (utility is null || level < 90)) return -1;
        var best = -1;
        var amount = 0;
        for (byte i = 0; i < 24; i++) {
            if (i == index || me.GetSpellFromLastHand(i) is not { m_treasureCard: false } spell ||
                CoreObjectFactory.GetCoreTemplate(spell.m_templateID) is not SpellTemplate t ||
                BotEnchants.Of(t) is not { } enchant || enchant.Amount <= amount || BotCards.IsDevSpell(spell.m_templateID) ||
                (utility != null ? (string)t.m_name != utility || t.m_levelRestriction > level :
                    enchant.Kind != BotEnchants.DAMAGE || !DamageEnchants.Contains((string)t.m_name) || !Learned((string)t.m_name, level))) {
                continue;
            }
            CombatEnchantments.Apply(target, t, out var changes);
            if (changes) {
                best = i;
                amount = enchant.Amount;
            }
        }
        return best;
    }

    internal static int Bonus(CombatDuelSubCircle me, int index, int level) {
        var id = me.GetSpellFromLastHand((byte)index).m_enchantment;
        if (id == 0 && EnchantFor(me, index, level) is var i and >= 0) id = me.GetSpellFromLastHand((byte)i).m_templateID;
        return id == 0 ? 0 : BotEnchants.Of(id)?.Amount ?? 0;
    }

    internal static List<int> Discards(CombatDuelSubCircle me, IReadOnlyList<CombatDuelSubCircle> circles, BotStyle style, int selected) {
        var foes = circles.Where(c => c.IsAlive && c.OccupiedTeam != me.OccupiedTeam).ToList();
        bool Useless(Card c) => (c.Name.EndsWith(" Prism", StringComparison.Ordinal) && foes.All(e => RewrittenAI.ResistOf(e, c.School) < 0.35f))
            || (c.Name == "Feint" && !foes.Any(RewrittenAI.IsBoss))
            || (c.Name is "Amplify" or "Fortify" or "Mend" or "Brace" && me._hangingEffects?.Any(CombatRequirements.IsAura) == true);
        var hand = Enumerable.Range(0, 24).Select(i => (Index: i, Spell: me.GetSpellFromLastHand((byte)i)))
            .Where(x => x.Spell is not null).ToList();
        if (hand.Count < 4) {
            return [];
        }
        var cards = hand.Where(x => BotEnchants.Of(x.Spell.m_templateID) is null)
            .Select(x => (x.Index, Card: RewrittenAI.Read(x.Spell))).Where(x => x.Card is not null).ToList();
        if (TrioBody.Active.TryGetValue(me.ParticipantObject.m_globalID.Full, out var helper) && helper.Preset) {
            // Save attack and enchant pairs. Cycle gear cards and stranded utility when no area hit was drawn.
            if (cards.Any(x => x.Card is { Hit: true, HitsAll: true }) || me._combatDeck.RemainingCardCount == 0) return [];
            var cycle = cards.Where(x => x.Index != selected && !x.Card.Heal && !x.Card.Blade && x.Card.Name is not ("Feint" or "Reshuffle"))
                .OrderBy(x => x.Card.Name.EndsWith(" Prism", StringComparison.Ordinal)).Take(2)
                .Select(x => x.Index).OrderDescending().ToList();
            if (cycle.Count == 0 && selected < 0 && hand.Count >= 7) {
                var spare = hand.OrderBy(x => BotEnchants.Of(x.Spell.m_templateID) is { Kind: BotEnchants.WARD } ? 0 :
                    BotEnchants.Of(x.Spell.m_templateID) != null ? 1 : 2).First();
                cycle.Add(spare.Index);
            }
            return cycle;
        }
        var result = BotCards.Discards(me, circles, style, Useless);
        if (foes.Count > 1 && !cards.Any(x => x.Card.HitsAll)) {
            result.AddRange(cards.Where(x => x.Card.Hit).OrderByDescending(x => x.Card.BaseDamage).Skip(1).Select(x => x.Index));
        }
        result.AddRange(cards.GroupBy(x => x.Card.Id).SelectMany(g => g.Skip(1))
            .Where(x => !x.Card.HitsAll && !x.Card.Heal).Select(x => x.Index));
        if (!cards.Any(x => x.Card.Hit)) {
            result.AddRange(cards.Where(x => !x.Card.Heal && !x.Card.Blade && x.Card.Name != "Feint")
                .Select(x => x.Index));
        }
        bool Reserve(Card c) => (me.OwnSchool == MagicSchool.Life && c.Heal && !c.Hit && c.HealForTeammate)
            || (me.OwnSchool == MagicSchool.Ice && c.Name is "Tower Shield" or "Legion Shield")
            || (c.Blade && !c.Hit && c.Name != "Amplify" && BotCore.Stacks(me, c));
        var discards = result.Where(i => i != selected && cards.Any(x => x.Index == i && !x.Card.HitsAll &&
                (!Reserve(x.Card) || cards.Any(y => y.Index < i && y.Card.Id == x.Card.Id))))
            .Distinct().Take(2).OrderDescending().ToList();
        // A full hand of reserved cards can otherwise pass forever without drawing another attack.
        if (discards.Count == 0 && selected < 0 && !cards.Any(x => x.Card.Hit)) {
            var duplicate = cards.GroupBy(x => x.Card.Id).SelectMany(g => g.Skip(1)).FirstOrDefault();
            if (duplicate.Card is not null) {
                discards.Add(duplicate.Index);
            } else if (cards.Count >= 3) {
                discards.Add(cards.OrderBy(x => x.Card.HealAmount).ThenBy(x => x.Card.BladePercent).First().Index);
            }
        }
        return discards;
    }
}

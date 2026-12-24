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
 * Plan temporary helpers in seating order, using earlier casts and current hand costs.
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
using System.Linq;
using Imcodec.ObjectProperty.TypeCache;
using Imlight.CoreLib.Game.BotShared;
using Imlight.CoreLib.Game.Combat;
using Imlight.CoreLib.Shared.Resources;
using Card = Imlight.CoreLib.Game.Combat.RewrittenAI.Card;
using Imlight.CoreLib.Shared.Behaviors;
using Circle = Imlight.CoreLib.Game.Combat.CombatDuelSubCircle;

namespace Imlight.CoreLib.Game.BotPlayers;

internal static partial class BotTactics {
    private const int BossHitPercent = 30;
    private static int MissingPips(Circle me, InHand h) {
        var s = h.Card.Spell;
        if (!me.HasSchoolPipsForSpell(s) || me.ParticipantGameStats.m_currentMana < h.Card.Rank ||
            me.CombatParticipant?.m_pipCount is not { } p) {
            return int.MaxValue;
        }
        var mastery = me.HasSchoolMastery(s.m_magicSchoolID);
        var available = p.m_genericPips + p.m_powerPips * (mastery ? 2 : 1)
                      + me.SchoolPipsWorth((MagicSchool)s.m_magicSchoolID, mastery);
        return h.Card.Rank - available;
    }

    private static double HealthFraction(Circle c) => RewrittenAI.Health(c) /
        (double)Math.Max(1, c.ParticipantGameStats.m_baseHitpoints + c.ParticipantGameStats.m_bonusHitpoints);

    private static IEnumerable<SpellEffect> Effects(Circle c)
        => c.CombatParticipant is null ? [] : c._hangingEffects.Where(e => e is not null);

    private static bool PrismOn(Circle c, string school)
        => Effects(c).Any(e => e.m_effectType == kSpellEffects.kModifyIncomingDamageType && RewrittenAI.Fits(e.m_sDamageType, school));

    private static string Opposite(string school) => school switch {
        "Ice" => "Fire", "Fire" => "Ice", "Storm" => "Myth", "Myth" => "Storm",
        "Life" => "Death", "Death" => "Life", _ => ""
    };

    private static Choice TrioTurn(Circle me, IReadOnlyList<Circle> circles, List<Circle> allies, List<Circle> enemies,
        int kept, List<InHand> hand, List<InHand> ready, ulong owner, BotStyle style, bool prepared, int preset, Func<Circle, bool> isBot,
        Func<Circle, (Spell Spell, Circle Target)?> moveOf) {
        Choice Play(InHand h, Circle on, string reason) => new(Move.Cast, h.Index, on?.SlotIndex ?? -1,
            $"{reason}: {h.Card.Shown}", on is not null && enemies.Contains(on) ? on.SlotIndex : kept);
        InHand Get(string name) => ready.FirstOrDefault(h => h.Card.Name == name);
        var player = allies.FirstOrDefault(a => a.ParticipantObject.m_globalID.Full == owner);
        var support = style != BotStyle.Hitter;
        var plans = new List<PlayerPlan>();
        foreach (var ally in allies.Where(a => a != me && (!isBot(a) || a.SlotIndex < me.SlotIndex))) {
            if (moveOf(ally) is not { } move || RewrittenAI.Read(move.Spell) is not { } card) {
                continue;
            }
            if (preset == 0 && card.Hit && move.Spell.m_enchantment != 0 && BotEnchants.Of(move.Spell.m_enchantment) is { Kind: BotEnchants.DAMAGE } boost) {
                card.BaseDamage += boost.Amount;
            }
            plans.Add(new(ally, card, move.Target, 0));
        }

        bool Aimed(PlayerPlan p, Circle target) => p.Target == target || p.Card.HitsAll;
        bool Fresh(InHand h, Circle target) => !RewrittenAI.HasEffectOfSpell(target, h.Card.Id) &&
            !plans.Any(p => p.Card.Id == h.Card.Id && (p.Target == target || p.Card.TrapAll || p.Card.ShieldWholeTeam ||
                p.Card.BladeWholeTeam || p.Card.Name.StartsWith("Mass ", StringComparison.Ordinal)));
        bool Covered(Circle a) => plans.Any(p => p.Card.Heal && !p.Card.Hit && (p.Card.HealWholeTeam || p.Target == a));
        InHand Heal(Circle a) => ready.Where(h => h.Card.Heal && !h.Card.Hit && !h.Card.HealTakesFromEnemy &&
            (a == me || h.Card.HealForTeammate || h.Card.HealWholeTeam)).OrderByDescending(h => h.Card.HealAmount).FirstOrDefault();
        var fallen = circles.Where(c => c.OccupiedTeam == me.OccupiedTeam && c.IsHumanPlayer && c.AddedToDuel &&
            !c.IsAlive && !isBot(c) && !Covered(c)).OrderByDescending(c => c.ParticipantObject.m_globalID.Full == owner).FirstOrDefault();
        if (fallen is not null && Heal(fallen) is { } revive) {
            return Play(revive, revive.Card.HealWholeTeam ? null : fallen, "revives a player");
        }

        // A queued hit is better evidence than pips. Limit the allowance for enemies still choosing.
        double Risk(Circle a) {
            var max = Math.Max(1, a.ParticipantGameStats.m_baseHitpoints + a.ParticipantGameStats.m_bonusHitpoints);
            var incoming = 0.0;
            var unknown = 0.0;
            foreach (var e in enemies) {
                if (moveOf(e) is { } next && RewrittenAI.Read(next.Spell) is { } spell) {
                    if (spell.Hit && (spell.HitsAll || next.Target == a)) {
                        incoming += BotCore.Estimate(spell, e, a);
                    }
                } else {
                    var pips = e.CombatParticipant?.m_pipCount;
                    var readyPips = pips is null ? 0 : Circle.TotalPips(pips) + pips.m_powerPips;
                    unknown += Math.Clamp(readyPips - 3, 0, 7) * 0.035;
                }
            }
            var burn = Effects(a).Where(e => e.m_effectType == kSpellEffects.kDamageOverTime && e.m_numRounds > 0)
                .Sum(e => Math.Max(0, e.m_paramPerRound));
            return HealthFraction(a) - (incoming + burn) / max - Math.Min(0.28, unknown);
        }
        var risks = allies.ToDictionary(a => a, Risk);
        var life = me.OwnSchool == MagicSchool.Life;
        var ice = me.OwnSchool == MagicSchool.Ice;
        if (player is not null && risks[player] <= 0.50) {
            if (life && !Covered(player) && HealthFraction(player) < 0.98 && Heal(player) is { } rescue) {
                return Play(rescue, rescue.Card.HealWholeTeam ? null : player, "rescues the caller");
            }
            if (ice && !plans.Any(p => p.Card.Shield && (p.Target == player || p.Card.ShieldWholeTeam))) {
                var shield = ready.Where(h => h.Card.Shield && !h.Card.Hit && (h.Card.ShieldWholeTeam || h.Card.ShieldForTeammate)
                    && Fresh(h, player) && (h.Card.ShieldSchools.Length == 0 || h.Card.ShieldSchools.Any(s =>
                        FitsSchool(s, "All") || enemies.Any(e => FitsSchool(s, RewrittenAI.SchoolOf(e))))))
                    .OrderByDescending(h => h.Card.Name == "Tower Shield").ThenBy(h => h.Card.Rank).FirstOrDefault();
                if (shield is not null) {
                    return Play(shield, shield.Card.ShieldWholeTeam ? null : player, "shields the caller");
                }
            }
        }
        foreach (var a in allies.Where(a => !Covered(a) && HealthFraction(a) < 0.98)
                     .OrderBy(a => risks[a] - (a == player ? 0.12 : 0))) {
            var threshold = life && preset > 0 ? 0.50 : isBot(a) ? BOT_HEAL_AT : life ? 0.72 : 0.30;
            if (!life && a == player && allies.Any(c => c != me && c.OwnSchool == MagicSchool.Life && isBot(c)
                && c.SlotIndex > me.SlotIndex && c.AddedToDuel && c._combatDeck is not null && Hand(c).Any(h => h.Castable &&
                    !h.Card.Hit && h.Card.Heal && (h.Card.HealForTeammate || h.Card.HealWholeTeam)))) {
                continue;
            }
            if (risks[a] < threshold && Heal(a) is { } heal) {
                return Play(heal, heal.Card.HealWholeTeam || !heal.Card.HealForTeammate ? null : a, "heals before incoming damage");
            }
        }

        var wards = preset == 0 ? null : enemies.ToDictionary(e => e, TrioDamage.Snapshot);
        int Remaining(Circle e) {
            var hp = RewrittenAI.Health(e);
            foreach (var p in plans.Where(p => Aimed(p, e)).OrderBy(p => p.Player.SlotIndex)) {
                if (preset == 0) {
                    if (p.Card.Hit) hp -= BotCore.Estimate(p.Card, p.Player, e);
                    continue;
                }
                var boost = p.Card.Spell.m_enchantment == 0 ? null : BotEnchants.Of(p.Card.Spell.m_enchantment);
                if (p.Card.Hit) {
                    hp -= TrioDamage.Predict(p.Card, p.Player, e, wards[e],
                        boost?.Kind == BotEnchants.DAMAGE ? boost.Amount : 0, commit: true);
                } else if (p.Card.Name == "Feint") {
                    wards[e].Add(new SpellEffect { m_effectType = kSpellEffects.kModifyIncomingDamage,
                        m_sDamageType = "All", m_effectParam = p.Card.TrapPercent + (boost?.Amount ?? 0),
                        m_spellTemplateID = p.Card.Id, m_enchantmentSpellTemplateID = p.Card.Spell.m_enchantment });
                }
            }
            return Math.Max(0, hp);
        }
        var left = enemies.ToDictionary(e => e, Remaining);
        var live = enemies.Where(e => left[e] > 0).OrderByDescending(RewrittenAI.IsBoss).ThenByDescending(e => left[e]).ToList();
        if (live.Count == 0) {
            return new(Move.Pass, 0, -1, "all enemies covered by earlier attacks", kept);
        }
        var focus = live[0];
        var boss = RewrittenAI.IsBoss(focus);
        var hits = ready.Where(h => h.Card.Hit && !h.Card.Natural).ToList();
        var school = hand.FirstOrDefault(h => h.Card.Hit && !h.Card.Natural)?.Card.DamageSchool ?? RewrittenAI.SchoolOf(me);
        var aura = Effects(me).Any(CombatRequirements.IsAura);
        if (preset > 0) {
            var attacks = hand.Where(h => h.Card is { Hit: true, HitsAll: true, Natural: false } &&
                (ready.Contains(h) || !h.Castable && MissingPips(me, h) != int.MaxValue) && !BotCards.IsDevSpell(h.Card.Id))
                .GroupBy(h => (h.Card.Id, h.Card.Spell.m_enchantment)).Select(g => g.First()).ToList();
            var bosses = live.Select(RewrittenAI.IsBoss).ToArray();
            var minions = bosses.Count(b => !b);
            var estimates = new List<(InHand Hit, int[] Damage, int Kills, int Total, bool Immediate)>();
            foreach (var attack in attacks) {
                var bonus = TrioSpells.Bonus(me, attack.Index, preset);
                var values = live.Select(e => TrioDamage.Predict(attack.Card, me, e, wards[e], bonus)).ToArray();
                int kills = 0, addsKilled = 0, total = 0;
                bool hurtsBoss = false;
                for (int i = 0; i < live.Count; i++) {
                    var hp = left[live[i]];
                    total += Math.Min(hp, values[i]);
                    if (values[i] >= hp) {
                        kills++;
                        if (!bosses[i]) addsKilled++;
                    }
                    if (bosses[i] && 100L * values[i] >= (long)BossHitPercent * hp) hurtsBoss = true;
                }
                estimates.Add((attack, values, kills, total, hurtsBoss || minions > 0 && addsKilled == minions));
            }
            var ranked = estimates.OrderByDescending(x => x.Immediate).ThenByDescending(x => x.Kills)
                .ThenByDescending(x => x.Total).ThenBy(x => x.Hit.Card.Rank);
            var now = ranked.FirstOrDefault(x => x.Hit.Castable && (!x.Hit.Card.XPip || CombatActionResolver.GetXPipCost(x.Hit.Card.Spell, me) > 0));
            if (now.Immediate) return GroupHit(now.Hit);
            var next = now.Hit != null ? now : ranked.FirstOrDefault();
            if (next.Hit == null && me._combatDeck.RemainingCardCount == 0 && Get("Reshuffle") is { } refill)
                return Play(refill, me, "refills spent area attacks");
            var hitBonus = next.Hit == null ? 0 : TrioSpells.Bonus(me, next.Hit.Index, preset);
            var element = next.Hit?.Card.DamageSchool ?? RewrittenAI.SchoolOf(me);
            var reverseSchool = Opposite(element);
            var resistant = live.Where(e => reverseSchool.Length > 0 && !PrismOn(e, element) &&
                RewrittenAI.ResistOf(e, element) - BotCore.PierceOf(me, element) >= 0.35f &&
                RewrittenAI.ResistOf(e, reverseSchool) + 0.15f < RewrittenAI.ResistOf(e, element)).ToList();
            if (resistant.Count > 0) {
                if (Get("Mass " + element + " Prism") is { } mass) return Play(mass, null, "converts group damage");
                if (Get(element + " Prism") is { } prism) return Play(prism, resistant[0], "converts resisted damage");
            }
            if (!prepared && Boosts(me, element) < 2) {
                // Score the extra HP removed, capped at each target's remaining HP. Prefer finishing blows.
                var options = new List<(InHand Spell, Circle Target, int Kills, int Gain)>();
                void Offer(InHand h, Circle target, int percent) {
                    int kills = 0, gain = 0;
                    for (int i = 0; i < live.Count; i++) {
                        var e = live[i];
                        if (target != me && target != e) continue;
                        var before = next.Damage?[i] ?? 100;
                        var after = next.Hit == null ? before + percent :
                            TrioDamage.Predict(next.Hit.Card, me, e, wards[e], hitBonus,
                                blade: target == me ? percent : 0, trap: target == me ? 0 : percent);
                        if (before < left[e] && after >= left[e]) kills++;
                        gain += Math.Min(after, left[e]) - Math.Min(before, left[e]);
                    }
                    if (gain > 0 || next.Hit == null && target == me) options.Add((h, target, kills, gain));
                }
                foreach (var blade in ready.Where(h => CanBlade(h, me, element))) {
                    Offer(blade, me, blade.Card.BladePercent + TrioSpells.Bonus(me, blade.Index, preset));
                }
                if (Get("Feint") is { } areaFeint && risks[me] > 0.35) {
                    var percent = areaFeint.Card.TrapPercent + TrioSpells.Bonus(me, areaFeint.Index, preset);
                    foreach (var e in live.Where(e => Fresh(areaFeint, e))) Offer(areaFeint, e, percent);
                }
                var buff = options.OrderByDescending(x => x.Kills).ThenByDescending(x => x.Gain)
                    .ThenBy(x => x.Spell.Card.Rank).FirstOrDefault();
                if (buff.Spell != null) return Play(buff.Spell, buff.Spell.Card.BladeWholeTeam ? null : buff.Target,
                    $"prepares area hit (+{buff.Gain} effective damage)");
            }
            if (now.Hit != null) return GroupHit(now.Hit);
            if (next.Hit != null || me._combatDeck.RemainingCardCount > 0)
                return new(Move.Pass, 0, -1, "saves pips for area damage", kept);
        }
        if (!aura && risks[me] < 0.42 && (Get("Brace") ?? Get("Fortify")) is { } defense) {
            return Play(defense, null, "defensive aura");
        }
        if (Get("Cleanse Charm") is { } cleanse) {
            var cursed = allies.Where(a => CombatCharms.All(a, kHangingDisposition.kHarmful).Count > 0 && Fresh(cleanse, a))
                .OrderByDescending(a => a == player).ThenByDescending(a => a == me).FirstOrDefault();
            if (cursed is not null) {
                return Play(cleanse, cursed, "removes a harmful charm");
            }
        }

        var reverse = Opposite(school);
        var resisted = live.Where(e => reverse.Length > 0 && !PrismOn(e, school) &&
            !plans.Any(p => p.Card.Name == "Mass " + school + " Prism" || p.Target == e && p.Card.Name == school + " Prism") &&
            RewrittenAI.ResistOf(e, school) - BotCore.PierceOf(me, school) >= 0.35f &&
            RewrittenAI.ResistOf(e, reverse) + 0.15f < RewrittenAI.ResistOf(e, school)).ToList();
        if (resisted.Count > 0 && (live.Count == 1 || boss || resisted.Count * 2 >= live.Count)) {
            if (resisted.Count > 1 && resisted.Count == live.Count && Get("Mass " + school + " Prism") is { } mass) {
                return Play(mass, null, "converts group damage");
            }
            if (Get(school + " Prism") is { } prism) {
                return Play(prism, resisted[0], "converts resisted damage");
            }
        }

        foreach (var enemy in live) {
            var shields = Effects(enemy).Count(e => CombatRequirements.IsWard(e) && CombatRequirements.IsBeneficial(e) &&
                e.m_effectType is kSpellEffects.kModifyIncomingDamage or kSpellEffects.kAbsorbDamage or kSpellEffects.kModifyIncomingDamageFlat);
            if (shields == 0 || plans.Any(p => p.Target == enemy && p.Card.Name is "Pierce" or "Shatter")) {
                continue;
            }
            var removal = shields >= 2 ? Get("Shatter") ?? Get("Pierce") : Get("Pierce") ?? Get("Shatter");
            if (removal is not null && (boss || live.Count == 1 || shields >= 2 || !hits.Any(h => h.Card.HitsAll))) {
                return Play(removal, enemy, "removes shields");
            }
        }

        bool Protected(Circle e, Card card) => plans.Any(p => !isBot(p.Player) && p.Card.Hit && Aimed(p, e)) &&
            RewrittenAI.TrapsOn(e, card.DamageSchool) > 0 && BotCore.Estimate(card, me, e) < left[e];
        int Damage(Card card, Circle enemy) {
            if (!PrismOn(enemy, card.DamageSchool) || Opposite(card.DamageSchool) is not { Length: > 0 } other) {
                return BotCore.Estimate(card, me, enemy);
            }
            var adjusted = RewrittenAI.Read(card.Spell);
            adjusted.DamageSchool = other;
            return BotCore.Estimate(adjusted, me, enemy);
        }
        var area = hits.Where(h => h.Card.HitsAll && !enemies.Any(e => Protected(e, h.Card)))
            .Select(h => (Hand: h, Total: live.Sum(e => Math.Min(left[e], Damage(h.Card, e)))))
            .OrderByDescending(x => x.Total).ThenBy(x => x.Hand.Card.Rank).FirstOrDefault();
        Choice GroupHit(InHand h) {
            var mixed = CoreObjectFactory.GetCoreTemplate(h.Card.Id) is SpellTemplate t &&
                CombatEnchantments.Leaves(t.m_effects ?? []).Any(e => e?.m_effectTarget is
                    kEffectTarget.kEnemySingle or kEffectTarget.kPreselectedEnemySingle or kEffectTarget.kAtLeastOneEnemy);
            return Play(h, mixed ? focus : null, "hits every enemy");
        }
        if (live.Count > 1 && area.Total > 0 && live.All(e => Damage(area.Hand.Card, e) >= left[e])) {
            return GroupHit(area.Hand);
        }

        var best = hits.Where(h => !h.Card.HitsAll)
            .SelectMany(h => live.Where(e => !Protected(e, h.Card)).Select(e => (Hand: h, Target: e, Damage: Damage(h.Card, e))))
            .Where(x => x.Damage > 0).OrderByDescending(x => x.Damage >= left[x.Target])
            .ThenByDescending(x => Math.Min(left[x.Target], x.Damage)).ThenBy(x => x.Hand.Card.Rank)
            .ThenByDescending(x => x.Target.SlotIndex == kept).FirstOrDefault();
        var upcoming = hand.Where(h => !h.Castable && h.Card.Hit && !h.Card.Natural && !BotCards.IsDevSpell(h.Card.Id)
            && MissingPips(me, h) is > 0 and <= 2 && (live.Count > 1 ? h.Card.HitsAll : boss))
            .OrderByDescending(h => h.Card.BaseDamage).FirstOrDefault();
        if (live.Count == 1 && best.Hand is not null && best.Damage >= left[focus]) {
            return Play(best.Hand, focus, "finishes the last enemy");
        }
        if (live.Count == 1 && area.Total >= left[focus]) {
            return GroupHit(area.Hand);
        }

        // Count only damage boosts that apply to the intended hit. One spell may carry several school effects.
        int Boosts(Circle target, string hitSchool) => CombatCharms.OnePerSpell(Effects(target).Where(e =>
            e.m_effectType == kSpellEffects.kModifyOutgoingDamage && e.m_effectParam > 0 &&
            RewrittenAI.Fits(e.m_sDamageType, hitSchool))).Count();
        bool CanBlade(InHand h, Circle on, string hitSchool) => h.Card.Blade && !h.Card.Hit && h.Card.Name != "Amplify" &&
            (on == me ? !h.Card.BladeOnlyTeammate : h.Card.BladeForTeammate || h.Card.BladeWholeTeam) &&
            FitsSchool(h.Card.BladeSchool, hitSchool) && Fresh(h, on) && BotCore.Stacks(on, h.Card);
        var save = upcoming is not null && (live.Count > 1 || upcoming.Card.BaseDamage > (best.Hand?.Card.BaseDamage ?? 0) * 1.4);
        var hitSchool = (live.Count > 1 ? area.Hand?.Card : best.Hand?.Card)?.DamageSchool ?? upcoming?.Card.DamageSchool ?? school;
        if (!prepared && me.OwnSchool == MagicSchool.Balance && player is not null) {
            var playerSchool = RewrittenAI.SchoolOf(player);
            var action = plans.FirstOrDefault(p => p.Player == player);
            var stacking = action is { Card.Blade: true, Card.Hit: false } && (action.Target == player || action.Card.BladeWholeTeam) ||
                (action?.Card.Hit != true && Boosts(player, playerSchool) > 0);
            if (stacking) {
                var aid = ready.Where(h => CanBlade(h, player, playerSchool) && (!save || h.Card.Rank == 0))
                    .OrderByDescending(h => h.Card.Name == "Balanceblade").ThenByDescending(h => h.Card.BladePercent).FirstOrDefault();
                if (aid is not null) {
                    return Play(aid, aid.Card.BladeWholeTeam ? null : player, "adds to the caller's damage buffs");
                }
            }
        }
        if (!prepared && Boosts(me, hitSchool) < 2 && risks[me] >= 0.30) {
            var blade = ready.Where(h => CanBlade(h, me, hitSchool) && (h.Card.Rank == 0 || hits.Count == 0 && !save))
                .OrderByDescending(h => h.Card.BladePercent).FirstOrDefault();
            if (blade is not null) {
                return Play(blade, blade.Card.BladeWholeTeam ? null : me, "stacks damage before attacking");
            }
            if (!aura && Get("Amplify") is { } amplify) {
                return Play(amplify, null, "offensive aura");
            }
        }
        if (live.Count > 1 && area.Total > 0) {
            return GroupHit(area.Hand);
        }
        if (save) {
            return new(Move.Pass, 0, -1, $"saves pips for {upcoming.Card.Shown}", kept);
        }

        // A trap goes down before a later hitter, or as preparation for the next round.
        bool LaterHit() => allies.Any(a => a.SlotIndex > me.SlotIndex && isBot(a) && a.AddedToDuel && a._combatDeck is not null &&
            Hand(a).Any(h => h.Castable && h.Card.Hit && !h.Card.Natural && !BotCards.IsDevSpell(h.Card.Id)
                && BotCore.Estimate(h.Card, a, focus) > 0));
        if (!prepared && boss && risks[me] > 0.45 && Get("Feint") is { } feint && Fresh(feint, focus)
            && !plans.Any(p => p.Target == focus && p.Card.Name == "Feint")
            && (upcoming is not null || support || best.Hand is null || LaterHit())) {
            return Play(feint, focus, "prepares a boss hit");
        }

        if (support && best.Hand is null && area.Total == 0) {
            if (boss && ready.FirstOrDefault(h => !h.Card.Hit && h.Card.Weakness && Fresh(h, focus)) is { } weakness) {
                return Play(weakness, focus, "weakens the boss");
            }
            if (!aura && style == BotStyle.Healer && risks.Values.Min() < 0.85 && Get("Mend") is { } mend) {
                return Play(mend, null, "healing aura");
            }
        }
        if (area.Total > 0 && area.Total > best.Damage) {
            return GroupHit(area.Hand);
        }
        if (best.Hand is not null) {
            return Play(best.Hand, best.Target, "attacks an uncovered enemy");
        }
        var trap = ready.FirstOrDefault(h => h.Card.Trap && !h.Card.Hit && h.Card.Name != "Feint"
            && FitsSchool(h.Card.TrapSchool, school) && Fresh(h, focus));
        return trap is not null ? Play(trap, trap.Card.TrapAll ? null : focus, "prepares the next hit")
            : new(Move.Pass, 0, -1, "saves pips", kept);
    }
}


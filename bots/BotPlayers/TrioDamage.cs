// SPDX-License-Identifier: AGPL-3.0-or-later
using System;
using System.Collections.Generic;
using System.Linq;
using Imcodec.ObjectProperty.TypeCache;
using Imlight.CoreLib.Game.Combat;
using Imlight.CoreLib.Shared.Resources;
using Card = Imlight.CoreLib.Game.Combat.RewrittenAI.Card;
using Circle = Imlight.CoreLib.Game.Combat.CombatDuelSubCircle;
using CombatResolver = Imlight.CoreLib.Game.Combat.CombatResolver;

namespace Imlight.CoreLib.Game.BotPlayers;

// Project direct hits without resolving a combat action or touching the duel's mutable wards.
internal static class TrioDamage {
    internal static List<SpellEffect> Snapshot(Circle enemy) =>
        [.. CombatWards.FindAppliedWards(enemy, null).Select(w => w with { })];

    internal static int Predict(Card card, Circle caster, Circle target, List<SpellEffect> snapshot,
        int bonus = 0, bool commit = false, int blade = 0, int trap = 0) {
        var school = card.DamageSchool;
        if (string.IsNullOrEmpty(school)) return 0;
        var power = card.BaseDamage;
        if (card.XPip && card.Tiers.Length > 0) {
            var paid = CombatActionResolver.GetXPipCost(card.Spell, caster);
            power = card.Tiers.LastOrDefault(t => t.Pips > 0 && t.Pips <= paid).Damage;
            if (power <= 0) return 0;
        } else if (card.HitsAll && CoreObjectFactory.GetCoreTemplate(card.Id) is SpellTemplate template) {
            // For a group kill count only the immediate team hit, using the lowest random roll.
            power = CombatEnchantments.Leaves(template.m_effects).Where(e => e != null &&
                e.m_effectType is kSpellEffects.kDamage or kSpellEffects.kStealHealth &&
                e.m_effectTarget is kEffectTarget.kEnemyTeamAllAtOnce or kEffectTarget.kEnemyTeam)
                .Select(e => e.m_effectParam).DefaultIfEmpty(power).Min();
        }
        var effect = new SpellEffect { m_effectType = kSpellEffects.kDamage, m_sDamageType = school };
        var stats = caster.ParticipantGameStats;
        var boostSchool = card.School == "Balance" ? "Balance" : school;
        var flat = caster.GetStatBySchool(stats.m_dmgBonusFlat, boostSchool) + stats.m_dmgBonusFlatAll;
        var percent = caster.GetStatBySchool(stats.m_dmgBonusPercent, boostSchool) + stats.m_dmgBonusPercentAll;
        var damage = (int)Math.Floor((power + bonus) * (1 + percent) + flat);
        var charms = CombatCharms.ForEffect(caster, effect);
        if (blade > 0) charms.Add(new SpellEffect { m_effectType = kSpellEffects.kModifyOutgoingDamage, m_effectParam = blade });
        damage = CombatCharms.GetOutgoingDamageFromCharms([.. charms], damage);
        var duel = caster._duelActor?.Duel;
        int Global(kSpellEffects kind) => CombatEffectApplicator.GetGlobalEffect(duel, kind, school, caster);
        damage = (int)Math.Floor(damage * (1 + Global(kSpellEffects.kModifyOutgoingDamage) / 100f));
        var pierce = Math.Clamp(CombatEffectApplicator.GetPierce(caster, boostSchool) +
            (CombatCharms.PierceFor(caster, effect).Sum(x => x.m_effectParam) + Global(kSpellEffects.kModifyOutgoingArmorPiercing)) / 100f, 0, 1);
        foreach (var (_, share) in CombatResolver.Interceptors(target)) damage -= CombatResolver.InterceptShare(damage, share);

        // Only earlier queued actions consume the forecast's wards. Comparing options must leave them intact.
        var wards = CombatWards.GetWardsBySchool([.. snapshot], school, out var final);
        if (!commit) wards = [.. wards.Select(w => w with { })];
        if (trap > 0) wards.Add(new SpellEffect { m_effectType = kSpellEffects.kModifyIncomingDamage, m_effectParam = trap });
        damage = CombatWards.GetIncomingDamageFromWards(wards, damage, ref pierce);
        if (commit) CombatCharms.RemoveExact(snapshot, wards.Where(w => !CombatRequirements.IsAura(w) &&
            (w.m_effectType != kSpellEffects.kAbsorbDamage || w.m_paramPerRound <= 0)));
        var defense = CombatPolymorph.TimedForm(target) ?? target.ParticipantGameStats;
        var resist = target.GetStatBySchool(defense.m_dmgReducePercent, final) + defense.m_dmgReducePercentAll;
        if (resist > 0) resist = Math.Max(0, resist - pierce);
        var reduction = target.GetStatBySchool(defense.m_dmgReduceFlat, final) + defense.m_dmgReduceFlatAll;
        var limit = (duel?.m_duelModifier?.m_battlefieldEffects ?? []).Concat(target._hangingEffects ?? [])
            .Where(w => w?.m_effectType == kSpellEffects.kMaximumIncomingDamage && w.m_effectParam > 0)
            .Select(w => w.m_effectParam).DefaultIfEmpty(int.MaxValue).Min();
        return Math.Clamp((int)Math.Floor(damage * (1 - resist) - reduction), 0, limit);
    }
}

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
 * COMBAT COMPANIONS: PICKING FOR A HELPER
 * ========================================================================
 * PURPOSE:
 * .trio manual: once the player has picked their own move, their game shows the first helper's hand and the next pick is
 * that helper's.
 * USAGE EXAMPLE:
 * .trio life, then .trio manual; .trio auto gives the helper back to its AI.
 * NOTE:
 * The game's move message does not say whose move it is, so whose hand is on screen decides. Opening the picker makes the
 * game send a ChangeMind by itself; taken as the player's it would drop the move they just picked.
 * The AI still picks when the time runs out.
 * TODO:
 *
 * Version: KALI 1.0
 * Last Updated: 12/21/2026
 */

using System;
using System.Linq;
using Akka.Actor;
using Imlight.Common;
using Imlight.CoreLib.Game.BotPlayers;
using Imlight.CoreLib.Game.Combat;
using Imlight.CoreLib.Game.Commands.Protocols;
using Imlight.CoreLib.Shared.Packets;

namespace Imlight.CoreLib.Game.Zone.Components;

internal sealed partial class DuelBots {
    private const double MANUAL_PICK_SECONDS = 20;

    private bool _manual;
    // The helper whose hand the player's game shows now.
    private CombatDuelSubCircle _shown;
    private int _manualRound = -1;
    private DateTime _ignoreUnreadyUntil;

    private CombatDuelSubCircle TrioOwner
        => D.ActiveSubCircles.FirstOrDefault(c => _trio is { } call && c.ParticipantObject.m_globalID.Full == call.Owner.GameObjectID);

    // shortcut: only the first helper is picked for, go through all of them once the game is seen to reopen its picker.
    private CombatDuelSubCircle ManualHelper => !_manual || TrioOwner is not { IsAlive: true } ? null
        : BotCircles.Where(c => _companions.ContainsKey(c.ParticipantActor)).OrderBy(c => c.SlotIndex).FirstOrDefault();

    private void SetManual(TrioCall request) {
        if (_trio?.Owner.GameObjectID != request.Owner.GameObjectID) {
            Reply(request, "call your helpers first.");
            return;
        }

        _manual = request.Mode == "manual";
        if (_manual) {
            Reply(request, "pick your own move, then your first helper's. .trio auto turns this off.");
            return;
        }

        GiveHandBack();
        Reply(request, "helpers pick for themselves again.");
        ScheduleBotThink(TimeSpan.FromMilliseconds(120));
    }

    // The player's own move is in: their helper's hand comes up.
    private void ManualNoticeMove(CombatDuelSubCircle caster) {
        if (_shown is not null || !D.PlanningMayEnd || !D._awaitingCombatMoves || _manualRound == D.Duel.m_roundNum
            || ManualHelper is not { } helper || !ReferenceEquals(caster, TrioOwner)
            || D.CombatResolver.GetQueuedAction(caster) is null || D.CombatResolver.GetQueuedAction(helper) is not null) {
            return;
        }

        _shown = helper;
        Reply(_trio, "now pick for " + _companions[helper.ParticipantActor] + ".");
        OpenHelperHand();
    }

    private void OpenHelperHand() {
        D.ShowHandTo(_shown, TrioOwner);
        var left = D.ReopenPicker(TrioOwner, MANUAL_PICK_SECONDS);
        D.BotTimer(BOT_DEADLINE_KEY, new BotThink(D.Duel.m_roundNum, true), TimeSpan.FromSeconds(left - BOT_DEADLINE_BEFORE_END));
    }

    // The player's game must hold their own cards again before the round plays, or it skips their spell.
    private void GiveHandBack() {
        if (_shown is null) {
            return;
        }

        _shown = null;
        _ignoreUnreadyUntil = DateTime.UtcNow.AddSeconds(1.5);
        D.TakeShownHandBack();
    }

    private bool ManualKeepsAiAway(CombatDuelSubCircle bot, int round) {
        if (!ReferenceEquals(bot, ManualHelper)) {
            return false;
        }

        if (_manualRound == round) {
            return true;
        }

        if (_botDeadlineRound != round) {
            return true;
        }

        if (_shown is not null) {
            Reply(_trio, "time is up, " + _companions[_shown.ParticipantActor] + " picks for itself.");
        }
        GiveHandBack();

        return false;
    }

    /// <summary>The player's click while their helper's hand is up (null: a treasure card draw). False: it is their own.</summary>
    internal bool ManualTakesClick(IActorRef actor, COMBAT_106_PROTOCOL.MSG_ACTORCOMBATMOVE move) {
        if (!_manual || TrioOwner is not { } owner || !actor.Equals(owner.ParticipantActor)) {
            return false;
        }

        var type = (CombatMoveType?) move?.MoveType;
        if (_shown is null) {
            return type == CombatMoveType.ChangeMind && DateTime.UtcNow < _ignoreUnreadyUntil;
        }

        if (type == CombatMoveType.Flee) {
            GiveHandBack();

            return false;
        }

        if (type is null or CombatMoveType.ChangeMind) {
            return true;
        }

        var helper = _shown;
        // The battle trusts a wizard's game to know what they can pay for; this game only knows the player's own pips.
        if (type == CombatMoveType.Attack
            && (helper.GetSpellFromLastHand(move.SpellSelection) is not { } spell || !helper.HasPipsForSpell(spell))) {
            Reply(_trio, "your helper can't cast that now.");
            OpenHelperHand();

            return true;
        }

        D.ReceiveCombatMove(new COMBAT_106_PROTOCOL.MSG_ACTORCOMBATMOVE {
            Actor = helper.ParticipantActor,
            MoveType = move.MoveType,
            SpellSelection = move.SpellSelection,
            SpellTarget = move.SpellTarget,
            RawSpellTarget = move.RawSpellTarget,
            TimeLeft = move.TimeLeft,
            ShadowPactTarget = move.ShadowPactTarget,
            SelectedTieredSpellID = move.SelectedTieredSpellID,
        });
        if (D.CombatResolver.GetQueuedAction(helper) is { } queued) {
            _manualRound = D.Duel.m_roundNum;
            Logger.Information("Trio | Round {0} | Slot {1} | The player picked {2} for their helper.",
                Logger.Args(_manualRound, helper.SlotIndex, queued.Spell?.m_templateID.ToString() ?? "a pass"));
            GiveHandBack();
        }
        else {
            // A discard, an enchantment or a fusion: the hand changed and the pick is still to come.
            D.ShowHandTo(helper, owner);
        }

        return true;
    }
}

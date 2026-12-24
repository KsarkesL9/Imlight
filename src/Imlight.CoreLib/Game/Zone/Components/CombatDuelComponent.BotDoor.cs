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
 */

using System;
using System.Linq;
using Akka.Actor;
using Imcodec.MessageLayer.Generated;
using Imcodec.ObjectProperty.TypeCache;
using Imlight.Common;
using Imlight.CoreLib.Game.Combat;
using Imlight.CoreLib.Shared.Networking;
using Imlight.CoreLib.Shared.Behaviors;
using Imlight.CoreLib.Shared.Packets;

namespace Imlight.CoreLib.Game.Zone.Components;

/// <summary>
/// The battle's side of the doorway to the bots (BotDoor). The bots' own battle work (their picks, orders and seats) lives in
/// the bots folder (bots/Battle) and keeps its state for this battle in <see cref="BotState"/>; the battle only hands on what
/// happens and the messages that are the bots' own.
/// </summary>
internal sealed partial class CombatDuelComponent {

    // This battle's own address, for bots sent to it from outside (BattleOf).
    private IActorRef _ref;

    /// <summary>What the bots keep about this battle (theirs alone; dropped when a new battle starts or the bots are swapped).</summary>
    internal object BotState { get; set; }

    /// <summary>The battle's own address.</summary>
    internal IActorRef Ref => _ref;

    /// <summary>The battle a wizard (by global id) stands in, or null.</summary>
    internal static IActorRef BattleOf(ulong globalId)
        => s_playerBattles.TryGetValue(globalId, out var claim) && claim.Battle.HoldsPlayer(globalId) ? claim.Battle._ref : null;

    /// <summary>Whether a wizard (by global id) stands in a battle right now.</summary>
    internal static bool IsInBattle(ulong globalId) => BattleOf(globalId) is not null;

    /// <summary>The battle (its component) a wizard (by global id) stands in, or null. For the bots' looks at a battle.</summary>
    internal static CombatDuelComponent DuelOf(ulong globalId)
        => s_playerBattles.TryGetValue(globalId, out var claim) && claim.Battle.HoldsPlayer(globalId) ? claim.Battle : null;

    /// <summary>A timer whose message only the bots understand (it comes back to them through <see cref="BotDoor"/>).</summary>
    internal void BotTimer(string key, object payload, TimeSpan after)
        => Timers.StartSingleTimer(key, new BotDoorMessage(payload, BotDoor.Generation), after);

    /// <summary>Stops a timer the bots started.</summary>
    internal void CancelBotTimer(string key) => Timers.Cancel(key);

    private const string SHOWN_PIPS_KEY = "shown-pips";

    private sealed record ShownPipsDue;

    // Whose hand a player's game shows as the player's own right now, and the pips it shows with it.
    private (CombatDuelSubCircle Helper, CombatDuelSubCircle Viewer, PipCount Pips)? _handShown;

    /// <summary>
    /// Shows a helper's hand in the viewer's game as if it were their own. The game checks each card at its real cost
    /// against the viewer's pips and masteries (a cost sent with the hand is not read), so it gets the helper's masteries
    /// and as many pips as the helper's cards need. The helper's own hand and what the server charges stay as they are.
    /// </summary>
    internal void ShowHandTo(CombatDuelSubCircle helper, CombatDuelSubCircle viewer) {
        if (_handShown is null) {
            SendMasteriesOf(helper, viewer);
        }

        var before = _handShown?.Pips ?? viewer.CombatParticipant.m_pipCount;
        var pips = viewer.PipsToPickFor(helper);
        _handShown = (helper, viewer, pips);
        SendPipsQuietly(viewer, before, pips);

        var current = helper.GetCurrentHand();
        Logger.Information("Duel {0} | Slot {1} | Hand shown to slot {2} with {3} normal pips: {4}", Logger.Args(SigilId,
            helper.SlotIndex, viewer.SlotIndex, pips.m_genericPips, string.Join("; ", (current.m_spellList ?? []).Select(spell =>
                $"{spell.m_templateID}{(spell.m_enchantment != 0 ? " enchanted" : "")} {(helper.HasPipsForSpell(spell) ? "yes" : "no")} ({helper.DescribePipsFor(spell)})"))));
        if (!_serializer.Serialize(current, _combatParticipantHandFlags, out var buffer)) {
            Logger.Error("Failed to serialize a helper's hand for duel {0}", Logger.Args(SigilId));

            return;
        }

        viewer.ParticipantActor?.Tell(new DOODLEDOUG_MESSAGES_51_PROTOCOL.MSG_COMBATHAND {
            DeckCount = (byte) helper.AvailableSpells,
            TotalDeckCount = (ushort) helper.TotalSpells,
            TreasureCardCount = 0,
            ParticipantID = viewer.ParticipantObject.m_globalID,
            HandData = buffer,
        });
    }

    /// <summary>Gives the viewer's game its own hand, pips and masteries back.</summary>
    internal void TakeShownHandBack() {
        if (_handShown is not { } shown) {
            return;
        }

        _handShown = null;
        Timers.Cancel(SHOWN_PIPS_KEY);
        if (shown.Viewer.Occupied) {
            SendMasteriesOf(shown.Viewer, shown.Viewer);
            SendPipsQuietly(shown.Viewer, shown.Pips, shown.Viewer.CombatParticipant.m_pipCount);
            SendCurrentCombatHand(shown.Viewer);
        }
    }

    private void SendMasteriesOf(CombatDuelSubCircle master, CombatDuelSubCircle viewer) {
        var stats = viewer.ClientGameStats;
        if (stats is null) {
            return;
        }

        viewer.ApplyPipGauges(stats);
        if (!ReferenceEquals(master, viewer)) {
            int Mastery(MagicSchool school) => master.HasSchoolMastery((uint) school) ? 1 : 0;
            stats = stats with {
                m_balanceMastery = Mastery(MagicSchool.Balance),
                m_deathMastery = Mastery(MagicSchool.Death),
                m_fireMastery = Mastery(MagicSchool.Fire),
                m_iceMastery = Mastery(MagicSchool.Ice),
                m_lifeMastery = Mastery(MagicSchool.Life),
                m_mythMastery = Mastery(MagicSchool.Myth),
                m_stormMastery = Mastery(MagicSchool.Storm),
            };
        }

        if (!_serializer.Serialize(stats, _combatParticipantStatFlags, out var buffer)) {
            Logger.Error("Failed to serialize the masteries shown to a player for duel {0}", Logger.Args(SigilId));

            return;
        }

        viewer.ParticipantActor?.Tell(new DOODLEDOUG_MESSAGES_51_PROTOCOL.MSG_COMBATSTATS {
            DuelID = SigilId, PartID = viewer.ParticipantObject.m_globalID, StatsData = buffer,
        });
    }

    // The game announces a gained pip when more than one normal pip comes at once, so they go up one message at a time.
    private void SendPipsQuietly(CombatDuelSubCircle viewer, PipCount from, PipCount to) {
        if (from == to) {
            return;
        }

        for (var normal = Math.Min(from.m_genericPips + 1, to.m_genericPips); normal <= to.m_genericPips; normal++) {
            var pips = new CombatPipListObj { m_duelID = SigilId, m_pipList = [PipDataOf(viewer, to with { m_genericPips = (byte) normal })] };
            if (!_serializer.Serialize(pips, _combatParticipantStatFlags, out var buffer)) {
                Logger.Error("Failed to serialize the pips shown to a player for duel {0}", Logger.Args(SigilId));

                return;
            }

            viewer.ParticipantActor?.Tell(new DOODLEDOUG_MESSAGES_51_PROTOCOL.MSG_COMBATPIPS { DuelID = SigilId, PipData = buffer });
        }
    }

    // Everyone's pips and stats (a late joiner) put the viewer's own back on screen. The pips go through the zone, so
    // the shown ones follow a little later, or they could arrive first.
    private void KeepShownPips() {
        if (_handShown is not null) {
            Timers.StartSingleTimer(SHOWN_PIPS_KEY, new ShownPipsDue(), TimeSpan.FromMilliseconds(250));
        }
    }

    [MessageHandler(typeof(ShownPipsDue))]
    private void ReceiveShownPipsDue(ShownPipsDue message) {
        if (_handShown is { } shown) {
            SendMasteriesOf(shown.Helper, shown.Viewer);
            SendPipsQuietly(shown.Viewer, shown.Viewer.CombatParticipant.m_pipCount, shown.Pips);
        }
    }

    /// <summary>
    /// Opens the card picker again in one player's game, with at least this many seconds of planning left (longer for
    /// everyone when less was left). Returns the seconds left.
    /// </summary>
    internal double ReopenPicker(CombatDuelSubCircle viewer, double least) {
        var left = PlanningSeconds - (DateTime.UtcNow - _planningStartedAt).TotalSeconds;
        var longer = left < least;
        if (longer) {
            left = least;
            _planningStartedAt = DateTime.UtcNow - TimeSpan.FromSeconds(PlanningSeconds - left);
            Timers.StartSingleTimer(PLANNING_TIME_KEY, new COMBAT_106_PROTOCOL.MSG_PLANNINGPHASEOVER(), TimeSpan.FromSeconds(left));
        }

        viewer.ParticipantActor?.Tell(new DOODLEDOUG_MESSAGES_51_PROTOCOL.MSG_SHOWCOMBATUI { DuelID = SigilId, AltTurn = 0, AltTurnTeam = 0 });
        var timer = new DOODLEDOUG_MESSAGES_51_PROTOCOL.MSG_SETPLANNINGPHASETIMER { DuelID = SigilId, Time = (byte) Math.Ceiling(left) };
        if (longer) {
            HumanBroadcast(timer);
        }
        else {
            viewer.ParticipantActor?.Tell(timer);
        }

        return left;
    }

    [MessageHandler(typeof(BotDoorMessage))]
    private void ReceiveBotDoorMessage(BotDoorMessage message) {
        // A message from bots that were swapped out since is dropped: the new bots plan again on their own.
        if (message.Generation == BotDoor.Generation) {
            BotDoor.Side?.DuelMessage(this, message.Payload);
        }
    }

}

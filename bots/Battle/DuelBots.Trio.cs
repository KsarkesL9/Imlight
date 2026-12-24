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
 * Reserve only free player circles and release the caller's own helpers.
 * USAGE EXAMPLE:
 * .trio during a PvE battle
 * NOTE:
 * No persistent characters.
 * TODO:
 *
 * Created by: KsarkesL9 with Codex (GPT-6)
 * Version: KALI 1.0
 * Last Updated: 12/16/2026
 */

using System;
using System.Collections.Generic;
using System.Linq;
using Akka.Actor;
using Imcodec.MessageLayer.Generated;
using Imlight.Common;
using Imlight.CoreLib.Game.BotPlayers;
using Imlight.CoreLib.Game.BotShared;
using Imlight.CoreLib.Game.Commands;
using Imlight.CoreLib.Game.Commands.Protocols;
using Imlight.CoreLib.Game.Tools;
using Imlight.CoreLib.Shared.Behaviors;
using Imlight.CoreLib.Shared.Packets;

namespace Imlight.CoreLib.Game.Zone.Components;

internal sealed partial class DuelBots {
    private TrioCall _trio;
    private readonly Dictionary<IActorRef, MagicSchool> _companions = [];
    private readonly Queue<MagicSchool> _pending = new();
    private IActorRef _making;

    private readonly HashSet<ulong> _buttonShown = [];

    // Each real player gets the button once per stay: one who leaves loses it in their game and gets it again on return.
    private void TrioPlanningBegins() {
        if (D.IsPvPDuel || D.IsTutorialDuel) {
            return;
        }

        var players = D.SubCircles.Where(c => c is { Occupied: true, IsHumanPlayer: true, ParticipantActor: not null } && !IsBot(c)
            && !(c._wizard is { } wizard && OnlineList.IsBotWizard(wizard.CharId))).ToList();
        _buttonShown.IntersectWith(players.Select(c => c.ParticipantObject.m_globalID.Full));
        foreach (var player in players.Where(c => _buttonShown.Add(c.ParticipantObject.m_globalID.Full))) {
            CommandTrio.ShowButton(player.ParticipantActor, player.ParticipantObject.m_globalID.Full);
        }
    }

    private static void Reply(TrioCall request, string text)
        => request.Session.Tell(new EXTENDEDBASE_2_PROTOCOL.MSG_SERVERMESSAGE { Message = "Trio: " + text });

    private bool CanJoin(TrioCall request)
        => D._isActive && !D.IsPvPDuel && D.Duel?.m_duelID.Full == request.DuelId &&
           D.HoldsPlayer(request.Owner.GameObjectID) && !_botsKicked && ScoutIn() is null;

    private void CallTrio(TrioCall request) {
        if (request.Mode is "manual" or "auto") {
            SetManual(request);
            return;
        }
        if (request.Schools.Length == 0) {
            if (_trio?.Owner.GameObjectID == request.Owner.GameObjectID) {
                EndTrio(_trio);
                Reply(request, "helpers dismissed.");
            } else {
                Reply(request, "you have no helpers here.");
            }
            return;
        }
        if (_trio is not null) {
            Reply(request, "this duel already has a party.");
            return;
        }
        if (!CanJoin(request)) {
            Reply(request, "helpers cannot enter this fight.");
            return;
        }
        _trio = request;
        foreach (var school in request.Schools) {
            _pending.Enqueue(school);
        }
        NextHelper();
    }

    private void NextHelper() {
        if (_trio is not { } call || _making is not null) {
            return;
        }
        if (!CanJoin(call)) {
            EndTrio(call);
            return;
        }
        if (_pending.Count == 0 || !D.SubCircles.Skip(4).Take(4).Any(c => c is { Free: true })) {
            _pending.Clear();
            if (_companions.Count == 0) {
                Reply(call, "no available player circles.");
                _trio = null;
            } else {
                Reply(call, string.Join(", ", _companions.Values) + " (level " + call.Level + ").");
            }
            return;
        }
        try {
            var school = _pending.Dequeue();
            var enemies = BotCards.SituationOf(D.ActiveSubCircles.Where(c => c.IsAiCreature));
            var battle = D.Ref;
            _making = AgentBridge.Actors.ActorOf(Props.Create(() => new TrioBody(call, battle, school, enemies)));
            _companions.Add(_making, school);
        } catch (Exception ex) {
            Logger.Error("Trio | Could not create companion: {0}", Logger.Args(ex));
            Reply(call, "could not create the party.");
            EndTrio(call);
        }
    }

    private void SeatHelper(TrioReady ready) {
        if (!ReferenceEquals(_trio, ready.Request) || !ready.Body.Equals(_making) || !CanJoin(ready.Request)) {
            ready.Body.Tell(new BotLeave("stale request"));
            return;
        }
        try {
            D.ZoneBroadcast(ready.Show);
            D.AddParticipant(ready.Player, ready.Body);
            var slot = D.ActiveSubCircles.FirstOrDefault(c => ready.Body.Equals(c.ParticipantActor));
            if (slot is null) {
                _pending.Clear();
                ready.Body.Tell(new BotLeave("seat reserved"));
                return;
            }
            D.ZoneBroadcast(new GAME_5_PROTOCOL.MSG_SERVERTELEPORT {
                LocationX = CombatDuelComponent.CompressTeleportCoordinate(slot.WorldPosition.X),
                LocationY = CombatDuelComponent.CompressTeleportCoordinate(slot.WorldPosition.Y),
                LocationZ = CombatDuelComponent.CompressTeleportCoordinate(slot.WorldPosition.Z),
                Direction = (byte)Math.Round(slot.WorldRotation / (2 * Math.PI) * 250),
                MobileID = ready.Player.m_nMobileID,
            });
            ready.Body.Tell(new BotSeated(slot.WorldPosition, slot.WorldRotation));
            _botPicks.Remove(slot.SlotIndex);
            _botPlanned.Remove(slot.SlotIndex);
            _botTargets.Remove(slot.SlotIndex);
            _botClickGeneration[slot.SlotIndex] = _botClickGeneration.GetValueOrDefault(slot.SlotIndex) + 1;
            ScheduleBotThink(TimeSpan.FromMilliseconds(350));
            if (D._awaitingCombatMoves && D.PlanningMayEnd) {
                var left = D.PlanningSeconds - (DateTime.UtcNow - D._planningStartedAt).TotalSeconds;
                D.BotTimer(BOT_DEADLINE_KEY, new BotThink(D.Duel.m_roundNum, true),
                    TimeSpan.FromSeconds(Math.Max(0.15, left - BOT_DEADLINE_BEFORE_END)));
            }
            _making = null;
            NextHelper();
        } catch (Exception ex) {
            Logger.Error("Trio | Could not seat {0}: {1}", Logger.Args(ready.Name, ex));
            Reply(ready.Request, "could not enter this battle.");
            EndTrio(ready.Request);
        }
    }

    private void HelperGone(TrioGone gone) {
        if (!ReferenceEquals(_trio, gone.Request) || !_companions.Remove(gone.Body)) {
            return;
        }
        if (gone.Body.Equals(_shown?.ParticipantActor)) {
            GiveHandBack();
        }
        ReleaseSeat(gone.Body);
        if (gone.Error is not null) {
            Reply(gone.Request, "a helper could not join. See the server log.");
        }
        if (gone.Body.Equals(_making)) {
            _making = null;
            NextHelper();
        } else if (_companions.Count == 0) {
            _trio = null;
        }
    }

    private void ReleaseSeat(IActorRef body) {
        if (D._isActive && D.ActiveSubCircles.FirstOrDefault(c => body.Equals(c.ParticipantActor)) is { } slot) {
            D.HandleFleeAction(slot, drainMana: false);
        }
    }

    private void EndTrio(TrioCall call) {
        if (!ReferenceEquals(_trio, call)) {
            return;
        }
        GiveHandBack();
        _manual = false;
        _trio = null;
        _pending.Clear();
        _making = null;
        foreach (var body in _companions.Keys.ToList()) {
            ReleaseSeat(body);
            body.Tell(new BotLeave("party ended"));
        }
        _companions.Clear();
    }
}

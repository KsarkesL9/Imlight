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
 * Transient wizard for a single battle, with no walking or external bot service.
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
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Threading;
using Akka.Actor;
using Imcodec.CoreObject;
using Imcodec.MessageLayer.Generated;
using Imcodec.ObjectProperty;
using Imcodec.ObjectProperty.TypeCache;
using Imlight.Common;
using Imlight.CoreLib.Game.BotShared;
using Imlight.CoreLib.Game.Commands.Protocols;
using Imlight.CoreLib.Game.Zone.Components;
using Imlight.CoreLib.Game.Zone.Core;
using Imlight.CoreLib.Shared.Behaviors;
using Imlight.CoreLib.Shared.Packets;
using Imlight.CoreLib.Shared.Resources;
using Imlight.CoreLib.WizardData.Models.Player;

namespace Imlight.CoreLib.Game.BotPlayers;

internal sealed record TrioReady(TrioCall Request, IActorRef Body, WizClientObject Player, GAME_5_PROTOCOL.MSG_NEWOBJECT Show, string Name);
internal sealed record TrioGone(TrioCall Request, IActorRef Body, string Error);
internal sealed record TrioCancel(TrioCall Request);

internal sealed class TrioBody : ReceiveActor, IWithTimers {
    // The duel actor alone updates the rounds, once a damage buff is actually queued.
    internal static readonly ConcurrentDictionary<ulong, (IActorRef Body, IActorRef Zone, ulong Owner, BotStyle Style, int Level, HashSet<int> BuffRounds, bool Preset)> Active = new();
    private static int s_serial = 1_000_000_000;
    private readonly TrioCall _call;
    private readonly IActorRef _battle;
    private readonly MagicSchool _school;
    private readonly BotCards.Situation _enemies;
    private readonly int _generation = BotDoor.Generation;
    private Wizard _wizard;
    private WizClientObject _object;
    private ushort _mobile;
    private bool _seated;
    private string _error;
    private readonly DateTime _deadline = DateTime.UtcNow.AddSeconds(25);
    private sealed record Tick;
    public ITimerScheduler Timers { get; set; }

    public TrioBody(TrioCall call, IActorRef battle, MagicSchool school, BotCards.Situation enemies) {
        _call = call;
        _battle = battle;
        _school = school;
        _enemies = enemies;
        Receive<CHARACTER_103_PROTOCOL.MSG_QUERYACTIVEWIZARD>(_ =>
            Sender.Tell(new CHARACTER_103_PROTOCOL.MSG_CHARACTER { Wizard = _wizard, WizardGameObject = _object }));
        Receive<BotSeated>(m => {
            _seated = true;
            _wizard.Location = _object.m_location = m.Where;
            _wizard.Orientation = _object.m_orientation = new Imcodec.Math.Vector3(0, 0, m.Yaw);
        });
        Receive<BotShowTo>(m => {
            if (_seated && Spawn() is { } show) {
                m.Player.Tell(show);
            }
        });
        Receive<BotLeave>(_ => Context.Stop(Self));
        Receive<COMBAT_106_PROTOCOL.MSG_COMBATDEFEAT>(_ => Context.Stop(Self));
        Receive<COMBAT_106_PROTOCOL.MSG_COMBATWIN>(_ => Context.Stop(Self));
        Receive<Terminated>(m => {
            if (m.ActorRef.Equals(_call.Session)) {
                Tell(new TrioCancel(_call));
            } else {
                Context.Stop(Self);
            }
        });
        Receive<Tick>(_ => {
            if (BotDoor.Generation != _generation || (!_seated && DateTime.UtcNow > _deadline) ||
                (_seated && !Here(_wizard.GameObjectID))) {
                Context.Stop(Self);
            } else if (!Here(_call.Owner.GameObjectID)) {
                Tell(new TrioCancel(_call));
            }
        });
        ReceiveAny(_ => { });
    }

    private bool Here(ulong id) => CombatDuelComponent.DuelOf(id) is { } d && _battle.Equals(d.Ref) && d.Duel?.m_duelID.Full == _call.DuelId;
    private void Tell(object payload) => _battle.Tell(new BotDoorMessage(payload, _generation), Self);

    private GAME_5_PROTOCOL.MSG_NEWOBJECT Spawn() {
        var serializer = new CoreObjectSerializer(versionable: false, behaviors: SerializerFlags.None);
        var flags = PropertyFlags.Prop_Public | PropertyFlags.Prop_Transmit | PropertyFlags.Prop_AuthorityTransmit;
        return serializer.Serialize(_object, flags, out var data) ? new GAME_5_PROTOCOL.MSG_NEWOBJECT { Data = data } : null;
    }

    protected override void PreStart() {
        try {
            Context.Watch(_battle);
            Context.Watch(_call.Zone);
            Context.Watch(_call.Session);
            var id = Interlocked.Increment(ref s_serial);
            var gender = Random.Shared.Next(2) == 0 ? eGender.Female : eGender.Male;
            var (first, middle, last) = WizardNameBank.WizardNameListSizes(gender);
            int Part(int n) => Random.Shared.Next(Math.Clamp(n, 1, 256));
            uint keys = (uint)((Part(first) << 16) | (Part(middle) << 8) | Part(last));
            var owner = _call.Owner;
            var level = _call.Level;
            var style = _call.Mode == "attack" ? BotStyle.Hitter : BotGear.StyleOf(_school.ToString());
            _wizard = Wizard.NewBot(BotIds.CharIdOf(id), _school, BotLooks.NewAvatar(owner.WizardAvatar, gender, new Random(id)), keys, level);
            _wizard.Zone = owner.Zone;
            _wizard.ZoneDisplayName = owner.ZoneDisplayName;
            _wizard.ZoneIsInstance = owner.ZoneIsInstance;
            _wizard.Location = owner.Location;
            _wizard.Orientation = owner.Orientation;
            var areaTactics = TrioKit.Equip(_wizard, _school, level, style, _enemies, _call.Preset);
            if (!Here(owner.GameObjectID)) {
                Context.Stop(Self);
                return;
            }
            _mobile = _call.Zone.Ask<ZONE_102_PROTOCOL.MSG_GETRESERVEDMOBILEIDRSP>(
                new ZONE_102_PROTOCOL.MSG_GETRESERVEDMOBILEID(), TimeSpan.FromSeconds(4)).GetAwaiter().GetResult().MobileID;
            if (_mobile == 0) {
                throw new InvalidOperationException("No mobile ID");
            }
            _wizard.GameObject.m_nMobileID = _mobile;
            _object = WizardObjectLoader.GetPlayerGameObject(_wizard);
            _object.m_nMobileID = _mobile;
            var spawn = Spawn() ?? throw new InvalidOperationException("Could not serialize wizard");
            Active[_wizard.GameObjectID] = (Self, _call.Zone, owner.GameObjectID, style, level, [], areaTactics);
            Tell(new TrioReady(_call, Self, _object, spawn, _wizard.PlayerNameBehavior.GetWizardName()));
            Timers.StartPeriodicTimer("watch", new Tick(), TimeSpan.FromMilliseconds(600));
        } catch (Exception ex) {
            _error = ex.Message;
            Logger.Error("Trio | {0} could not join: {1}", Logger.Args(_school, ex));
            Context.Stop(Self);
        }
    }

    protected override void PostStop() {
        if (_wizard is not null) {
            var id = _wizard.GameObjectID;
            if (Active.TryRemove(id, out _)) {
                _call.Zone.Tell(new ZONE_102_PROTOCOL.MSG_ZONEBROADCAST {
                    Message = new GAME_5_PROTOCOL.MSG_REMOVEOBJECT { GameObjectID = id }, Targets = ZoneBroadcastTarget.Players,
                });
            }
            CombatDuelComponent.s_playerBattles.TryRemove(id, out _);
            BotCards.ForgetBot(id);
        }
        if (_mobile != 0) {
            _call.Zone.Tell(new ZONE_102_PROTOCOL.MSG_RELEASEMOBILEID { MobileId = _mobile });
        }
        Tell(new TrioGone(_call, Self, _error));
        base.PostStop();
    }
}

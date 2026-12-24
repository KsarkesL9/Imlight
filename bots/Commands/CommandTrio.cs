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
 * Summon a party for the current duel.
 * USAGE EXAMPLE:
 * .trio, .trio life 60 or .trio attack 190 during a PvE battle
 * NOTE:
 * No persistent characters.
 * TODO:
 *
 * Created by: KsarkesL9 with Codex (GPT-6)
 * Version: KALI 1.0
 * Last Updated: 12/17/2026
 */

using System;
using System.Linq;
using Akka.Actor;
using Imcodec.MessageLayer.Generated;
using Imlight.CoreLib.Game.BotPlayers;
using Imlight.CoreLib.Game.Services;
using Imlight.CoreLib.Game.Zone.Components;
using Imlight.CoreLib.Shared.Behaviors;
using Imlight.CoreLib.Shared.Character;
using Imlight.CoreLib.WizardData.Models.Player;

namespace Imlight.CoreLib.Game.Commands.Protocols;

internal sealed record TrioCall(Wizard Owner, IActorRef Session, IActorRef Zone, ulong DuelId, MagicSchool[] Schools, string Mode, byte Level, bool Preset);

internal sealed class CommandTrio : CommandProtocol {
    internal override string Group { get; set; } = "";

    private static readonly MagicSchool[] Schools = [MagicSchool.Storm, MagicSchool.Life, MagicSchool.Balance,
        MagicSchool.Fire, MagicSchool.Death, MagicSchool.Ice, MagicSchool.Myth];

    internal static MagicSchool[] Choose(string words, MagicSchool own) {
        var order = words switch {
            "" => Schools,
            "attack" => [MagicSchool.Storm, MagicSchool.Fire, MagicSchool.Myth, MagicSchool.Death],
            "support" => [MagicSchool.Life, MagicSchool.Balance, MagicSchool.Ice, MagicSchool.Death],
            "leave" => Array.Empty<MagicSchool>(),
            _ => null
        };
        if (order is not null) {
            return [.. order.Where(s => s != own).Take(3)];
        }

        var requested = words.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Select(w => Schools.FirstOrDefault(s => s.ToString().Equals(w, StringComparison.OrdinalIgnoreCase))).ToArray();
        return requested.Length is >= 1 and <= 3 && requested.Distinct().Count() == requested.Length
            && !requested.Contains(MagicSchool.None) ? requested : null;
    }

    internal static (MagicSchool[] Schools, string Mode, byte Level, bool Preset)? Parse(string words, MagicSchool own, int ownerLevel) {
        var args = (words ?? "").ToLowerInvariant().Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
        var level = ownerLevel;
        static bool Preset(string arg) => arg is "60" or "100" or "190";
        var preset = args.Length > 0 && (Preset(args[0]) || Preset(args[^1]));
        if (preset) {
            var first = Preset(args[0]);
            level = int.Parse(first ? args[0] : args[^1]);
            if (level > MagicLevelsConfig.MaxLevel) return null;
            args = first ? args[1..] : args[..^1];
        }
        var mode = string.Join(" ", args);
        if (mode is "manual" or "auto") {
            return preset ? null : ([], mode, (byte)level, false);
        }
        var schools = Choose(mode, own);
        if (schools is null || (schools.Length == 0 && !string.Equals(words?.Trim(), "leave", StringComparison.OrdinalIgnoreCase))
            || level < 1 || level > byte.MaxValue) {
            return null;
        }
        return (schools, mode, (byte)level, preset);
    }

    /// <summary>Puts the battle window's button (tools/trio-button) on a player's screen; it goes when the battle ends.</summary>
    internal static void ShowButton(IActorRef session, ulong owner) {
        // The last one is stopped first, so there is never more than one button.
        session.Tell(new GAME_5_PROTOCOL.MSG_KILL_CLIENT_PROCESS { JobID = MinigameService.TRIO_BUTTON_PROCESS });
        session.Tell(new GAME_5_PROTOCOL.MSG_START_CLIENT_PROCESS {
            OwnerGID = owner,
            JobID = MinigameService.TRIO_BUTTON_PROCESS,
            // The game runs scripts from Root.wad only, so install.ps1 puts ours in place of this one. The original only
            // defines a function: a game without our script does nothing.
            ScriptName = "HelperScripts/GetPath.lua"
        });
    }

    [Command("trio")]
    private void Call([Remainder] string words = "") {
        var owner = Context.Character;
        if (owner is null || CombatDuelComponent.DuelOf(owner.GameObjectID) is not { IsPvPDuel: false, Duel: { } state } duel) {
            InformSenderClient("Trio: start a PvE battle first.");
            return;
        }

        if (words.Trim().Equals("button", StringComparison.OrdinalIgnoreCase)) {
            ShowButton(Context.SessionActor, owner.GameObjectID);
            return;
        }

        if (Parse(words, owner.MagicSchoolBehavior.MagicSchool, owner.MagicSchoolBehavior.Level) is not { } party) {
            InformSenderClient(".trio [attack|support|1-3 different schools] [60|100|190], .trio manual, .trio auto or .trio leave. Your school is allowed.");
            return;
        }

        duel.Ref.Tell(new BotDoorMessage(new TrioCall(owner, Context.SessionActor, Context.ZoneActor,
            state.m_duelID.Full, party.Schools, party.Mode, party.Level, party.Preset), BotDoor.Generation));
    }
}

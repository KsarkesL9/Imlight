/*
 * Patches, this server's mascot in The Commons, crafts the gear, jewels and pins players really use at each level, and the
 * reagents and spellements nobody sells, for Golden Patchlings, a reagent only this server has. The reagent, the recipes and their texts are new game files: tools/patches-gear makes
 * them (Patches.wad, held inside this program) and its install.ps1 puts the same files into a player's game. The game
 * draws the crafting window from its own copy, so a player without them sees no recipes.
 */

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Imcodec.ObjectProperty;
using Imcodec.ObjectProperty.TypeCache;
using Imcodec.Wad;
using Imlight.CoreLib.Game.World;
using Imlight.CoreLib.WizardData.Models.Player;

namespace Imlight.CoreLib.Game.Crafting;

internal static class PatchesGear {

    /// <summary>The Golden Patchling, what every recipe costs.</summary>
    internal const uint REAGENT = 90000001;

    private const string RECIPE_PREFIX = "Recipe-Patches-";

    private static readonly Lazy<Archive> s_pack = new(() => {
        using var stream = typeof(PatchesGear).Assembly.GetManifestResourceStream("Patches.wad");
        var copy = new MemoryStream();
        stream.CopyTo(copy);
        copy.Position = 0;

        return ArchiveParser.Parse(copy);
    });

    /// <summary>The new game files' numbers and names, for the server's template list.</summary>
    internal static IEnumerable<TemplateLocation> Templates
        => Lines("ids.txt").Select(line => new TemplateLocation { m_id = uint.Parse(line[0]), m_filename = line[1] });

    /// <summary>The new texts: their table, key and words.</summary>
    internal static IEnumerable<string[]> Texts => Lines("texts.txt");

    /// <summary>One of the new game files, or null when the name is not one.</summary>
    internal static byte[] FileOf(string name) {
        lock (s_pack) {
            return name is not null && s_pack.Value.Files.ContainsKey(name) ? s_pack.Value.OpenFile(name)?.ToArray() : null;
        }
    }

    /// <summary>One of the new templates, or null when the name is not one.</summary>
    internal static CoreTemplate TemplateOf(string name)
        => FileOf(name) is { } data && new BindSerializer().Deserialize<CoreTemplate>(data, out var template) ? template : null;

    /// <summary>The kinds of things Patches crafts, one menu option each: a crafting window holds at most 16 tabs, and the gear fills them.</summary>
    internal enum Shop : uint { Gear, Jewels, Reagents, Spellements }

    /// <summary>What Patches crafts for a wizard: gear, jewels and spellements of the wizard's own school, and the reagents for everyone.</summary>
    internal static CraftingStation StationFor(Wizard wizard, ulong objectId, Shop shop) {
        var school = wizard.MagicSchoolBehavior?.MagicSchool;
        var prefix = RECIPE_PREFIX + shop switch { Shop.Jewels or Shop.Spellements => $"{shop}-{school}-", Shop.Reagents => "Reagents-", _ => $"{school}-" };

        return new CraftingStation(objectId, "Patches", [],
            [.. Templates.Select(template => Path.GetFileNameWithoutExtension(template.m_filename)).Where(name => name.StartsWith(prefix, StringComparison.Ordinal))],
            NoCooldown: true, NoCategories: false, Title: "", CreateButton: "");
    }

    /// <summary>How many reagents or spellements a recipe makes, from its name (Recipe-Patches-Reagents-All-x25-...); null for every other recipe.</summary>
    internal static int? MakesOf(string recipeName)
        => recipeName?.Split('-') is ["Recipe", "Patches", "Reagents" or "Spellements", _, var count, ..] ? int.Parse(count[1..]) : null;

    /// <summary>Patches as an NPC of the Customs tab's kind, beside the arrival point of The Commons.</summary>
    internal static CustomNpcs.CustomNpc Npc => new() {
        Id = 9001, Name = "Patches the Sock Unicorn", Kind = CustomNpcs.CRAFTER, TemplateID = 1569451,
        Zone = "WizardCity/WC_Hub", X = -1016, Y = -183, Z = 0, Yaw = -1.75f,
    };

    private static IEnumerable<string[]> Lines(string file)
        => Encoding.ASCII.GetString(FileOf(file)).Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line.Split('\t'));

}

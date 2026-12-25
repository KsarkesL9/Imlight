# What this fork changes

This is [KsarkesL9](https://github.com/KsarkesL9)'s fork of [Niduus/Imlight](https://github.com/Niduus/Imlight) (Ahziael and Hellhound), which is itself a fork of [Revive101/Imlight](https://github.com/Revive101/Imlight). It is based on version **0.10.997** and was modified in December 2026. Everything not listed here is the work of the original authors.

The license stays the same: [GNU AGPL v3.0](LICENSE). The changes were made with AI tools (Codex and Claude Code).

## Fixes

- **Quests from Celestia to Khrysalis, and in Aquila, can start.** 1063 quests in those six worlds had no giver and never started, among them almost the whole main story. Their files keep the giver's lines and the quest before them in an older form, which the server now reads. Quests told by a portrait (King of Fang and Claw) start by themselves after the quest before them. Other worlds are untouched.
- **Creatures follow their paths.** They walk the points in the order the path lists them. Sorted by ID, they zigzagged across streets and through walls.
- **Creatures no longer stand still when you enter a zone.** Your game is told at once where each one is walking, not only when its next leg begins.
- **Gardening shows the right times.** The plant tooltip said there were hundreds of thousands of hours to harvest.
- **Plant All works.** The seed is read from the item when the game sends the spell's ID in its place.
- **A trainer shows the card of the spell you learned.** The server sent the trainer's spell list again at once, which put it back over the card. It now waits until the game has shown the card for its 4 seconds.

## Additions

- **`.trio`: temporary helpers for a PvE battle.** They come with gear, jewels and a deck, heal, prepare damage together and leave when the battle ends.

  | Command | What it does |
  |---|---|
  | `.trio` | Calls up to three helpers of your level |
  | `.trio attack` / `.trio support` | Prefers damage or support schools |
  | `.trio life ice storm` | Calls one to three schools you name |
  | `.trio attack 60` | Uses a preset level: 60, 100 or 190 |
  | `.trio manual` / `.trio auto` | You pick the first helper's cards / its AI picks again |
  | `.trio leave` | Sends the helpers away |

  For the preset levels you can write your own decks in `Config/trio-decks.json`: `{"Storm 60": {"<card ID>": <copies>}}`.
- **Patches the Sock Unicorn crafts the gear players really use.** Patches stands in The Commons, near the arrival point, and crafts gear for your own school in sixteen tabs in order of level, from level 1 to Sinek gear (level 190). There are hats, robes, boots, wands, athames, amulets, rings and decks, also ones the game sells only for Crowns, such as the mastery amulets of the other schools. A second option of the menu (Jewel Shop) crafts jewels, pet jewels and pins for your school, a third (Reagent Shop) the rare crafting reagents that neither a shop nor the Bazaar sells, some in packs, and a fourth (Spellements) the Spellements of every upgradable spell of your school and of the two Sun spells: 25 for 3 Golden Patchlings, or 1 for 6 where one is all an upgrade takes. Every recipe costs only Golden Patchlings, a new reagent of this server that cannot be traded or sold. Playing gives them: 4 for a battle with a boss (1 if it is far below your level), 1 for half of the other battles, 1 for each quest a character finishes for the first time and 10 for the Daily Assignment. The amounts are in `Imlight.ini` under `[Patchlings]`. Testers and admins can also use `.mod addreagent 90000001 <count>`.

  The reagent, the recipes and their texts are new game files, so **each player's game needs them**: close the game, then run [tools/patches-gear/install.ps1](tools/patches-gear/install.ps1) (`-Remove` takes them out; `-Wad <path to Root.wad>` for a computer without the server). Run it again after a game update, and take it out before playing on the official server. To update the helpers' button (`tools/trio-button`), take Patches out first and put it back after. The items and prices are in `tools/patches-gear/items.csv` (gear) and `extras.csv` (jewels, pins, reagents and spellements); `make-pack.py` turns them into the game files.
- **Pins of other schools with `.jewel add`.** The command (for testers and admins) can put another school's pin in a pin socket. Your own school's pin still comes first, and jewels keep their school rule.
- **Katherine RockHammer sells more.** 257 jewels instead of 18, and a new equipment shop with 439 items.
- **Its own app and updates.** `ImlightManager.exe` from this fork builds and updates the server from here, and says in its title that it is modified. Versions are numbered 0.(Niduus's release).(this fork's release): 0.997.1 is the first one based on 0.10.997.
- **Bots plan together.** A bot sees what the bots before it chose this round, so two of them no longer heal the same wizard. Bots may also wear Balaur's two level 180 boots.
- **Zoom can start scouting at a quest you choose.** `StartQuest` under `[Zoom]` in `Imlight.ini` takes a quest's code, such as `CL-MAIN-C01-001` for Celestia's first. The story before it counts as done for Zoom alone. Empty leaves Zoom where it is.
- **Holidays in Wizard City.** `[Holidays]` in `Imlight.ini` turns on what the game already keeps in its zones: the Christmas tree, presents and shopkeeper, Halloween's pumpkins and haunted streets, the game's birthday, the Lunar New Year, and the shopkeepers of Valentine's Day, St. Patrick's Day and Easter. Each one is `On`, `Off`, or its days, such as `12-01..01-05`, and comes by itself every year. Players see a change when they walk into the area again. The Halloween towers and Krampus (off) were not tested.

## Known limits

- The quest fix was checked against the server's quest data: every quest in those worlds can start, and the chain has no gaps. Not every step of every quest was played.
- `.trio manual` covers the first helper only.
- Installing Ahziael from the original releases gives you the original server without these changes. Install `ImlightManager.exe` from [this fork's releases](https://github.com/KsarkesL9/Imlight/releases/latest) instead. It uses the same folder, so it takes the place of an original Ahziael and keeps its settings, accounts and characters.
- Updates by Niduus arrive here only after they are merged into this fork.

## Checks

[tools/fork-checks](tools/fork-checks) holds four small programs that test these changes against an installed server that has started at least once. Copy the four folders into `ImlightManager/Trio`, then run them from `ImlightManager`, one at a time (they have short time limits):

```
dotnet run --project Trio/QuestStart/Check.csproj -c Release -- quests.txt
dotnet run --project Trio/ManualCheck/Check.csproj -c Release -- Server/bots/Imlight.Bots.dll
dotnet run --project Trio/Review/Check.csproj -c Release -- Server/bots/Imlight.Bots.dll
dotnet run --project Trio/PatchesGear/Check.csproj -c Release -- Source/tools/patches-gear/items.csv
```

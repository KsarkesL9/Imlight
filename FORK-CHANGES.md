# What this fork changes

This is [KsarkesL9](https://github.com/KsarkesL9)'s fork of [Niduus/Imlight](https://github.com/Niduus/Imlight) (Ahziael and Hellhound), which is itself a fork of [Revive101/Imlight](https://github.com/Revive101/Imlight). It is based on version **0.10.997** and was modified in December 2026. Everything not listed here is the work of the original authors.

The license stays the same: [GNU AGPL v3.0](LICENSE). The changes were made with AI tools (Codex and Claude Code).

## Fixes

- **Quests from Celestia to Khrysalis, and in Aquila, can start.** 1063 quests in those six worlds had no giver and never started, among them almost the whole main story. Their files keep the giver's lines and the quest before them in an older form, which the server now reads. Quests told by a portrait (King of Fang and Claw) start by themselves after the quest before them. Other worlds are untouched.
- **Creatures follow their paths.** They walk the points in the order the path lists them. Sorted by ID, they zigzagged across streets and through walls.
- **Creatures no longer stand still when you enter a zone.** Your game is told at once where each one is walking, not only when its next leg begins.
- **Gardening shows the right times.** The plant tooltip said there were hundreds of thousands of hours to harvest.
- **Plant All works.** The seed is read from the item when the game sends the spell's ID in its place.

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
- **A helpers' button in battle.** An icon under the friends button opens a window in the game: choose schools, level and who picks the cards, then Call or Dismiss. It comes up by itself in every PvE battle. The game runs scripts from its own archive only, so with the game and server closed, run this once in the server's folder, and again after a game update (`-Remove` undoes it; do that before playing on the official server):

  ```
  powershell -ExecutionPolicy Bypass -File Source/tools/trio-button/install.ps1
  ```

  Without it nothing changes in the game, and `.trio` works as before.
- **Pins of other schools with `.jewel add`.** The command (for testers and admins) can put another school's pin in a pin socket. Your own school's pin still comes first, and jewels keep their school rule.
- **Katherine RockHammer sells more.** 257 jewels instead of 18, and a new equipment shop with 439 items.
- **Its own app and updates.** `ImlightManager.exe` from this fork builds and updates the server from here, and says in its title that it is modified. Versions are numbered 0.(Niduus's release).(this fork's release): 0.997.1 is the first one based on 0.10.997.
- **Bots plan together.** A bot sees what the bots before it chose this round, so two of them no longer heal the same wizard. Bots may also wear Balaur's two level 180 boots.
- **Zoom can start scouting at a quest you choose.** `StartQuest` under `[Zoom]` in `Imlight.ini` takes a quest's code, such as `CL-MAIN-C01-001` for Celestia's first. The story before it counts as done for Zoom alone. Empty leaves Zoom where it is.

## Known limits

- The quest fix was checked against the server's quest data: every quest in those worlds can start, and the chain has no gaps. Not every step of every quest was played.
- `.trio manual` covers the first helper only.
- Installing Ahziael from the original releases gives you the original server without these changes. Install `ImlightManager.exe` from [this fork's releases](https://github.com/KsarkesL9/Imlight/releases/latest) instead. It uses the same folder, so it takes the place of an original Ahziael and keeps its settings, accounts and characters.
- Updates by Niduus arrive here only after they are merged into this fork.

## Checks

[tools/fork-checks](tools/fork-checks) holds three small programs that test these changes against an installed server that has started at least once. Copy the three folders into `ImlightManager/Trio`, then run them from `ImlightManager`, one at a time (they have short time limits):

```
dotnet run --project Trio/QuestStart/Check.csproj -c Release -- quests.txt
dotnet run --project Trio/ManualCheck/Check.csproj -c Release -- Server/bots/Imlight.Bots.dll
dotnet run --project Trio/Review/Check.csproj -c Release -- Server/bots/Imlight.Bots.dll
```

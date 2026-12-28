# Goob's Gunsmith Guide (SPT 5.0)

Gunsmith quests are the most intimidating part of Tarkov for new players. This mod takes the guessing out of it.

When you **accept a weapon-building quest**, the server works out a cheap build that meets the quest, using only parts **you can actually get** (what you own, what your traders sell you at your loyalty levels, or what the flea has), and saves it into your weapon builds. Open the build screen, pick the build named `GG: <quest> - <weapon>`, let the game buy the parts you are missing, and assemble.

- **Shows up instantly.** A small client plugin makes the game re-read your builds right after you accept the quest, so the build appears in seconds. No restart, no raid.
- **Find them fast:** type `GG` in the build screen search box (or look under the weapon's name). Every build starts with `GG: `.
- **Finds quests by itself.** At startup the server scans every quest for the standard weapon-build task, so quests added by trader mods are picked up too.
- **Safe for your own builds.** Every saved build starts with `GG: `, so it can never replace a build you made yourself. Accepting the quest again refreshes the same build.
- **Checked twice.** Every build passes an independent verifier before it is used. If the solver and the verifier disagree, the verifier wins and the build is not used.
- **Fika friendly.** One low-priority worker prepares builds for every profile, so a bigger group does not mean a slower server.

## Install
1. Server OFF. Extract `GoobsGunsmithGuide-1.1.5.zip` into your SPT folder (the one that contains `SPT_Runtime` and `BepInEx`), and let it merge. You end up with:
   - `SPT_Runtime\user\mods\GoobsGunsmithGuide\` (the server mod, required)
   - `BepInEx\plugins\GoobsGunsmithGuide\` (the client plugin, recommended for every player)
2. Start the server. The log says `Gunsmith Guide: ready`, followed by one `found '<quest>' ...` line per weapon quest it picked up.

Players without the client plugin still get their builds, they just show up after the next login instead of right away.

## Config (`config\config.json`)
- `Enabled`: master switch.
- `SaveOnAccept`: save the build when a weapon quest is accepted. Default on.
- `LogSaves`: log a line for every build saved or declined.
- `LogQuestList`: at startup, list every weapon quest that was picked up. Default on. Handy for bug reports.
- `RestoreOnLogin`: when a player starts the game or opens the build screen, check their active weapon quests and make any missing build. Default on.
- `RestoreLimit`: how many times a build the player deleted is put back, per quest. 0 = never. Default 3.
- `MailWhenNoBuild`: when a quest has no build yet, send the player an in-game message saying why and what unlocks it, and another when the build is ready. Default on.

## A quest was not picked up?
Check the server log. Every quest found has a `Gunsmith Guide:   found '<name>' from <trader> ...` line. If a trader mod's gun quest is missing, or a line says `NO BUILD FOUND`, post those log lines (plus a `Gunsmith Guide:` warning about "a build-style condition this mod does not read", if there is one) and the mod can be adjusted.

## I accepted a quest and got no build?
You get an in-game message saying why. The mod only builds from parts you can actually get right now: what you own, what unlocked traders sell at your loyalty levels (money or a barter), and the flea once you reach its level. A trader you have not unlocked yet does not count. The message names each missing part and what unlocks it, like "Pistol grip from Jaeger (not unlocked yet - finish his intro quest) at loyalty 1". Each time you start the game or open the build screen the mod checks again, and when the build becomes possible it is saved and you get a second message. The server log has the same detail: look for `no saveable build for '<quest>' - trader level - ...`.

## 💬 Join the Discord

Found a bug? Got an idea? Want to yell at the bots? Come hang out in Goob's Workshop, where I take requests and break things on purpose: https://discord.gg/S4J2jrF7q2

## Credits and licence
**The weapon builder is the work of HellMonkey**, from his *Quest Tracker* mod: https://github.com/Hellmonkeyy/SPT-QUEST-TREE
The solver, the verifier, the stat model, the parts graph, the price and availability logic and the preset writer are his. HellMonkey gave his explicit permission for this mod to use and republish his weapon-builder code. This mod trims it out into a standalone SPT 5.0 mod and adds the "save it when you accept the quest" part and the client plugin.

Released under the **GNU General Public License v3.0**, the same licence as the original, with HellMonkey's copyright kept. See `LICENSE`. Changes from the original are marked at the top of each file.

## Building from source
Install the .NET 10 SDK and run `BUILD.bat`. It references the DLLs from `D:\SPT 5.0` (or pass your own SPT path). Nothing is copied into the game folder.


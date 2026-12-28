# Changelog

## 1.1.5
- **New: trade parts are called out.** Some parts a trader only trades for items (Mechanic's rail forestock for the MP-133 wants a Damaged hard drive, for example). The guide still uses them, because you can get them, but the assemble window's Buy Parts button can't do trades. Now the guide mails you which parts need a trade and what to hand over, once per quest.

## 1.1.4
- **New: a menu check.** When a player starts the game or opens the build screen (never during a raid, and there is no background timer), the server looks at their active weapon quests and makes any missing build: one they deleted, or one for a quest they accepted before the mod (or the 1.1.3 fix) was installed.
- **A deleted build comes back up to 3 times per quest.** The guide remembers (in `cache\restore-state.json`) that it saved a build, so it can tell "deleted" from "never made". A build that was never made is always made and does not count. Change the limit with `RestoreLimit`; 0 turns putting-back off.
- New settings `RestoreOnLogin` (default on) and `RestoreLimit` (default 3). Existing configs keep working: a missing line uses the default.
- If nothing can be built yet, the player gets the same "why" message as when they accept the quest. The next time they start the game or open the build screen (at most once a minute), it checks again, and mails them when the build is ready.

## 1.1.3
- **Fixed: builds could use parts from a trader you have not unlocked.** Jaeger, for example, starts locked in Tarkov 1.0, but his stock was counted as buyable, so a build could ask for a Jaeger part you could not get. Traders you have not unlocked (or that are disabled) are no longer a source.
- **New: the guide tells you why.** When a quest has no build yet, you get an in-game message saying what is missing and what unlocks it, for example "Pistol grip from Jaeger (not unlocked yet - finish his intro quest) at loyalty 1". Once per quest per server start.
- **New: it tries again by itself.** While the server runs, a quest with no build is re-checked every few minutes. When you can get what it needs, the build is saved and you get a second message ("your build is ready"). This replaces the "retry is planned" note.
- New setting `MailWhenNoBuild` (default on) in `config\config.json`. Updates that ship without a config keep your settings, and a missing line just uses the default.

## 1.1.2
- A quest with no build at startup now says **why** on its log line (`-> NO BUILD FOUND (...)`): either the closest attempt and what it missed, or that the search ran out of time.
- The startup search now gets 10 seconds per quest instead of 2. It runs once at boot, off the game's request thread, and the hardest quest (the TDI KRISS Vector) needs a long search, so a slower PC could run out of time and report no build for a quest that has one.
- The "solver and verifier DISAGREE" warning is now a calm info line ("dropped a remembered build ... because it does not fit this install"). It was never a fault: the starter cache can name parts that fit on another install, and the check drops them and solves fresh.
- No change to how builds are saved. A quest that needs parts from a trader level you do not have yet is still skipped until the quest is accepted again.

## 1.1.1
- The client plugin now uses the same ID as the server mod (`com.theprodigalgoob.gunsmithguide`), so the sp-mod GUID check passes. No behaviour change.

## 1.1.0
- New **client plugin**: right after you accept a quest, the game re-reads your saved builds, so the `GG:` build shows up in the build screen without a restart or a raid.
- The server now lists every weapon quest it finds at startup (config `LogQuestList`), and warns about quests with a build-style condition it does not read.
- Old remembered builds that use parts this install does not have are skipped quietly (no more red item-database errors in the log).

## 1.0.0
- First version. Trimmed from HellMonkey's Quest Tracker weapon builder (GPL-3.0) into a standalone SPT 5.0 server mod.
- Saves a build into the player's weapon builds when they accept a weapon quest.

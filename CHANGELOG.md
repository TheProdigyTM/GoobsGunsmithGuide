# Changelog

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

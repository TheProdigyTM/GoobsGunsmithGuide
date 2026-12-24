# Changelog

## 1.1.1
- The client plugin now uses the same ID as the server mod (`com.theprodigalgoob.gunsmithguide`), so the sp-mod GUID check passes. No behaviour change.

## 1.1.0
- New **client plugin**: right after you accept a quest, the game re-reads your saved builds, so the `GG:` build shows up in the build screen without a restart or a raid.
- The server now lists every weapon quest it finds at startup (config `LogQuestList`), and warns about quests with a build-style condition it does not read.
- Old remembered builds that use parts this install does not have are skipped quietly (no more red item-database errors in the log).

## 1.0.0
- First version. Trimmed from HellMonkey's Quest Tracker weapon builder (GPL-3.0) into a standalone SPT 5.0 server mod.
- Saves a build into the player's weapon builds when they accept a weapon quest.

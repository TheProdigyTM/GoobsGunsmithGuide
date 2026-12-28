// Goob's Gunsmith Guide - Copyright (C) 2026 TheProdigalGoob.
// Licensed under the GNU General Public License v3.0 (see LICENSE). Works together with code derived from Quest Tracker by HellMonkey (see README).
namespace GunsmithGuide
{
    /// <summary>config/config.json. Every setting has a safe default, so a missing file or a missing line is fine.</summary>
    public sealed class GuideConfig
    {
        /// <summary>Master switch.</summary>
        public bool Enabled { get; set; } = true;

        /// <summary>Save the build into the player's weapon builds the moment they accept a weapon quest.</summary>
        public bool SaveOnAccept { get; set; } = true;

        /// <summary>Write a line to the server log whenever a build is saved or declined.</summary>
        public bool LogSaves { get; set; } = true;

        /// <summary>At startup, list every weapon-build quest that was picked up (handy for bug reports; turn off for a quieter log).</summary>
        public bool LogQuestList { get; set; } = true;

        /// <summary>When no build can be made yet (a trader is locked, a level is too low), send the player an
        /// in-game message saying why and what unlocks it. Default on.</summary>
        public bool MailWhenNoBuild { get; set; } = true;

        /// <summary>At login, check the player's active weapon quests and put back a build that is missing
        /// (deleted, or the quest was accepted before this mod was installed). Default on.</summary>
        public bool RestoreOnLogin { get; set; } = true;

        /// <summary>How many times a build the player DELETED is put back, per quest. A build that was never
        /// made is always made, and does not count. 0 turns restoring off. Default 3.</summary>
        public int RestoreLimit { get; set; } = 3;
    }
}

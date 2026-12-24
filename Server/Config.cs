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
    }
}

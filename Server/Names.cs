// Derived from Quest Tracker (SPT-QUEST-TREE) by HellMonkey - https://github.com/Hellmonkeyy/SPT-QUEST-TREE
// Licensed under the GNU General Public License v3.0 (see LICENSE). Original code copyright HellMonkey.
// Modified by TheProdigalGoob in 2026 for SPT 5.0 (Goob's Gunsmith Guide).
using System.Collections.Generic;

namespace GunsmithGuide
{
    /// <summary>Display names from the locale table. Replaces the helpers the original kept inside its
    /// quest payload builder, which this mod does not have.</summary>
    internal static class Names
    {
        /// <summary>An item's display name, falling back to its template id.</summary>
        internal static string Item(string template, Dictionary<string, string> locale) =>
            locale.TryGetValue($"{template} Name", out var name) && !string.IsNullOrWhiteSpace(name)
                ? name
                : template;

        /// <summary>A quest's display name, falling back to its id.</summary>
        internal static string Quest(string id, string? fallback, Dictionary<string, string> locale)
        {
            if (locale.TryGetValue($"{id} name", out var localized) && !string.IsNullOrWhiteSpace(localized))
                return localized;

            return string.IsNullOrWhiteSpace(fallback) ? id : fallback!;
        }
    }
}

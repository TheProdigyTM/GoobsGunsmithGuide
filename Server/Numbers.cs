// Derived from Quest Tracker (SPT-QUEST-TREE) by HellMonkey - https://github.com/Hellmonkeyy/SPT-QUEST-TREE
// Licensed under the GNU General Public License v3.0 (see LICENSE). Original code copyright HellMonkey.
// Modified by TheProdigalGoob in 2026 for SPT 5.0 (Goob's Gunsmith Guide): trimmed to the weapon builder.
using System;

using System.Globalization;

namespace GunsmithGuide
{
    internal static class Numbers
    {
        /// <summary>A coordinate rounded to the metre as an integer, invariant. The client draws
        /// the same key (ZoneHarvester.Grid). An integer rather than "F0": that format gave "-0"
        /// here and "0" under Unity's Mono for the same value, and a locale with its own minus
        /// sign would have made the halves disagree about what "the same zone" is.</summary>
        public static string Grid(float value) =>
            ((int)Math.Round(value, MidpointRounding.AwayFromZero)).ToString(CultureInfo.InvariantCulture);

        /// <summary>A quest count from the database's double, safely: an unchecked cast of NaN or
        /// a value past int range is undefined by the spec and lands on int.MinValue in practice,
        /// which a modded quest's "value": 1e30 would turn into a negative requirement.</summary>
        public static int ToCount(double? value, int fallback = 0)
        {
            if (value is not { } v || double.IsNaN(v) || double.IsInfinity(v)) return fallback;
            if (v <= 0d) return 0;
            return v >= int.MaxValue ? int.MaxValue : (int)v;
        }
    }
}

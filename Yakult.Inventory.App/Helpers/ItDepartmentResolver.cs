using System;
using System.Collections.Generic;
using System.Linq;
using Yakult.Inventory.App.Models;

namespace Yakult.Inventory.App.Helpers
{
    /// <summary>
    /// Resolves the IT department from a department lookup list.
    ///
    /// Do NOT use a bare substring search for "IT": "Audit Department",
    /// "Credit & Collection Department", "Quality Control Section" and
    /// "Utility Control Section" all contain those two letters, and the
    /// alphabetical first match before "Information Technology" is
    /// "Audit Department". That silently routed the call-monitoring
    /// assignee dropdown to Audit supervisors.
    /// </summary>
    internal static class ItDepartmentResolver
    {
        /// <summary>
        /// Returns the best-matching IT department name, or <paramref name="fallback"/>
        /// when the list is null/empty or contains no recognizable IT department.
        /// </summary>
        public static string Resolve(IEnumerable<LookupItem> departments, string fallback = null)
        {
            if (departments == null)
                return fallback;

            LookupItem best = null;
            var bestScore = 0;

            foreach (var department in departments.Where(x => x != null && !string.IsNullOrWhiteSpace(x.Name)))
            {
                var name = department.Name.Trim();
                if (name.Length == 0)
                    continue;

                var score = Score(name.ToUpperInvariant());
                if (score > bestScore)
                {
                    bestScore = score;
                    best = department;
                }
            }

            return bestScore > 0 ? (best?.Name ?? string.Empty).Trim() : fallback;
        }

        private static int Score(string upperName)
        {
            if (upperName == "IT") return 100;
            if (upperName == "I.T.") return 95;
            if (upperName == "IT DEPARTMENT") return 90;
            if (upperName.Contains("INFORMATION") && upperName.Contains("TECH")) return 85;
            if (upperName.StartsWith("IT")) return 80;
            if (upperName.Contains(" I.T.")) return 70;
            if (upperName.Contains(" IT ")) return 60;
            if (upperName.EndsWith(" IT")) return 55;
            return 0;
        }
    }
}

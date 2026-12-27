using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace OtaStudio.Services
{
    public static class VersionIndexService
    {
        private static readonly Regex NumericVersion = new Regex(@"(?<!\d)(\d+(?:\.\d+){1,4})(?!\d)", RegexOptions.Compiled);

        public static int[] NumericSegments(string version)
        {
            var match = NumericVersion.Match(version ?? "");
            if (!match.Success) return new int[0];
            var segments = new List<int>();
            foreach (var part in match.Groups[1].Value.Split('.'))
            {
                int value;
                if (!int.TryParse(part, out value)) return new int[0];
                segments.Add(value);
            }
            return segments.ToArray();
        }

        public static List<OtaPackage> SortAndDeduplicate(IEnumerable<OtaPackage> packages)
        {
            return packages
                .Where(item => item != null && (!string.IsNullOrEmpty(item.Version) || !string.IsNullOrEmpty(item.OtaVersion)))
                .GroupBy(item => (string.IsNullOrEmpty(item.Version) ? item.OtaVersion : item.Version).ToUpperInvariant())
                .Select(group => group.OrderByDescending(item => item.Source == "official").ThenByDescending(item => item.Published).First())
                .OrderByDescending(item => NumericSegments(string.IsNullOrEmpty(item.Version) ? item.OtaVersion : item.Version), SegmentsComparer.Instance)
                .ThenByDescending(item => item.Published)
                .ThenByDescending(item => item.Version, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        public static List<OtaPackage> Match(IEnumerable<OtaPackage> packages, string query)
        {
            query = (query ?? "").Trim();
            if (string.IsNullOrEmpty(query)) return packages.ToList();
            if (Regex.IsMatch(query, @"^\d+(?:\.\d+)*$"))
            {
                var requested = query.Split('.').Select(part => int.Parse(part)).ToArray();
                return packages.Where(item =>
                {
                    var version = string.IsNullOrEmpty(item.Version) ? item.OtaVersion : item.Version;
                    var segments = NumericSegments(version);
                    if (segments.Length < requested.Length) return false;
                    if (requested.Length == 1)
                        return segments[0] == requested[0] && (segments.Length < 2 || segments[1] == 0);
                    for (int index = 0; index < requested.Length; index++)
                        if (segments[index] != requested[index]) return false;
                    return true;
                }).ToList();
            }
            return packages.Where(item =>
                (item.Version ?? "").IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0
                || (item.OtaVersion ?? "").IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
        }

        private class SegmentsComparer : IComparer<int[]>
        {
            public static readonly SegmentsComparer Instance = new SegmentsComparer();
            public int Compare(int[] left, int[] right)
            {
                int count = Math.Max(left.Length, right.Length);
                for (int index = 0; index < count; index++)
                {
                    int a = index < left.Length ? left[index] : 0;
                    int b = index < right.Length ? right[index] : 0;
                    int compared = a.CompareTo(b);
                    if (compared != 0) return compared;
                }
                return 0;
            }
        }
    }
}

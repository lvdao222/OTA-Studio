using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace OtaStudio.Services
{
    public class MobileModelEntry
    {
        public string Brand { get; set; } = "";
        public string Name { get; set; } = "";
        public string Family { get; set; } = "";
        public string Codename { get; set; } = "";
        public List<string> Aliases { get; set; } = new List<string>();
        public List<string> Codes { get; set; } = new List<string>();
        public string Locale { get; set; } = "";
        public string Market { get; set; } = "";
        public string Section { get; set; } = "";
        public string SourceFile { get; set; } = "";
    }

    public class ModelIndexDocument
    {
        public int Schema { get; set; }
        public string Source { get; set; } = "";
        public string SourceCommit { get; set; } = "";
        public string License { get; set; } = "";
        public List<MobileModelEntry> Entries { get; set; } = new List<MobileModelEntry>();
    }

    public class ModelIndexService
    {
        public ModelIndexDocument Document { get; private set; }
        public List<MobileModelEntry> Entries => Document.Entries;

        public ModelIndexService()
        {
            Document = LoadDocument();
            Document.Entries = Document.Entries.Where(entry => !IsWearable(entry)).ToList();
        }

        public bool ReloadFromCache()
        {
            try
            {
                var path = Path.Combine(AppConfig.DataDirectory, "model_index.json");
                if (!File.Exists(path)) return false;
                var document = Json.Serializer.Deserialize<ModelIndexDocument>(File.ReadAllText(path));
                if (document == null || document.Schema != 1 || document.Entries == null || document.Entries.Count == 0)
                    return false;
                Document = document;
                Document.Entries = Document.Entries.Where(entry => !IsWearable(entry)).ToList();
                return true;
            }
            catch { return false; }
        }

        private static ModelIndexDocument LoadDocument()
        {
            try
            {
                var path = Path.Combine(AppConfig.DataDirectory, "model_index.json");
                if (File.Exists(path))
                {
                    var document = Json.Serializer.Deserialize<ModelIndexDocument>(File.ReadAllText(path));
                    if (document != null && document.Schema == 1
                        && document.Entries != null && document.Entries.Count > 0) return document;
                }
            }
            catch { }
            return Json.Serializer.Deserialize<ModelIndexDocument>(EmbeddedResources.Read("model_index.json"));
        }

        private static bool IsWearable(MobileModelEntry entry)
        {
            var section = entry.Section ?? "";
            return section.IndexOf("Wearable", StringComparison.OrdinalIgnoreCase) >= 0
                || section.IndexOf("穿戴", StringComparison.OrdinalIgnoreCase) >= 0
                || section.IndexOf("Watch", StringComparison.OrdinalIgnoreCase) >= 0
                || section.IndexOf("Band", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        public List<MobileModelEntry> Search(string query, int limit = 60)
        {
            var needle = CatalogService.Normalize(query);
            if (string.IsNullOrEmpty(needle)) return new List<MobileModelEntry>();
            var leading = Regex.Match(query ?? "", @"^\s*(\d+)");
            var leadingNumber = leading.Success ? leading.Groups[1].Value : "";
            var chinese = (query ?? "").Any(character => character >= '\u3400' && character <= '\u9fff');
            var ranked = new List<Tuple<int, int, string, string, MobileModelEntry>>();
            foreach (var entry in Entries)
            {
                var name = CatalogService.Normalize(entry.Name);
                var aliases = entry.Aliases.Select(CatalogService.Normalize).ToList();
                var codes = entry.Codes.Select(CatalogService.Normalize).ToList();
                var score = 0;
                if (codes.Contains(needle)) score = 1200;
                else if (!needle.All(char.IsDigit) && codes.Any(code => code.StartsWith(needle))) score = 1050;
                else if (!needle.All(char.IsDigit) && codes.Any(code => code.Contains(needle))) score = 950;
                else if (name == needle) score = 1100;
                else if (aliases.Contains(needle)) score = 1000;
                else if (entry.Aliases.Any(alias => StartsWithQuery(alias, needle))) score = 880;
                else if (StartsWithQuery(entry.Name, needle)) score = 900;
                else if (CatalogService.ContainsModelQuery(entry.Name, needle, leadingNumber)) score = 800;
                else if (entry.Aliases.Any(alias => CatalogService.ContainsModelQuery(alias, needle, leadingNumber))) score = 720;
                if (score == 0) continue;
                if (chinese && entry.Locale == "zh-CN") score += 40;
                if (entry.Market == "CN") score += 10;
                ranked.Add(Tuple.Create(-score, name.Length, entry.Name.ToLowerInvariant(), entry.Brand, entry));
            }
            return ranked.OrderBy(item => item.Item1).ThenBy(item => item.Item2).ThenBy(item => item.Item3)
                .Select(item => item.Item5).Take(limit).ToList();
        }

        private static bool StartsWithQuery(string value, string needle)
        {
            if (Regex.IsMatch(needle, @"^\d")) return false;
            return CatalogService.Normalize(value).StartsWith(needle);
        }
    }
}

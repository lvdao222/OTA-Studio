using System;
using System.Collections.Generic;
using System.Linq;

namespace OtaStudio.Services
{
    public class LegacyVersionRecord
    {
        public string Model { get; set; } = "";
        public string Region { get; set; } = "";
        public string Device { get; set; } = "";
        public List<string> Versions { get; set; } = new List<string>();
    }

    public static class LegacyVersionService
    {
        private static List<LegacyVersionRecord> Records()
        {
            return Json.Serializer.Deserialize<List<LegacyVersionRecord>>(
                EmbeddedResources.Read("legacy_versions.json")) ?? new List<LegacyVersionRecord>();
        }

        public static List<OtaPackage> GetPackages(
            IEnumerable<string> models, string region, string brand, string device)
        {
            var wanted = new HashSet<string>(models ?? Enumerable.Empty<string>(), StringComparer.OrdinalIgnoreCase);
            var packages = new List<OtaPackage>();
            foreach (var record in Records().Where(item =>
                wanted.Contains(item.Model) && item.Region.Equals(region, StringComparison.OrdinalIgnoreCase)))
            {
                foreach (var version in record.Versions)
                {
                    packages.Add(new OtaPackage
                    {
                        Id = "legacy-index-" + record.Model + "-" + version,
                        Device = string.IsNullOrEmpty(device) ? record.Device : device,
                        Brand = brand,
                        Region = region.ToUpperInvariant(),
                        Model = record.Model,
                        Version = version,
                        Source = "version-index",
                        SourceLabel = "旧机型版本记录（官方链接已下架）",
                        FullConfirmed = false,
                        FullEvidence = "旧机型已移出当前官方 Component OTA 与公开完整包目录，仅保留版本号",
                        RetrievedAt = LinkResolver.NowSeconds()
                    });
                }
            }
            return packages;
        }

        public static List<string> GetKnownRegions(IEnumerable<string> models)
        {
            var wanted = new HashSet<string>(models ?? Enumerable.Empty<string>(), StringComparer.OrdinalIgnoreCase);
            return Records().Where(item => wanted.Contains(item.Model))
                .Select(item => item.Region.ToUpperInvariant())
                .Where(item => !string.IsNullOrEmpty(item))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(item => item, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
    }
}

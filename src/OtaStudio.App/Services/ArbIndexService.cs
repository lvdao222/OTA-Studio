using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;

namespace OtaStudio.Services
{
    public class ArbVersionRecord
    {
        public int? Arb { get; set; }
        public bool ArbDetected { get; set; } = true;
        public bool IsHardcoded { get; set; }
        public List<string> Regions { get; set; } = new List<string>();
        public Dictionary<string, string> Md5ByRegion { get; set; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        public string Md5 { get; set; } = "";
        public string PackageType { get; set; } = "";
        public bool IsIncremental { get; set; }
        public string OtaVersion { get; set; } = "";
        public string LastChecked { get; set; } = "";
    }

    public class ArbDeviceRecord
    {
        public string DeviceName { get; set; } = "";
        public Dictionary<string, ArbVersionRecord> Versions { get; set; } =
            new Dictionary<string, ArbVersionRecord>(StringComparer.OrdinalIgnoreCase);
    }

    public class ArbLookupResult
    {
        public bool Found { get; set; }
        public bool RegionUnavailable { get; set; }
        public string MatchedVersion { get; set; } = "";
        public ArbVersionRecord Record { get; set; }
        public string Error { get; set; } = "";
    }

    public class ArbSnapshot
    {
        public Dictionary<string, ArbDeviceRecord> Devices { get; set; } =
            new Dictionary<string, ArbDeviceRecord>(StringComparer.OrdinalIgnoreCase);
    }

    public class ArbIndexService
    {
        private const string DatabaseUrl = "https://oparb.pages.dev/database.json";
        private static readonly TimeSpan CacheAge = TimeSpan.FromHours(6);
        private readonly string cachePath = Path.Combine(AppConfig.DataDirectory, "oparb-database.json");
        private ArbSnapshot snapshot;
        private Task<ArbSnapshot> loadingTask;
        private readonly object sync = new object();

        public async Task<ArbLookupResult> LookupAsync(string model, string version, string region, string md5)
        {
            ArbSnapshot current;
            try { current = await EnsureLoadedAsync().ConfigureAwait(false); }
            catch (Exception error) { return new ArbLookupResult { Error = error.Message }; }
            if (current == null || current.Devices.Count == 0) return new ArbLookupResult();
            ArbDeviceRecord device;
            if (string.IsNullOrEmpty(model) || !current.Devices.TryGetValue(model, out device))
                return new ArbLookupResult();
            var matchedKey = FindVersionKey(device, model, version);
            ArbVersionRecord record = null;
            if (!string.IsNullOrEmpty(matchedKey)) record = device.Versions[matchedKey];
            if (record == null && !string.IsNullOrEmpty(md5))
            {
                var md5Matches = device.Versions.Where(pair => string.Equals(Md5ForRegion(pair.Value, region), md5,
                    StringComparison.OrdinalIgnoreCase)).ToList();
                if (md5Matches.Count == 1)
                {
                    matchedKey = md5Matches[0].Key;
                    record = md5Matches[0].Value;
                }
            }
            if (record == null) return new ArbLookupResult();
            if (record.Regions.Count > 0 && !record.Regions.Any(item => item.Equals(region, StringComparison.OrdinalIgnoreCase)))
                return new ArbLookupResult { RegionUnavailable = true, MatchedVersion = matchedKey };
            return new ArbLookupResult { Found = true, MatchedVersion = matchedKey, Record = record };
        }

        public async Task<List<OtaPackage>> GetVersionPackagesAsync(
            string model, string region, string brand, string device)
        {
            var packages = new List<OtaPackage>();
            try
            {
                var current = await EnsureLoadedAsync().ConfigureAwait(false);
                ArbDeviceRecord record;
                if (current == null || string.IsNullOrEmpty(model)
                    || !current.Devices.TryGetValue(model, out record)) return packages;
                foreach (var pair in record.Versions)
                {
                    var version = pair.Value;
                    if (version.Regions.Count > 0
                        && !version.Regions.Any(item => item.Equals(region, StringComparison.OrdinalIgnoreCase)))
                        continue;
                    packages.Add(new OtaPackage
                    {
                        Id = "arb-index-" + model + "-" + pair.Key,
                        Device = string.IsNullOrEmpty(device) ? record.DeviceName : device,
                        Brand = string.IsNullOrEmpty(brand) ? BrandFromModel(model) : brand,
                        Region = region,
                        Model = model,
                        Version = pair.Key,
                        OtaVersion = version.OtaVersion,
                        Md5 = Md5ForRegion(version, region),
                        Source = "version-index",
                        SourceLabel = "ARB 索引（仅版本记录 · 官方链接已下架）",
                        FullConfirmed = false,
                        FullEvidence = "旧机型已移出官方 Component OTA 与公开完整包目录，仅保留精确版本记录",
                        RetrievedAt = LinkResolver.NowSeconds()
                    });
                }
            }
            catch { }
            return packages;
        }

        public List<string> GetKnownRegions(IEnumerable<string> models)
        {
            var regions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                lock (sync)
                {
                    if (snapshot == null && File.Exists(cachePath))
                    {
                        try { snapshot = Parse(File.ReadAllText(cachePath)); }
                        catch { }
                    }
                    if (snapshot == null) return new List<string>();
                    foreach (var model in models ?? Enumerable.Empty<string>())
                    {
                        ArbDeviceRecord device;
                        if (!snapshot.Devices.TryGetValue(model, out device)) continue;
                        foreach (var record in device.Versions.Values)
                            foreach (var region in record.Regions)
                                if (!string.IsNullOrWhiteSpace(region)) regions.Add(region.ToUpperInvariant());
                    }
                }
            }
            catch { }
            return regions.OrderBy(item => item, StringComparer.OrdinalIgnoreCase).ToList();
        }

        private static string BrandFromModel(string model)
        {
            var value = (model ?? "").ToUpperInvariant();
            return value.StartsWith("RMX") ? "realme" : value.StartsWith("CPH") || value.StartsWith("LE")
                || value.StartsWith("MT") || value.StartsWith("PH") || value.StartsWith("NE")
                || value.StartsWith("PYB") || value.StartsWith("PLK")
                ? "OnePlus" : "OPPO";
        }

        public void Invalidate()
        {
            lock (sync)
            {
                snapshot = null;
                loadingTask = null;
            }
        }

        private Task<ArbSnapshot> EnsureLoadedAsync()
        {
            lock (sync)
            {
                if (snapshot != null) return Task.FromResult(snapshot);
                if (loadingTask == null) loadingTask = LoadAsync();
                return loadingTask;
            }
        }

        private async Task<ArbSnapshot> LoadAsync()
        {
            if (File.Exists(cachePath) && DateTime.UtcNow - File.GetLastWriteTimeUtc(cachePath) < CacheAge)
            {
                try { snapshot = Parse(File.ReadAllText(cachePath)); return snapshot; }
                catch { }
            }
            try
            {
                using (var client = new HttpClient { Timeout = TimeSpan.FromSeconds(25) })
                {
                    client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "OTA-Studio/0.3 ARB index");
                    var text = await client.GetStringAsync(DatabaseUrl).ConfigureAwait(false);
                    var temp = cachePath + ".tmp";
                    File.WriteAllText(temp, text);
                    if (File.Exists(cachePath)) File.Delete(cachePath);
                    File.Move(temp, cachePath);
                    snapshot = Parse(text);
                    return snapshot;
                }
            }
            catch
            {
                if (File.Exists(cachePath))
                {
                    try { snapshot = Parse(File.ReadAllText(cachePath)); return snapshot; }
                    catch { }
                }
                throw;
            }
        }

        private static ArbSnapshot Parse(string text)
        {
            var root = Json.Serializer.DeserializeObject(text) as Dictionary<string, object>;
            var result = new ArbSnapshot();
            if (root == null) return result;
            foreach (var modelPair in root)
            {
                var rawDevice = modelPair.Value as Dictionary<string, object>;
                if (rawDevice == null) continue;
                var device = new ArbDeviceRecord { DeviceName = StringValue(rawDevice, "device_name") };
                var versions = rawDevice.ContainsKey("versions") ? rawDevice["versions"] as Dictionary<string, object> : null;
                if (versions != null)
                {
                    foreach (var versionPair in versions)
                    {
                        var raw = versionPair.Value as Dictionary<string, object>;
                        if (raw == null) continue;
                        var record = new ArbVersionRecord
                        {
                            Arb = NullableInt(raw, "arb"),
                            ArbDetected = BoolValue(raw, "arb_detected", true),
                            IsHardcoded = BoolValue(raw, "is_hardcoded", false),
                            Md5 = StringValue(raw, "md5"),
                            PackageType = StringValue(raw, "package_type"),
                            IsIncremental = BoolValue(raw, "is_incremental", false),
                            OtaVersion = StringValue(raw, "ota_version"),
                            LastChecked = StringValue(raw, "last_checked")
                        };
                        var regions = raw.ContainsKey("regions") ? raw["regions"] as object[] : null;
                        if (regions != null)
                            foreach (var item in regions)
                                if (item != null) record.Regions.Add(Convert.ToString(item, CultureInfo.InvariantCulture));
                        var md5ByRegion = raw.ContainsKey("md5_by_region")
                            ? raw["md5_by_region"] as Dictionary<string, object> : null;
                        if (md5ByRegion != null)
                            foreach (var item in md5ByRegion)
                                record.Md5ByRegion[item.Key] = Convert.ToString(item.Value, CultureInfo.InvariantCulture);
                        device.Versions[versionPair.Key] = record;
                    }
                }
                result.Devices[modelPair.Key] = device;
            }
            return result;
        }

        private static string FindVersionKey(ArbDeviceRecord device, string model, string version)
        {
            if (string.IsNullOrEmpty(version)) return null;
            var wanted = version.Trim().ToUpperInvariant();
            var exact = device.Versions.Keys.FirstOrDefault(key => key.ToUpperInvariant() == wanted);
            if (exact != null) return exact;
            var wantedTail = VersionTail(version, model).ToUpperInvariant();
            return device.Versions.Keys.FirstOrDefault(key =>
                VersionTail(key, model).Equals(wantedTail, StringComparison.OrdinalIgnoreCase));
        }

        private static string VersionTail(string value, string model)
        {
            value = (value ?? "").Trim();
            var prefix = (model ?? "").Trim() + "_";
            return value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? value.Substring(prefix.Length) : value;
        }

        private static string Md5ForRegion(ArbVersionRecord record, string region)
        {
            string value;
            return record.Md5ByRegion.TryGetValue(region ?? "", out value) ? value : record.Md5;
        }

        private static string StringValue(Dictionary<string, object> data, string key)
        {
            object value;
            return data.TryGetValue(key, out value) && value != null ? Convert.ToString(value, CultureInfo.InvariantCulture) : "";
        }

        private static int? NullableInt(Dictionary<string, object> data, string key)
        {
            object value;
            if (!data.TryGetValue(key, out value) || value == null) return null;
            int parsed;
            return int.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), out parsed) ? parsed : (int?)null;
        }

        private static bool BoolValue(Dictionary<string, object> data, string key, bool fallback)
        {
            object value;
            if (!data.TryGetValue(key, out value) || value == null) return fallback;
            bool parsed;
            return value is bool ? (bool)value : bool.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), out parsed) ? parsed : fallback;
        }
    }
}

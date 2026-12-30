using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Net.Http.Headers;

namespace OtaStudio.Services
{
    public class OosDownloaderService
    {
        private const string DefaultBaseUrl = "https://oosdownloader-gui.fly.dev";
        private static readonly TimeSpan DeviceCacheAge = TimeSpan.FromHours(6);
        private readonly string baseUrl;
        private readonly HttpClient client;
        private readonly object sync = new object();
        private object[] devices;
        private DateTime devicesLoadedUtc;

        public OosDownloaderService(string baseUrl = DefaultBaseUrl)
        {
            this.baseUrl = (baseUrl ?? DefaultBaseUrl).TrimEnd('/');
            client = new HttpClient { Timeout = TimeSpan.FromSeconds(35) };
            client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "OTA-Studio/0.3 (+desktop OTA metadata client)");
            client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        }

        public List<OtaPackage> GetLatestPackages(
            string brand, string device, string model, string product, string region)
        {
            var result = new List<OtaPackage>();
            region = (region ?? "").ToUpperInvariant();
            var configurations = FindConfigurations(brand, model, product, region)
                .GroupBy(item => item.Name + "|" + item.ProductModel + "|" + item.Region + "|" + item.Letter + "|" + item.Mode,
                    StringComparer.OrdinalIgnoreCase)
                .Select(group => group.OrderByDescending(item => item.Android).First())
                .ToList();
            foreach (var configuration in configurations)
            {
                try
                {
                    var package = QueryLatest(configuration, brand, device);
                    if (package != null) result.Add(package);
                }
                catch
                {
                }
            }
            return result
                .GroupBy(item => item.Version, StringComparer.OrdinalIgnoreCase)
                .Select(group => group.OrderByDescending(item => item.Source == "oosdownloader").First())
                .ToList();
        }

        private List<OosConfiguration> FindConfigurations(
            string brand, string model, string product, string region)
        {
            var result = new List<OosConfiguration>();
            var expectedModels = new HashSet<string>(
                new[] { model, product }.Where(item => !string.IsNullOrWhiteSpace(item)),
                StringComparer.OrdinalIgnoreCase);
            foreach (var rawDevice in LoadDevices().OfType<Dictionary<string, object>>())
            {
                var deviceBrand = StringValue(rawDevice, "brand");
                if (!string.IsNullOrEmpty(deviceBrand)
                    && !string.Equals(deviceBrand, brand, StringComparison.OrdinalIgnoreCase)) continue;
                var name = StringValue(rawDevice, "name");
                var groups = rawDevice.ContainsKey("firmwareGroups")
                    ? rawDevice["firmwareGroups"] as Dictionary<string, object> : null;
                if (string.IsNullOrEmpty(name) || groups == null) continue;
                foreach (var group in groups)
                {
                    var android = AndroidNumber(group.Key);
                    if (android == 0 && !string.IsNullOrWhiteSpace(group.Key)) android = 1;
                    var variants = group.Value as object[];
                    if (variants == null) continue;
                    foreach (var rawVariant in variants.OfType<Dictionary<string, object>>())
                    {
                        var productModel = StringValue(rawVariant, "productModel");
                        var displayRegion = StringValue(rawVariant, "displayName").ToUpperInvariant();
                        if (!expectedModels.Contains(productModel)
                            || !string.Equals(displayRegion, region, StringComparison.OrdinalIgnoreCase)) continue;
                        result.Add(new OosConfiguration
                        {
                            Name = name,
                            Brand = string.IsNullOrEmpty(deviceBrand) ? brand : deviceBrand,
                            ProductModel = productModel,
                            Region = displayRegion,
                            Android = android,
                            Letter = StringValue(rawVariant, "versionLetter"),
                            Mode = StringValue(rawVariant, "reqMode")
                        });
                    }
                }
            }
            return result;
        }

        private OtaPackage QueryLatest(OosConfiguration configuration, string brand, string requestedDevice)
        {
            var devicePath = Uri.EscapeDataString(configuration.Name)
                + "/" + Uri.EscapeDataString(configuration.Region);
            var letter = Uri.EscapeDataString(string.IsNullOrEmpty(configuration.Letter) ? "A" : configuration.Letter);
            var mode = Uri.EscapeDataString(string.IsNullOrEmpty(configuration.Mode) ? "manual" : configuration.Mode);
            var directUrl = baseUrl + "/api/ota/query/" + devicePath + "/" + letter + "?mode=" + mode;
            Dictionary<string, object> root = null;
            try
            {
                root = Json.Serializer.DeserializeObject(client.GetStringAsync(directUrl).GetAwaiter().GetResult())
                    as Dictionary<string, object>;
            }
            catch
            {
            }
            if (root != null && StringValue(root, "source").IndexOf("ota_protocol", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                var direct = PackageFromResponse(root, configuration, brand, requestedDevice);
                if (direct != null) return direct;
            }
            var fallbackUrl = baseUrl + "/api/ota/best/" + devicePath + "?letter="
                + letter + "&mode=" + mode;
            root = Json.Serializer.DeserializeObject(client.GetStringAsync(fallbackUrl).GetAwaiter().GetResult())
                as Dictionary<string, object>;
            return root == null ? null : PackageFromResponse(root, configuration, brand, requestedDevice);
        }

        private static OtaPackage PackageFromResponse(
            Dictionary<string, object> root, OosConfiguration configuration, string brand, string requestedDevice)
        {
            if (root == null) return null;
            var components = root.ContainsKey("components") ? root["components"] as object[] : null;
            var component = components == null ? null : components.OfType<Dictionary<string, object>>().FirstOrDefault();
            var packet = component != null && component.ContainsKey("componentPackets")
                ? component["componentPackets"] as Dictionary<string, object> : component;
            var source = StringValue(root, "source");
            var version = FirstNonEmpty(
                StringValue(root, "versionName"), StringValue(root, "realVersionName"),
                StringValue(root, "version_number"), packet == null ? "" : StringValue(packet, "componentVersion"));
            var otaVersion = FirstNonEmpty(
                StringValue(root, "realOtaVersion"), StringValue(root, "otaVersion"),
                StringValue(root, "version_number"));
            var sourceUrl = FirstNonEmpty(
                packet == null ? "" : StringValue(packet, "manualUrl"),
                packet == null ? "" : StringValue(packet, "url"),
                StringValue(root, "download_url"));
            sourceUrl = sourceUrl.Replace(" ", "").Replace("\r", "").Replace("\n", "");
            Uri uri;
            if (string.IsNullOrEmpty(version) || string.IsNullOrEmpty(sourceUrl)
                || !Uri.TryCreate(sourceUrl, UriKind.Absolute, out uri)
                || !UrlSafety.IsOfficialHost(uri.Host)) return null;
            var oxygenFallback = source.IndexOf("oxygen_updater", StringComparison.OrdinalIgnoreCase) >= 0;
            var description = root.ContainsKey("changelog")
                ? root["changelog"] as Dictionary<string, object> : null;
            return new OtaPackage
            {
                Id = "oos-" + configuration.ProductModel + "-" + configuration.Region + "-" + version,
                Device = string.IsNullOrEmpty(requestedDevice) ? configuration.Name : requestedDevice,
                Brand = string.IsNullOrEmpty(brand) ? configuration.Brand : brand,
                Region = configuration.Region,
                Model = configuration.ProductModel,
                Version = version,
                OtaVersion = string.IsNullOrEmpty(otaVersion) ? version : otaVersion,
                SourceUrl = sourceUrl,
                Size = packet == null ? LongValue(root, "download_size", 0) : LongValue(packet, "size", 0),
                Md5 = FirstNonEmpty(packet == null ? "" : StringValue(packet, "md5"),
                    StringValue(root, "md5sum"), StringValue(root, "md5")).ToLowerInvariant(),
                SecurityPatch = StringValue(root, "securityPatch"),
                Published = LongValue(root, "publishedTime", 0),
                ChangelogUrl = description == null ? "" : FirstNonEmpty(
                    StringValue(description, "panelUrl"), StringValue(description, "url")),
                Source = oxygenFallback ? "oxygenupdater" : "oosdownloader",
                SourceLabel = oxygenFallback
                    ? "OxygenUpdater 完整包记录（经 OOS Downloader）"
                    : "OOS Downloader · OTA 协议查询",
                FullConfirmed = true,
                FullEvidence = oxygenFallback
                    ? "OxygenUpdater 收录的完整 OTA 包记录；下载链接仍可能已过期或下架"
                    : "OOS Downloader 按对应 Android 版本与尝鲜渠道查询返回的完整 OTA 元数据",
                RetrievedAt = LinkResolver.NowSeconds()
            };
        }

        private object[] LoadDevices()
        {
            lock (sync)
            {
                if (devices != null && DateTime.UtcNow - devicesLoadedUtc < DeviceCacheAge) return devices;
                var text = client.GetStringAsync(baseUrl + "/api/ota/devices").GetAwaiter().GetResult();
                devices = Json.Serializer.DeserializeObject(text) as object[];
                if (devices == null || devices.Length == 0) throw new ServiceException("OOS Downloader 机型索引为空");
                devicesLoadedUtc = DateTime.UtcNow;
                return devices;
            }
        }

        private class OosConfiguration
        {
            public string Name { get; set; } = "";
            public string Brand { get; set; } = "";
            public string ProductModel { get; set; } = "";
            public string Region { get; set; } = "";
            public string Letter { get; set; } = "";
            public string Mode { get; set; } = "";
            public int Android { get; set; }
        }

        private static int AndroidNumber(string groupName)
        {
            var digits = new string((groupName ?? "").Where(char.IsDigit).ToArray());
            int value;
            return int.TryParse(digits, out value) ? value : 0;
        }

        private static string StringValue(Dictionary<string, object> data, string key)
        {
            object value;
            return data != null && data.TryGetValue(key, out value) && value != null
                ? Convert.ToString(value, CultureInfo.InvariantCulture) : "";
        }

        private static long LongValue(Dictionary<string, object> data, string key, long fallback)
        {
            long value;
            return long.TryParse(StringValue(data, key), NumberStyles.Any, CultureInfo.InvariantCulture, out value)
                ? value : fallback;
        }

        private static string FirstNonEmpty(params string[] values)
        {
            return values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value)) ?? "";
        }
    }
}

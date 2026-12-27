using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;

namespace OtaStudio.Services
{
    public class RegionInfo
    {
        public string Nv { get; set; } = "";
        public string Server { get; set; } = "";
    }

    public class ServerInfo
    {
        public string Url { get; set; } = "";
        public string PubKey { get; set; } = "";
        public string Negotiation { get; set; } = "";
        public string Carrier { get; set; } = "";
    }

    public static class EmbeddedResources
    {
        public static string Read(string suffix)
        {
            var assembly = Assembly.GetExecutingAssembly();
            var name = assembly.GetManifestResourceNames()
                .FirstOrDefault(item => item.EndsWith(suffix, StringComparison.OrdinalIgnoreCase));
            if (name == null) throw new InvalidOperationException("缺少内置资源：" + suffix);
            using (var stream = assembly.GetManifestResourceStream(name))
            using (var reader = new StreamReader(stream, Encoding.UTF8))
                return reader.ReadToEnd();
        }

        public static IEnumerable<string> CatalogFiles()
        {
            return Assembly.GetExecutingAssembly().GetManifestResourceNames()
                .Where(item => item.IndexOf(".Resources.catalog.", StringComparison.OrdinalIgnoreCase) >= 0
                    && item.EndsWith(".json", StringComparison.OrdinalIgnoreCase));
        }
    }

    public class CatalogService
    {
        public Dictionary<string, ServerInfo> Servers { get; } = new Dictionary<string, ServerInfo>(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, RegionInfo> Regions { get; } = new Dictionary<string, RegionInfo>(StringComparer.OrdinalIgnoreCase);
        public List<DeviceVariant> Variants { get; } = new List<DeviceVariant>();

        public CatalogService()
        {
            LoadServers();
            LoadVariants();
        }

        private void LoadServers()
        {
            var root = Json.Serializer.DeserializeObject(EmbeddedResources.Read("servers.json")) as Dictionary<string, object>;
            if (root == null) return;
            var servers = root["servers"] as Dictionary<string, object>;
            if (servers != null)
            {
                foreach (var pair in servers)
                {
                    var value = pair.Value as Dictionary<string, object>;
                    if (value == null) continue;
                    Servers[pair.Key] = new ServerInfo
                    {
                        Url = Str(value, "url"),
                        PubKey = Str(value, "pubkey"),
                        Negotiation = Str(value, "negotiation"),
                        Carrier = Str(value, "carrier")
                    };
                }
            }
            var regions = root["regions"] as Dictionary<string, object>;
            if (regions != null)
            {
                foreach (var pair in regions)
                {
                    var value = pair.Value as Dictionary<string, object>;
                    if (value == null) continue;
                    Regions[pair.Key] = new RegionInfo { Nv = Str(value, "nv"), Server = Str(value, "server") };
                }
            }
        }

        private void LoadVariants()
        {
            foreach (var resource in EmbeddedResources.CatalogFiles())
            {
                var brand = resource.IndexOf("oneplus", StringComparison.OrdinalIgnoreCase) >= 0
                    ? "OnePlus"
                    : resource.IndexOf("realme", StringComparison.OrdinalIgnoreCase) >= 0 ? "realme" : "OPPO";
                var documents = Json.Serializer.DeserializeObject(EmbeddedResources.Read(resource)) as object[];
                if (documents == null) continue;
                foreach (var rawDocument in documents)
                {
                    var document = rawDocument as Dictionary<string, object>;
                    if (document == null) continue;
                    var device = Str(document, "name");
                    var baseVariants = AsObjectArray(document.ContainsKey("variants") ? document["variants"] : null);
                    var groups = document.ContainsKey("firmwareGroups") ? document["firmwareGroups"] as Dictionary<string, object> : null;
                    if (groups == null) continue;
                    foreach (var group in groups)
                    {
                        IEnumerable<Dictionary<string, object>> items;
                        var letter = "";
                        var reqMode = "";
                        if (group.Value is string)
                        {
                            items = baseVariants;
                            letter = (string)group.Value;
                        }
                        else if (group.Value is Dictionary<string, object>)
                        {
                            items = baseVariants;
                            var spec = (Dictionary<string, object>)group.Value;
                            if (spec.ContainsKey("versionLetter")) letter = Str(spec, "versionLetter");
                            if (spec.ContainsKey("reqMode")) reqMode = Str(spec, "reqMode");
                        }
                        else if (group.Value is object[])
                        {
                            items = AsObjectArray(group.Value);
                        }
                        else
                        {
                            continue;
                        }
                        foreach (var item in items)
                        {
                            var region = Str(item, "displayName");
                            if (string.IsNullOrEmpty(region)) region = Str(item, "region");
                            var model = Str(item, "productModel");
                            if (string.IsNullOrEmpty(model)) model = Str(item, "model");
                            if (string.IsNullOrEmpty(region) || string.IsNullOrEmpty(model)) continue;
                            region = region.ToUpperInvariant();
                            if (region == "GL" || region == "GLOBAL") region = "GLO";
                            if (region == "EEA") region = "EU";
                            RegionInfo regionInfo;
                            if (!Regions.TryGetValue(region, out regionInfo)) regionInfo = new RegionInfo { Nv = "", Server = "EU" };
                            var variantLetter = string.IsNullOrEmpty(letter) ? Str(item, "versionLetter") : letter;
                            if (string.IsNullOrEmpty(variantLetter)) variantLetter = "A";
                            var itemMode = string.IsNullOrEmpty(reqMode) ? Str(item, "reqMode") : reqMode;
                            if (string.IsNullOrEmpty(itemMode)) itemMode = "manual";
                            var product = Str(item, "productName");
                            if (string.IsNullOrEmpty(product)) product = model;
                            var androidMatch = Regex.Match(group.Key, @"\d+");
                            var android = androidMatch.Success ? int.Parse(androidMatch.Value) : 16;
                            var nv = regionInfo.Nv;
                            Variants.Add(new DeviceVariant
                            {
                                Device = device,
                                Brand = brand,
                                Region = region,
                                Group = group.Key,
                                Model = model,
                                Product = product,
                                Letter = variantLetter,
                                ReqMode = itemMode,
                                Android = android,
                                Server = regionInfo.Server,
                                Nv = nv,
                                BaseVersion = model + nv + "_11." + variantLetter + ".01_0001_100001010000"
                            });
                        }
                    }
                }
            }
        }

        public static string Normalize(string value)
        {
            if (string.IsNullOrEmpty(value)) return "";
            var builder = new StringBuilder();
            foreach (var character in value.ToLowerInvariant())
                if (char.IsLetterOrDigit(character)) builder.Append(character);
            return builder.ToString();
        }

        public static bool ContainsModelQuery(string value, string needle, string leadingNumber = "")
        {
            if (string.IsNullOrEmpty(needle)) return false;
            var lower = (value ?? "").ToLowerInvariant();
            if (!string.IsNullOrEmpty(leadingNumber))
            {
                if (needle.All(char.IsDigit))
                {
                    if (!Regex.IsMatch(lower, $@"(?<![a-z0-9]){Regex.Escape(leadingNumber)}(?![a-z0-9])")) return false;
                }
                else if (!Regex.IsMatch(lower, $@"(?<![a-z0-9]){Regex.Escape(leadingNumber)}"))
                {
                    return false;
                }
            }
            return Normalize(value).Contains(needle);
        }

        public List<DeviceVariant> Search(string query)
        {
            var needle = Normalize(query);
            if (string.IsNullOrEmpty(needle)) return new List<DeviceVariant>();
            var leading = Regex.Match(query ?? "", @"^\s*(\d+)");
            var leadingNumber = leading.Success ? leading.Groups[1].Value : "";
            var exact = Variants.Where(item =>
                Normalize(item.Model) == needle || Normalize(item.Product) == needle || Normalize(item.Device) == needle).ToList();
            return exact.Count > 0
                ? exact
                : Variants.Where(item => ContainsModelQuery(item.Device, needle, leadingNumber)).ToList();
        }

        public List<DeviceVariant> VariantsForCodes(IEnumerable<string> codes)
        {
            var wanted = new HashSet<string>(codes.Select(Normalize));
            return Variants.Where(item => wanted.Contains(Normalize(item.Model)) || wanted.Contains(Normalize(item.Product))).ToList();
        }

        private static string Str(Dictionary<string, object> dictionary, string key)
        {
            object value;
            return dictionary.TryGetValue(key, out value) && value != null ? Convert.ToString(value, CultureInfo.InvariantCulture) : "";
        }

        private static IEnumerable<Dictionary<string, object>> AsObjectArray(object raw)
        {
            var array = raw as object[];
            if (array == null) yield break;
            foreach (var item in array)
            {
                var dictionary = item as Dictionary<string, object>;
                if (dictionary != null) yield return dictionary;
            }
        }
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace OtaStudio.Services
{
    public class ServiceException : Exception
    {
        public ServiceException(string message) : base(message) { }
        public ServiceException(string message, Exception inner) : base(message, inner) { }
    }

    public static class UrlSafety
    {
        private static readonly string[] Domains =
        {
            "allawntech.com", "allawnos.com", "allawnofs.com", "allawnfs.com",
            "allawn.com", "oppo.com", "oneplus.com", "realme.com"
        };

        public static bool IsOfficialHost(string host)
        {
            host = (host ?? "").ToLowerInvariant().TrimEnd('.');
            return Domains.Any(domain => host == domain || host.EndsWith("." + domain));
        }

        public static string RedactUrl(string url)
        {
            Uri uri;
            if (!Uri.TryCreate(url, UriKind.Absolute, out uri)) return "<链接已隐藏>";
            return uri.Scheme + "://" + uri.Host + (uri.IsDefaultPort ? "" : ":" + uri.Port) + uri.AbsolutePath;
        }

        public static string RedactText(string text)
        {
            if (string.IsNullOrEmpty(text)) return "";
            return Regex.Replace(text, @"https?://[^\s]+", match => RedactUrl(match.Value));
        }
    }

    public class LinkResolver
    {
        public ResolvedLink Resolve(string sourceUrl)
        {
            Uri source;
            if (!Uri.TryCreate(sourceUrl, UriKind.Absolute, out source) || !UrlSafety.IsOfficialHost(source.Host))
                throw new ServiceException("下载地址不属于受信任的官方 OTA 域名");
            try
            {
                using (var handler = new HttpClientHandler { AllowAutoRedirect = true })
                using (var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(25) })
                {
                    client.DefaultRequestHeaders.TryAddWithoutValidation("userId", "oplus-ota|16002018");
                    client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "okhttp/3.12.12");
                    client.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "*/*");
                    using (var request = new HttpRequestMessage(HttpMethod.Get, source))
                    {
                        request.Headers.Range = new RangeHeaderValue(0, 0);
                        using (var response = client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead).GetAwaiter().GetResult())
                        {
                            if (response.StatusCode != HttpStatusCode.OK && response.StatusCode != HttpStatusCode.PartialContent)
                                throw new ServiceException("官方链接验证返回 HTTP " + (int)response.StatusCode);
                            var contentType = response.Content.Headers.ContentType == null ? "" : response.Content.Headers.ContentType.MediaType.ToLowerInvariant();
                            if (contentType.Contains("json") || contentType.Contains("html"))
                                throw new ServiceException("官方链接返回了页面或错误信息，链接可能已经过期");
                            var finalUrl = response.RequestMessage.RequestUri;
                            if (!UrlSafety.IsOfficialHost(finalUrl.Host))
                                throw new ServiceException("官方链接重定向到了非官方域名");
                            long size = 0;
                            var range = response.Content.Headers.ContentRange;
                            if (range != null && range.Length.HasValue) size = range.Length.Value;
                            else if (response.Content.Headers.ContentLength.HasValue) size = response.Content.Headers.ContentLength.Value;
                            return new ResolvedLink
                            {
                                Url = sourceUrl,
                                FinalUrl = finalUrl.AbsoluteUri,
                                Size = size,
                                ContentType = contentType,
                                ExpiresAt = ExpiryFromUrl(finalUrl.AbsoluteUri) ?? ExpiryFromUrl(sourceUrl),
                                CheckedAt = NowSeconds()
                            };
                        }
                    }
                }
            }
            catch (ServiceException) { throw; }
            catch (Exception error) { throw new ServiceException("无法验证官方链接：" + UrlSafety.RedactText(error.Message), error); }
        }

        public static long? ExpiryFromUrl(string url)
        {
            Uri uri;
            if (!Uri.TryCreate(url, UriKind.Absolute, out uri) || string.IsNullOrEmpty(uri.Query)) return null;
            var pairs = uri.Query.TrimStart('?').Split('&').Select(item => item.Split(new[] { '=' }, 2))
                .Where(item => item.Length == 2).GroupBy(item => Uri.UnescapeDataString(item[0])).ToDictionary(g => g.Key, g => Uri.UnescapeDataString(g.First()[1]));
            foreach (var key in new[] { "expires", "expire", "Expires", "Expire", "x-oss-expires", "deadline" })
            {
                string value;
                long stamp;
                if (pairs.TryGetValue(key, out value) && long.TryParse(value, out stamp))
                    return stamp > 10000000000L ? stamp / 1000 : stamp;
            }
            return null;
        }

        public static long NowSeconds() => DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    }

    public class OfficialOtaService
    {
        private readonly CatalogService catalog;

        public OfficialOtaService(CatalogService catalog) { this.catalog = catalog; }

        public OtaPackage QueryLatest(DeviceVariant variant)
        {
            ServerInfo server;
            if (!catalog.Servers.TryGetValue(variant.Server, out server))
                throw new ServiceException("缺少地区服务器配置：" + variant.Server);
            try { return QueryServer(variant, server); }
            catch (ServiceException) { throw; }
            catch (Exception error) { throw new ServiceException("官方接口响应异常：" + error.Message, error); }
        }

        private OtaPackage QueryServer(DeviceVariant variant, ServerInfo server)
        {
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var prefix = string.Join("_", variant.BaseVersion.Split('_').Take(2).ToArray());
            var language = variant.Server == "CN" ? "zh-CN" : "en-EN";
            var androidText = variant.Android >= 17 ? "Android " + variant.Android : "Android" + variant.Android + ".0";
            var colorText = variant.Android >= 17 ? "ColorOS " + variant.Android + ".0" : "ColorOS" + variant.Android;
            var deviceId = Sha256Hex("0");
            var fields = new Dictionary<string, object>
            {
                {"language",language},{"romVersion",prefix},{"otaVersion",variant.BaseVersion},
                {"androidVersion",androidText},{"colorOSVersion",colorText},{"model",variant.Product},
                {"uRegion",variant.Server},{"trackRegion",variant.Server},{"imei",new string('0',15)},
                {"imei1",new string('0',15)},{"deviceId",deviceId}
            };
            var body = new Dictionary<string, object>(fields)
            {
                {"productName",variant.Product},{"operator","unknown"},{"mode","0"},
                {"registrationId","unknown"},{"version","3"},{"type","1"},{"otaPrefix",prefix},
                {"isRealme","0"},{"time",now.ToString(CultureInfo.InvariantCulture)},{"canCheckSelf","0"},
                {"gray","0"},{"reqMode",variant.ReqMode}
            };
            var key = RandomBytes(32);
            var iv = RandomBytes(16);
            var cipherBytes = AesCtr(Encoding.UTF8.GetBytes(Json.Serializer.Serialize(body)), key, iv);
            var protectedKey = ProtectKey(Convert.ToBase64String(key), server.PubKey);
            var protectedJson = Json.Serializer.Serialize(new Dictionary<string, object>
            {
                {"SCENE_1",new Dictionary<string, object>
                    {
                        {"protectedKey",protectedKey},{"version",(now + 86400000L).ToString(CultureInfo.InvariantCulture)},
                        {"negotiationVersion",server.Negotiation}
                    }}
            });
            var requestParams = Json.Serializer.Serialize(new Dictionary<string, object>
            {
                {"cipher",Convert.ToBase64String(cipherBytes)},{"iv",Convert.ToBase64String(iv)}
            });
            var payload = Json.Serializer.Serialize(new Dictionary<string, object> { { "params", requestParams } });
            using (var client = new HttpClient { Timeout = TimeSpan.FromSeconds(30) })
            using (var request = new HttpRequestMessage(HttpMethod.Post, server.Url))
            {
                foreach (var pair in fields)
                    request.Headers.TryAddWithoutValidation(pair.Key, Convert.ToString(pair.Value, CultureInfo.InvariantCulture));
                request.Headers.TryAddWithoutValidation("infVersion", "1");
                request.Headers.TryAddWithoutValidation("operator", "unknown");
                request.Headers.TryAddWithoutValidation("nvCarrier", variant.Nv);
                request.Headers.TryAddWithoutValidation("mode", variant.ReqMode);
                request.Headers.TryAddWithoutValidation("channel", "pc");
                request.Headers.TryAddWithoutValidation("version", "2");
                request.Headers.TryAddWithoutValidation("User-Agent", "NULL");
                request.Headers.TryAddWithoutValidation("protectedKey", protectedJson);
                request.Content = new StringContent(payload, Encoding.UTF8, "application/json");
                using (var response = client.SendAsync(request).GetAwaiter().GetResult())
                {
                    var text = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
                    if (!response.IsSuccessStatusCode) throw new ServiceException("官方 OTA 接口返回 HTTP " + (int)response.StatusCode);
                    return ParseResponse(text, key, variant);
                }
            }
        }

        private OtaPackage ParseResponse(string text, byte[] key, DeviceVariant variant)
        {
            var response = Json.Serializer.DeserializeObject(text) as Dictionary<string, object>;
            if (response == null) throw new ServiceException("官方接口返回了无法识别的数据");
            var code = GetInt(response, "responseCode", 200);
            if (code != 200) throw new ServiceException("官方接口错误 " + code + "：" + GetString(response, "errMsg"));
            var wrappedText = GetString(response, "body");
            var wrapped = Json.Serializer.DeserializeObject(wrappedText) as Dictionary<string, object>;
            if (wrapped == null) throw new ServiceException("官方接口响应无法解密");
            var wrappedIv = Convert.FromBase64String(GetString(wrapped, "iv"));
            var encrypted = Convert.FromBase64String(GetString(wrapped, "cipher"));
            var decrypted = AesCtr(encrypted, key, wrappedIv);
            var content = Json.Serializer.DeserializeObject(Encoding.UTF8.GetString(decrypted)) as Dictionary<string, object>;
            if (content == null) throw new ServiceException("官方接口解密结果无效");
            var root = content.ContainsKey("body") && content["body"] is Dictionary<string, object>
                ? (Dictionary<string, object>)content["body"] : content;
            var fail = GetString(root, "checkFailReason");
            if (!string.IsNullOrEmpty(fail)) throw new ServiceException("更新检查失败：" + fail);
            var components = root.ContainsKey("components") ? root["components"] as object[] : null;
            if (components == null || components.Length == 0) throw new ServiceException("官方接口没有返回可用更新包");
            var component = components[0] as Dictionary<string, object>;
            var packet = component == null ? null : component.ContainsKey("componentPackets") ? component["componentPackets"] as Dictionary<string, object> : null;
            if (packet == null) throw new ServiceException("官方响应缺少 componentPackets");
            var version = GetString(root, "realVersionName");
            if (string.IsNullOrEmpty(version)) version = GetString(root, "versionName");
            var otaVersion = GetString(root, "realOtaVersion");
            if (string.IsNullOrEmpty(otaVersion)) otaVersion = GetString(root, "otaVersion");
            var url = GetString(packet, "manualUrl");
            if (string.IsNullOrEmpty(url)) url = GetString(packet, "url");
            url = Regex.Replace(url, @"\s+", "");
            var description = root.ContainsKey("description") ? root["description"] as Dictionary<string, object> : null;
            var changelog = Regex.Replace(GetString(description, "panelUrl"), @"\s+", "");
            var id = Sha1Hex(otaVersion + "|" + variant.Region).Substring(0, 24);
            return new OtaPackage
            {
                Id = id, Device = variant.Device, Brand = variant.Brand, Region = variant.Region,
                Model = variant.Model, Version = string.IsNullOrEmpty(version) ? otaVersion : version,
                OtaVersion = otaVersion, SourceUrl = url, Size = GetLong(packet, "size", 0),
                Md5 = GetString(packet, "md5").ToLowerInvariant(), SecurityPatch = GetString(root, "securityPatch"),
                BuildTimestamp = otaVersion, Published = GetLong(root, "publishedTime", 0),
                ChangelogUrl = changelog,
                Source = "official", SourceLabel = "官方 Component OTA 接口直连", FullConfirmed = true,
                FullEvidence = "官方手动更新接口返回的完整 OTA 包", RetrievedAt = LinkResolver.NowSeconds()
            };
        }

        private static string ProtectKey(string base64Key, string publicKeyBase64)
        {
            var parameters = ReadRsaPublicKey(Convert.FromBase64String(publicKeyBase64));
            using (var rsa = new RSACryptoServiceProvider())
            {
                rsa.ImportParameters(parameters);
                return Convert.ToBase64String(rsa.Encrypt(Encoding.UTF8.GetBytes(base64Key), true));
            }
        }

        private static RSAParameters ReadRsaPublicKey(byte[] der)
        {
            int offset = 0;
            var outer = ReadDer(der, ref offset, 0x30);
            int outerOffset = 0;
            ReadDer(outer, ref outerOffset, 0x30);
            var bit = ReadDer(outer, ref outerOffset, 0x03);
            if (bit.Length < 2 || bit[0] != 0) throw new ServiceException("官方签名公钥格式无效");
            var rsaKey = new byte[bit.Length - 1];
            Buffer.BlockCopy(bit, 1, rsaKey, 0, rsaKey.Length);
            int bitOffset = 0;
            var inner = ReadDer(rsaKey, ref bitOffset, 0x30);
            int innerOffset = 0;
            var modulus = ReadDer(inner, ref innerOffset, 0x02);
            var exponent = ReadDer(inner, ref innerOffset, 0x02);
            if (modulus.Length > 1 && modulus[0] == 0)
            {
                var trimmed = new byte[modulus.Length - 1];
                Buffer.BlockCopy(modulus, 1, trimmed, 0, trimmed.Length);
                modulus = trimmed;
            }
            if (exponent.Length > 1 && exponent[0] == 0)
            {
                var trimmed = new byte[exponent.Length - 1];
                Buffer.BlockCopy(exponent, 1, trimmed, 0, trimmed.Length);
                exponent = trimmed;
            }
            return new RSAParameters { Modulus = modulus, Exponent = exponent };
        }

        private static byte[] ReadDer(byte[] data, ref int offset, byte expectedTag)
        {
            if (offset >= data.Length || data[offset++] != expectedTag) throw new ServiceException("官方签名公钥格式无效");
            int length = data[offset++];
            if ((length & 0x80) != 0)
            {
                int count = length & 0x7f;
                length = 0;
                for (int index = 0; index < count; index++) length = (length << 8) | data[offset++];
            }
            var output = new byte[length];
            Buffer.BlockCopy(data, offset, output, 0, length);
            offset += length;
            return output;
        }

        private static byte[] AesCtr(byte[] data, byte[] key, byte[] iv)
        {
            using (var aes = Aes.Create())
            {
                aes.KeySize = 256; aes.Mode = CipherMode.ECB; aes.Padding = PaddingMode.None; aes.Key = key;
                using (var transform = aes.CreateEncryptor())
                {
                    var output = new byte[data.Length];
                    var counter = (byte[])iv.Clone();
                    var stream = new byte[16];
                    for (int offset = 0; offset < data.Length; offset += 16)
                    {
                        transform.TransformBlock(counter, 0, 16, stream, 0);
                        int count = Math.Min(16, data.Length - offset);
                        for (int index = 0; index < count; index++) output[offset + index] = (byte)(data[offset + index] ^ stream[index]);
                        for (int index = 15; index >= 0; index--)
                        {
                            counter[index]++;
                            if (counter[index] != 0) break;
                        }
                    }
                    return output;
                }
            }
        }

        private static byte[] RandomBytes(int length)
        {
            var data = new byte[length];
            using (var random = RandomNumberGenerator.Create()) random.GetBytes(data);
            return data;
        }

        private static string Sha256Hex(string value)
        {
            using (var sha = SHA256.Create())
                return string.Concat(sha.ComputeHash(Encoding.UTF8.GetBytes(value)).Select(item => item.ToString("x2")));
        }

        private static string Sha1Hex(string value)
        {
            using (var sha = SHA1.Create())
                return string.Concat(sha.ComputeHash(Encoding.UTF8.GetBytes(value)).Select(item => item.ToString("x2")));
        }

        private static string GetString(Dictionary<string, object> data, string key)
        {
            object value;
            return data != null && data.TryGetValue(key, out value) && value != null ? Convert.ToString(value, CultureInfo.InvariantCulture) : "";
        }

        private static int GetInt(Dictionary<string, object> data, string key, int fallback)
        {
            var text = GetString(data, key);
            int value;
            return int.TryParse(text, out value) ? value : fallback;
        }

        private static long GetLong(Dictionary<string, object> data, string key, long fallback)
        {
            var text = GetString(data, key);
            long value;
            return long.TryParse(text, NumberStyles.Any, CultureInfo.InvariantCulture, out value) ? value : fallback;
        }
    }

    public class ReferenceCatalogService
    {
        private readonly HttpClient client;
        public string BaseUrl { get; set; }
        public bool AllowReference { get; set; } = true;

        public ReferenceCatalogService(string baseUrl)
        {
            BaseUrl = baseUrl;
            client = new HttpClient { Timeout = TimeSpan.FromSeconds(25) };
            client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "OTA-Studio/0.3 (+desktop catalog client)");
            client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        }

        private List<OtaPackage> Get(params KeyValuePair<string, string>[] parameters)
        {
            try
            {
                var query = "format=json" + string.Concat(parameters.Select(item => "&" + Uri.EscapeDataString(item.Key) + "=" + Uri.EscapeDataString(item.Value)));
                var text = client.GetStringAsync(BaseUrl + "?" + query).GetAwaiter().GetResult();
                var root = Json.Serializer.DeserializeObject(text) as Dictionary<string, object>;
                if (root == null || GetString(root, "api_version") != "1") throw new ServiceException("参考目录 API 版本不兼容");
                var releases = root.ContainsKey("releases") ? root["releases"] as object[] : null;
                if (releases == null) return new List<OtaPackage>();
                return releases.OfType<Dictionary<string, object>>().Select(PackageFromRelease).ToList();
            }
            catch (ServiceException) { throw; }
            catch (Exception error) { throw new ServiceException("参考目录请求失败：" + error.Message, error); }
        }

        public List<OtaPackage> Search(string query)
        {
            var result = new Dictionary<string, OtaPackage>();
            foreach (var parameter in new[] { "model", "device" })
            {
                try
                {
                    foreach (var package in Get(new KeyValuePair<string, string>(parameter, query), new KeyValuePair<string, string>("latest", "1")))
                        result[package.Id] = package;
                }
                catch { }
            }
            return result.Values.ToList();
        }

        public List<OtaPackage> Latest(string model, string region)
        {
            return Get(new KeyValuePair<string, string>("model", model), new KeyValuePair<string, string>("region", region), new KeyValuePair<string, string>("latest", "1"));
        }

        public List<OtaPackage> History(string model, string region)
        {
            return Get(new KeyValuePair<string, string>("model", model), new KeyValuePair<string, string>("region", region))
                .OrderByDescending(item => item.Published).ThenByDescending(item => item.OtaVersion).ToList();
        }

        private OtaPackage PackageFromRelease(Dictionary<string, object> release)
        {
            var url = GetString(release, "source_url");
            Uri uri;
            var host = Uri.TryCreate(url, UriKind.Absolute, out uri) ? uri.Host.ToLowerInvariant() : "";
            var officialSource = (host.StartsWith("component-") || host.StartsWith("gauss-")) && UrlSafety.IsOfficialHost(host);
            var device = GetString(release, "device");
            var model = GetString(release, "model");
            var version = GetString(release, "version");
            if (string.IsNullOrEmpty(version)) version = GetString(release, "ota_version");
            return new OtaPackage
            {
                Id = GetString(release, "id"), Device = device, Brand = BrandFromText(device, model),
                Region = GetString(release, "region").ToUpperInvariant(), Model = model, Version = version,
                OtaVersion = GetString(release, "ota_version"), SourceUrl = url, Size = GetLong(release, "size", 0),
                Md5 = GetString(release, "md5").ToLowerInvariant(), SecurityPatch = GetString(release, "security_patch"),
                BuildTimestamp = GetString(release, "build_timestamp"), Published = GetLong(release, "published", 0),
                ChangelogUrl = GetString(release, "changelog_url"),
                Source = officialSource ? "reference" : "reference-unverified",
                SourceLabel = officialSource ? "OTA 目录兜底（官方地址）" : "参考目录（不可直接下载）",
                FullConfirmed = officialSource,
                FullEvidence = officialSource ? "参考目录以完整 OTA 包登记，并提供完整包校验值" : "缺少完整包类型证据",
                RetrievedAt = LinkResolver.NowSeconds()
            };
        }

        public static string BrandFromText(string device, string model)
        {
            var value = ((device ?? "") + " " + (model ?? "")).ToLowerInvariant();
            if (value.Contains("realme") || (model ?? "").ToUpperInvariant().StartsWith("RMX")) return "realme";
            if (value.Contains("oneplus") || value.TrimStart().StartsWith("op ") || Regex.IsMatch((model ?? "").ToUpperInvariant(), "^(PHB|PHK|PHN|PLR|PJD|PJA)")) return "OnePlus";
            return "OPPO";
        }

        private static string GetString(Dictionary<string, object> data, string key)
        {
            object value;
            return data != null && data.TryGetValue(key, out value) && value != null ? Convert.ToString(value, CultureInfo.InvariantCulture) : "";
        }

        private static long GetLong(Dictionary<string, object> data, string key, long fallback)
        {
            long value;
            return long.TryParse(GetString(data, key), NumberStyles.Any, CultureInfo.InvariantCulture, out value) ? value : fallback;
        }
    }
}

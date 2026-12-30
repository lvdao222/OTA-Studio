using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;

namespace OtaStudio.Services
{
    public static class AppInfo
    {
        public const string Version = "0.4.0";
        public const string GitHubUrl = "https://github.com/lvdao222/OTA-Studio";
        public const string ReleasesUrl = GitHubUrl + "/releases";
        public const string LanzouUrl = "https://wwbpp.lanzn.com/b00oejkgid";
        public const string LanzouPassword = "lvdao";
    }

    public class AppUpdateResult
    {
        public string CurrentVersion { get; set; } = AppInfo.Version;
        public string LatestVersion { get; set; } = "";
        public bool HasUpdate { get; set; }
        public string ReleaseUrl { get; set; } = "";
        public string DownloadUrl { get; set; } = "";
        public string Error { get; set; } = "";
    }

    public class AppUpdateService
    {
        private const string LatestReleaseApi =
            "https://api.github.com/repos/lvdao222/OTA-Studio/releases/latest";

        public async Task<AppUpdateResult> CheckAsync()
        {
            var result = new AppUpdateResult();
            using (var client = new HttpClient { Timeout = TimeSpan.FromSeconds(15) })
            {
                client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent",
                    "OTA-Studio/" + AppInfo.Version);
                try
                {
                    client.DefaultRequestHeaders.TryAddWithoutValidation("Accept",
                        "application/vnd.github+json");
                    using (var response = await client.GetAsync(LatestReleaseApi).ConfigureAwait(false))
                    {
                        if (!response.IsSuccessStatusCode)
                            result.Error = "GitHub 返回 HTTP " + (int)response.StatusCode;
                        else
                        {
                            var json = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                            var root = Json.Serializer.DeserializeObject(json) as Dictionary<string, object>;
                            if (root != null)
                            {
                                result.LatestVersion = Value(root, "tag_name").TrimStart('v', 'V');
                                result.ReleaseUrl = Value(root, "html_url");
                                var assets = root.ContainsKey("assets") ? root["assets"] as object[] : null;
                                var executable = assets == null ? null : assets
                                    .OfType<Dictionary<string, object>>()
                                    .FirstOrDefault(item => string.Equals(Value(item, "name"),
                                        "OTA-Studio.exe", StringComparison.OrdinalIgnoreCase));
                                result.DownloadUrl = executable == null ? "" : Value(executable, "browser_download_url");
                                result.HasUpdate = CompareVersions(result.LatestVersion, AppInfo.Version) > 0;
                            }
                        }
                    }
                }
                catch (Exception error)
                {
                    result.Error = error.Message;
                }

                if (string.IsNullOrEmpty(result.LatestVersion))
                {
                    var fallback = await CheckViaReleaseRedirectAsync(client).ConfigureAwait(false);
                    if (string.IsNullOrEmpty(fallback.Error)) return fallback;
                    result.Error = "API：" + (string.IsNullOrEmpty(result.Error) ? "无有效版本信息" : result.Error)
                        + "；网页：" + fallback.Error;
                }
            }
            return result;
        }

        private static async Task<AppUpdateResult> CheckViaReleaseRedirectAsync(HttpClient client)
        {
            var result = new AppUpdateResult();
            try
            {
                client.DefaultRequestHeaders.Accept.Clear();
                using (var response = await client.GetAsync(
                    AppInfo.ReleasesUrl + "/latest?ota="
                    + DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                    HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false))
                {
                    if (!response.IsSuccessStatusCode)
                    {
                        result.Error = "GitHub 返回 HTTP " + (int)response.StatusCode;
                        return result;
                    }
                    var finalUrl = response.RequestMessage.RequestUri.AbsoluteUri.TrimEnd('/');
                    var tag = finalUrl.Substring(finalUrl.LastIndexOf('/') + 1);
                    if (string.IsNullOrEmpty(tag) || string.Equals(tag, "latest", StringComparison.OrdinalIgnoreCase))
                    {
                        result.Error = "未能从发布页确定最新版本号";
                        return result;
                    }
                    result.LatestVersion = tag.TrimStart('v', 'V');
                    result.ReleaseUrl = AppInfo.ReleasesUrl + "/tag/" + tag;
                    result.DownloadUrl = AppInfo.ReleasesUrl + "/download/" + tag + "/OTA-Studio.exe";
                    result.HasUpdate = CompareVersions(result.LatestVersion, AppInfo.Version) > 0;
                }
            }
            catch (Exception error)
            {
                result.Error = error.Message;
            }
            return result;
        }

        private static int CompareVersions(string left, string right)
        {
            Version leftVersion;
            Version rightVersion;
            if (!Version.TryParse(VersionPart(left), out leftVersion)
                || !Version.TryParse(VersionPart(right), out rightVersion)) return 0;
            return leftVersion.CompareTo(rightVersion);
        }

        private static string VersionPart(string value)
        {
            value = (value ?? "").Trim().TrimStart('v', 'V');
            var dash = value.IndexOf('-');
            return dash >= 0 ? value.Substring(0, dash) : value;
        }

        private static string Value(Dictionary<string, object> data, string key)
        {
            object value;
            return data != null && data.TryGetValue(key, out value) && value != null
                ? Convert.ToString(value, CultureInfo.InvariantCulture) : "";
        }
    }
}

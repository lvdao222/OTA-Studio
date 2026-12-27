using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace OtaStudio.Services
{
    public class SourceUpdateMetadata
    {
        public string LastAttemptUtc { get; set; } = "";
        public string LastSuccessUtc { get; set; } = "";
        public string MirrorName { get; set; } = "";
        public string MirrorBaseUrl { get; set; } = "";
        public int ModelEntries { get; set; }
        public int ArbModels { get; set; }
        public string LastError { get; set; } = "";
    }

    public class SourceUpdateStatus
    {
        public bool Updating { get; set; }
        public bool Success { get; set; }
        public string Message { get; set; } = "";
        public SourceUpdateMetadata Metadata { get; set; }
    }

    public class SourceUpdateService
    {
        private const string MobileModelsRepository = "KHwang9883/MobileModels";
        private const string MobileModelsBranch = "master";
        private const string ArbRepository = "Bartixxx32/Oneplus-antirollchecker";
        private const string ArbBranch = "main";
        private static readonly TimeSpan AutomaticInterval = TimeSpan.FromHours(12);
        private static readonly TimeSpan MirrorTimeout = TimeSpan.FromSeconds(7);
        private readonly AppConfig config;
        private readonly SemaphoreSlim gate = new SemaphoreSlim(1, 1);
        private readonly string metadataPath = Path.Combine(AppConfig.DataDirectory, "source-update.json");

        private static readonly SourceMirror[] Mirrors =
        {
            new SourceMirror("jsDelivr 主站", "https://cdn.jsdelivr.net/gh", false),
            new SourceMirror("jsDelivr Fastly", "https://fastly.jsdelivr.net/gh", false),
            new SourceMirror("jsDelivr Gcore", "https://gcore.jsdelivr.net/gh", false),
            new SourceMirror("jsDelivr TestingCF", "https://testingcf.jsdelivr.net/gh", false),
            new SourceMirror("GitHub Raw", "https://raw.githubusercontent.com", true)
        };

        private static readonly MobileModelSource[] MobileSources =
        {
            new MobileModelSource("oppo_cn.md", "OPPO", "zh-CN", "CN"),
            new MobileModelSource("oppo_global_en.md", "OPPO", "en", "Global"),
            new MobileModelSource("oneplus.md", "OnePlus", "zh-CN", "ALL"),
            new MobileModelSource("oneplus_en.md", "OnePlus", "en", "Global"),
            new MobileModelSource("realme_cn.md", "realme", "zh-CN", "CN"),
            new MobileModelSource("realme_global_en.md", "realme", "en", "Global")
        };

        public SourceUpdateMetadata Metadata { get; private set; }
        public event Action<SourceUpdateStatus> StatusChanged;
        public event Action<bool> Completed;

        public SourceUpdateService(AppConfig config)
        {
            this.config = config;
            Metadata = ReadMetadata();
        }

        public async Task<bool> UpdateIfDueAsync()
        {
            if (!config.AutoUpdateSources) return false;
            DateTime last;
            if (DateTime.TryParse(Metadata.LastSuccessUtc, null,
                System.Globalization.DateTimeStyles.RoundtripKind, out last)
                && DateTime.UtcNow - last.ToUniversalTime() < AutomaticInterval) return false;
            return await RefreshAsync().ConfigureAwait(false);
        }

        public async Task<bool> RefreshAsync()
        {
            if (!await gate.WaitAsync(0).ConfigureAwait(false))
                return false;
            try
            {
                Publish(new SourceUpdateStatus
                {
                    Updating = true,
                    Message = "正在测试镜像连接与速度…",
                    Metadata = Metadata
                });
                using (var client = CreateClient(TimeSpan.FromSeconds(45)))
                {
                    var probe = await ProbeMirrorsAsync(client).ConfigureAwait(false);
                    if (probe.Count == 0)
                        throw new RemoteArbException("所有数据镜像均无法连接");

                    Publish(new SourceUpdateStatus
                    {
                        Updating = true,
                        Message = "已选择 " + probe[0].Mirror.Name + "，正在同步最新数据…",
                        Metadata = Metadata
                    });

                    var modelFiles = new List<ParsedModelFile>();
                    var usedMirrors = new HashSet<string>();
                    foreach (var source in MobileSources)
                    {
                        var downloaded = await DownloadTextAsync(client, probe,
                            MobileModelsRepository, MobileModelsBranch, "brands/" + source.FileName, 4 * 1024 * 1024)
                            .ConfigureAwait(false);
                        usedMirrors.Add(downloaded.Mirror.Name);
                        modelFiles.Add(ParseMobileModelFile(downloaded.Text, source));
                    }
                    var document = BuildModelIndex(modelFiles);
                    if (document.Entries.Count < 500)
                        throw new RemoteArbException("下载的 MobileModels 数据不完整，已保留旧数据");

                    var arbDownload = await DownloadTextAsync(client, probe,
                        ArbRepository, ArbBranch, "data/database.json", 32 * 1024 * 1024).ConfigureAwait(false);
                    usedMirrors.Add(arbDownload.Mirror.Name);
                    var arbRoot = Json.Serializer.DeserializeObject(arbDownload.Text) as Dictionary<string, object>;
                    if (arbRoot == null || arbRoot.Count < 20)
                        throw new RemoteArbException("下载的 ARB 数据库不完整，已保留旧数据");

                    WriteAtomic(Path.Combine(AppConfig.DataDirectory, "model_index.json"),
                        Json.Serializer.Serialize(document));
                    WriteAtomic(Path.Combine(AppConfig.DataDirectory, "oparb-database.json"), arbDownload.Text);
                    Metadata = new SourceUpdateMetadata
                    {
                        LastAttemptUtc = DateTime.UtcNow.ToString("o"),
                        LastSuccessUtc = DateTime.UtcNow.ToString("o"),
                        MirrorName = probe[0].Mirror.Name,
                        MirrorBaseUrl = probe[0].Mirror.BaseUrl,
                        ModelEntries = document.Entries.Count,
                        ArbModels = arbRoot.Count,
                        LastError = ""
                    };
                    WriteMetadata();
                    Publish(new SourceUpdateStatus
                    {
                        Success = true,
                        Message = usedMirrors.Count == 1
                            ? "数据已更新 · 最快镜像：" + probe[0].Mirror.Name + " · 约 " + probe[0].Milliseconds + " ms"
                            : "数据已更新 · 主镜像：" + probe[0].Mirror.Name + " · 部分下载已自动切换备用镜像",
                        Metadata = Metadata
                    });
                    Completed?.Invoke(true);
                    return true;
                }
            }
            catch (Exception error)
            {
                Metadata.LastAttemptUtc = DateTime.UtcNow.ToString("o");
                Metadata.LastError = UrlSafety.RedactText(error.Message);
                WriteMetadata();
                Publish(new SourceUpdateStatus
                {
                    Success = false,
                    Message = "更新失败，已保留上次数据：" + Metadata.LastError,
                    Metadata = Metadata
                });
                Completed?.Invoke(false);
                return false;
            }
            finally
            {
                gate.Release();
            }
        }

        private static HttpClient CreateClient(TimeSpan timeout)
        {
            var handler = new HttpClientHandler
            {
                AllowAutoRedirect = true,
                AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
            };
            var client = new HttpClient(handler) { Timeout = timeout };
            client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "OTA-Studio/0.3 source-updater");
            client.DefaultRequestHeaders.TryAddWithoutValidation("Accept", "application/json,text/plain,*/*");
            return client;
        }

        private static async Task<List<ProbeResult>> ProbeMirrorsAsync(HttpClient client)
        {
            var tasks = Mirrors.Select(async mirror =>
            {
                var stopwatch = Stopwatch.StartNew();
                try
                {
                    var mobileTask = ProbeAsync(client,
                        BuildUrl(mirror, MobileModelsRepository, MobileModelsBranch, "brands/oneplus.md"));
                    var arbTask = ProbeAsync(client,
                        BuildUrl(mirror, ArbRepository, ArbBranch, "README.md"));
                    await Task.WhenAll(mobileTask, arbTask).ConfigureAwait(false);
                    if (!mobileTask.Result || !arbTask.Result) return null;
                    stopwatch.Stop();
                    return new ProbeResult { Mirror = mirror, Milliseconds = stopwatch.ElapsedMilliseconds };
                }
                catch
                {
                    return null;
                }
            }).ToList();
            var results = await Task.WhenAll(tasks).ConfigureAwait(false);
            return results.Where(item => item != null).OrderBy(item => item.Milliseconds).ToList();
        }

        private static async Task<bool> ProbeAsync(HttpClient client, string url)
        {
            using (var timeout = new CancellationTokenSource(MirrorTimeout))
            using (var request = new HttpRequestMessage(HttpMethod.Get, url))
            {
                request.Headers.Range = new RangeHeaderValue(0, 0);
                request.Headers.CacheControl = new CacheControlHeaderValue { NoCache = true };
                using (var response = await client.SendAsync(
                    request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false))
                {
                    if (response.StatusCode != HttpStatusCode.OK
                        && response.StatusCode != HttpStatusCode.PartialContent) return false;
                    using (var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                    {
                        var sample = new byte[1];
                        return await stream.ReadAsync(sample, 0, 1, timeout.Token).ConfigureAwait(false) == 1;
                    }
                }
            }
        }

        private static async Task<DownloadedText> DownloadTextAsync(
            HttpClient client, List<ProbeResult> probes, string repository, string branch, string path, int maxBytes)
        {
            var errors = new List<string>();
            foreach (var probe in probes)
            {
                try
                {
                    using (var request = new HttpRequestMessage(HttpMethod.Get,
                        BuildUrl(probe.Mirror, repository, branch, path)))
                    using (var response = await client.SendAsync(
                        request, HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(false))
                    {
                        if (!response.IsSuccessStatusCode)
                            throw new IOException("HTTP " + (int)response.StatusCode);
                        if (response.Content.Headers.ContentLength.HasValue
                            && response.Content.Headers.ContentLength.Value > maxBytes)
                            throw new IOException("文件超过大小上限");
                        var bytes = await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                        if (bytes.Length == 0 || bytes.Length > maxBytes)
                            throw new IOException("文件为空或超过大小上限");
                        var text = Encoding.UTF8.GetString(bytes).TrimStart('\ufeff');
                        return new DownloadedText { Text = text, Mirror = probe.Mirror };
                    }
                }
                catch (Exception error)
                {
                    errors.Add(probe.Mirror.Name + "：" + error.Message);
                }
            }
            throw new RemoteArbException("所有镜像均下载失败：" + string.Join("；", errors.Take(2)));
        }

        private static string BuildUrl(SourceMirror mirror, string repository, string branch, string path)
        {
            return mirror.RawGitHub
                ? mirror.BaseUrl + "/" + repository + "/" + branch + "/" + path
                : mirror.BaseUrl + "/" + repository + "@" + branch + "/" + path;
        }

        private static ParsedModelFile ParseMobileModelFile(string text, MobileModelSource source)
        {
            var result = new ParsedModelFile { Source = source };
            var section = "";
            var group = "";
            var groupAlias = "";
            var skip = false;
            foreach (var rawLine in text.Replace("\r", "").Split('\n'))
            {
                var heading = Regex.Match(rawLine, @"^##\s+(?<title>.+?)\s*$");
                if (heading.Success)
                {
                    section = heading.Groups["title"].Value;
                    skip = section.IndexOf("手表", StringComparison.OrdinalIgnoreCase) >= 0
                        || section.IndexOf("手环", StringComparison.OrdinalIgnoreCase) >= 0
                        || section.IndexOf("穿戴", StringComparison.OrdinalIgnoreCase) >= 0
                        || section.IndexOf("Watch", StringComparison.OrdinalIgnoreCase) >= 0
                        || section.IndexOf("Band", StringComparison.OrdinalIgnoreCase) >= 0
                        || section.IndexOf("Wearable", StringComparison.OrdinalIgnoreCase) >= 0;
                    group = "";
                    groupAlias = "";
                    continue;
                }
                if (skip) continue;
                var header = Regex.Match(rawLine.Trim(),
                    @"^\*\*(?<name>.+?)(?:\s+\(`(?<codename>[^`]+)`\))?:\*\*$");
                if (header.Success)
                {
                    group = header.Groups["name"].Value.Trim();
                    groupAlias = header.Groups["codename"].Success ? header.Groups["codename"].Value.Trim() : "";
                    continue;
                }
                var model = Regex.Match(rawLine.Trim(),
                    @"^(?<codes>(?:`[^`]+`\s*)+):\s*(?<name>.+?)\s*$");
                if (!model.Success) continue;
                var codes = Regex.Matches(model.Groups["codes"].Value, @"`([^`]+)`")
                    .Cast<Match>().Select(match => match.Groups[1].Value.Trim()).Where(value => value.Length > 0).ToList();
                if (codes.Count == 0) continue;
                var name = model.Groups["name"].Value.Trim();
                var aliases = new List<string>();
                foreach (var alias in new[] { group, groupAlias })
                    if (!string.IsNullOrEmpty(alias) && !string.Equals(alias, name, StringComparison.OrdinalIgnoreCase)
                        && !aliases.Contains(alias)) aliases.Add(alias);
                result.Entries.Add(new MobileModelEntry
                {
                    Brand = source.Brand,
                    Name = name,
                    Family = string.IsNullOrEmpty(group) ? name : group,
                    Codename = groupAlias,
                    Aliases = aliases,
                    Codes = codes,
                    Locale = source.Locale,
                    Market = source.Market,
                    Section = section,
                    SourceFile = source.FileName
                });
            }
            if (result.Entries.Count == 0)
                throw new RemoteArbException(source.FileName + " 中没有解析到机型，已保留旧数据");
            return result;
        }

        private static ModelIndexDocument BuildModelIndex(List<ParsedModelFile> files)
        {
            var document = new ModelIndexDocument
            {
                Schema = 1,
                Source = "https://github.com/" + MobileModelsRepository,
                SourceCommit = "mirror:" + MobileModelsBranch,
                License = "CC BY-NC-SA 4.0"
            };
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in files.SelectMany(file => file.Entries)
                .OrderBy(entry => entry.Brand, StringComparer.OrdinalIgnoreCase)
                .ThenBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(entry => string.Join("|", entry.Codes), StringComparer.OrdinalIgnoreCase))
            {
                var key = entry.Brand + "\u001f" + entry.Name + "\u001f"
                    + string.Join("\u001e", entry.Codes) + "\u001f" + entry.Locale + "\u001f" + entry.Market;
                if (seen.Add(key)) document.Entries.Add(entry);
            }
            return document;
        }

        private SourceUpdateMetadata ReadMetadata()
        {
            try
            {
                if (File.Exists(metadataPath))
                    return Json.Serializer.Deserialize<SourceUpdateMetadata>(File.ReadAllText(metadataPath))
                        ?? new SourceUpdateMetadata();
            }
            catch { }
            return new SourceUpdateMetadata();
        }

        private void WriteMetadata()
        {
            WriteAtomic(metadataPath, Json.Serializer.Serialize(Metadata));
        }

        private static void WriteAtomic(string path, string contents)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            var temp = path + ".tmp";
            File.WriteAllText(temp, contents, new UTF8Encoding(false));
            if (File.Exists(path)) File.Delete(path);
            File.Move(temp, path);
        }

        private void Publish(SourceUpdateStatus status)
        {
            var handler = StatusChanged;
            if (handler != null) handler(status);
        }

        private sealed class SourceMirror
        {
            public string Name { get; }
            public string BaseUrl { get; }
            public bool RawGitHub { get; }

            public SourceMirror(string name, string baseUrl, bool rawGitHub)
            {
                Name = name;
                BaseUrl = baseUrl;
                RawGitHub = rawGitHub;
            }
        }

        private sealed class ProbeResult
        {
            public SourceMirror Mirror { get; set; }
            public long Milliseconds { get; set; }
        }

        private sealed class DownloadedText
        {
            public string Text { get; set; }
            public SourceMirror Mirror { get; set; }
        }

        private sealed class MobileModelSource
        {
            public string FileName { get; }
            public string Brand { get; }
            public string Locale { get; }
            public string Market { get; }

            public MobileModelSource(string fileName, string brand, string locale, string market)
            {
                FileName = fileName;
                Brand = brand;
                Locale = locale;
                Market = market;
            }
        }

        private sealed class ParsedModelFile
        {
            public MobileModelSource Source { get; set; }
            public List<MobileModelEntry> Entries { get; set; } = new List<MobileModelEntry>();
        }
    }
}

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace OtaStudio.Services
{
    public class OtaPartitionInfo
    {
        public string Name { get; set; } = "";
        public long Size { get; set; }

        public override string ToString()
        {
            return Name + "  ·  " + FormatSize(Size);
        }

        private static string FormatSize(long size)
        {
            if (size <= 0) return "大小未知";
            string[] units = { "B", "KB", "MB", "GB" };
            var value = (double)size;
            var unit = 0;
            while (value >= 1024 && unit < units.Length - 1)
            {
                value /= 1024;
                unit++;
            }
            return value.ToString(unit == 0 ? "F0" : "F1", CultureInfo.InvariantCulture) + " " + units[unit];
        }
    }

    public class ImageDownloadProgress
    {
        public long Received { get; set; }
        public long Total { get; set; }
    }

    public class RemoteImageService
    {
        private const string DefaultBaseUrl = "https://oosdownloader-gui.fly.dev";
        private readonly string baseUrl;
        private readonly HttpClient client;

        public RemoteImageService(string baseUrl = DefaultBaseUrl)
        {
            this.baseUrl = (baseUrl ?? DefaultBaseUrl).TrimEnd('/');
            var handler = new HttpClientHandler
            {
                AutomaticDecompression = System.Net.DecompressionMethods.GZip | System.Net.DecompressionMethods.Deflate
            };
            client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
            client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "OTA-Studio/0.3 (+desktop OTA image client)");
        }

        public async Task<List<OtaPartitionInfo>> ListPartitionsAsync(
            string sourceUrl, string md5, CancellationToken cancellationToken)
        {
            var url = baseUrl + "/api/ota/partitions?url=" + Uri.EscapeDataString(sourceUrl ?? "");
            if (!string.IsNullOrWhiteSpace(md5)) url += "&md5=" + Uri.EscapeDataString(md5);
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
            {
                timeout.CancelAfter(TimeSpan.FromMinutes(5));
                using (var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false))
                {
                    var text = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                    if (!response.IsSuccessStatusCode) throw new ServiceException(ReadError(text, (int)response.StatusCode));
                    var items = Json.Serializer.DeserializeObject(text) as object[];
                    if (items == null) throw new ServiceException("镜像列表响应格式无效");
                    return items.OfType<Dictionary<string, object>>().Select(item => new OtaPartitionInfo
                    {
                        Name = StringValue(item, "name"),
                        Size = LongValue(item, "size")
                    }).Where(item => !string.IsNullOrWhiteSpace(item.Name))
                        .OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase).ToList();
                }
            }
        }

        public async Task<long> DownloadImageAsync(
            string sourceUrl, string md5, OtaPartitionInfo partition, string targetPath,
            IProgress<ImageDownloadProgress> progress, CancellationToken cancellationToken)
        {
            if (partition == null || string.IsNullOrWhiteSpace(partition.Name))
                throw new ServiceException("请选择要下载的镜像分区");
            if (string.IsNullOrWhiteSpace(targetPath)) throw new ServiceException("镜像保存路径为空");
            var url = baseUrl + "/api/ota/extract-stream?url=" + Uri.EscapeDataString(sourceUrl ?? "")
                + "&partition=" + Uri.EscapeDataString(partition.Name);
            if (!string.IsNullOrWhiteSpace(md5)) url += "&md5=" + Uri.EscapeDataString(md5);
            var temp = targetPath + ".part-" + Guid.NewGuid().ToString("N").Substring(0, 8);
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(targetPath));
                using (var response = await client.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false))
                {
                    if (!response.IsSuccessStatusCode)
                    {
                        var error = await response.Content.ReadAsStringAsync().ConfigureAwait(false);
                        throw new ServiceException(ReadError(error, (int)response.StatusCode));
                    }
                    long total;
                    long.TryParse(Header(response, "X-Total-Size"), NumberStyles.Any, CultureInfo.InvariantCulture, out total);
                    if (total <= 0 && response.Content.Headers.ContentLength.HasValue)
                        total = response.Content.Headers.ContentLength.Value;
                    long received = 0;
                    using (var source = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                    using (var target = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 131072, true))
                    {
                        var buffer = new byte[131072];
                        while (true)
                        {
                            var count = await source.ReadAsync(buffer, 0, buffer.Length, cancellationToken).ConfigureAwait(false);
                            if (count == 0) break;
                            await target.WriteAsync(buffer, 0, count, cancellationToken).ConfigureAwait(false);
                            received += count;
                            if (progress != null) progress.Report(new ImageDownloadProgress { Received = received, Total = total });
                        }
                        await target.FlushAsync(cancellationToken).ConfigureAwait(false);
                    }
                    if (File.Exists(targetPath)) File.Delete(targetPath);
                    File.Move(temp, targetPath);
                    return received;
                }
            }
            catch
            {
                try { if (File.Exists(temp)) File.Delete(temp); } catch { }
                throw;
            }
        }

        private static string Header(HttpResponseMessage response, string name)
        {
            IEnumerable<string> values;
            return response.Headers.TryGetValues(name, out values) ? values.FirstOrDefault() ?? "" : "";
        }

        private static string ReadError(string body, int status)
        {
            try
            {
                var root = Json.Serializer.DeserializeObject(body) as Dictionary<string, object>;
                var error = StringValue(root, "error");
                if (!string.IsNullOrWhiteSpace(error)) return "镜像服务错误：" + error;
            }
            catch { }
            return "镜像服务返回 HTTP " + status;
        }

        private static string StringValue(Dictionary<string, object> data, string key)
        {
            object value;
            return data != null && data.TryGetValue(key, out value) && value != null
                ? Convert.ToString(value, CultureInfo.InvariantCulture) : "";
        }

        private static long LongValue(Dictionary<string, object> data, string key)
        {
            long value;
            return long.TryParse(StringValue(data, key), NumberStyles.Any, CultureInfo.InvariantCulture, out value)
                ? value : 0;
        }
    }
}

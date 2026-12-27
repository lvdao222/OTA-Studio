using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using ICSharpCode.SharpZipLib.BZip2;
using SharpCompress.Compressors.Xz;

namespace OtaStudio.Services
{
    public class RemoteArbResult
    {
        public int Arb { get; set; }
        public int Major { get; set; }
        public int Minor { get; set; }
        public string Partition { get; set; } = "";
        public long BytesRead { get; set; }
    }

    public class RemoteArbException : Exception
    {
        public bool Undetectable { get; }

        public RemoteArbException(string message, bool undetectable = false, Exception inner = null)
            : base(message, inner)
        {
            Undetectable = undetectable;
        }
    }

    public class RemoteArbChecker
    {
        private static readonly string[] PartitionCandidates =
        {
            "xbl_config", "xbl", "abl", "xbl_ramdump"
        };

        public async Task<RemoteArbResult> CheckAsync(
            string sourceUrl,
            CancellationToken cancellationToken = default(CancellationToken))
        {
            Uri source;
            if (!Uri.TryCreate(sourceUrl, UriKind.Absolute, out source)
                || !UrlSafety.IsOfficialHost(source.Host))
                throw new RemoteArbException("OTA 链接不属于受信任的官方域名");

            using (var handler = new HttpClientHandler { AllowAutoRedirect = true })
            using (var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(90) })
            {
                var reader = new RangeReader(client, source, cancellationToken);
                try
                {
                    var first = await reader.ReadAsync(0, 0).ConfigureAwait(false);
                    if (first.Length != 1) throw new RemoteArbException("服务器返回了空的分段响应");
                    var size = reader.TotalLength;
                    if (size < 64) throw new RemoteArbException("OTA 文件过小，无法识别 ZIP 结构");

                    var payload = await FindStoredZipEntryAsync(reader, size, "payload.bin")
                        .ConfigureAwait(false);
                    var payloadHeader = await reader.ReadAsync(payload.DataOffset, payload.DataOffset + 23)
                        .ConfigureAwait(false);
                    if (payloadHeader.Length < 24 || Encoding.ASCII.GetString(payloadHeader, 0, 4) != "CrAU")
                        throw new RemoteArbException("payload.bin 文件头无效（"
                            + BitConverter.ToString(payloadHeader, 0, Math.Min(8, payloadHeader.Length))
                            + "，偏移 " + payload.DataOffset + "），无法读取更新清单");

                    var manifestSize = checked((long)ReadUInt64BigEndian(payloadHeader, 12));
                    var metadataSignatureSize = checked((long)ReadUInt32BigEndian(payloadHeader, 20));
                    if (manifestSize <= 0 || manifestSize > 32 * 1024 * 1024)
                        throw new RemoteArbException("payload.bin 更新清单大小异常");
                    var manifestStart = checked(payload.DataOffset + 24);
                    var manifestEnd = checked(manifestStart + manifestSize - 1);
                    var manifestData = await reader.ReadAsync(manifestStart, manifestEnd).ConfigureAwait(false);
                    var blobStart = checked(manifestStart + manifestSize + metadataSignatureSize);
                    var partitions = ParsePayloadManifest(manifestData);

                    foreach (var name in PartitionCandidates)
                    {
                        PayloadPartition partition;
                        if (!partitions.TryGetValue(name, out partition)) continue;
                        var image = await RebuildPartitionAsync(reader, partition, blobStart).ConfigureAwait(false);
                        if (image == null || image.Length == 0) continue;
                        if (image.Length > 10 * 1024 * 1024)
                            throw new RemoteArbException(name + " 分区超过安全解析上限", true);

                        int major, minor, arb;
                        if (!TryParseElfArb(image, out arb, out major, out minor)) continue;
                        return new RemoteArbResult
                        {
                            Arb = arb,
                            Major = major,
                            Minor = minor,
                            Partition = name,
                            BytesRead = reader.BytesRead
                        };
                    }
                }
                catch (RemoteArbException) { throw; }
                catch (OperationCanceledException) { throw; }
                catch (Exception error)
                {
                    throw new RemoteArbException("包内 ARB 读取失败：" + UrlSafety.RedactText(error.Message), false, error);
                }
                throw new RemoteArbException("包内未找到可解析的 ARB 记录", true);
            }
        }

        private sealed class RangeReader
        {
            private readonly HttpClient client;
            private readonly CancellationToken cancellationToken;
            private string url;

            public long TotalLength { get; private set; }
            public long BytesRead { get; private set; }

            public RangeReader(HttpClient client, Uri source, CancellationToken cancellationToken)
            {
                this.client = client;
                this.cancellationToken = cancellationToken;
                url = source.AbsoluteUri;
            }

            public async Task<byte[]> ReadAsync(long start, long end)
            {
                if (start < 0 || end < start) throw new ArgumentOutOfRangeException();
                Exception lastError = null;
                for (var attempt = 0; attempt < 3; attempt++)
                {
                    try
                    {
                        using (var request = new HttpRequestMessage(HttpMethod.Get, url))
                        {
                            request.Headers.TryAddWithoutValidation("User-Agent", "okhttp/3.12.12");
                            request.Headers.TryAddWithoutValidation("userId", "oplus-ota|16002018");
                            request.Headers.Range = new RangeHeaderValue(start, end);
                            using (var response = await client.SendAsync(
                                request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false))
                            {
                                if (response.StatusCode != HttpStatusCode.PartialContent)
                                {
                                    if (response.StatusCode == HttpStatusCode.OK && start == 0 && end == 0)
                                    {
                                        TotalLength = response.Content.Headers.ContentLength
                                            ?? throw new RemoteArbException("官方服务器未提供文件长度");
                                        var single = new byte[1];
                                        using (var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                                        {
                                            var read = await stream.ReadAsync(single, 0, 1, cancellationToken).ConfigureAwait(false);
                                            if (read != 1) throw new RemoteArbException("无法读取 OTA 文件头");
                                        }
                                        BytesRead++;
                                        return single;
                                    }
                                    throw new RemoteArbException("官方服务器不支持分段读取（HTTP "
                                        + (int)response.StatusCode + "）");
                                }

                                var finalUri = response.RequestMessage.RequestUri;
                                if (!UrlSafety.IsOfficialHost(finalUri.Host))
                                    throw new RemoteArbException("分段请求被重定向到了非官方域名");
                                url = finalUri.AbsoluteUri;
                                var range = response.Content.Headers.ContentRange;
                                if (range != null && range.Length.HasValue) TotalLength = range.Length.Value;
                                else if (TotalLength == 0) throw new RemoteArbException("分段响应缺少文件总长度");

                                var expected = checked((int)(end - start + 1));
                                var data = new byte[expected];
                                using (var stream = await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                                {
                                    var offset = 0;
                                    while (offset < expected)
                                    {
                                        var read = await stream.ReadAsync(data, offset, expected - offset, cancellationToken)
                                            .ConfigureAwait(false);
                                        if (read == 0) break;
                                        offset += read;
                                    }
                                    if (offset != expected)
                                        throw new RemoteArbException("分段响应长度不足");
                                }
                                BytesRead += expected;
                                return data;
                            }
                        }
                    }
                    catch (RemoteArbException) { throw; }
                    catch (OperationCanceledException) { throw; }
                    catch (Exception error)
                    {
                        lastError = error;
                        if (attempt < 2) await Task.Delay(250 * (attempt + 1), cancellationToken).ConfigureAwait(false);
                    }
                }
                throw new RemoteArbException("分段请求连续失败", false, lastError);
            }
        }

        private sealed class StoredZipEntry
        {
            public long DataOffset { get; set; }
            public long CompressedSize { get; set; }
            public long LocalOffset { get; set; }
        }

        private static async Task<StoredZipEntry> FindStoredZipEntryAsync(
            RangeReader reader, long size, string name)
        {
            var tailLength = (int)Math.Min(65557L, size);
            var tailStart = size - tailLength;
            var tail = await reader.ReadAsync(tailStart, size - 1).ConfigureAwait(false);
            var eocd = LastIndexOf(tail, new byte[] { 0x50, 0x4b, 0x05, 0x06 });
            if (eocd < 0 || eocd + 22 > tail.Length)
                throw new RemoteArbException("OTA ZIP 结束记录无效");

            long centralSize = ReadUInt32LittleEndian(tail, eocd + 12);
            long centralOffset = ReadUInt32LittleEndian(tail, eocd + 16);
            var entries = ReadUInt16LittleEndian(tail, eocd + 10);
            if (centralOffset == 0xffffffffL || centralSize == 0xffffffffL || entries == 0xffff)
            {
                var locator = LastIndexOf(tail, new byte[] { 0x50, 0x4b, 0x06, 0x07 }, eocd);
                if (locator < 0 || locator + 20 > eocd)
                    throw new RemoteArbException("OTA ZIP64 定位记录无效");
                var zip64Offset = checked((long)ReadUInt64LittleEndian(tail, locator + 8));
                if (zip64Offset < 0 || zip64Offset + 56 > size)
                    throw new RemoteArbException("OTA ZIP64 记录超出文件范围");
                var zip64 = await reader.ReadAsync(zip64Offset, zip64Offset + 55).ConfigureAwait(false);
                if (!StartsWith(zip64, new byte[] { 0x50, 0x4b, 0x06, 0x06 }))
                    throw new RemoteArbException("OTA ZIP64 记录签名无效");
                centralSize = checked((long)ReadUInt64LittleEndian(zip64, 40));
                centralOffset = checked((long)ReadUInt64LittleEndian(zip64, 48));
            }
            if (centralSize <= 0 || centralSize > 32 * 1024 * 1024
                || centralOffset < 0 || centralOffset + centralSize > size)
                throw new RemoteArbException("OTA ZIP 中央目录无效或过大");

            var directory = await reader.ReadAsync(
                centralOffset, centralOffset + centralSize - 1).ConfigureAwait(false);
            StoredZipEntry found = null;
            var position = 0;
            while (position + 46 <= directory.Length
                && StartsWith(directory, position, new byte[] { 0x50, 0x4b, 0x01, 0x02 }))
            {
                var flags = ReadUInt16LittleEndian(directory, position + 8);
                var compression = ReadUInt16LittleEndian(directory, position + 10);
                long compressedSize = ReadUInt32LittleEndian(directory, position + 20);
                var nameLength = ReadUInt16LittleEndian(directory, position + 28);
                var extraLength = ReadUInt16LittleEndian(directory, position + 30);
                var commentLength = ReadUInt16LittleEndian(directory, position + 32);
                long localOffset = ReadUInt32LittleEndian(directory, position + 42);
                var recordLength = 46 + nameLength + extraLength + commentLength;
                if (position + recordLength > directory.Length)
                    throw new RemoteArbException("OTA ZIP 中央目录记录不完整");
                var entryName = Encoding.UTF8.GetString(directory, position + 46, nameLength);
                if (string.Equals(entryName, name, StringComparison.OrdinalIgnoreCase))
                {
                    if ((flags & 1) != 0) throw new RemoteArbException("payload.bin 已加密，无法读取");
                    if (compression != 0)
                        throw new RemoteArbException("payload.bin 不是存储模式，无法用 Range 直接检测 ARB");
                    if (compressedSize == 0xffffffffL || localOffset == 0xffffffffL)
                    {
                        long zip64Uncompressed;
                        long zip64Compressed = compressedSize;
                        long zip64Offset = localOffset;
                        if (!TryReadZip64Extra(directory, position + 46 + nameLength, extraLength,
                            ReadUInt32LittleEndian(directory, position + 24) == 0xffffffffL,
                            compressedSize == 0xffffffffL, localOffset == 0xffffffffL,
                            out zip64Uncompressed, out zip64Compressed, out zip64Offset))
                            throw new RemoteArbException("payload.bin 缺少 ZIP64 扩展信息");
                        if (compressedSize == 0xffffffffL) compressedSize = zip64Compressed;
                        if (localOffset == 0xffffffffL) localOffset = zip64Offset;
                    }
                    found = new StoredZipEntry
                    {
                        CompressedSize = compressedSize,
                        LocalOffset = localOffset
                    };
                }
                if (found != null) break;
                position += recordLength;
            }
            if (found == null) throw new RemoteArbException("OTA ZIP 中未找到 payload.bin");

            var actualLocalOffset = found.LocalOffset;
            if (actualLocalOffset < 0 || actualLocalOffset + 30 > size)
                throw new RemoteArbException("payload.bin 本地文件头超出范围");
            var local = await reader.ReadAsync(actualLocalOffset, actualLocalOffset + 29).ConfigureAwait(false);
            if (!StartsWith(local, new byte[] { 0x50, 0x4b, 0x03, 0x04 }))
                throw new RemoteArbException("payload.bin 本地文件头签名无效");
            var localNameLength = ReadUInt16LittleEndian(local, 26);
            var localExtraLength = ReadUInt16LittleEndian(local, 28);
            found.DataOffset = checked(actualLocalOffset + 30 + localNameLength + localExtraLength);
            if (found.CompressedSize <= 0 || found.DataOffset + found.CompressedSize > size)
                throw new RemoteArbException("payload.bin 数据范围无效");
            return found;
        }

        private static bool TryReadZip64Extra(
            byte[] data, int offset, int length, bool needUncompressed, bool needCompressed, bool needOffset,
            out long uncompressedSize, out long compressedSize, out long localOffset)
        {
            uncompressedSize = 0;
            compressedSize = 0;
            localOffset = 0;
            var end = offset + length;
            while (offset + 4 <= end)
            {
                var tag = ReadUInt16LittleEndian(data, offset);
                var size = ReadUInt16LittleEndian(data, offset + 2);
                offset += 4;
                if (offset + size > end) return false;
                if (tag != 1) { offset += size; continue; }
                var cursor = offset;
                if (needUncompressed)
                {
                    if (cursor + 8 > offset + size) return false;
                    uncompressedSize = checked((long)ReadUInt64LittleEndian(data, cursor));
                    cursor += 8;
                }
                if (needCompressed)
                {
                    if (cursor + 8 > offset + size) return false;
                    compressedSize = checked((long)ReadUInt64LittleEndian(data, cursor));
                    cursor += 8;
                }
                if (needOffset)
                {
                    if (cursor + 8 > offset + size) return false;
                    localOffset = checked((long)ReadUInt64LittleEndian(data, cursor));
                }
                return true;
            }
            return false;
        }

        private sealed class PayloadOperation
        {
            public int Type { get; set; }
            public long DataOffset { get; set; }
            public long DataLength { get; set; }
        }

        private sealed class PayloadPartition
        {
            public string Name { get; set; } = "";
            public List<PayloadOperation> Operations { get; set; } = new List<PayloadOperation>();
        }

        private static Dictionary<string, PayloadPartition> ParsePayloadManifest(byte[] data)
        {
            var partitions = new Dictionary<string, PayloadPartition>(StringComparer.Ordinal);
            var position = 0;
            while (position < data.Length)
            {
                ulong tag;
                if (!ReadVarint(data, ref position, out tag)) break;
                var field = (int)(tag >> 3);
                var wire = (int)(tag & 7);
                if (field == 13 && wire == 2)
                {
                    byte[] partitionData;
                    if (!ReadLengthDelimited(data, ref position, out partitionData)) break;
                    var partition = ParsePartition(partitionData);
                    if (!string.IsNullOrEmpty(partition.Name) && !partitions.ContainsKey(partition.Name))
                        partitions.Add(partition.Name, partition);
                }
                else if (!SkipField(data, ref position, wire)) break;
            }
            return partitions;
        }

        private static PayloadPartition ParsePartition(byte[] data)
        {
            var partition = new PayloadPartition();
            var position = 0;
            while (position < data.Length)
            {
                ulong tag;
                if (!ReadVarint(data, ref position, out tag)) break;
                var field = (int)(tag >> 3);
                var wire = (int)(tag & 7);
                if (field == 1 && wire == 2)
                {
                    byte[] value;
                    if (!ReadLengthDelimited(data, ref position, out value)) break;
                    partition.Name = Encoding.UTF8.GetString(value);
                }
                else if (field == 8 && wire == 2)
                {
                    byte[] value;
                    if (!ReadLengthDelimited(data, ref position, out value)) break;
                    partition.Operations.Add(ParseOperation(value));
                }
                else if (!SkipField(data, ref position, wire)) break;
            }
            return partition;
        }

        private static PayloadOperation ParseOperation(byte[] data)
        {
            var operation = new PayloadOperation();
            var position = 0;
            while (position < data.Length)
            {
                ulong tag;
                if (!ReadVarint(data, ref position, out tag)) break;
                var field = (int)(tag >> 3);
                var wire = (int)(tag & 7);
                if (wire == 0 && (field == 1 || field == 2 || field == 3))
                {
                    ulong value;
                    if (!ReadVarint(data, ref position, out value)) break;
                    if (field == 1) operation.Type = checked((int)value);
                    else if (field == 2) operation.DataOffset = checked((long)value);
                    else operation.DataLength = checked((long)value);
                }
                else if (!SkipField(data, ref position, wire)) break;
            }
            return operation;
        }

        private static bool ReadVarint(byte[] data, ref int position, out ulong value)
        {
            value = 0;
            for (var shift = 0; shift < 64 && position < data.Length; shift += 7)
            {
                var item = data[position++];
                value |= (ulong)(item & 0x7f) << shift;
                if ((item & 0x80) == 0) return true;
            }
            return false;
        }

        private static bool ReadLengthDelimited(byte[] data, ref int position, out byte[] value)
        {
            value = null;
            ulong length;
            if (!ReadVarint(data, ref position, out length) || length > int.MaxValue
                || (ulong)(data.Length - position) < length) return false;
            value = new byte[(int)length];
            Buffer.BlockCopy(data, position, value, 0, value.Length);
            position += value.Length;
            return true;
        }

        private static bool SkipField(byte[] data, ref int position, int wire)
        {
            ulong ignored;
            switch (wire)
            {
                case 0: return ReadVarint(data, ref position, out ignored);
                case 1:
                    if (position + 8 > data.Length) return false;
                    position += 8;
                    return true;
                case 2:
                    byte[] bytes;
                    return ReadLengthDelimited(data, ref position, out bytes);
                case 5:
                    if (position + 4 > data.Length) return false;
                    position += 4;
                    return true;
                default:
                    return false;
            }
        }

        private static async Task<byte[]> RebuildPartitionAsync(
            RangeReader reader, PayloadPartition partition, long blobStart)
        {
            using (var result = new MemoryStream())
            {
                foreach (var operation in partition.Operations)
                {
                    if (operation.Type >= 2 && operation.Type <= 7) continue;
                    if (operation.Type != 0 && operation.Type != 1 && operation.Type != 8)
                        return null;
                    if (operation.DataLength <= 0) continue;
                    if (operation.DataLength > 10 * 1024 * 1024) return null;
                    var start = checked(blobStart + operation.DataOffset);
                    var end = checked(start + operation.DataLength - 1);
                    var compressed = await reader.ReadAsync(start, end).ConfigureAwait(false);
                    var data = Decompress(compressed, operation.Type);
                    if (data == null) return null;
                    if (result.Length + data.Length > 10 * 1024 * 1024) return null;
                    result.Write(data, 0, data.Length);
                }
                return result.ToArray();
            }
        }

        private static byte[] Decompress(byte[] data, int operationType)
        {
            if (operationType == 0) return data;
            try
            {
                using (var input = new MemoryStream(data, false))
                using (var output = new MemoryStream())
                {
                    if (operationType == 1)
                    {
                        using (var bzip = new BZip2InputStream(input))
                            bzip.CopyTo(output);
                    }
                    else if (operationType == 8)
                    {
                        using (var xz = new XZStream(input))
                            xz.CopyTo(output);
                    }
                    else return null;
                    return output.ToArray();
                }
            }
            catch
            {
                return null;
            }
        }

        internal static bool TryParseElfArb(byte[] data, out int arb, out int major, out int minor)
        {
            arb = major = minor = 0;
            if (data == null || data.Length < 64 || data[0] != 0x7f || data[1] != (byte)'E'
                || data[2] != (byte)'L' || data[3] != (byte)'F' || data[4] != 2) return false;
            var programOffset = ReadUInt64LittleEndian(data, 0x20);
            var programEntrySize = ReadUInt16LittleEndian(data, 0x36);
            var programCount = ReadUInt16LittleEndian(data, 0x38);
            long segmentStart = -1;
            long segmentLength = 0;
            for (var index = 0; index < programCount; index++)
            {
                var position = checked((long)programOffset + index * programEntrySize);
                if (position < 0 || position + 56 > data.Length) break;
                var type = ReadUInt32LittleEndian(data, (int)position);
                var fileOffset = ReadUInt64LittleEndian(data, (int)position + 8);
                var fileSize = ReadUInt64LittleEndian(data, (int)position + 32);
                if (type == 0 && fileSize > 0x100)
                {
                    segmentStart = checked((long)fileOffset);
                    segmentLength = checked((long)fileSize);
                }
            }
            if (segmentStart < 0 || segmentStart + segmentLength > data.Length) return false;

            var headerOffset = -1;
            long commonSize = 0;
            long qtiSize = 0;
            var scanLength = (int)Math.Min(0x1000L, Math.Max(0L, segmentLength - 36));
            for (var offset = 0; offset < scanLength; offset += 4)
            {
                var position = checked((int)segmentStart + offset);
                var version = ReadUInt32LittleEndian(data, position);
                var common = ReadUInt32LittleEndian(data, position + 4);
                var qti = ReadUInt32LittleEndian(data, position + 8);
                var oem = ReadUInt32LittleEndian(data, position + 12);
                var hashTable = ReadUInt32LittleEndian(data, position + 16);
                if (version >= 1 && version <= 10 && common <= 0x1000 && qti <= 0x4000
                    && oem <= 0x4000 && hashTable <= 0x4000
                    && offset + 36 + common + qti + oem <= segmentLength)
                {
                    headerOffset = offset;
                    commonSize = common;
                    qtiSize = qti;
                    break;
                }
            }
            if (headerOffset < 0) return false;

            var classic = checked((int)(segmentStart + headerOffset + 36 + commonSize + qtiSize));
            int candidateMajor, candidateMinor, candidateArb, reserved;
            if (TryReadArbRecord(data, classic, out candidateArb, out candidateMajor, out candidateMinor, out reserved)
                && candidateMajor >= 0 && candidateMajor <= 10 && candidateMinor >= 0 && candidateMinor <= 10
                && candidateArb >= 0 && candidateArb <= 100 && reserved == 0)
            {
                arb = candidateArb;
                major = candidateMajor;
                minor = candidateMinor;
                return true;
            }

            var limit = (int)Math.Min(segmentStart + segmentLength - 16, classic + 0x400);
            for (var position = classic + 16; position <= limit; position += 16)
            {
                if (!TryReadArbRecord(data, position, out candidateArb, out candidateMajor, out candidateMinor,
                    out reserved)) continue;
                if (candidateMajor >= 1 && candidateMajor <= 10 && candidateMinor >= 0 && candidateMinor <= 10
                    && candidateArb >= 0 && candidateArb <= 100 && reserved == 0)
                {
                    arb = candidateArb;
                    major = candidateMajor;
                    minor = candidateMinor;
                    return true;
                }
            }
            return false;
        }

        private static bool TryReadArbRecord(byte[] data, int position, out int arb, out int major,
            out int minor, out int reserved)
        {
            arb = major = minor = reserved = 0;
            if (position < 0 || position + 16 > data.Length) return false;
            major = (int)ReadUInt32LittleEndian(data, position);
            minor = (int)ReadUInt32LittleEndian(data, position + 4);
            arb = (int)ReadUInt32LittleEndian(data, position + 8);
            reserved = (int)ReadUInt32LittleEndian(data, position + 12);
            return true;
        }

        private static uint ReadUInt32LittleEndian(byte[] data, int offset)
        {
            return (uint)(data[offset] | data[offset + 1] << 8 | data[offset + 2] << 16 | data[offset + 3] << 24);
        }

        private static ushort ReadUInt16LittleEndian(byte[] data, int offset)
        {
            return (ushort)(data[offset] | data[offset + 1] << 8);
        }

        private static ulong ReadUInt64LittleEndian(byte[] data, int offset)
        {
            return ReadUInt32LittleEndian(data, offset)
                | ((ulong)ReadUInt32LittleEndian(data, offset + 4) << 32);
        }

        private static uint ReadUInt32BigEndian(byte[] data, int offset)
        {
            return (uint)(data[offset] << 24 | data[offset + 1] << 16 | data[offset + 2] << 8 | data[offset + 3]);
        }

        private static ulong ReadUInt64BigEndian(byte[] data, int offset)
        {
            return ((ulong)ReadUInt32BigEndian(data, offset) << 32) | ReadUInt32BigEndian(data, offset + 4);
        }

        private static bool StartsWith(byte[] data, byte[] expected)
        {
            return StartsWith(data, 0, expected);
        }

        private static bool StartsWith(byte[] data, int offset, byte[] expected)
        {
            if (offset < 0 || offset + expected.Length > data.Length) return false;
            for (var index = 0; index < expected.Length; index++)
                if (data[offset + index] != expected[index]) return false;
            return true;
        }

        private static int LastIndexOf(byte[] data, byte[] pattern, int limit = -1)
        {
            var maximum = limit < 0 ? data.Length - pattern.Length : Math.Min(limit, data.Length - pattern.Length);
            for (var offset = maximum; offset >= 0; offset--)
                if (StartsWith(data, offset, pattern)) return offset;
            return -1;
        }
    }
}

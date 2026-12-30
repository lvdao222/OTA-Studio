using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Web.Script.Serialization;

namespace OtaStudio
{
    public static class Statuses
    {
        public const string Queued = "queued";
        public const string Preparing = "preparing";
        public const string Accepted = "accepted";
        public const string Downloading = "downloading";
        public const string Stalled = "stalled";
        public const string NeedsRefresh = "needs_refresh";
        public const string Verifying = "verifying";
        public const string Verified = "verified";
        public const string LengthVerified = "length_verified";
        public const string DownloadFailed = "download_failed";
        public const string HashMismatch = "hash_mismatch";
        public const string Stopped = "stopped";
        public const string Unpacking = "unpacking";
        public const string Unpacked = "unpacked";
        public const string UnpackFailed = "unpack_failed";

        public static readonly HashSet<string> Active = new HashSet<string>
        {
            Preparing, Accepted, Downloading, Stalled, Verifying, Unpacking
        };

        public static readonly HashSet<string> Retryable = new HashSet<string>
        {
            NeedsRefresh, DownloadFailed, HashMismatch, Stopped
        };

        public static readonly HashSet<string> Stoppable = new HashSet<string>
        {
            Queued, Preparing, Accepted, Downloading, Stalled
        };

        public static readonly HashSet<string> VerifiedSet = new HashSet<string>
        {
            Verified, LengthVerified, Unpacking, Unpacked, UnpackFailed
        };

        public static string Label(string status)
        {
            switch (status)
            {
                case Queued: return "等待下载";
                case Preparing: return "刷新链接并提交 NDM";
                case Accepted: return "NDM 已接收";
                case Downloading: return "NDM 下载中";
                case Stalled: return "下载已暂停或停滞";
                case NeedsRefresh: return "链接或任务需要刷新";
                case Verifying: return "下载完成，校验中";
                case Verified: return "官方哈希校验通过";
                case LengthVerified: return "长度校验通过（官方未提供哈希）";
                case DownloadFailed: return "NDM 下载失败";
                case HashMismatch: return "文件校验不匹配";
                case Stopped: return "已强制停止";
                case Unpacking: return "lvdao-tool 解包中";
                case Unpacked: return "解包完成";
                case UnpackFailed: return "OTA 已完成，解包失败";
                default: return status;
            }
        }
    }

    public class OtaPackage
    {
        public string Id { get; set; } = "";
        public string Device { get; set; } = "";
        public string Brand { get; set; } = "";
        public string Region { get; set; } = "";
        public string Model { get; set; } = "";
        public string Version { get; set; } = "";
        public string OtaVersion { get; set; } = "";
        public string SourceUrl { get; set; } = "";
        public long Size { get; set; }
        public string Md5 { get; set; } = "";
        public string SecurityPatch { get; set; } = "";
        public string BuildTimestamp { get; set; } = "";
        public long Published { get; set; }
        public string ChangelogUrl { get; set; } = "";
        public string Source { get; set; } = "official";
        public string SourceLabel { get; set; } = "官方 OTA 接口";
        public bool FullConfirmed { get; set; } = true;
        public string FullEvidence { get; set; } = "";
        public long RetrievedAt { get; set; }
    }

    public class DownloadTask
    {
        public string Id { get; set; } = "";
        public OtaPackage Package { get; set; } = new OtaPackage();
        public string SaveRoot { get; set; } = "";
        public bool AutoUnpack { get; set; }
        public string Status { get; set; } = Statuses.Queued;
        public long CreatedAt { get; set; }
        public long UpdatedAt { get; set; }
        public string ResolvedUrl { get; set; } = "";
        public long? ExpiresAt { get; set; }
        public long NdmAfterId { get; set; }
        public long? NdmTaskId { get; set; }
        public string NdmFilename { get; set; } = "";
        public string NdmFolder { get; set; } = "";
        public string TargetPath { get; set; } = "";
        public string UnpackPath { get; set; } = "";
        public long DownloadedSize { get; set; }
        public string VerifiedHash { get; set; } = "";
        public string Error { get; set; } = "";
        public List<string> Logs { get; set; } = new List<string>();
    }

    public class ResolvedLink
    {
        public string Url { get; set; } = "";
        public string FinalUrl { get; set; } = "";
        public long Size { get; set; }
        public string ContentType { get; set; } = "";
        public long? ExpiresAt { get; set; }
        public long CheckedAt { get; set; }
    }

    public class NdmRecord
    {
        public long Id { get; set; }
        public string Url { get; set; } = "";
        public string Filename { get; set; } = "";
        public string Status { get; set; } = "";
        public long ExpectedSize { get; set; }
        public string Folder { get; set; } = "";
        public string Error { get; set; } = "";

        public string Path => System.IO.Path.Combine(Folder, Filename);
        public string NormalizedStatus
        {
            get
            {
                var value = (Status ?? "").Trim().ToLowerInvariant();
                if (value == "complete" || value == "completed" || value == "done" || value == "finished") return "complete";
                if (value == "downloading" || value == "active" || value == "connecting") return "downloading";
                if (value == "paused" || value == "stopped" || value == "waiting" || value == "queued") return "stalled";
                if (value == "error" || value == "failed" || value == "failure" || value == "cancelled" || value == "canceled") return "error";
                return value;
            }
        }
    }

    public class DeviceVariant
    {
        public string Device { get; set; } = "";
        public string Brand { get; set; } = "";
        public string Region { get; set; } = "";
        public string Group { get; set; } = "";
        public string Model { get; set; } = "";
        public string Product { get; set; } = "";
        public string Letter { get; set; } = "";
        public string ReqMode { get; set; } = "manual";
        public int Android { get; set; }
        public string Server { get; set; } = "";
        public string Nv { get; set; } = "";
        public string BaseVersion { get; set; } = "";
    }

    public class QueryResponse
    {
        public List<OtaPackage> Packages { get; set; } = new List<OtaPackage>();
        public List<OtaPackage> Alternatives { get; set; } = new List<OtaPackage>();
        public string Note { get; set; } = "";
    }

    public static class Json
    {
        public static JavaScriptSerializer Serializer { get; } = new JavaScriptSerializer { MaxJsonLength = int.MaxValue };
    }
}

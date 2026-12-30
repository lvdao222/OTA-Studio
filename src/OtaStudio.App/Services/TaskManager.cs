using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace OtaStudio.Services
{
    public class TaskStore
    {
        public int Version { get; set; } = 1;
        public List<DownloadTask> Tasks { get; set; } = new List<DownloadTask>();
    }

    public class TaskManager
    {
        private readonly AppConfig config;
        private readonly object sync = new object();
        private readonly HashSet<string> inProgress = new HashSet<string>();
        private readonly DispatcherTimer timer;
        private List<DownloadTask> tasks = new List<DownloadTask>();
        private readonly LinkResolver resolver = new LinkResolver();

        public event Action TasksChanged;
        public AppConfig Config => config;

        public TaskManager(AppConfig config)
        {
            this.config = config;
            Load();
            timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1200) };
            timer.Tick += (sender, args) => Tick();
            timer.Start();
        }

        public List<DownloadTask> GetTasks()
        {
            lock (sync)
            {
                var payload = Json.Serializer.Serialize(new TaskStore { Tasks = tasks });
                return Json.Serializer.Deserialize<TaskStore>(payload).Tasks;
            }
        }

        public DownloadTask GetTask(string id)
        {
            return GetTasks().FirstOrDefault(item => item.Id == id);
        }

        public DownloadTask AddTask(OtaPackage package, bool autoUnpack)
        {
            if (!package.FullConfirmed) throw new InvalidOperationException("该候选尚未确认是完整 OTA 包，不能自动提交");
            var task = new DownloadTask
            {
                Id = Guid.NewGuid().ToString("N"), Package = package, SaveRoot = config.DownloadRoot,
                AutoUnpack = autoUnpack, Status = Statuses.Queued, CreatedAt = Now(), UpdatedAt = Now()
            };
            AppendLog(task, "已加入下载队列，等待刷新并验证官方链接");
            lock (sync)
            {
                tasks.Insert(0, task);
                SaveLocked();
            }
            Notify();
            Schedule();
            return task;
        }

        public bool RetryTask(string id)
        {
            lock (sync)
            {
                var task = tasks.FirstOrDefault(item => item.Id == id);
                if (task == null || !Statuses.Retryable.Contains(task.Status) || inProgress.Contains(id)) return false;
                task.Status = Statuses.Queued; task.Error = ""; task.NdmTaskId = null; task.NdmAfterId = 0;
                task.NdmFilename = ""; task.NdmFolder = ""; task.ResolvedUrl = ""; task.TargetPath = "";
                task.UpdatedAt = Now();
                AppendLog(task, "用户确认后重新加入队列；不会自动删除旧的 NDM 任务");
                SaveLocked();
            }
            Notify(); Schedule(); return true;
        }

        public bool ForceStopTask(string id)
        {
            lock (sync)
            {
                var task = tasks.FirstOrDefault(item => item.Id == id);
                if (task == null || !Statuses.Stoppable.Contains(task.Status)) return false;
                task.Status = Statuses.Stopped;
                task.Error = "";
                AppendLog(task, "用户强制停止；已冻结 OTA Studio 状态，不再采用 NDM 数据库中的旧状态");
                SaveLocked();
            }
            Notify();
            return true;
        }

        public bool RetryUnpack(string id)
        {
            DownloadTask task;
            lock (sync)
            {
                task = tasks.FirstOrDefault(item => item.Id == id);
                if (task == null || task.Status != Statuses.UnpackFailed || string.IsNullOrEmpty(task.TargetPath)
                    || !File.Exists(task.TargetPath) || inProgress.Contains(id)) return false;
                if (!string.IsNullOrEmpty(task.UnpackPath) && Directory.Exists(task.UnpackPath))
                    task.UnpackPath = UniquePath(task.UnpackPath);
                task.Status = Statuses.Unpacking; task.Error = ""; task.UpdatedAt = Now();
                AppendLog(task, "按用户确认重新启动 lvdao-tool；现有文件与旧输出目录保持不变");
                inProgress.Add(id); SaveLocked();
            }
            Notify(); Task.Run(() => UnpackOnlyWorker(id)); return true;
        }

        public bool RemoveTask(string id)
        {
            lock (sync)
            {
                var task = tasks.FirstOrDefault(item => item.Id == id);
                if (task == null || Statuses.Active.Contains(task.Status) || task.Status == Statuses.Queued
                    || inProgress.Contains(id)) return false;
                tasks.Remove(task); SaveLocked();
            }
            Notify(); return true;
        }

        public void Reschedule() { Schedule(); }

        private void Load()
        {
            if (!File.Exists(config.TasksFile)) return;
            try
            {
                var store = Json.Serializer.Deserialize<TaskStore>(File.ReadAllText(config.TasksFile));
                tasks = store.Tasks ?? new List<DownloadTask>();
                foreach (var task in tasks)
                {
                    if (!task.ExpiresAt.HasValue && !string.IsNullOrEmpty(task.ResolvedUrl))
                        task.ExpiresAt = LinkResolver.ExpiryFromUrl(task.ResolvedUrl);
                    if (task.Status == Statuses.Preparing) task.Status = Statuses.Queued;
                    else if (task.Status == Statuses.Unpacking)
                    {
                        task.Status = Statuses.UnpackFailed;
                        task.Error = "程序在上次解包期间退出，请检查输出目录后手动处理";
                    }
                }
            }
            catch { tasks = new List<DownloadTask>(); }
        }

        private void SaveLocked()
        {
            Directory.CreateDirectory(AppConfig.DataDirectory);
            var temp = config.TasksFile + ".tmp";
            File.WriteAllText(temp, Json.Serializer.Serialize(new TaskStore { Tasks = tasks }));
            if (File.Exists(config.TasksFile)) File.Delete(config.TasksFile);
            File.Move(temp, config.TasksFile);
        }

        private void AppendLog(DownloadTask task, string message)
        {
            task.Logs.Add(DateTime.Now.ToString("HH:mm:ss") + "  " + UrlSafety.RedactText(message));
            if (task.Logs.Count > 80) task.Logs = task.Logs.Skip(task.Logs.Count - 80).ToList();
            task.UpdatedAt = Now();
        }

        private void Set(string id, string status, string log = "", string error = null, bool changed = true)
        {
            lock (sync)
            {
                var task = tasks.FirstOrDefault(item => item.Id == id);
                if (task == null || task.Status == Statuses.Stopped) return;
                task.Status = status;
                if (error != null) task.Error = UrlSafety.RedactText(error);
                if (!string.IsNullOrEmpty(log)) AppendLog(task, log);
                task.UpdatedAt = Now(); SaveLocked();
            }
            if (changed) Notify();
        }

        private void Notify() { var handler = TasksChanged; if (handler != null) handler(); }

        private void Schedule()
        {
            var selected = new List<string>();
            lock (sync)
            {
                var active = tasks.Count(item => Statuses.Active.Contains(item.Status));
                var slots = Math.Max(0, Math.Max(1, config.MaxConcurrent) - active);
                for (int index = tasks.Count - 1; index >= 0 && slots > 0; index--)
                {
                    var task = tasks[index];
                    if (task.Status != Statuses.Queued || inProgress.Contains(task.Id)) continue;
                    task.Status = Statuses.Preparing; task.Error = ""; AppendLog(task, "开始重新解析并验证链接");
                    inProgress.Add(task.Id); SaveLocked(); selected.Add(task.Id); slots--;
                }
            }
            if (selected.Count > 0) Notify();
            foreach (var id in selected) Task.Run(() => SubmitWorker(id));
        }

        private void SubmitWorker(string id)
        {
            try
            {
                var task = GetTask(id);
                if (task == null || IsStopped(id)) return;
                ResolvedLink resolved;
                try { resolved = resolver.Resolve(task.Package.SourceUrl); }
                catch (Exception error) { Set(id, Statuses.NeedsRefresh, "链接验证失败，未提交给 NDM", error.Message); return; }
                if (IsStopped(id)) return;
                var expected = task.Package.Size > 0 ? task.Package.Size : resolved.Size;
                var target = TargetPath(task);
                var ndmName = Path.GetFileNameWithoutExtension(target) + "__ota-" + task.Id.Substring(0, 6) + ".zip";
                NdmBridge bridge;
                long before;
                try
                {
                    bridge = new NdmBridge(config.NdmPort, config.NdmDatabase);
                    if (!bridge.Database.Available) throw new ServiceException("未找到 Neat Download Manager 数据库，请确认已安装并成功运行过 NDM");
                    before = bridge.Database.MaxId();
                    if (IsStopped(id)) return;
                    bridge.Submit(resolved.FinalUrl, ndmName, "OTA Studio · " + task.Package.Model + " · " + task.Package.Version, expected, resolved.ContentType);
                }
                catch (Exception error) { Set(id, Statuses.DownloadFailed, "NDM 投递失败，未切换其他下载器", error.Message); return; }
                lock (sync)
                {
                    var current = tasks.First(item => item.Id == id);
                    if (current.Status == Statuses.Stopped) return;
                    current.ResolvedUrl = resolved.FinalUrl; current.ExpiresAt = resolved.ExpiresAt; current.NdmAfterId = before;
                    current.NdmFilename = ndmName; current.TargetPath = target; current.DownloadedSize = expected;
                    current.Status = Statuses.Accepted; current.UpdatedAt = Now();
                    AppendLog(current, "NDM 已接收任务；官方域名 " + SafeHost(resolved.FinalUrl));
                    SaveLocked();
                }
                Notify();
                var record = bridge.WaitForTask(before, resolved.FinalUrl);
                if (record != null) ApplyNdmRecord(id, record);
            }
            catch (Exception error)
            {
                Set(id, Statuses.DownloadFailed, "下载准备失败", "准备下载任务时发生异常：" + error.Message);
            }
            finally
            {
                bool changed;
                lock (sync) changed = inProgress.Remove(id);
                if (changed) Notify();
                Schedule();
            }
        }

        private bool IsStopped(string id)
        {
            lock (sync)
            {
                var task = tasks.FirstOrDefault(item => item.Id == id);
                return task == null || task.Status == Statuses.Stopped;
            }
        }

        private string TargetPath(DownloadTask task)
        {
            var p = task.Package;
            var root = Path.Combine(task.SaveRoot, Safe(p.Brand), Safe(p.Model), Safe(p.Version), Safe(p.Region));
            var file = Safe(p.Model) + "__" + Safe(p.Version) + "__" + Safe(p.Region) + ".zip";
            return UniquePath(Path.Combine(root, file));
        }

        private void Tick()
        {
            List<DownloadTask> snapshot;
            lock (sync) snapshot = tasks.Select(item => new DownloadTask { Id = item.Id, Status = item.Status, NdmTaskId = item.NdmTaskId, NdmAfterId = item.NdmAfterId, ResolvedUrl = item.ResolvedUrl }).ToList();
            var database = new NdmDatabase(config.NdmDatabase);
            var finalize = new List<string>();
            foreach (var item in snapshot)
            {
                if (item.Status == Statuses.Accepted || item.Status == Statuses.Downloading || item.Status == Statuses.Stalled)
                {
                    var record = item.NdmTaskId.HasValue ? database.FindById(item.NdmTaskId) : null;
                    if (record == null && item.NdmAfterId > 0) record = database.FindNew(item.NdmAfterId, expectedUrl: item.ResolvedUrl);
                    if (record != null) ApplyNdmRecord(item.Id, record);
                }
                else if (item.Status == Statuses.Verifying && item.NdmTaskId.HasValue)
                {
                    lock (sync)
                    {
                        if (inProgress.Contains(item.Id)) continue;
                        inProgress.Add(item.Id);
                    }
                    finalize.Add(item.Id);
                }
            }
            foreach (var id in finalize) Task.Run(() => FinalizeWorker(id));
            Schedule();
        }

        private void ApplyNdmRecord(string id, NdmRecord record)
        {
            var changed = false;
            lock (sync)
            {
                var task = tasks.FirstOrDefault(item => item.Id == id);
                if (task == null || task.Status == Statuses.Stopped || task.Status == Statuses.NeedsRefresh
                    || task.Status == Statuses.DownloadFailed || task.Status == Statuses.HashMismatch) return;
                changed = task.NdmTaskId != record.Id || task.Status != MappedStatus(record.NormalizedStatus);
                task.NdmTaskId = record.Id; task.NdmFilename = record.Filename; task.NdmFolder = record.Folder;
                if (record.ExpectedSize > 0) task.DownloadedSize = record.ExpectedSize;
                if (record.NormalizedStatus == "complete") task.Status = Statuses.Verifying;
                else if (record.NormalizedStatus == "error")
                {
                    var expired = new[] { "403", "404", "expired", "forbidden", "denied" }.Any(word => (record.Error ?? "").ToLowerInvariant().Contains(word));
                    task.Status = expired ? Statuses.NeedsRefresh : Statuses.DownloadFailed;
                    task.Error = UrlSafety.RedactText(string.IsNullOrEmpty(record.Error) ? "NDM 报告下载失败" : record.Error);
                }
                else
                {
                    var mapped = MappedStatus(record.NormalizedStatus);
                    if (mapped != null) { task.Status = mapped; task.Error = ""; }
                }
                task.UpdatedAt = Now();
                if (changed) AppendLog(task, "NDM 状态：" + (string.IsNullOrEmpty(record.Status) ? record.NormalizedStatus : record.Status));
                SaveLocked();
            }
            if (changed) Notify();
        }

        private static string MappedStatus(string status)
        {
            if (status == "downloading") return Statuses.Downloading;
            if (status == "stalled") return Statuses.Stalled;
            if (status == "complete") return Statuses.Verifying;
            return null;
        }

        private void FinalizeWorker(string id)
        {
            try
            {
                var task = GetTask(id);
                if (task == null || !task.NdmTaskId.HasValue) return;
                var record = new NdmBridge(config.NdmPort, config.NdmDatabase).Database.FindById(task.NdmTaskId);
                if (record == null) { Set(id, Statuses.DownloadFailed, "无法找到已完成的下载文件", "NDM 数据库中的任务记录已不存在"); return; }
                var source = record.Path;
                for (int index = 0; index < 30 && !File.Exists(source); index++) Thread.Sleep(500);
                if (!File.Exists(source)) { Set(id, Statuses.DownloadFailed, "未找到 NDM 落盘文件", "NDM 报告完成，但找不到文件：" + source); return; }
                var target = UniquePath(string.IsNullOrEmpty(task.TargetPath) ? TargetPath(task) : task.TargetPath);
                Directory.CreateDirectory(Path.GetDirectoryName(target));
                File.Copy(source, target, false);
                File.Delete(source);
                var size = new FileInfo(target).Length;
                var expected = task.Package.Size > 0 ? task.Package.Size : record.ExpectedSize;
                lock (sync)
                {
                    var current = tasks.First(item => item.Id == id);
                    current.TargetPath = target; current.DownloadedSize = size; current.UpdatedAt = Now();
                }
                if (expected > 0 && size != expected)
                {
                    Set(id, Statuses.HashMismatch, "已归档但不通过长度校验：" + target, "文件长度不匹配：期望 " + expected + " 字节，实际 " + size + " 字节"); return;
                }
                Set(id, Statuses.Verifying, "NDM 下载完成，已归档到目标目录，开始校验");
                if (!string.IsNullOrEmpty(task.Package.Md5))
                {
                    var actual = Md5File(target);
                    lock (sync) tasks.First(item => item.Id == id).VerifiedHash = actual;
                    if (!string.Equals(actual, task.Package.Md5, StringComparison.OrdinalIgnoreCase))
                    {
                        Set(id, Statuses.HashMismatch, "MD5 校验失败，文件保留供诊断", "MD5 不匹配：官方值 " + task.Package.Md5.ToLowerInvariant() + "，实际 " + actual); return;
                    }
                    Set(id, Statuses.Verified, "MD5 校验通过：" + actual, changed: false);
                }
                else Set(id, Statuses.LengthVerified, "官方未提供内容哈希，仅完成文件长度校验", changed: false);
                if (!task.AutoUnpack) { Notify(); return; }
                var output = Path.Combine(task.SaveRoot, Safe(task.Package.Brand), Safe(task.Package.Model), Safe(task.Package.Version), "unpacked_" + Safe(task.Package.Region));
                lock (sync)
                {
                    var current = tasks.First(item => item.Id == id);
                    current.UnpackPath = output; current.Status = Statuses.Unpacking;
                    AppendLog(current, "启动 lvdao-tool 解出全部可用分区"); current.UpdatedAt = Now(); SaveLocked();
                }
                Notify();
                RunUnpackAndSet(id, target, output);
            }
            catch (Exception error) { Set(id, Statuses.DownloadFailed, "下载后处理发生异常", "归档或校验失败：" + error.Message); }
            finally
            {
                lock (sync) inProgress.Remove(id);
                Schedule();
            }
        }

        private void UnpackOnlyWorker(string id)
        {
            try
            {
                var task = GetTask(id);
                if (task != null) RunUnpackAndSet(id, task.TargetPath, task.UnpackPath);
            }
            catch (Exception error) { Set(id, Statuses.UnpackFailed, "重新解包失败", "解包阶段发生异常：" + error.Message); }
            finally
            {
                lock (sync) inProgress.Remove(id);
                Schedule();
            }
        }

        private void RunUnpackAndSet(string id, string source, string output)
        {
            string log;
            if (UnpackService.Run(config.LvdaoPath, config.LvdaoArgsTemplate, source, output, out log))
                Set(id, Statuses.Unpacked, log);
            else
                Set(id, Statuses.UnpackFailed, log, "解包失败；OTA 文件保持完整并已通过下载校验");
        }

        private static string Md5File(string path)
        {
            using (var md5 = MD5.Create())
            using (var stream = File.OpenRead(path))
                return string.Concat(md5.ComputeHash(stream).Select(item => item.ToString("x2")));
        }

        private static string Safe(string value)
        {
            var cleaned = Regex.Replace(value ?? "", "[<>:\"/\\\\|?*\\x00-\\x1f]", "_").Trim().TrimEnd('.');
            if (string.IsNullOrEmpty(cleaned)) cleaned = "Unknown";
            var reserved = new[] { "CON","PRN","AUX","NUL","COM1","COM2","COM3","COM4","COM5","COM6","COM7","COM8","COM9","LPT1","LPT2","LPT3","LPT4","LPT5","LPT6","LPT7","LPT8","LPT9" };
            if (reserved.Contains(cleaned.ToUpperInvariant())) cleaned = "_" + cleaned;
            return cleaned.Length > 120 ? cleaned.Substring(0, 120) : cleaned;
        }

        private static string UniquePath(string path)
        {
            if (!File.Exists(path) && !Directory.Exists(path)) return path;
            var isDirectoryStyle = string.IsNullOrEmpty(Path.GetExtension(path));
            for (int index = 2; index < 10000; index++)
            {
                var candidate = isDirectoryStyle ? path + " (" + index + ")" : Path.Combine(Path.GetDirectoryName(path), Path.GetFileNameWithoutExtension(path) + " (" + index + ")" + Path.GetExtension(path));
                if (!File.Exists(candidate) && !Directory.Exists(candidate)) return candidate;
            }
            throw new IOException("无法为文件生成不冲突的名称");
        }

        private static string SafeHost(string url)
        {
            Uri uri;
            return Uri.TryCreate(url, UriKind.Absolute, out uri) ? uri.Host : "<已隐藏>";
        }

        public static long Now() => DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    }
}

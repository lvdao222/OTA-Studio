using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using OtaStudio.Services;

namespace OtaStudio.UI
{
    public partial class TasksPage : UserControl
    {
        private readonly TaskManager manager;
        private readonly DispatcherTimer subtitleTimer;
        private readonly DispatcherTimer expiryTimer;
        private readonly Dictionary<string, ExpiryLabel> expiryLabels = new Dictionary<string, ExpiryLabel>();

        private class ExpiryLabel
        {
            public TextBlock Text { get; set; }
            public long ExpiresAt { get; set; }
        }

        public TasksPage(TaskManager manager)
        {
            InitializeComponent();
            this.manager = manager;
            subtitleTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(6) };
            subtitleTimer.Tick += (sender, args) =>
            {
                subtitleTimer.Stop();
                Subtitle.Text = "由 NDM 执行下载；OTA Studio 负责链接、归档、校验与可选解包";
            };
            expiryTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
            expiryTimer.Tick += (sender, args) => UpdateExpiryCountdowns();
            expiryTimer.Start();
            Refresh();
        }

        public void Flash(string message)
        {
            Subtitle.Text = message;
            subtitleTimer.Stop();
            subtitleTimer.Start();
        }

        public void Refresh()
        {
            var tasks = manager.GetTasks();
            TaskList.Children.Clear();
            expiryLabels.Clear();
            EmptyCard.Visibility = tasks.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
            var active = tasks.Count(item => Statuses.Active.Contains(item.Status) || item.Status == Statuses.Queued);
            ActiveBadgeText.Text = active + " 个进行中";
            foreach (var task in tasks) TaskList.Children.Add(BuildCard(task));
        }

        private UIElement BuildCard(DownloadTask task)
        {
            var card = new Border
            {
                Style = (Style)FindResource("Card"), Padding = new Thickness(22), Margin = new Thickness(0, 0, 0, 14)
            };
            var stack = new StackPanel();
            card.Child = stack;

            var top = new StackPanel { Orientation = Orientation.Horizontal };
            top.Children.Add(Badge(task.Package.Brand.ToUpperInvariant(), "AccentBrush", "Surface3Brush"));
            top.Children.Add(Badge(task.Package.Region, "MutedBrush", "Surface2Brush"));
            top.Children.Add(Badge(Statuses.Label(task.Status), ToneBrush(task.Status), "Surface3Brush"));
            stack.Children.Add(top);

            stack.Children.Add(new TextBlock
            {
                Text = task.Package.Version, Style = (Style)FindResource("VersionTitle"), Margin = new Thickness(0, 13, 0, 0)
            });
            var subtitle = task.Package.Device + "  ·  " + task.Package.Model + "  ·  " + QueryPage.FormatSize(task.Package.Size) + "  ·  " + task.Package.SourceLabel;
            stack.Children.Add(new TextBlock
            {
                Text = subtitle, Foreground = Brush("MutedBrush"), FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 4, 0, 0)
            });
            var expiresAt = task.ExpiresAt ?? LinkResolver.ExpiryFromUrl(task.ResolvedUrl);
            if (expiresAt.HasValue && !Statuses.VerifiedSet.Contains(task.Status))
            {
                var expiry = new TextBlock { Margin = new Thickness(0, 5, 0, 0), FontSize = 11, FontWeight = FontWeights.SemiBold };
                stack.Children.Add(expiry);
                expiryLabels[task.Id] = new ExpiryLabel { Text = expiry, ExpiresAt = expiresAt.Value };
                UpdateExpiryLabel(expiryLabels[task.Id]);
            }
            var progress = new ProgressBar { Margin = new Thickness(0, 13, 0, 0), Value = Statuses.VerifiedSet.Contains(task.Status) ? 100 : Statuses.Active.Contains(task.Status) ? 55 : 0 };
            stack.Children.Add(progress);

            string detail;
            if (task.Status == Statuses.Accepted) detail = "WebSocket 已投递；正在等待 NDM 创建下载记录。";
            else if (task.Status == Statuses.Downloading) detail = "NDM 正在执行下载。该状态直接读取自 NDM 本机任务记录。";
            else if (task.Status == Statuses.Stalled) detail = "NDM 报告任务暂停、停止或排队；应用不会自动删除或重复投递。";
            else if (task.Status == Statuses.Stopped) detail = "已强制停止。此任务不再采用 NDM 数据库中的旧状态；不会自动删除 NDM 任务或已下载的部分文件。";
            else if (task.Status == Statuses.Verified) detail = "官方 MD5 校验通过。";
            else if (task.Status == Statuses.LengthVerified) detail = "文件长度校验通过；官方未提供内容哈希。";
            else if (task.Status == Statuses.Unpacked) detail = "OTA 文件完成校验并已通过 lvdao-tool 解包。";
            else if (task.Status == Statuses.UnpackFailed) detail = "OTA 下载和完整性校验没有问题；仅解包阶段失败，可在排除工具问题后重试解包。";
            else detail = string.IsNullOrEmpty(task.Error) ? "等待队列调度。" : task.Error;
            var isError = task.Status == Statuses.DownloadFailed || task.Status == Statuses.HashMismatch || task.Status == Statuses.NeedsRefresh || task.Status == Statuses.UnpackFailed;
            stack.Children.Add(new TextBlock
            {
                Text = detail, Foreground = Brush(isError ? "DangerBrush" : "MutedBrush"), Margin = new Thickness(0, 10, 0, 0)
            });
            if (!string.IsNullOrEmpty(task.TargetPath))
                stack.Children.Add(new TextBlock
                {
                    Text = task.TargetPath, Style = (Style)FindResource("MonoText"), Margin = new Thickness(0, 8, 0, 0)
                });
            if (task.Logs.Count > 0)
                stack.Children.Add(new TextBlock
                {
                    Text = task.Logs.Last(), Foreground = Brush("FaintBrush"), FontSize = 11, Margin = new Thickness(0, 7, 0, 0)
                });

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 0) };
            if (Statuses.Stoppable.Contains(task.Status))
            {
                var stop = ActionButton("强制停止", () =>
                {
                    var answer = MessageBox.Show(
                        "强制停止只会结束 OTA Studio 中的任务状态，不会删除 NDM 任务或已下载的部分文件。\n\n"
                        + "如果 NDM 仍在下载，请先在 NDM 中停止。是否继续？",
                        "强制停止下载", MessageBoxButton.YesNo, MessageBoxImage.Warning);
                    if (answer == MessageBoxResult.Yes) manager.ForceStopTask(task.Id);
                });
                stop.ToolTip = "不再采用 NDM 数据库里残留的“下载中”状态";
                buttons.Children.Add(stop);
            }
            if (Statuses.Retryable.Contains(task.Status))
                buttons.Children.Add(ActionButton(task.Status == Statuses.NeedsRefresh ? "刷新链接并新建任务" : "重新下载", () => manager.RetryTask(task.Id)));
            if (task.Status == Statuses.UnpackFailed)
                buttons.Children.Add(ActionButton("重新解包", () => manager.RetryUnpack(task.Id)));
            if (!string.IsNullOrEmpty(task.TargetPath) && File.Exists(task.TargetPath))
                buttons.Children.Add(ActionButton("打开所在位置", () => OpenPath(task.TargetPath)));
            if (!string.IsNullOrEmpty(task.ResolvedUrl))
                buttons.Children.Add(ActionButton("复制当前链接", () => Clipboard.SetText(task.ResolvedUrl)));
            if (!Statuses.Active.Contains(task.Status) && task.Status != Statuses.Queued)
            {
                var remove = ActionButton("移除记录", () => manager.RemoveTask(task.Id));
                remove.Style = (Style)FindResource("GhostButton"); remove.ToolTip = "只移除任务记录，不会删除已经下载或解包的文件";
                buttons.Children.Add(remove);
            }
            stack.Children.Add(buttons);
            return card;
        }

        private void UpdateExpiryCountdowns()
        {
            foreach (var item in expiryLabels.Values) UpdateExpiryLabel(item);
        }

        private void UpdateExpiryLabel(ExpiryLabel item)
        {
            if (item == null || item.Text == null) return;
            var remaining = item.ExpiresAt - DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            if (remaining <= 0)
            {
                item.Text.Foreground = Brush("DangerBrush");
                item.Text.Text = "下载签名已过期 " + Duration(-remaining)
                    + " · 已建立的连接可能继续，但 NDM 续传或重试会使用失效链接";
                return;
            }
            if (remaining <= 300) item.Text.Foreground = Brush("WarningBrush");
            else item.Text.Foreground = Brush("MutedBrush");
            item.Text.Text = "下载签名剩余 " + Duration(remaining)
                + " · 到期时间 " + QueryPage.FormatTime(item.ExpiresAt * 1000)
                + (remaining <= 300 ? " · 建议尽快完成或停止后刷新链接" : "");
        }

        private static string Duration(long seconds)
        {
            if (seconds < 0) seconds = 0;
            var span = TimeSpan.FromSeconds(seconds);
            return span.TotalHours >= 1
                ? ((int)span.TotalHours).ToString("00") + ":" + span.Minutes.ToString("00") + ":" + span.Seconds.ToString("00")
                : span.Minutes.ToString("00") + ":" + span.Seconds.ToString("00");
        }

        private UIElement Badge(string text, string foregroundKey, string backgroundKey)
        {
            return new Border
            {
                Background = Brush(backgroundKey), CornerRadius = new CornerRadius(10), Padding = new Thickness(10, 5, 10, 5),
                Margin = new Thickness(0, 0, 7, 0), Child = new TextBlock
                {
                    Text = text, Foreground = Brush(foregroundKey), FontSize = 12, FontWeight = FontWeights.Bold,
                    TextWrapping = TextWrapping.NoWrap
                }
            };
        }

        private static string ToneBrush(string status)
        {
            if (status == Statuses.Verified || status == Statuses.LengthVerified || status == Statuses.Unpacked) return "SuccessBrush";
            if (status == Statuses.NeedsRefresh || status == Statuses.Stalled || status == Statuses.Stopped || status == Statuses.UnpackFailed) return "WarningBrush";
            if (status == Statuses.DownloadFailed || status == Statuses.HashMismatch) return "DangerBrush";
            if (status == Statuses.Accepted || status == Statuses.Downloading || status == Statuses.Unpacking) return "AccentBrush";
            return "MutedBrush";
        }

        private Button ActionButton(string text, Action action)
        {
            var button = new Button { Content = text, Style = (Style)FindResource("BaseButton"), Margin = new Thickness(0, 0, 8, 0) };
            button.Click += (sender, args) => action();
            return button;
        }

        private void OpenPath(string path)
        {
            var folder = Directory.Exists(path) ? path : Path.GetDirectoryName(path);
            Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + path + "\"") { UseShellExecute = true });
        }

        private Brush Brush(string key) { return (Brush)FindResource(key); }
    }
}

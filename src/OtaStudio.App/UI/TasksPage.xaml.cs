using System;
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
            if (task.ExpiresAt.HasValue) subtitle += "  ·  已解析链接有效至 " + QueryPage.FormatTime(task.ExpiresAt.Value * 1000);
            stack.Children.Add(new TextBlock
            {
                Text = subtitle, Foreground = Brush("MutedBrush"), FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 4, 0, 0)
            });
            var progress = new ProgressBar { Margin = new Thickness(0, 13, 0, 0), Value = Statuses.VerifiedSet.Contains(task.Status) ? 100 : Statuses.Active.Contains(task.Status) ? 55 : 0 };
            stack.Children.Add(progress);

            string detail;
            if (task.Status == Statuses.Accepted) detail = "WebSocket 已投递；正在等待 NDM 创建下载记录。";
            else if (task.Status == Statuses.Downloading) detail = "NDM 正在执行下载。该状态直接读取自 NDM 本机任务记录。";
            else if (task.Status == Statuses.Stalled) detail = "NDM 报告任务暂停、停止或排队；应用不会自动删除或重复投递。";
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
            if (status == Statuses.NeedsRefresh || status == Statuses.Stalled || status == Statuses.UnpackFailed) return "WarningBrush";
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

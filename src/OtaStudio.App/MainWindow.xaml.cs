using System;
using System.ComponentModel;
using System.IO;
using System.Windows;
using OtaStudio.Services;
using OtaStudio.UI;

namespace OtaStudio
{
    public partial class MainWindow : Window
    {
        private readonly AppConfig config;
        private readonly OtaQueryService query;
        private readonly TaskManager tasks;
        private readonly QueryPage queryPage;
        private readonly TasksPage tasksPage;
        private readonly SettingsPage settingsPage;
        private readonly SourceUpdateService sources;

        public MainWindow(AppConfig config, OtaQueryService query, TaskManager tasks, SourceUpdateService sources)
        {
            InitializeComponent();
            this.config = config;
            this.query = query;
            this.tasks = tasks;
            this.sources = sources;
            Width = config.WindowWidth;
            Height = config.WindowHeight;
            queryPage = new QueryPage(config, query);
            tasksPage = new TasksPage(tasks);
            settingsPage = new SettingsPage(config);
            queryPage.DownloadRequested += QueryPage_DownloadRequested;
            settingsPage.ThemeRequested += theme => ((App)Application.Current).ApplyTheme(theme);
            settingsPage.SettingsSaved += SettingsPage_SettingsSaved;
            tasks.TasksChanged += () => Dispatcher.Invoke(tasksPage.Refresh);
            ContentHost.Content = queryPage;
            VersionText.Text = "版本 " + AppInfo.Version + "  ·  .NET Framework 4.8";
            RefreshNdmBadge();
            RefreshSourceDate();
            sources.StatusChanged += status => Dispatcher.BeginInvoke(
                new Action(() => ApplySourceStatus(status)));
        }

        public void ApplySourceUpdate()
        {
            queryPage.ApplySourceUpdate();
            RefreshSourceDate();
        }

        private async void SourceRefresh_Click(object sender, RoutedEventArgs e)
        {
            await sources.RefreshAsync();
        }

        private void ApplySourceStatus(SourceUpdateStatus status)
        {
            SourceRefreshButton.IsEnabled = !status.Updating;
            SourceStatusText.Text = status.Message;
            SourceStatusText.Foreground = (System.Windows.Media.Brush)FindResource(
                status.Updating ? "MutedBrush" : status.Success ? "SuccessBrush" : "WarningBrush");
            if (status.Updating && SourceRefreshButton != null)
                SourceRefreshButton.Content = "更新中";
            else if (SourceRefreshButton != null)
                SourceRefreshButton.Content = "刷新";
            if (!string.IsNullOrEmpty(status.Metadata.LastSuccessUtc)) RefreshSourceDate();
        }

        private void RefreshSourceDate()
        {
            DateTime date;
            if (DateTime.TryParse(sources.Metadata.LastSuccessUtc, null,
                System.Globalization.DateTimeStyles.RoundtripKind, out date))
            {
                SourceDateText.Text = "数据更新 " + date.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
                SourceDateText.ToolTip = sources.Metadata.MirrorName + " · "
                    + sources.Metadata.ModelEntries + " 个机型条目 · " + sources.Metadata.ArbModels + " 个 ARB 型号";
            }
            else
            {
                SourceDateText.Text = "当前使用内置数据";
                SourceDateText.ToolTip = "点击刷新可测速并下载最新数据";
            }
        }

        private void QueryNav_Checked(object sender, RoutedEventArgs e)
        {
            if (!IsLoaded || ContentHost == null) return;
            ContentHost.Content = queryPage;
        }

        private void TasksNav_Checked(object sender, RoutedEventArgs e)
        {
            if (!IsLoaded || ContentHost == null) return;
            tasksPage.Refresh();
            ContentHost.Content = tasksPage;
        }

        private void SettingsNav_Checked(object sender, RoutedEventArgs e)
        {
            if (!IsLoaded || ContentHost == null) return;
            RefreshNdmBadge();
            ContentHost.Content = settingsPage;
        }

        private void QueryPage_DownloadRequested(OtaPackage package, bool autoUnpack)
        {
            if (!new NdmDatabase(config.NdmDatabase).Available)
            {
                MessageBox.Show(this,
                    "找不到 Neat Download Manager 的本机数据库。请先启动并完成一次 NDM 初始化，再在设置中确认 NeatDB.db 路径。\n\n本程序不会切换到其他下载器。",
                    "未检测到 NDM", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            try { tasks.AddTask(package, autoUnpack); }
            catch (Exception error)
            {
                MessageBox.Show(this, error.Message, "无法加入队列", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            tasksPage.Flash("已加入队列：" + package.Model + " · " + package.Version + "；将在提交前重新验证链接。");
            TasksNav.IsChecked = true;
            ContentHost.Content = tasksPage;
        }

        private void SettingsPage_SettingsSaved()
        {
            query.Reference.AllowReference = config.UseReferenceFallback;
            tasks.Reschedule();
            RefreshNdmBadge();
        }

        private void RefreshNdmBadge()
        {
            var exists = new NdmDatabase(config.NdmDatabase).Available;
            NdmStatusText.Text = exists ? "● 已检测到本机 NDM" : "○ 未检测到 NeatDB.db";
            NdmStatusText.Foreground = (System.Windows.Media.Brush)FindResource(exists ? "SuccessBrush" : "WarningBrush");
        }

        protected override void OnClosing(CancelEventArgs e)
        {
            config.WindowWidth = Width;
            config.WindowHeight = Height;
            config.Save();
            base.OnClosing(e);
        }
    }
}

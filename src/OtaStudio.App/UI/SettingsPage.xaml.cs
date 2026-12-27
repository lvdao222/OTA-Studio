using System;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Navigation;
using Microsoft.Win32;
using OtaStudio.Services;

namespace OtaStudio.UI
{
    public partial class SettingsPage : UserControl
    {
        private readonly AppConfig config;
        private readonly AppUpdateService updateService = new AppUpdateService();
        public event Action<string> ThemeRequested;
        public event Action SettingsSaved;

        public SettingsPage(AppConfig config)
        {
            InitializeComponent();
            this.config = config;
            DownloadRootInput.Text = config.DownloadRoot;
            NdmPortInput.Text = config.NdmPort.ToString();
            NdmDatabaseInput.Text = config.NdmDatabase;
            ConcurrentInput.Text = config.MaxConcurrent.ToString();
            AutoUnpackCheck.IsChecked = config.AutoUnpack;
            LvdaoPathInput.Text = config.LvdaoPath;
            LvdaoTemplateInput.Text = config.LvdaoArgsTemplate;
            ReferenceCheck.IsChecked = config.UseReferenceFallback;
            SourceUpdateCheck.IsChecked = config.AutoUpdateSources;
            foreach (var item in ThemeCombo.Items)
            {
                if (item is ComboBoxItem && Convert.ToString(((ComboBoxItem)item).Tag) == config.Theme) ThemeCombo.SelectedItem = item;
            }
            if (ThemeCombo.SelectedIndex < 0) ThemeCombo.SelectedIndex = 0;
            UpdateNdmStatus(config.NdmDatabase);
            AboutVersionText.Text = "版本 " + AppInfo.Version;
        }

        private void BrowseRoot_Click(object sender, RoutedEventArgs e)
        {
            using (var dialog = new System.Windows.Forms.FolderBrowserDialog { SelectedPath = DownloadRootInput.Text })
                if (dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK) DownloadRootInput.Text = dialog.SelectedPath;
        }

        private void BrowseDatabase_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFileDialog { Filter = "NDM 数据库 (*.db)|*.db|所有文件 (*.*)|*.*", FileName = Path.GetFileName(NdmDatabaseInput.Text) };
            if (dialog.ShowDialog() == true) { NdmDatabaseInput.Text = dialog.FileName; UpdateNdmStatus(dialog.FileName); }
        }

        private void BrowseLvdao_Click(object sender, RoutedEventArgs e)
        {
            var dialog = new OpenFileDialog { Filter = "可执行文件 (*.exe)|*.exe|所有文件 (*.*)|*.*" };
            if (dialog.ShowDialog() == true) LvdaoPathInput.Text = dialog.FileName;
        }

        private void UpdateNdmStatus(string path)
        {
            var exists = new NdmDatabase(path).Available;
            NdmBadgeText.Text = exists ? "已检测到 NDM" : "未检测到 NDM";
            NdmBadgeText.Foreground = (System.Windows.Media.Brush)FindResource(exists ? "SuccessBrush" : "DangerBrush");
        }

        private void SaveButton_Click(object sender, RoutedEventArgs e)
        {
            var root = DownloadRootInput.Text.Trim();
            if (string.IsNullOrEmpty(root)) { Fail("保存位置不能为空。"); return; }
            try { Directory.CreateDirectory(root); }
            catch (Exception error) { Fail("无法创建保存目录：" + error.Message); return; }
            var template = LvdaoTemplateInput.Text.Trim();
            if (!template.Contains("{input}") || !template.Contains("{output}")) { Fail("命令模板必须包含 {input} 与 {output}。"); return; }
            int port, concurrent;
            if (!int.TryParse(NdmPortInput.Text.Trim(), out port) || port < 1 || port > 65535) { Fail("NDM 端口必须在 1–65535 之间。"); return; }
            if (!int.TryParse(ConcurrentInput.Text.Trim(), out concurrent) || concurrent < 1 || concurrent > 8) { Fail("同时下载任务数必须在 1–8 之间。"); return; }
            config.DownloadRoot = root; config.NdmPort = port; config.NdmDatabase = NdmDatabaseInput.Text.Trim();
            config.MaxConcurrent = concurrent; config.AutoUnpack = AutoUnpackCheck.IsChecked == true;
            config.LvdaoPath = LvdaoPathInput.Text.Trim(); config.LvdaoArgsTemplate = template;
            config.UseReferenceFallback = ReferenceCheck.IsChecked == true;
            config.AutoUpdateSources = SourceUpdateCheck.IsChecked == true;
            var theme = ThemeCombo.SelectedItem as ComboBoxItem;
            config.Theme = theme == null ? "system" : Convert.ToString(theme.Tag);
            config.Save(); UpdateNdmStatus(config.NdmDatabase);
            SaveHint.Text = "设置已保存并立即生效。"; SaveHint.Foreground = (System.Windows.Media.Brush)FindResource("SuccessBrush");
            ThemeRequested?.Invoke(config.Theme); SettingsSaved?.Invoke();
        }

        private void Fail(string message)
        {
            SaveHint.Text = message; SaveHint.Foreground = (System.Windows.Media.Brush)FindResource("DangerBrush");
        }

        private void Hyperlink_RequestNavigate(object sender, RequestNavigateEventArgs e)
        {
            Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true }); e.Handled = true;
        }

        private void OpenGitHub_Click(object sender, RoutedEventArgs e)
        {
            OpenUrl(AppInfo.GitHubUrl);
        }

        private void OpenLanzou_Click(object sender, RoutedEventArgs e)
        {
            OpenUrl(AppInfo.LanzouUrl);
        }

        private async void GetLatestVersion_Click(object sender, RoutedEventArgs e)
        {
            GetLatestVersionButton.IsEnabled = false;
            GetLatestVersionButton.Content = "正在检查…";
            UpdateStatusText.Foreground = (System.Windows.Media.Brush)FindResource("MutedBrush");
            UpdateStatusText.Text = "正在连接 GitHub Releases…";
            try
            {
                var result = await updateService.CheckAsync();
                if (!string.IsNullOrEmpty(result.Error))
                {
                    UpdateStatusText.Foreground = (System.Windows.Media.Brush)FindResource("WarningBrush");
                    UpdateStatusText.Text = "检查更新失败：" + result.Error;
                    return;
                }
                if (!result.HasUpdate)
                {
                    UpdateStatusText.Foreground = (System.Windows.Media.Brush)FindResource("SuccessBrush");
                    UpdateStatusText.Text = "当前已是最新版本 v" + result.CurrentVersion;
                    return;
                }
                UpdateStatusText.Foreground = (System.Windows.Media.Brush)FindResource("SuccessBrush");
                UpdateStatusText.Text = "发现新版本 v" + result.LatestVersion + "，正在打开下载页面…";
                OpenUrl(string.IsNullOrEmpty(result.DownloadUrl) ? result.ReleaseUrl : result.DownloadUrl);
            }
            catch (Exception error)
            {
                UpdateStatusText.Foreground = (System.Windows.Media.Brush)FindResource("WarningBrush");
                UpdateStatusText.Text = "检查更新失败：" + error.Message;
            }
            finally
            {
                GetLatestVersionButton.IsEnabled = true;
                GetLatestVersionButton.Content = "获取新版本";
            }
        }

        private static void OpenUrl(string url)
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
    }
}

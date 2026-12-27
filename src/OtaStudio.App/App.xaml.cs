using System;
using System.Collections.Generic;
using System.IO;
using System.Windows;
using System.Windows.Media;
using OtaStudio.Services;

namespace OtaStudio
{
    public partial class App : Application
    {
        protected override void OnStartup(StartupEventArgs e)
        {
            base.OnStartup(e);
            if (e.Args.Length >= 2 && string.Equals(e.Args[0], "--self-test", StringComparison.OrdinalIgnoreCase))
            {
                try { File.WriteAllText(e.Args[1], SelfTest.Run(), System.Text.Encoding.UTF8); }
                catch (Exception error) { File.WriteAllText(e.Args[1], "FAIL: " + error, System.Text.Encoding.UTF8); }
                Shutdown(0);
                return;
            }
            var config = AppConfig.Load();
            ApplyTheme(config.Theme);
            var catalog = new CatalogService();
            var reference = new ReferenceCatalogService(config.ReferenceCatalogUrl) { AllowReference = config.UseReferenceFallback };
            var modelIndex = new ModelIndexService();
            var query = new OtaQueryService(catalog, new OfficialOtaService(catalog), reference, modelIndex);
            var tasks = new TaskManager(config);
            var sources = new SourceUpdateService(config);
            var window = new MainWindow(config, query, tasks, sources);
            MainWindow = window;
            sources.Completed += success => Dispatcher.BeginInvoke(new Action(() =>
            {
                if (!success) return;
                modelIndex.ReloadFromCache();
                query.RefreshModelIndex();
                window.ApplySourceUpdate();
            }));
            window.Show();
            _ = sources.UpdateIfDueAsync();
        }

        public void ApplyTheme(string theme)
        {
            bool dark;
            if (theme == "dark") dark = true;
            else if (theme == "light") dark = false;
            else
            {
                var value = 0;
                try
                {
                    using (var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                        value = Convert.ToInt32(key == null ? 0 : key.GetValue("AppsUseLightTheme", 0));
                }
                catch { value = 0; }
                dark = value == 0;
            }
            var colors = dark ? new Dictionary<string, string>
            {
                {"BgBrush","#071011"},{"SidebarBrush","#0A1516"},{"SurfaceBrush","#101C1E"},{"Surface2Brush","#152629"},
                {"Surface3Brush","#1B3033"},{"BorderBrush","#203638"},{"TextBrush","#F1F7F5"},{"MutedBrush","#91A7A4"},
                {"FaintBrush","#607774"},{"AccentBrush","#39D9BE"},{"AccentHoverBrush","#55E6CE"},{"AccentInkBrush","#04211C"},
                {"SuccessBrush","#55D98B"},{"WarningBrush","#F5BD62"},{"DangerBrush","#FF7777"}
            } : new Dictionary<string, string>
            {
                {"BgBrush","#F1F6F4"},{"SidebarBrush","#FAFCFB"},{"SurfaceBrush","#FFFFFF"},{"Surface2Brush","#F3F8F6"},
                {"Surface3Brush","#E8F1EE"},{"BorderBrush","#DCE9E5"},{"TextBrush","#14211F"},{"MutedBrush","#60736F"},
                {"FaintBrush","#8DA09C"},{"AccentBrush","#0EAD94"},{"AccentHoverBrush","#0A9B85"},{"AccentInkBrush","#FFFFFF"},
                {"SuccessBrush","#17965A"},{"WarningBrush","#B6750A"},{"DangerBrush","#D54646"}
            };
            foreach (var pair in colors)
                Resources[pair.Key] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(pair.Value));
        }
    }
}

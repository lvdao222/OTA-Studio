using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using OtaStudio.Services;

namespace OtaStudio.UI
{
    public partial class QueryPage : UserControl
    {
        private readonly AppConfig config;
        private readonly OtaQueryService service;
        private readonly ArbIndexService arbIndex = new ArbIndexService();
        private readonly RemoteArbChecker remoteArb = new RemoteArbChecker();
        private readonly RemoteImageService imageService = new RemoteImageService();
        private CancellationTokenSource imageOperation;
        private int imageOperationVersion;
        private static readonly string[] CommonImageOrder = { "init_boot", "boot", "vendor_boot", "dtbo", "recovery" };
        private List<OtaPartitionInfo> otherImagePartitions = new List<OtaPartitionInfo>();
        private OtaPartitionInfo selectedImagePartition;
        private bool suppressImageSelection;
        private List<DeviceChoice> choices = new List<DeviceChoice>();
        private List<OtaPackage> alternatives = new List<OtaPackage>();
        private OtaPackage currentPackage;
        private DeviceChoice selectedChoice;
        private readonly Dictionary<string, List<DeviceChoice>> defaultChoiceCache = new Dictionary<string, List<DeviceChoice>>();
        private readonly DispatcherTimer searchTimer;
        private readonly DispatcherTimer versionTimer;
        private readonly List<OtaPackage> versionChoices = new List<OtaPackage>();
        private List<OtaPackage> visibleVersionChoices = new List<OtaPackage>();
        private bool suppressSearch;
        private bool suppressBrandChange;
        private bool suppressSelectionCommit;
        private bool suppressVersionCommit;
        private bool suppressVersionText;
        private bool suppressRegionReload;
        private bool suppressSkuChange;
        private int queryRequestId;
        private int searchVersion;
        private int versionLoadId;
        private string versionPlaceholderText = "选择机型和地区后加载版本索引";
        public event Action<OtaPackage, bool> DownloadRequested;

        public void ApplySourceUpdate()
        {
            defaultChoiceCache.Clear();
            service.RefreshModelIndex();
            arbIndex.Invalidate();
            if (currentPackage != null) _ = LoadArbAsync(currentPackage);
            var region = RegionCombo.SelectedItem as string;
            if (selectedChoice != null && !string.IsNullOrEmpty(region)
                && UpdateSkuOptions(selectedChoice, region))
                _ = LoadVersionIndexAsync();
        }

        public QueryPage(AppConfig config, OtaQueryService service)
        {
            InitializeComponent();
            this.config = config;
            this.service = service;
            UnpackCheck.IsChecked = config.AutoUnpack;
            BrandCombo.Items.Add("OPPO");
            BrandCombo.Items.Add("一加");
            BrandCombo.Items.Add("realme");
            BrandCombo.Items.Add("全部品牌");
            suppressBrandChange = true;
            BrandCombo.SelectedIndex = config.LastBrand == "OnePlus" ? 1 : config.LastBrand == "realme" ? 2
                : config.LastBrand == "all" ? 3 : 0;
            suppressBrandChange = false;
            searchTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(420) };
            searchTimer.Tick += async (sender, args) => { searchTimer.Stop(); await SearchAsync(false); };
            versionTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(260) };
            versionTimer.Tick += (sender, args) => { versionTimer.Stop(); ShowFilteredVersions(VersionInput.Text); };
            SearchList.PreviewMouseLeftButtonDown += (sender, args) =>
            {
                var source = args.OriginalSource as DependencyObject;
                while (source != null && !(source is ListBoxItem)) source = VisualTreeHelper.GetParent(source);
                var item = source as ListBoxItem;
                if (item == null) return;
                var index = SearchList.ItemContainerGenerator.IndexFromContainer(item);
                if (index >= 0)
                {
                    SelectChoice(index);
                    args.Handled = true;
                }
            };
            VersionList.PreviewMouseLeftButtonDown += (sender, args) =>
            {
                var source = args.OriginalSource as DependencyObject;
                while (source != null && !(source is ListBoxItem)) source = VisualTreeHelper.GetParent(source);
                var item = source as ListBoxItem;
                if (item == null) return;
                var index = VersionList.ItemContainerGenerator.IndexFromContainer(item);
                if (index >= 0)
                {
                    SelectVersion(index);
                    args.Handled = true;
                }
            };
            ResetVersionIndex("选择机型和地区后加载版本索引");
        }

        private async void SearchButton_Click(object sender, RoutedEventArgs e) { await SearchAsync(true); }

        private async void DeviceInput_KeyDown(object sender, KeyEventArgs e)
        {
            if (SearchPopup.IsOpen && (e.Key == Key.Down || e.Key == Key.Up) && SearchList.Items.Count > 0)
            {
                var next = SearchList.SelectedIndex + (e.Key == Key.Down ? 1 : -1);
                SearchList.SelectedIndex = Math.Max(0, Math.Min(SearchList.Items.Count - 1, next));
                SearchList.ScrollIntoView(SearchList.SelectedItem);
                e.Handled = true;
                return;
            }
            if (e.Key == Key.Escape && SearchPopup.IsOpen) { SearchPopup.IsOpen = false; e.Handled = true; return; }
            if (e.Key != Key.Enter) return;
            if (SearchPopup.IsOpen && SearchList.SelectedIndex >= 0)
            {
                SelectChoice(SearchList.SelectedIndex);
                e.Handled = true;
                return;
            }
            if (choices.Count == 1) { SelectChoice(0); e.Handled = true; return; }
            await SearchAsync(true);
        }

        private void DeviceInput_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (DeviceWatermark != null)
                DeviceWatermark.Visibility = string.IsNullOrEmpty(DeviceInput.Text) ? Visibility.Visible : Visibility.Collapsed;
            if (suppressSearch || searchTimer == null) return;
            searchVersion++;
            selectedChoice = null;
            QueryButton.IsEnabled = false;
            SearchPopup.IsOpen = false;
            searchTimer.Stop();
            if (!string.IsNullOrWhiteSpace(DeviceInput.Text)) searchTimer.Start();
            else Dispatcher.BeginInvoke(new Action(ShowDefaultChoices));
        }

        private void DeviceInput_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            if (Mouse.LeftButton == MouseButtonState.Released && string.IsNullOrWhiteSpace(DeviceInput.Text))
                Dispatcher.BeginInvoke(new Action(ShowDefaultChoices));
        }

        private void DeviceInput_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(DeviceInput.Text)) Dispatcher.BeginInvoke(new Action(ShowDefaultChoices));
        }

        private void BrandCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (suppressBrandChange || BrandCombo == null || DeviceInput == null) return;
            searchVersion++;
            queryRequestId++;
            var brand = CurrentBrandInternal();
            config.LastBrand = brand;
            config.Save();
            selectedChoice = null;
            QueryButton.IsEnabled = false;
            SearchPopup.IsOpen = false;
            suppressSearch = true;
            DeviceInput.Text = "";
            suppressSearch = false;
            RegionCombo.ItemsSource = null;
            ResetVersionIndex("选择机型和地区后加载版本索引");
            SelectionHint.Text = "已切换品牌，点击设备框或直接输入关键词开始选择。";
            Dispatcher.BeginInvoke(new Action(ShowDefaultChoices));
        }

        private string CurrentBrandInternal()
        {
            return BrandCombo.SelectedIndex == 1 ? "OnePlus" : BrandCombo.SelectedIndex == 2 ? "realme"
                : BrandCombo.SelectedIndex == 3 ? "all" : "OPPO";
        }

        private void ShowDefaultChoices()
        {
            if (SearchPopup.IsOpen || selectedChoice != null || !string.IsNullOrWhiteSpace(DeviceInput.Text)) return;
            var brand = CurrentBrandInternal();
            List<DeviceChoice> defaults;
            if (!defaultChoiceCache.TryGetValue(brand, out defaults))
            {
                defaults = service.DefaultDevices(brand).Choices;
                defaultChoiceCache[brand] = defaults;
            }
            choices = defaults;
            SetSearchItems(choices.Select(item => item.Label).ToList(), 0);
            if (choices.Count == 0) return;
            SearchPopup.IsOpen = true;
            QueryButton.IsEnabled = false;
            var brandName = BrandCombo.SelectedItem as string ?? "全部品牌";
            SelectionHint.Text = brandName + " · 共 " + choices.Count + " 个候选；可直接滚动选择，或继续输入筛选。";
        }

        private void VersionInput_TextChanged(object sender, TextChangedEventArgs e)
        {
            UpdateVersionWatermark();
            if (suppressVersionText || versionTimer == null) return;
            VersionPopup.IsOpen = false;
            versionTimer.Stop();
            if (!string.IsNullOrWhiteSpace(VersionInput.Text)) versionTimer.Start();
            else if (VersionInput.IsKeyboardFocused) Dispatcher.BeginInvoke(new Action(() => ShowFilteredVersions("")));
        }

        private void VersionInput_GotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            if (Mouse.LeftButton == MouseButtonState.Released && versionChoices.Count > 0)
                Dispatcher.BeginInvoke(new Action(() => ShowFilteredVersions(VersionInput.Text)));
        }

        private void VersionInput_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (versionChoices.Count > 0) Dispatcher.BeginInvoke(new Action(() => ShowFilteredVersions(VersionInput.Text)));
        }

        private void VersionInput_KeyDown(object sender, KeyEventArgs e)
        {
            if (VersionPopup.IsOpen && (e.Key == Key.Down || e.Key == Key.Up) && VersionList.Items.Count > 0)
            {
                var next = VersionList.SelectedIndex + (e.Key == Key.Down ? 1 : -1);
                VersionList.SelectedIndex = Math.Max(0, Math.Min(VersionList.Items.Count - 1, next));
                VersionList.ScrollIntoView(VersionList.SelectedItem);
                e.Handled = true;
            }
            else if (VersionPopup.IsOpen && e.Key == Key.Enter && VersionList.SelectedIndex >= 0)
            {
                SelectVersion(VersionList.SelectedIndex);
                e.Handled = true;
            }
            else if (VersionPopup.IsOpen && e.Key == Key.Escape)
            {
                VersionPopup.IsOpen = false;
                e.Handled = true;
            }
        }

        private void UpdateVersionWatermark()
        {
            if (VersionWatermark == null || VersionInput == null) return;
            VersionWatermark.Text = versionPlaceholderText;
            VersionWatermark.Visibility = string.IsNullOrEmpty(VersionInput.Text) ? Visibility.Visible : Visibility.Collapsed;
        }

        private void ResetVersionIndex(string placeholder)
        {
            versionLoadId++;
            versionChoices.Clear();
            visibleVersionChoices.Clear();
            suppressVersionCommit = true;
            VersionList.ItemsSource = null;
            suppressVersionCommit = false;
            VersionPopup.IsOpen = false;
            versionPlaceholderText = placeholder;
            UpdateVersionWatermark();
        }

        private async Task LoadVersionIndexAsync()
        {
            var choice = selectedChoice;
            var region = RegionCombo.SelectedItem as string;
            if (choice == null || string.IsNullOrEmpty(region))
            {
                ResetVersionIndex("选择机型和地区后加载版本索引");
                return;
            }
            var loadId = ++versionLoadId;
            versionChoices.Clear();
            visibleVersionChoices.Clear();
            VersionPopup.IsOpen = false;
            versionPlaceholderText = "正在读取版本索引…";
            UpdateVersionWatermark();
            try
            {
                var response = await Task.Run(() => service.GetVersions(choice, region));
                if (loadId != versionLoadId) return;
                versionChoices.AddRange(response.Packages);
                versionPlaceholderText = versionChoices.Count > 0
                    ? "留空=最新全量版；点选版本，或输入 17 匹配 17.0.x.xxx"
                    : string.IsNullOrEmpty(response.Note)
                        ? "当前数据源未返回该机型/地区的版本"
                        : response.Note;
                UpdateVersionWatermark();
                if (VersionInput.IsKeyboardFocused && versionChoices.Count > 0)
                    ShowFilteredVersions(VersionInput.Text);
            }
            catch (Exception error)
            {
                if (loadId != versionLoadId) return;
                versionChoices.Clear();
                versionPlaceholderText = "版本索引读取失败；仍可留空获取最新版或输入完整版本号";
                UpdateVersionWatermark();
                ShowBanner("版本索引读取失败：" + error.Message, true);
            }
        }

        private void ShowFilteredVersions(string query)
        {
            if (versionChoices.Count == 0) return;
            visibleVersionChoices = VersionIndexService.Match(versionChoices, query);
            if (visibleVersionChoices.Count == 0)
            {
                VersionPopup.IsOpen = false;
                return;
            }
            SetVersionItems(visibleVersionChoices.Select(item => item.Version + "  ·  " + item.SourceLabel).ToList(), 0);
            VersionPopup.IsOpen = VersionInput.IsKeyboardFocused;
        }

        private void SetVersionItems(List<string> items, int selectedIndex)
        {
            suppressVersionCommit = true;
            VersionList.ItemsSource = items;
            VersionList.SelectedIndex = selectedIndex;
            suppressVersionCommit = false;
        }

        private void VersionList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (suppressVersionCommit || !VersionPopup.IsOpen || VersionList.SelectedIndex < 0) return;
            var index = VersionList.SelectedIndex;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (VersionPopup.IsOpen && index == VersionList.SelectedIndex) SelectVersion(index);
            }));
        }

        private void SelectVersion(int index)
        {
            if (index < 0 || index >= visibleVersionChoices.Count) return;
            var package = visibleVersionChoices[index];
            suppressVersionText = true;
            VersionInput.Text = package.Version;
            suppressVersionText = false;
            versionTimer.Stop();
            VersionPopup.IsOpen = false;
            UpdateVersionWatermark();
        }

        private async Task SearchAsync(bool allowRemote)
        {
            var query = DeviceInput.Text.Trim();
            if (string.IsNullOrEmpty(query))
            {
                if (allowRemote) ShowBanner("请输入型号代码、中文名、英文名或版本关键词。", true);
                return;
            }
            var requestVersion = ++searchVersion;
            if (allowRemote) { SearchButton.IsEnabled = false; SearchButton.Content = "正在查找…"; }
            try
            {
                var result = await Task.Run(() => service.FindDevices(query, allowRemote));
                if (requestVersion != searchVersion) return;
                var selectedBrand = CurrentBrandInternal();
                var allChoices = result.Choices;
                choices = selectedBrand == "all"
                    ? allChoices
                    : allChoices.Where(item => string.Equals(item.Brand, selectedBrand, StringComparison.OrdinalIgnoreCase)).ToList();
                SetSearchItems(choices.Select(item => item.Label).ToList(), choices.Count == 0 ? -1 : 0);
                if (choices.Count == 0)
                {
                    selectedChoice = null; QueryButton.IsEnabled = false; RegionCombo.ItemsSource = null; SearchPopup.IsOpen = false;
                    ResetVersionIndex("选择机型和地区后加载版本索引");
                    if (allowRemote)
                        ShowBanner(allChoices.Count > 0 ? "当前品牌下没有匹配设备，请切换品牌或选择“全部品牌”。" : result.Warnings.LastOrDefault() ?? "没有找到匹配设备。", true);
                    return;
                }
                if (choices.Count == 1)
                {
                    SelectChoice(0);
                    ShowBanner(result.Warnings.Count > 0 ? string.Join("；", result.Warnings) : "已从内置机型表选定设备，可继续选择地区和版本。", false);
                    return;
                }
                selectedChoice = null; QueryButton.IsEnabled = false;
                SearchPopup.IsOpen = true;
                SelectionHint.Text = "找到 " + choices.Count + " 个候选，请从下拉列表选择，或继续输入更完整的型号。";
                if (allowRemote || result.Warnings.Count > 0)
                    ShowBanner(result.Warnings.Count > 0 ? string.Join("；", result.Warnings) : "找到多个设备候选，请选择后继续。", false);
            }
            catch (Exception error) { ShowBanner(error.Message, true); }
            finally
            {
                if (allowRemote) { SearchButton.IsEnabled = true; SearchButton.Content = "查找设备"; }
            }
        }

        private void SearchList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (suppressSelectionCommit || !SearchPopup.IsOpen || SearchList.SelectedIndex < 0) return;
            var index = SearchList.SelectedIndex;
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (SearchPopup.IsOpen && index == SearchList.SelectedIndex) SelectChoice(index);
            }));
        }

        private void SetSearchItems(List<string> items, int selectedIndex)
        {
            suppressSelectionCommit = true;
            SearchList.ItemsSource = items;
            SearchList.SelectedIndex = selectedIndex;
            suppressSelectionCommit = false;
        }

        private void SearchList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (SearchList.SelectedIndex >= 0) SelectChoice(SearchList.SelectedIndex);
        }

        private void SelectChoice(int index)
        {
            if (index < 0 || index >= choices.Count) return;
            var choice = choices[index];
            selectedChoice = choice;
            choice.SelectedModel = "";
            queryRequestId++;
            suppressSearch = true;
            DeviceInput.Text = choice.Label;
            suppressSearch = false;
            suppressVersionText = true;
            VersionInput.Text = "";
            suppressVersionText = false;
            SearchPopup.IsOpen = false;
            QueryButton.IsEnabled = true;
            UpdateRegions(choice);
        }

        private void UpdateRegions(DeviceChoice choice)
        {
            suppressRegionReload = true;
            RegionCombo.ItemsSource = choice.Regions;
            var preferred = choice.Regions.Contains(config.LastRegion) ? config.LastRegion
                : choice.Regions.Contains("CN") ? "CN" : choice.Regions.FirstOrDefault();
            RegionCombo.SelectedItem = preferred;
            suppressRegionReload = false;
            if (!string.IsNullOrEmpty(preferred)) { config.LastRegion = preferred; config.Save(); }
            if (choice.Origin == "builtin")
                SelectionHint.Text = "已选机型 · " + choice.DisplayName + " · " + choice.Regions.Count + " 个可用地区 · 请在第二行选择 CN / GLO / EU 等";
            else
                SelectionHint.Text = choice.Brand + " · " + Math.Max(choice.Variants.Count, choice.RemotePackages.Count) + " 条目录记录 · 地区每次可重新选择";
            if (!UpdateSkuOptions(choice, preferred))
            {
                ResetVersionIndex("请先选择同地区下的具体硬件型号");
                return;
            }
            _ = LoadVersionIndexAsync();
        }

        private sealed class SkuChoice
        {
            public string Label { get; set; } = "";
            public string Model { get; set; } = "";
        }

        private bool UpdateSkuOptions(DeviceChoice choice, string region)
        {
            suppressSkuChange = true;
            var options = (choice.Variants ?? new List<DeviceVariant>())
                .Where(item => item.Region.Equals(region, StringComparison.OrdinalIgnoreCase))
                .GroupBy(item => item.Model, StringComparer.OrdinalIgnoreCase)
                .Select(group =>
                {
                    var variant = group.OrderByDescending(item => item.Android).First();
                    return new SkuChoice
                    {
                        Label = variant.Device + "  ·  " + variant.Model,
                        Model = variant.Model
                    };
                })
                .OrderBy(item => item.Label, StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (options.Count <= 1)
            {
                choice.SelectedModel = options.Count == 1 ? options[0].Model : "";
                SkuCombo.ItemsSource = null;
                SkuCombo.SelectedIndex = -1;
                SkuPanel.Visibility = Visibility.Collapsed;
                suppressSkuChange = false;
                return true;
            }
            choice.SelectedModel = "";
            SkuCombo.ItemsSource = options.Select(item => item.Label).ToList();
            SkuCombo.SelectedIndex = -1;
            SkuPanel.Visibility = Visibility.Visible;
            suppressSkuChange = false;
            SelectionHint.Text = "同一地区对应多个硬件型号，请先从上方选择具体 SKU。";
            return false;
        }

        private void SkuCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (suppressSkuChange || selectedChoice == null || SkuCombo.SelectedIndex < 0) return;
            var region = RegionCombo.SelectedItem as string;
            var variants = selectedChoice.Variants
                .Where(item => item.Region.Equals(region ?? "", StringComparison.OrdinalIgnoreCase))
                .GroupBy(item => item.Model, StringComparer.OrdinalIgnoreCase)
                .Select(group => group.OrderByDescending(item => item.Android).First())
                .OrderBy(item => item.Device + "  ·  " + item.Model, StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (SkuCombo.SelectedIndex >= variants.Count) return;
            selectedChoice.SelectedModel = variants[SkuCombo.SelectedIndex].Model;
            SelectionHint.Text = "已选机型 · " + selectedChoice.DisplayName + " · " + region
                + " · " + selectedChoice.SelectedModel + " · 正在加载该 SKU 的版本";
            queryRequestId++;
            suppressVersionText = true;
            VersionInput.Text = "";
            suppressVersionText = false;
            VersionPopup.IsOpen = false;
            _ = LoadVersionIndexAsync();
        }

        private void RegionCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            var region = RegionCombo.SelectedItem as string;
            if (!string.IsNullOrEmpty(region) && region != config.LastRegion) { config.LastRegion = region; config.Save(); }
            if (!suppressRegionReload && selectedChoice != null && !string.IsNullOrEmpty(region))
            {
                suppressVersionText = true;
                VersionInput.Text = "";
                suppressVersionText = false;
                versionTimer.Stop();
                VersionPopup.IsOpen = false;
                queryRequestId++;
                if (!UpdateSkuOptions(selectedChoice, region))
                {
                    ResetVersionIndex("请先选择同地区下的具体硬件型号");
                    return;
                }
                _ = LoadVersionIndexAsync();
            }
        }

        private async void QueryButton_Click(object sender, RoutedEventArgs e)
        {
            var choice = selectedChoice;
            if (choice == null) { ShowBanner("请先输入并从候选中选择设备。", true); return; }
            var region = RegionCombo.SelectedItem as string ?? "";
            var version = VersionInput.Text.Trim();
            var selectedModel = choice.SelectedModel ?? "";
            var mode = string.IsNullOrEmpty(version) ? "latest" : "exact";
            var hint = DeviceInput.Text.Trim();
            var requestId = ++queryRequestId;
            if (SkuPanel.Visibility == Visibility.Visible && string.IsNullOrEmpty(selectedModel))
            {
                ShowBanner("同一地区有多个硬件型号，请先选择具体 SKU。", true);
                return;
            }
            QueryButton.IsEnabled = false; QueryButton.Content = "正在解析…";
            try
            {
                QueryResponse response;
                var indexed = string.IsNullOrEmpty(version) ? null : versionChoices.FirstOrDefault(item =>
                    string.Equals(item.Version, version, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(item.OtaVersion, version, StringComparison.OrdinalIgnoreCase));
                if (indexed != null)
                {
                    response = new QueryResponse { Packages = { indexed }, Note = "已从版本索引命中精确版本" };
                }
                else if (!string.IsNullOrEmpty(version) && VersionIndexService.Match(versionChoices, version).Count > 0)
                {
                    ShowBanner("已按“" + version + "”命中版本前缀，请从版本下拉列表选择完整版本。", false);
                    ShowFilteredVersions(version);
                    VersionInput.Focus();
                    return;
                }
                else
                {
                    response = await Task.Run(() => service.Query(choice, region, mode, version, hint));
                }
                if (requestId != queryRequestId || !ReferenceEquals(choice, selectedChoice)
                    || !string.Equals(RegionCombo.SelectedItem as string, region, StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(choice.SelectedModel ?? "", selectedModel, StringComparison.OrdinalIgnoreCase))
                    return;
                alternatives = response.Packages.Count > 1 ? response.Packages : response.Packages.Count == 0 ? response.Alternatives : new List<OtaPackage>();
                AlternativesCard.Visibility = alternatives.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
                AlternativesTitle.Text = response.Packages.Count > 1 ? "同一版本找到多个完整包，请明确选择" : "最近可用的完整包";
                if (alternatives.Count > 0)
                    AlternativesCombo.ItemsSource = alternatives.Select(item => item.Version + "  ·  " + FormatSize(item.Size) + "  ·  " + item.OtaVersion).ToList();
                ShowBanner(string.IsNullOrEmpty(response.Note) ? "查询完成。" : response.Note,
                    response.Packages.Count == 0 || response.Packages.All(item => !item.FullConfirmed));
                if (response.Packages.Count > 1)
                {
                    currentPackage = null; DetailCard.Visibility = Visibility.Collapsed; EmptyCard.Visibility = Visibility.Visible;
                    EmptyTitle.Text = "请选择一个完整包候选";
                    EmptyBody.Text = "同一版本存在多个完整包。只有你从上方明确选择其中一个后，下载按钮才会出现。";
                }
                else if (response.Packages.Count == 1) PresentPackage(response.Packages[0]);
                else
                {
                    currentPackage = null; DetailCard.Visibility = Visibility.Collapsed; EmptyCard.Visibility = Visibility.Visible;
                    EmptyTitle.Text = "没有可直接使用的精确匹配";
                    EmptyBody.Text = "请调整版本号或地区；应用不会把近似版本当成你指定的版本。";
                }
            }
            catch (Exception error) { ShowBanner(error.Message, true); DetailCard.Visibility = Visibility.Collapsed; EmptyCard.Visibility = Visibility.Visible; }
            finally { QueryButton.IsEnabled = true; QueryButton.Content = "获取 OTA"; }
        }

        private void ChooseAlternative_Click(object sender, RoutedEventArgs e)
        {
            var index = AlternativesCombo.SelectedIndex;
            if (index < 0 || index >= alternatives.Count) return;
            AlternativesCard.Visibility = Visibility.Collapsed;
            PresentPackage(alternatives[index]);
        }

        private void PresentPackage(OtaPackage package)
        {
            currentPackage = package; EmptyCard.Visibility = Visibility.Collapsed; DetailCard.Visibility = Visibility.Visible;
            ResetImagePanel(package);
            BrandBadgeText.Text = package.Brand.ToUpperInvariant(); RegionBadgeText.Text = package.Region;
            FullBadgeText.Text = package.FullConfirmed ? "已确认完整包" : "完整包类型未确认";
            FullBadgeText.Foreground = Brush(package.FullConfirmed ? "SuccessBrush" : "WarningBrush");
            SourceBadgeText.Text = package.SourceLabel; VersionTitle.Text = package.Version;
            var displayDevice = selectedChoice != null && selectedChoice.Origin == "builtin"
                && !string.IsNullOrEmpty(selectedChoice.DisplayName) ? selectedChoice.DisplayName : package.Device;
            DeviceTitle.Text = displayDevice + "  ·  " + package.Model;
            PatchChip.Text = "补丁 · " + (string.IsNullOrEmpty(package.SecurityPatch) ? "未知" : package.SecurityPatch);
            SizeChip.Text = "大小 · " + FormatSize(package.Size); DateChip.Text = "发布 · " + FormatTime(package.Published);
            BuildMeta.Text = package.BuildTimestamp; Md5Meta.Text = string.IsNullOrEmpty(package.Md5) ? "官方未提供" : package.Md5;
            SourceMeta.Text = package.SourceLabel; EvidenceMeta.Text = package.FullEvidence;
            FullStateText.Text = package.FullConfirmed ? "完整包 · 已确认" : "完整包 · 类型未确认";
            FullStateText.Foreground = Brush(package.FullConfirmed ? "SuccessBrush" : "WarningBrush");
            ArbStateText.Text = "ARB / 防回滚 · 等待检测";
            ArbStateText.Foreground = Brush("MutedBrush");
            ArbSourceText.Text = "ARB 索引：oparb.pages.dev · 按型号、版本与地区匹配";
            _ = LoadArbAsync(package);
            LinkState.Text = string.IsNullOrEmpty(package.SourceUrl)
                ? "该旧机型仅保留精确版本与 ARB 记录；官方完整包下载链接已经下架，无法直接加入 NDM。"
                : "链接尚未验证；点击下载后才会刷新并提交 NDM。";
            DownloadButton.IsEnabled = package.FullConfirmed; CopyButton.IsEnabled = !string.IsNullOrEmpty(package.SourceUrl);
            ChangelogButton.Visibility = string.IsNullOrEmpty(package.ChangelogUrl) ? Visibility.Collapsed : Visibility.Visible;
            UnpackCheck.IsChecked = config.AutoUnpack;
        }

        private void ResetImagePanel(OtaPackage package)
        {
            imageOperationVersion++;
            if (imageOperation != null)
            {
                try { imageOperation.Cancel(); } catch { }
                imageOperation.Dispose();
                imageOperation = null;
            }
            suppressImageSelection = true;
            ImagePartitionCombo.ItemsSource = null;
            ImagePartitionCombo.IsEnabled = false;
            OtherImageCombo.ItemsSource = null;
            OtherImageCombo.IsEnabled = false;
            otherImagePartitions.Clear();
            ImageSearchInput.Text = "";
            OtherImagesPanel.Visibility = Visibility.Collapsed;
            MoreImagesButton.Visibility = Visibility.Collapsed;
            selectedImagePartition = null;
            suppressImageSelection = false;
            DownloadImageButton.IsEnabled = false;
            CancelImageButton.Visibility = Visibility.Collapsed;
            ImageDownloadProgress.IsIndeterminate = false;
            ImageDownloadProgress.Value = 0;
            ImageStatus.Foreground = Brush("MutedBrush");
            ImageStatus.Text = "先加载镜像列表，再选择要单独下载的分区。";
            LoadImagesButton.Content = "加载镜像列表";
            LoadImagesButton.IsEnabled = package != null && !string.IsNullOrEmpty(package.SourceUrl);
            ImageCard.Visibility = package != null && !string.IsNullOrEmpty(package.SourceUrl)
                ? Visibility.Visible : Visibility.Collapsed;
        }

        private async void LoadImagesButton_Click(object sender, RoutedEventArgs e)
        {
            var package = currentPackage;
            if (package == null || string.IsNullOrEmpty(package.SourceUrl)) return;
            var operation = BeginImageOperation(out var version);
            LoadImagesButton.IsEnabled = false;
            LoadImagesButton.Content = "正在准备镜像…";
            CancelImageButton.Visibility = Visibility.Visible;
            ImageStatus.Foreground = Brush("MutedBrush");
            ImageStatus.Text = "正在读取分区列表；首次处理该 OTA 可能需要等待服务端提取。";
            try
            {
                var partitions = await imageService.ListPartitionsAsync(package.SourceUrl, package.Md5, operation.Token);
                if (version != imageOperationVersion || !ReferenceEquals(currentPackage, package)) return;
                var common = new List<OtaPartitionInfo>();
                foreach (var name in CommonImageOrder)
                {
                    var match = partitions.FirstOrDefault(item => string.Equals(
                        NormalizedImageName(item.Name), name, StringComparison.OrdinalIgnoreCase));
                    if (match != null) common.Add(match);
                }
                otherImagePartitions = partitions
                    .Where(item => !common.Any(known => ReferenceEquals(known, item)))
                    .OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase).ToList();
                suppressImageSelection = true;
                ImagePartitionCombo.ItemsSource = common;
                var preferred = common.FirstOrDefault(item =>
                    string.Equals(NormalizedImageName(item.Name), "init_boot", StringComparison.OrdinalIgnoreCase))
                    ?? common.FirstOrDefault();
                ImagePartitionCombo.SelectedItem = preferred;
                selectedImagePartition = preferred;
                OtherImageCombo.SelectedItem = null;
                suppressImageSelection = false;
                ImagePartitionCombo.IsEnabled = common.Count > 0;
                MoreImagesButton.Visibility = otherImagePartitions.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
                MoreImagesButton.Content = "其他镜像 · " + otherImagePartitions.Count;
                if (otherImagePartitions.Count == 0) OtherImagesPanel.Visibility = Visibility.Collapsed;
                UpdateOtherImageResults();
                DownloadImageButton.IsEnabled = selectedImagePartition != null;
                ImageStatus.Text = partitions.Count == 0
                    ? "该 OTA 没有返回可单独提取的镜像分区。"
                    : "已找到 " + partitions.Count + " 个镜像，其中 " + common.Count + " 个常用镜像已排在上方；其余 "
                        + otherImagePartitions.Count + " 个可在二级区域搜索。首次下载某个分区时可能需要等待解压。";
            }
            catch (OperationCanceledException) when (operation.IsCancellationRequested)
            {
                if (version == imageOperationVersion) SetImageStatus("已取消加载镜像列表。", false);
            }
            catch (OperationCanceledException)
            {
                if (version == imageOperationVersion) SetImageStatus("读取镜像列表超时，请稍后重试。", true);
            }
            catch (Exception error)
            {
                if (version == imageOperationVersion)
                    SetImageStatus("镜像列表加载失败：" + UrlSafety.RedactText(error.Message), true);
            }
            finally
            {
                if (version == imageOperationVersion)
                {
                    LoadImagesButton.Content = "重新加载镜像";
                    LoadImagesButton.IsEnabled = true;
                    CancelImageButton.Visibility = Visibility.Collapsed;
                }
            }
        }

        private void ImagePartitionCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (suppressImageSelection) return;
            var partition = ImagePartitionCombo.SelectedItem as OtaPartitionInfo;
            if (partition == null) return;
            selectedImagePartition = partition;
            suppressImageSelection = true;
            OtherImageCombo.SelectedItem = null;
            suppressImageSelection = false;
            DownloadImageButton.IsEnabled = true;
            SetImageStatus("已选择常用镜像 " + partition.Name + " · " + FormatSize(partition.Size), false);
        }

        private void MoreImagesButton_Click(object sender, RoutedEventArgs e)
        {
            OtherImagesPanel.Visibility = OtherImagesPanel.Visibility == Visibility.Visible
                ? Visibility.Collapsed : Visibility.Visible;
            if (OtherImagesPanel.Visibility == Visibility.Visible)
            {
                UpdateOtherImageResults();
                ImageSearchInput.Focus();
            }
        }

        private void ImageSearchInput_TextChanged(object sender, TextChangedEventArgs e)
        {
            UpdateOtherImageResults();
        }

        private void OtherImageCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (suppressImageSelection) return;
            var partition = OtherImageCombo.SelectedItem as OtaPartitionInfo;
            if (partition == null) return;
            selectedImagePartition = partition;
            suppressImageSelection = true;
            ImagePartitionCombo.SelectedItem = null;
            suppressImageSelection = false;
            DownloadImageButton.IsEnabled = true;
            SetImageStatus("已从其他镜像中选择 " + partition.Name + " · " + FormatSize(partition.Size), false);
        }

        private void UpdateOtherImageResults()
        {
            if (OtherImageCombo == null || ImageSearchInput == null) return;
            var query = (ImageSearchInput.Text ?? "").Trim();
            var filtered = string.IsNullOrEmpty(query)
                ? otherImagePartitions.ToList()
                : otherImagePartitions.Where(item => item.Name.IndexOf(query, StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            suppressImageSelection = true;
            OtherImageCombo.ItemsSource = filtered;
            OtherImageCombo.IsEnabled = filtered.Count > 0;
            suppressImageSelection = false;
            OtherImageHint.Text = string.IsNullOrEmpty(query)
                ? "输入分区名可实时筛选，例如 vendor、modem、system。"
                : filtered.Count == 0
                    ? "没有匹配“" + query + "”的其他镜像。"
                    : "找到 " + filtered.Count + " 个匹配镜像。";
        }

        private static string NormalizedImageName(string name)
        {
            var value = (name ?? "").Trim();
            return value.EndsWith(".img", StringComparison.OrdinalIgnoreCase)
                ? value.Substring(0, value.Length - 4) : value;
        }

        private async void DownloadImageButton_Click(object sender, RoutedEventArgs e)
        {
            var package = currentPackage;
            var partition = selectedImagePartition;
            if (package == null || partition == null) return;
            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                FileName = partition.Name.EndsWith(".img", StringComparison.OrdinalIgnoreCase)
                    ? partition.Name : partition.Name + ".img",
                Filter = "镜像文件 (*.img)|*.img|所有文件 (*.*)|*.*",
                Title = "保存 " + partition.Name
            };
            if (Directory.Exists(config.DownloadRoot)) dialog.InitialDirectory = config.DownloadRoot;
            if (dialog.ShowDialog() != true) return;
            var operation = BeginImageOperation(out var version);
            DownloadImageButton.IsEnabled = false;
            ImagePartitionCombo.IsEnabled = false;
            OtherImageCombo.IsEnabled = false;
            MoreImagesButton.IsEnabled = false;
            ImageSearchInput.IsEnabled = false;
            LoadImagesButton.IsEnabled = false;
            CancelImageButton.Visibility = Visibility.Visible;
            ImageDownloadProgress.IsIndeterminate = false;
            ImageDownloadProgress.Value = 0;
            SetImageStatus("正在启动 " + partition.Name + " 提取…", false);
            var progress = new Progress<ImageDownloadProgress>(item =>
            {
                if (version != imageOperationVersion) return;
                if (item.Total > 0)
                {
                    var percent = Math.Max(0, Math.Min(100, item.Received * 100.0 / item.Total));
                    ImageDownloadProgress.Value = percent;
                    ImageStatus.Text = "正在下载并解压 " + partition.Name + " · "
                        + FormatSize(item.Received) + " / " + FormatSize(item.Total)
                        + " · " + percent.ToString("F1") + "%";
                }
                else
                {
                    ImageDownloadProgress.IsIndeterminate = true;
                    ImageStatus.Text = "正在下载并解压 " + partition.Name + " · 已接收 " + FormatSize(item.Received);
                }
            });
            try
            {
                var received = await imageService.DownloadImageAsync(
                    package.SourceUrl, package.Md5, partition, dialog.FileName, progress, operation.Token);
                if (version != imageOperationVersion) return;
                ImageDownloadProgress.IsIndeterminate = false;
                ImageDownloadProgress.Value = 100;
                SetImageStatus("镜像已保存：" + FormatSize(received) + " · " + dialog.FileName, false);
            }
            catch (OperationCanceledException) when (operation.IsCancellationRequested)
            {
                if (version == imageOperationVersion)
                {
                    ImageDownloadProgress.IsIndeterminate = false;
                    SetImageStatus("镜像下载已取消，未完成的临时文件已删除。", false);
                }
            }
            catch (Exception error)
            {
                if (version == imageOperationVersion)
                {
                    ImageDownloadProgress.IsIndeterminate = false;
                    SetImageStatus("镜像提取失败：" + UrlSafety.RedactText(error.Message), true);
                }
            }
            finally
            {
                if (version == imageOperationVersion)
                {
                    CancelImageButton.Visibility = Visibility.Collapsed;
                    ImagePartitionCombo.IsEnabled = ImagePartitionCombo.Items.Count > 0;
                    OtherImageCombo.IsEnabled = otherImagePartitions.Count > 0;
                    MoreImagesButton.IsEnabled = otherImagePartitions.Count > 0;
                    ImageSearchInput.IsEnabled = true;
                    DownloadImageButton.IsEnabled = selectedImagePartition != null;
                    LoadImagesButton.IsEnabled = true;
                }
            }
        }

        private CancellationTokenSource BeginImageOperation(out int version)
        {
            version = ++imageOperationVersion;
            if (imageOperation != null)
            {
                try { imageOperation.Cancel(); } catch { }
                imageOperation.Dispose();
            }
            imageOperation = new CancellationTokenSource();
            return imageOperation;
        }

        private void CancelImageButton_Click(object sender, RoutedEventArgs e)
        {
            if (imageOperation != null)
            {
                try { imageOperation.Cancel(); } catch { }
                SetImageStatus("正在取消…", false);
            }
        }

        private void SetImageStatus(string text, bool error)
        {
            ImageStatus.Text = text;
            ImageStatus.Foreground = Brush(error ? "DangerBrush" : "MutedBrush");
        }

        private async Task LoadArbAsync(OtaPackage package)
        {
            try
            {
                var result = await arbIndex.LookupAsync(package.Model, package.Version, package.Region, package.Md5);
                if (!ReferenceEquals(currentPackage, package)) return;
                if (result.Found)
                {
                    ShowIndexedArb(result);
                    return;
                }
                ArbStateText.Text = "ARB / 防回滚 · 正在读取包内记录";
                ArbStateText.Foreground = Brush("MutedBrush");
                if (string.IsNullOrEmpty(package.SourceUrl))
                {
                    ArbStateText.Text = "ARB / 防回滚 · 索引未收录此版本";
                    ArbStateText.Foreground = Brush("MutedBrush");
                    ArbSourceText.Text = "官方下载链接已下架，无法读取包内记录；未猜测 ARB 值";
                    return;
                }
                ArbSourceText.Text = "索引未收录 · 通过 HTTP Range 读取 xbl_config，无需下载完整包";
                await LoadRemoteArbAsync(package);
            }
            catch (Exception error)
            {
                if (ReferenceEquals(currentPackage, package))
                {
                    ArbStateText.Text = "ARB / 防回滚 · 索引查询失败";
                    ArbStateText.Foreground = Brush("MutedBrush");
                    ArbSourceText.Text = "ARB 索引：oparb.pages.dev · " + error.Message;
                }
            }
        }

        private void ShowIndexedArb(ArbLookupResult result)
        {
            var record = result.Record;
            if (record.IsHardcoded)
            {
                ArbStateText.Text = "ARB / 防回滚 · 存在但不可探测";
                ArbStateText.Foreground = Brush("WarningBrush");
            }
            else if (!record.ArbDetected)
            {
                ArbStateText.Text = "ARB / 防回滚 · 包内未解析到记录";
                ArbStateText.Foreground = Brush("WarningBrush");
            }
            else if (!record.Arb.HasValue)
            {
                ArbStateText.Text = "ARB / 防回滚 · 数据未知";
                ArbStateText.Foreground = Brush("MutedBrush");
            }
            else
            {
                ShowArbValue(record.Arb.Value);
            }
            var source = "ARB 索引：oparb.pages.dev · 匹配 " + result.MatchedVersion;
            if (record.IsIncremental || string.Equals(record.PackageType, "incremental", StringComparison.OrdinalIgnoreCase))
                source += " · 来自增量包解析";
            if (!string.IsNullOrEmpty(record.LastChecked)) source += " · 检查于 " + record.LastChecked;
            ArbSourceText.Text = source;
        }

        private async Task LoadRemoteArbAsync(OtaPackage package)
        {
            try
            {
                var result = await remoteArb.CheckAsync(package.SourceUrl);
                if (!ReferenceEquals(currentPackage, package)) return;
                ShowArbValue(result.Arb);
                ArbSourceText.Text = "包内直检：xbl_config · HTTP Range 仅读取 "
                    + FormatSize(result.BytesRead) + " · OEM " + result.Major + "." + result.Minor;
            }
            catch (RemoteArbException error)
            {
                if (!ReferenceEquals(currentPackage, package)) return;
                ArbStateText.Text = error.Undetectable
                    ? "ARB / 防回滚 · 包内未解析到记录"
                    : "ARB / 防回滚 · 包内直检失败";
                ArbStateText.Foreground = Brush(error.Undetectable ? "WarningBrush" : "MutedBrush");
                ArbSourceText.Text = "索引未收录 · " + error.Message + "；未猜测 ARB 值";
            }
            catch (Exception error)
            {
                if (!ReferenceEquals(currentPackage, package)) return;
                ArbStateText.Text = "ARB / 防回滚 · 包内直检失败";
                ArbStateText.Foreground = Brush("MutedBrush");
                ArbSourceText.Text = "索引未收录 · " + UrlSafety.RedactText(error.Message) + "；未猜测 ARB 值";
            }
        }

        private void ShowArbValue(int arb)
        {
            if (arb == 0)
            {
                ArbStateText.Text = "ARB / 防回滚 · 安全（ARB 0）";
                ArbStateText.Foreground = Brush("SuccessBrush");
            }
            else
            {
                ArbStateText.Text = "ARB / 防回滚 · 已保护（ARB " + arb + "）";
                ArbStateText.Foreground = Brush("WarningBrush");
            }
        }

        private void DownloadButton_Click(object sender, RoutedEventArgs e)
        {
            if (currentPackage != null) DownloadRequested?.Invoke(currentPackage, UnpackCheck.IsChecked == true);
        }

        private async void CopyButton_Click(object sender, RoutedEventArgs e)
        {
            var package = currentPackage;
            if (package == null || string.IsNullOrEmpty(package.SourceUrl)) return;
            CopyButton.IsEnabled = false;
            CopyButton.Content = "正在解析直链…";
            try
            {
                var resolved = await Task.Run(() => new LinkResolver().Resolve(package.SourceUrl));
                if (!ReferenceEquals(currentPackage, package)) return;
                Clipboard.SetText(resolved.FinalUrl);
                var expiry = resolved.ExpiresAt.HasValue
                    ? "有效至 " + FormatTime(resolved.ExpiresAt.Value * 1000)
                    : "未声明有效期，但仍可能由服务端临时失效";
                LinkState.Text = "真实下载直链已验证并复制；" + expiry + "。";
                ShowBanner("已复制真实的 OTA 下载直链，而不是目录、接口或 JSON 地址；" + expiry + "。", false);
            }
            catch (Exception error)
            {
                if (ReferenceEquals(currentPackage, package))
                    ShowBanner("未能取得真实下载直链：" + UrlSafety.RedactText(error.Message), true);
            }
            finally
            {
                if (ReferenceEquals(currentPackage, package))
                {
                    CopyButton.Content = "复制 OTA 链接";
                    CopyButton.IsEnabled = !string.IsNullOrEmpty(package.SourceUrl);
                }
            }
        }

        private void ChangelogButton_Click(object sender, RoutedEventArgs e)
        {
            if (currentPackage != null && !string.IsNullOrEmpty(currentPackage.ChangelogUrl))
                Process.Start(new ProcessStartInfo(currentPackage.ChangelogUrl) { UseShellExecute = true });
        }

        private void ArbSourceLink_RequestNavigate(object sender, System.Windows.Navigation.RequestNavigateEventArgs e)
        {
            Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true });
            e.Handled = true;
        }

        private void ShowBanner(string text, bool error)
        {
            Banner.Text = text; Banner.Foreground = Brush(error ? "DangerBrush" : "MutedBrush"); Banner.Visibility = Visibility.Visible;
        }

        private Brush Brush(string key) { return (Brush)FindResource(key); }

        public static string FormatSize(long size)
        {
            if (size <= 0) return "未知";
            double value = size;
            var units = new[] { "B", "KB", "MB", "GB", "TB" };
            foreach (var unit in units)
            {
                if (value < 1024 || unit == "TB") return unit == "B" ? value.ToString("F0") + " " + unit : value.ToString("F2") + " " + unit;
                value /= 1024;
            }
            return size + " B";
        }

        public static string FormatTime(long milliseconds)
        {
            if (milliseconds <= 0) return "未知";
            try { return DateTimeOffset.FromUnixTimeMilliseconds(milliseconds).ToLocalTime().ToString("yyyy-MM-dd HH:mm"); }
            catch { return "未知"; }
        }
    }
}

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace OtaStudio.Services
{
    public class DeviceChoice
    {
        public string Device { get; set; } = "";
        public string Brand { get; set; } = "";
        public List<string> Regions { get; set; } = new List<string>();
        public List<DeviceVariant> Variants { get; set; } = new List<DeviceVariant>();
        public List<OtaPackage> RemotePackages { get; set; } = new List<OtaPackage>();
        public bool External { get; set; }
        public string DisplayName { get; set; } = "";
        public List<string> ModelCodes { get; set; } = new List<string>();
        public string Market { get; set; } = "";
        public string Origin { get; set; } = "official";
        public string SelectedModel { get; set; } = "";

        public string Label
        {
            get
            {
                var models = ModelCodes.Count > 0 ? ModelCodes : Variants.Select(item => item.Model).Distinct().ToList();
                if (models.Count == 0 && RemotePackages.Count > 0) models.Add(RemotePackages[0].Model);
                var primary = string.IsNullOrEmpty(DisplayName) ? Device : DisplayName;
                if (Origin == "builtin") return primary;
                var parts = new List<string> { primary };
                if (CatalogService.Normalize(Device) != CatalogService.Normalize(primary)) parts.Add(Device);
                if (models.Count > 0) parts.Add(string.Join(", ", models.Take(4)));
                return string.Join("  ·  ", parts.Where(item => !string.IsNullOrEmpty(item)));
            }
        }
    }

    public class DeviceSearchResult
    {
        public List<DeviceChoice> Choices { get; set; } = new List<DeviceChoice>();
        public List<string> Warnings { get; set; } = new List<string>();
    }

    public class OtaQueryService
    {
        private static readonly string[] WorldRegions =
        {
            "CN","IN","EU","GLO","NA","SG","TH","MY","ID","PH","TW","VN","RU","TR","BR","LATAM","MEA","SA","KZ","OCA","LK"
        };

        private readonly CatalogService catalog;
        private readonly OfficialOtaService official;
        private readonly ReferenceCatalogService reference;
        private readonly ModelIndexService modelIndex;
        private readonly ArbIndexService arbVersionIndex = new ArbIndexService();
        private readonly OosDownloaderService oosDownloader = new OosDownloaderService();
        private readonly ConcurrentDictionary<string, VersionIndexCacheEntry> versionIndexCache =
            new ConcurrentDictionary<string, VersionIndexCacheEntry>(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<string, Lazy<QueryResponse>> versionIndexLoads =
            new ConcurrentDictionary<string, Lazy<QueryResponse>>(StringComparer.OrdinalIgnoreCase);
        private static readonly TimeSpan VersionIndexCacheAge = TimeSpan.FromMinutes(5);
        private int versionCacheGeneration;
        private List<MobileFamily> families;

        private sealed class VersionIndexCacheEntry
        {
            public DateTime ExpiresAtUtc { get; set; }
            public QueryResponse Response { get; set; }
        }

        private class MobileFamily
        {
            public string Brand { get; set; } = "";
            public List<MobileModelEntry> Entries { get; set; } = new List<MobileModelEntry>();
        }

        public OtaQueryService(CatalogService catalog, OfficialOtaService official, ReferenceCatalogService reference, ModelIndexService modelIndex)
        {
            this.catalog = catalog;
            this.official = official;
            this.reference = reference;
            this.modelIndex = modelIndex;
        }

        public ReferenceCatalogService Reference => reference;

        public void RefreshModelIndex()
        {
            families = null;
            Interlocked.Increment(ref versionCacheGeneration);
            versionIndexCache.Clear();
            versionIndexLoads.Clear();
            arbVersionIndex.Invalidate();
        }

        public DeviceSearchResult FindDevices(string query, bool allowRemote = true)
        {
            query = (query ?? "").Trim();
            var result = new DeviceSearchResult();
            if (string.IsNullOrEmpty(query))
            {
                result.Warnings.Add("请输入型号代码、中文名、英文名或版本关键词");
                return result;
            }
            var choices = result.Choices;
            var mobileMatches = modelIndex.Search(query);
            var matchedFamilies = new HashSet<MobileFamily>();
            foreach (var entry in mobileMatches)
            {
                var family = FindFamily(entry);
                if (family != null && matchedFamilies.Add(family)) choices.Add(ChoiceFromFamily(family));
            }
            var grouped = new Dictionary<string, DeviceChoice>();
            if (mobileMatches.Count == 0)
            {
                foreach (var variant in catalog.Search(query))
                {
                    DeviceChoice choice;
                    if (!grouped.TryGetValue(variant.Device, out choice))
                    {
                        choice = new DeviceChoice { Device = variant.Device, Brand = variant.Brand };
                        grouped[variant.Device] = choice;
                    }
                    choice.Variants.Add(variant);
                    if (!choice.Regions.Contains(variant.Region)) choice.Regions.Add(variant.Region);
                }
                choices.AddRange(grouped.Values);
            }
            if (allowRemote && reference.AllowReference && choices.Count == 0 && mobileMatches.Count == 0)
            {
                try
                {
                    foreach (var package in reference.Search(query))
                    {
                        if (string.IsNullOrEmpty(package.Device)) continue;
                        DeviceChoice choice;
                        if (!grouped.TryGetValue(package.Device, out choice))
                        {
                            choice = new DeviceChoice { Device = package.Device, Brand = package.Brand, External = true, Origin = "reference" };
                            grouped[package.Device] = choice;
                            choices.Add(choice);
                        }
                        choice.RemotePackages.Add(package);
                        if (!choice.Regions.Contains(package.Region)) choice.Regions.Add(package.Region);
                    }
                }
                catch (Exception error) { result.Warnings.Add(error.Message); }
            }
            choices.Sort((left, right) =>
            {
                var priority = new Dictionary<string, int> { { "builtin", 0 }, { "official", 1 }, { "reference", 2 } };
                var leftPriority = priority.ContainsKey(left.Origin) ? priority[left.Origin] : 9;
                var rightPriority = priority.ContainsKey(right.Origin) ? priority[right.Origin] : 9;
                var compared = leftPriority.CompareTo(rightPriority);
                if (compared != 0) return compared;
                compared = left.External.CompareTo(right.External);
                return compared != 0 ? compared : string.Compare(left.Label, right.Label, StringComparison.OrdinalIgnoreCase);
            });
            foreach (var choice in choices) choice.Regions.Sort();
            if (choices.Count == 0) result.Warnings.Add("没有找到匹配设备；可尝试完整内部型号代码，或检查参考目录是否可访问");
            return result;
        }

        public DeviceSearchResult DefaultDevices(string brand = "all")
        {
            var result = new DeviceSearchResult();
            var choices = Families()
                .Where(family => brand == "all" || string.Equals(family.Brand, brand, StringComparison.OrdinalIgnoreCase))
                .Select(ChoiceFromFamily)
                .OrderBy(choice => choice.DisplayName, StringComparer.OrdinalIgnoreCase);
            foreach (var choice in choices)
            {
                result.Choices.Add(choice);
            }
            return result;
        }

        private List<MobileFamily> Families()
        {
            if (families != null) return families;
            var groups = modelIndex.Entries
                .GroupBy(entry => entry.Brand + "|" + CatalogService.Normalize(
                    string.IsNullOrEmpty(entry.Family) ? entry.Name : entry.Family))
                .Select(group => new MobileFamily
                {
                    Brand = group.First().Brand,
                    Entries = group.ToList()
                }).ToList();
            var parent = Enumerable.Range(0, groups.Count).ToArray();
            Func<int, int> root = null;
            root = index => parent[index] == index ? index : parent[index] = root(parent[index]);
            Action<int, int> unite = (left, right) =>
            {
                left = root(left);
                right = root(right);
                if (left != right) parent[right] = left;
            };
            var byExactCodes = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (int index = 0; index < groups.Count; index++)
            {
                var brand = groups[index].Brand;
                var codeSet = string.Join("|", groups[index].Entries
                    .SelectMany(entry => entry.Codes)
                    .Select(CatalogService.Normalize)
                    .Where(value => value.Length > 0)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .OrderBy(value => value, StringComparer.OrdinalIgnoreCase));
                if (string.IsNullOrEmpty(codeSet)) continue;
                var key = brand + "|" + codeSet;
                int previous;
                if (byExactCodes.TryGetValue(key, out previous)) unite(previous, index);
                else byExactCodes[key] = index;
            }
            families = groups.Select((group, index) => new { group, root = root(index) })
                .GroupBy(item => item.root)
                .Select(item =>
                {
                    var first = item.First().group;
                    return new MobileFamily
                    {
                        Brand = first.Brand,
                        Entries = item.SelectMany(value => value.group.Entries).ToList()
                    };
                }).ToList();
            return families;
        }

        private MobileFamily FindFamily(MobileModelEntry entry)
        {
            return Families().FirstOrDefault(family => family.Entries.Any(item => ReferenceEquals(item, entry)));
        }

        private DeviceChoice ChoiceFromFamily(MobileFamily family)
        {
            var codes = family.Entries.SelectMany(entry => entry.Codes).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var variants = catalog.VariantsForCodes(codes);
            var unique = variants.GroupBy(item => item.Device + "|" + item.Model + "|" + item.Region + "|" + item.Group)
                .Select(group => group.First()).ToList();
            var preferred = family.Entries.FirstOrDefault(entry => entry.Locale == "zh-CN") ?? family.Entries.First();
            var displayName = string.IsNullOrEmpty(preferred.Family) ? preferred.Name : preferred.Family;
            var market = family.Entries.All(entry => entry.Market == "CN") ? "CN" : "Global";
            if (unique.Count > 0)
            {
                return new DeviceChoice
                {
                    Device = unique[0].Device, Brand = family.Brand,
                    Regions = unique.Select(item => item.Region).Distinct().ToList(), Variants = unique,
                    DisplayName = displayName, ModelCodes = codes, Market = market, Origin = "builtin"
                };
            }
            var knownRegions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var item in LegacyVersionService.GetKnownRegions(codes)) knownRegions.Add(item);
            foreach (var item in arbVersionIndex.GetKnownRegions(codes)) knownRegions.Add(item);
            var fallbackRegions = knownRegions.Count > 0
                ? knownRegions.OrderBy(item => item, StringComparer.OrdinalIgnoreCase).ToList()
                : market == "CN" ? new List<string> { "CN" } : WorldRegions.ToList();
            return new DeviceChoice
            {
                Device = displayName, Brand = family.Brand,
                Regions = fallbackRegions,
                DisplayName = displayName, ModelCodes = codes, Market = market, Origin = "builtin"
            };
        }

        public QueryResponse GetVersions(DeviceChoice choice, string region)
        {
            region = (region ?? "").ToUpperInvariant();
            var key = VersionIndexCacheKey(choice, region);
            VersionIndexCacheEntry cached;
            if (versionIndexCache.TryGetValue(key, out cached) && cached.ExpiresAtUtc > DateTime.UtcNow)
                return CopyResponse(cached.Response);

            var generation = Volatile.Read(ref versionCacheGeneration);
            var load = versionIndexLoads.GetOrAdd(key, ignored => new Lazy<QueryResponse>(() =>
            {
                var response = LoadVersions(choice, region);
                if (generation == Volatile.Read(ref versionCacheGeneration))
                {
                    versionIndexCache[key] = new VersionIndexCacheEntry
                    {
                        ExpiresAtUtc = DateTime.UtcNow.Add(VersionIndexCacheAge),
                        Response = CopyResponse(response)
                    };
                }
                return response;
            }, true));
            try
            {
                return CopyResponse(load.Value);
            }
            finally
            {
                Lazy<QueryResponse> current;
                if (versionIndexLoads.TryGetValue(key, out current) && ReferenceEquals(current, load))
                {
                    Lazy<QueryResponse> ignored;
                    versionIndexLoads.TryRemove(key, out ignored);
                }
            }
        }

        private QueryResponse LoadVersions(DeviceChoice choice, string region)
        {
            var packages = new ConcurrentBag<OtaPackage>();
            var errors = new ConcurrentBag<string>();
            var regionalVariants = RegionalVariants(choice, region);
            var models = regionalVariants.Select(item => item.Model).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (models.Count == 0)
                models = (choice.ModelCodes ?? new List<string>()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var work = new List<Action>();
            if (reference.AllowReference)
            {
                foreach (var model in models)
                {
                    var requestedModel = model;
                    work.Add(() =>
                    {
                        try
                        {
                            foreach (var package in reference.History(requestedModel, region)) packages.Add(package);
                        }
                        catch (Exception error) { errors.Add(error.Message); }
                    });
                }
            }
            var officialVariants = regionalVariants
                .GroupBy(item => item.Model + "|" + item.Product, StringComparer.OrdinalIgnoreCase)
                .Select(group => group.OrderByDescending(item => item.Android).First())
                .ToList();
            foreach (var variant in officialVariants)
            {
                var requestedVariant = variant;
                work.Add(() =>
                {
                    try { packages.Add(official.QueryLatest(requestedVariant)); }
                    catch (Exception error) { errors.Add(error.Message); }
                });
                work.Add(() =>
                {
                    try
                    {
                        foreach (var package in oosDownloader.GetLatestPackages(
                            choice.Brand, choice.Device, requestedVariant.Model, requestedVariant.Product, region))
                            packages.Add(package);
                    }
                    catch { }
                });
            }
            if (work.Count > 0)
                Parallel.Invoke(new ParallelOptions { MaxDegreeOfParallelism = Math.Min(8, work.Count) }, work.ToArray());
            if (models.Count > 0)
            {
                foreach (var model in models)
                {
                    foreach (var legacyPackage in arbVersionIndex.GetVersionPackagesAsync(
                        model, region, choice.Brand, choice.Device).GetAwaiter().GetResult())
                        packages.Add(legacyPackage);
                }
                foreach (var legacyPackage in LegacyVersionService.GetPackages(
                    models, region, choice.Brand, choice.Device))
                    packages.Add(legacyPackage);
            }
            var sorted = packages.Count == 0
                ? ScanOfficialBranches(choice, region)
                : VersionIndexService.SortAndDeduplicate(packages);
            return new QueryResponse
            {
                Packages = sorted,
                Note = sorted.Count > 0 ? "" : errors.Count > 0 ? errors.FirstOrDefault() ?? ""
                    : "官方接口、完整包目录、ARB 与旧机型记录均未收录该机型/地区"
            };
        }

        private string VersionIndexCacheKey(DeviceChoice choice, string region)
        {
            var codes = (choice.ModelCodes ?? new List<string>()).OrderBy(item => item, StringComparer.OrdinalIgnoreCase);
            var variants = RegionalVariants(choice, region)
                .Select(item => item.Model + "|" + item.Android + "|" + item.BaseVersion)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(item => item, StringComparer.OrdinalIgnoreCase);
            return (choice.Device ?? "") + "|" + (choice.SelectedModel ?? "") + "|"
                + string.Join(",", codes) + "|" + string.Join(",", variants)
                + "|" + region + "|" + reference.BaseUrl + "|" + reference.AllowReference;
        }

        private static List<DeviceVariant> RegionalVariants(DeviceChoice choice, string region)
        {
            var variants = (choice.Variants ?? new List<DeviceVariant>())
                .Where(item => item.Region.Equals(region, StringComparison.OrdinalIgnoreCase));
            if (!string.IsNullOrEmpty(choice.SelectedModel))
                variants = variants.Where(item =>
                    string.Equals(item.Model, choice.SelectedModel, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(item.Product, choice.SelectedModel, StringComparison.OrdinalIgnoreCase));
            return variants.OrderByDescending(item => item.Android).ToList();
        }

        private static QueryResponse CopyResponse(QueryResponse response)
        {
            return new QueryResponse
            {
                Packages = response.Packages.ToList(),
                Alternatives = response.Alternatives.ToList(),
                Note = response.Note
            };
        }

        public QueryResponse Query(DeviceChoice choice, string region, string mode, string version = "", string queryHint = "")
        {
            region = region.ToUpperInvariant();
            return mode == "latest" ? Latest(choice, region, queryHint) : Exact(choice, region, (version ?? "").Trim(), queryHint);
        }

        private QueryResponse Latest(DeviceChoice choice, string region, string queryHint)
        {
            var indexed = GetVersions(choice, region);
            var latest = indexed.Packages.FirstOrDefault(item => item.FullConfirmed
                && !string.IsNullOrEmpty(item.SourceUrl));
            if (latest != null)
            {
                var note = latest.Source == "official"
                    ? "已对比官方接口与完整包目录，当前为版本号最高的可用完整包"
                    : latest.Source == "oosdownloader"
                        ? "已合并官方 Component OTA 与 OOS Downloader 的最新渠道配置，当前为版本号最高的可用完整包"
                        : latest.Source == "oxygenupdater"
                            ? "当前完整包来自 OxygenUpdater 收录记录（经 OOS Downloader），请留意链接有效期"
                            : "官方直连接口的基础版本较旧；已从完整包目录选择版本号最高的可用完整包";
                return new QueryResponse { Packages = { latest }, Note = note };
            }

            var versionOnly = indexed.Packages.FirstOrDefault(item =>
                !string.IsNullOrEmpty(item.Version) && item.Source == "version-index");
            if (versionOnly != null)
                return new QueryResponse
                {
                    Packages = { versionOnly },
                    Note = "已找到最高版本记录，但该旧机型的官方下载链接已下架，当前仅可查看版本与 ARB，不能直接下载"
                };

            var variant = RegionalVariants(choice, region).FirstOrDefault();
            var remote = choice.RemotePackages.Where(item => item.Region.ToUpperInvariant() == region)
                .OrderByDescending(item => item.Published).ThenByDescending(item => item.Version).ToList();
            if (remote.Count > 0)
                return new QueryResponse { Packages = { remote[0] }, Note = "当前显示参考目录的最近完整包" };
            if (!reference.AllowReference) throw new ServiceException("该地区没有可用的官方查询配置");
            var model = variant != null ? variant.Model : choice.ModelCodes.FirstOrDefault() ?? (queryHint ?? "").Trim();
            List<OtaPackage> packages;
            try { packages = reference.Latest(model, region); }
            catch (ServiceException) { throw; }
            if (packages.Count == 0)
            {
                var scanned = ScanOfficialBranches(choice, region);
                if (scanned.Count > 0)
                    return new QueryResponse { Packages = { scanned[0] }, Note = "官方 A–Z 分支扫描命中最新完整包" };
                return new QueryResponse { Note = "未找到该地区与型号可用的完整包" };
            }
            return new QueryResponse { Packages = { packages[0] }, Note = "来自参考目录" };
        }

        private List<OtaPackage> ScanOfficialBranches(DeviceChoice choice, string region)
        {
            RegionInfo regionInfo;
            if (!catalog.Regions.TryGetValue(region, out regionInfo)) return new List<OtaPackage>();
            var codes = choice.ModelCodes.Distinct(StringComparer.OrdinalIgnoreCase).Take(6).ToList();
            if (codes.Count == 0) return new List<OtaPackage>();
            var found = new ConcurrentBag<OtaPackage>();
            var work = (from code in codes from letter in "ABCDEFGHIJKLMNOPQRSTUVWXYZ" select new { code, letter }).ToList();
            Parallel.ForEach(work, new ParallelOptions { MaxDegreeOfParallelism = 8 }, item =>
            {
                try
                {
                    var synthetic = new DeviceVariant
                    {
                        Device = choice.Device, Brand = choice.Brand, Region = region, Group = "Android 16",
                        Model = item.code, Product = item.code, Letter = item.letter.ToString(), ReqMode = "manual",
                        Android = 16, Server = regionInfo.Server, Nv = regionInfo.Nv,
                        BaseVersion = item.code + regionInfo.Nv + "_11." + item.letter + ".01_0001_197001010000"
                    };
                    found.Add(official.QueryLatest(synthetic));
                }
                catch { }
            });
            return VersionIndexService.SortAndDeduplicate(found);
        }

        private QueryResponse Exact(DeviceChoice choice, string region, string version, string queryHint)
        {
            if (string.IsNullOrEmpty(version)) return new QueryResponse { Note = "请输入准确的版本号或 OTA 构建号" };
            if (!reference.AllowReference) return new QueryResponse { Note = "精确历史版本检索需要启用参考目录兜底" };
            var models = RegionalVariants(choice, region).Select(item => item.Model)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (models.Count == 0) models = (choice.ModelCodes ?? new List<string>())
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (models.Count == 0)
            {
                var remote = choice.RemotePackages.FirstOrDefault(item => item.Region.ToUpperInvariant() == region);
                var fallback = remote != null ? remote.Model : (queryHint ?? "").Trim();
                if (!string.IsNullOrEmpty(fallback)) models.Add(fallback);
            }
            var historyBag = new ConcurrentBag<OtaPackage>();
            var work = new List<Action>();
            foreach (var model in models)
            {
                var requestedModel = model;
                work.Add(() =>
                {
                    try
                    {
                        foreach (var item in reference.History(requestedModel, region)) historyBag.Add(item);
                    }
                    catch { }
                });
            }
            if (work.Count > 0)
                Parallel.Invoke(new ParallelOptions { MaxDegreeOfParallelism = Math.Min(8, work.Count) }, work.ToArray());
            var history = VersionIndexService.SortAndDeduplicate(historyBag);
            var exact = history.Where(item => string.Equals(item.Version, version, StringComparison.OrdinalIgnoreCase) || string.Equals(item.OtaVersion, version, StringComparison.OrdinalIgnoreCase)).ToList();
            if (exact.Count > 0) return new QueryResponse { Packages = exact, Note = "精确匹配历史完整包" };
            var response = new QueryResponse { Alternatives = history.Take(5).ToList(), Note = "没有找到精确版本“" + version + "”" };
            if (response.Alternatives.Count > 0) response.Note += "；下方列出最近可用完整包，只有你主动选择后才会用于查询";
            return response;
        }

        private OtaPackage MergeReferenceMetadata(OtaPackage package)
        {
            if (!reference.AllowReference) return package;
            try
            {
                var match = reference.Latest(package.Model, package.Region).FirstOrDefault(item =>
                    string.Equals(item.Version, package.Version, StringComparison.OrdinalIgnoreCase) || string.Equals(item.OtaVersion, package.OtaVersion, StringComparison.OrdinalIgnoreCase));
                if (match == null) return package;
                if (string.IsNullOrEmpty(package.SecurityPatch)) package.SecurityPatch = match.SecurityPatch;
                if (match.BuildTimestamp.Length > package.BuildTimestamp.Length) package.BuildTimestamp = match.BuildTimestamp;
                if (package.Published == 0) package.Published = match.Published;
                if (string.IsNullOrEmpty(package.ChangelogUrl)) package.ChangelogUrl = match.ChangelogUrl;
            }
            catch { }
            return package;
        }
    }

    public class OfficialOtaExceptionLike : Exception
    {
        public OfficialOtaExceptionLike(string message) : base(message) { }
    }
}

using System;
using System.IO;
using System.Linq;
using System.Text;
using OtaStudio.Services;

namespace OtaStudio
{
    public static class SelfTest
    {
        public static string Run()
        {
            var output = new StringBuilder();
            var models = new ModelIndexService();
            output.AppendLine("model_entries=" + models.Entries.Count);
            var fifteen = models.Search("15 5G");
            if (!fifteen.Any(item => item.Codes.Contains("RMX5106")) || fifteen.Any(item => item.Codes.Contains("RMX3780")))
                throw new Exception("数字型号分词回归失败");
            output.AppendLine("numeric_search=pass");
            var catalog = new CatalogService();
            if (!catalog.Variants.Any(item => item.Model == "PYB110" && item.Region == "CN")
                || !catalog.Variants.Any(item => item.Model == "RMX5171" && item.Region == "IN"))
                throw new Exception("firmwareGroups 数组格式的官方目录未被载入");
            output.AppendLine("official_catalog_array_groups=pass");
            var query = new OtaQueryService(catalog, new OfficialOtaService(catalog),
                new ReferenceCatalogService("https://roms.danielspringer.at/api/ota.php"), models);
            var found = query.FindDevices("一加 11 国行版");
            var choice = found.Choices.FirstOrDefault(item => item.Origin == "builtin" && item.ModelCodes.Contains("PHB110"));
            if (choice == null) throw new Exception("内置中文机型搜索失败");
            output.AppendLine("builtin_choice=" + choice.Label);
            var oppoDefaults = query.DefaultDevices("OPPO").Choices;
            if (oppoDefaults.Count == 0 || oppoDefaults.Any(item => item.Brand != "OPPO"))
                throw new Exception("品牌默认候选过滤失败");
            output.AppendLine("oppo_default_candidates=" + oppoDefaults.Count);
            var onePlus10 = query.FindDevices("一加 10 Pro").Choices.FirstOrDefault(item => item.ModelCodes.Contains("NE2217"));
            if (onePlus10 == null || !onePlus10.ModelCodes.Contains("NE2210") || !onePlus10.ModelCodes.Contains("NE2213")
                || !onePlus10.Regions.Contains("EU") || !onePlus10.Regions.Contains("GLO"))
                throw new Exception("机型家族/地区合并失败");
            output.AppendLine("oneplus10_family=" + onePlus10.Label + " regions=" + string.Join(",", onePlus10.Regions));
            var versionFixtures = new[]
            {
                new OtaPackage { Version = "PHB110_17.0.1.100(CN01)" },
                new OtaPackage { Version = "PHB110_17.0.2.200(CN01)" },
                new OtaPackage { Version = "PHB110_17.1.0.300(CN01)" },
                new OtaPackage { Version = "PHB110_16.0.5.1301(CN01)" }
            }.ToList();
            var matched17 = VersionIndexService.Match(versionFixtures, "17");
            if (matched17.Count != 2 || matched17.Any(item => !item.Version.Contains("_17.0.")))
                throw new Exception("版本索引 17 -> 17.0.x.xxx 匹配失败");
            output.AppendLine("version_index_17=" + string.Join(",", matched17.Select(item => item.Version)));
            var a1Pro = query.FindDevices("OPPO A1 Pro").Choices.FirstOrDefault(item => item.ModelCodes.Contains("PHQ110"));
            if (a1Pro == null) throw new Exception("OPPO A1 Pro 机型索引缺失");
            var a1Versions = query.GetVersions(a1Pro, "CN").Packages;
            if (a1Versions.Count == 0)
                throw new Exception("目录外机型官方分支扫描未返回版本");
            output.AppendLine("oppo_a1_pro_versions=" + string.Join(",", a1Versions.Select(item => item.Version)));
            var padGo2 = query.FindDevices("OnePlus Pad Go 2").Choices.FirstOrDefault(item =>
                item.ModelCodes.Contains("OPD2504") && item.ModelCodes.Contains("OPD2505"));
            if (padGo2 == null) throw new Exception("OnePlus Pad Go 2 同地区多 SKU 家族缺失");
            padGo2.SelectedModel = "OPD2504";
            var padLatest = query.Query(padGo2, "EU", "latest").Packages.FirstOrDefault();
            if (padLatest == null || !string.Equals(padLatest.Model, "OPD2504", StringComparison.OrdinalIgnoreCase))
                throw new Exception("同地区多 SKU 的最新查询选择了错误型号");
            output.AppendLine("multi_sku_latest=" + padLatest.Model + "|" + padLatest.Version);
            var onePlus9Choices = query.FindDevices("一加 9").Choices;
            var onePlus9 = onePlus9Choices.FirstOrDefault(item =>
                item.Brand == "OnePlus" && item.ModelCodes.Contains("LE2113"));
            if (onePlus9 == null || onePlus9.DisplayName != "一加 9"
                || onePlus9Choices.Count(item => item.ModelCodes.Contains("LE2113")) != 1)
                throw new Exception("OnePlus 9 中文机型映射或家族去重失败");
            if (onePlus9.Regions.Any(item => item == "SG" || item == "TH" || item == "BR"))
                throw new Exception("OnePlus 9 仍展示不存在的泛化地区");
            var onePlus9Versions = query.GetVersions(onePlus9, "EU").Packages;
            if (!onePlus9Versions.Any(item => item.Version == "LE2113_14.0.0.1902(EX01)")
                || !onePlus9Versions.Any(item => item.Version == "LE2113_13.1.0.593(EX01)"))
                throw new Exception("OnePlus 9 欧版旧机型版本兜底缺失");
            var onePlus9Latest = query.Query(onePlus9, "EU", "latest").Packages.FirstOrDefault();
            if (onePlus9Latest == null || onePlus9Latest.Version != "LE2113_14.0.0.1902(EX01)"
                || onePlus9Latest.FullConfirmed || !string.IsNullOrEmpty(onePlus9Latest.SourceUrl))
                throw new Exception("OnePlus 9 已下架版本应有精确记录且不能伪造下载链接");
            var onePlus9Cn = query.GetVersions(onePlus9, "CN").Packages;
            var onePlus9Global = query.GetVersions(onePlus9, "GLO").Packages;
            if (!onePlus9Cn.Any(item => item.Version == "LE2110_14.0.0.1901(CN01)")
                || !onePlus9Global.Any(item => item.Version == "LE2115_14.0.0.1902(EX01)"))
                throw new Exception("OnePlus 9 国行/国际版旧机型版本兜底缺失");
            output.AppendLine("oneplus9_eu_versions=" + string.Join(",", onePlus9Versions.Select(item => item.Version)));
            output.AppendLine("oneplus9_cn_versions=" + string.Join(",", onePlus9Cn.Select(item => item.Version)));
            output.AppendLine("oneplus9_global_versions=" + string.Join(",", onePlus9Global.Select(item => item.Version)));
            var arb = new ArbIndexService().LookupAsync("CPH2653", "CPH2653_16.0.5.703(EX01)", "EU", "").GetAwaiter().GetResult();
            if (!arb.Found || arb.Record == null || !arb.Record.Arb.HasValue || arb.Record.Arb.Value != 1)
                throw new Exception("ARB 索引精确匹配失败");
            output.AppendLine("arb_cph2653_16_0_5_703=" + arb.Record.Arb.Value);
            var onePlus13 = query.FindDevices("一加 13").Choices.FirstOrDefault(item =>
                item.DisplayName == "一加 13" && item.ModelCodes.Contains("CPH2653"));
            if (onePlus13 == null) throw new Exception("一加 13 机型家族缺失");
            var oosPackages = new OosDownloaderService().GetLatestPackages(
                "OnePlus", "一加 13", "CPH2653", "CPH2653EEA", "EU");
            if (!oosPackages.Any(item => item.FullConfirmed && item.Version.StartsWith("CPH2653_17.", StringComparison.OrdinalIgnoreCase)))
                throw new Exception("OOS Downloader 的 OnePlus 13 欧版 ColorOS 17 完整包查询失败");
            output.AppendLine("oos_downloader_oneplus13=" + string.Join(",", oosPackages.Select(item => item.Version).Distinct()));
            var versionWatch = System.Diagnostics.Stopwatch.StartNew();
            var indexedVersions = query.GetVersions(onePlus13, "EU");
            versionWatch.Stop();
            output.AppendLine("oneplus13_version_index_ms=" + versionWatch.ElapsedMilliseconds
                + " count=" + indexedVersions.Packages.Count);
            var cachedWatch = System.Diagnostics.Stopwatch.StartNew();
            query.GetVersions(onePlus13, "EU");
            cachedWatch.Stop();
            if (cachedWatch.ElapsedMilliseconds >= 2000)
                throw new Exception("版本索引短期缓存未生效");
            output.AppendLine("oneplus13_version_cache_ms=" + cachedWatch.ElapsedMilliseconds);
            var onePlus13Package = query.Query(onePlus13, "EU", "latest").Packages.FirstOrDefault();
            if (onePlus13Package == null) throw new Exception("一加 13 欧版最新全量包查询失败");
            output.AppendLine("oneplus13_eu=" + onePlus13Package.Model + "|" + onePlus13Package.Version);
            var onePlus13Version = VersionIndexService.NumericSegments(onePlus13Package.Version);
            if (onePlus13Version.Length == 0 || onePlus13Version[0] <= 15)
                throw new Exception("留空查询仍返回基础/初始版本，没有选择最新完整包");
            var remoteImages = new RemoteImageService().ListPartitionsAsync(
                onePlus13Package.SourceUrl, onePlus13Package.Md5, System.Threading.CancellationToken.None)
                .GetAwaiter().GetResult();
            if (remoteImages.Count < 10 || !remoteImages.Any(item =>
                    string.Equals(item.Name, "boot", StringComparison.OrdinalIgnoreCase)))
                throw new Exception("单镜像分区列表查询失败");
            output.AppendLine("remote_images=" + remoteImages.Count);
            try
            {
                var onePlus13Arb = new RemoteArbChecker().CheckAsync(onePlus13Package.SourceUrl)
                    .GetAwaiter().GetResult();
                output.AppendLine("oneplus13_arb_remote=" + onePlus13Arb.Arb
                    + " partition=" + onePlus13Arb.Partition + " range_bytes=" + onePlus13Arb.BytesRead);
            }
            catch (RemoteArbException error)
            {
                if (error.Message.IndexOf("HTTP 403", StringComparison.OrdinalIgnoreCase) < 0) throw;
                output.AppendLine("oneplus13_arb_remote=skipped (CDN HTTP 403)");
            }
            var package = query.Query(choice, "CN", "latest").Packages.First();
            output.AppendLine("official_version=" + package.Version);
            output.AppendLine("official_size=" + package.Size);
            try
            {
                var directArb = new RemoteArbChecker().CheckAsync(package.SourceUrl).GetAwaiter().GetResult();
                output.AppendLine("arb_remote=" + directArb.Arb + " partition=" + directArb.Partition
                    + " range_bytes=" + directArb.BytesRead);
            }
            catch (RemoteArbException error)
            {
                if (error.Message.IndexOf("HTTP 403", StringComparison.OrdinalIgnoreCase) < 0) throw;
                output.AppendLine("arb_remote=skipped (CDN HTTP 403)");
            }
            var sources = new SourceUpdateService(AppConfig.Load());
            var updated = sources.RefreshAsync().GetAwaiter().GetResult();
            if (!updated) throw new Exception("开源数据镜像同步失败：" + sources.Metadata.LastError);
            output.AppendLine("sources_mirror=" + sources.Metadata.MirrorName);
            output.AppendLine("sources_models=" + sources.Metadata.ModelEntries);
            output.AppendLine("sources_arb_models=" + sources.Metadata.ArbModels);
            var refreshedModels = new ModelIndexService();
            if (!refreshedModels.Search("一加 13").Any(item => item.Codes.Contains("CPH2653")))
                throw new Exception("镜像同步后的机型库未生效");
            if (refreshedModels.Search("OnePlus Watch").Any() || refreshedModels.Search("OnePlus Band").Any())
                throw new Exception("可穿戴设备仍混入手机 OTA 机型");
            output.AppendLine("sources_model_reload=pass");
            var resolved = new LinkResolver().Resolve(package.SourceUrl);
            output.AppendLine("resolved_size=" + resolved.Size);
            output.AppendLine("expires_at=" + (resolved.ExpiresAt.HasValue ? resolved.ExpiresAt.Value.ToString() : "none"));
            var ndm = new NdmDatabase(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NeatDM", "NeatDB.db"));
            output.AppendLine("ndm_database=" + ndm.Available);
            if (ndm.Available) output.AppendLine("ndm_max_id=" + ndm.MaxId());
            var update = new AppUpdateService().CheckAsync().GetAwaiter().GetResult();
            output.AppendLine("app_version=" + AppInfo.Version + " latest_release="
                + (string.IsNullOrEmpty(update.LatestVersion) ? "unavailable" : update.LatestVersion)
                + (string.IsNullOrEmpty(update.Error) ? "" : " error=" + update.Error));
            output.AppendLine("PASS");
            return output.ToString();
        }
    }
}

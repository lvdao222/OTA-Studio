using System;
using System.Collections.Generic;
using System.IO;
using System.Web.Script.Serialization;

namespace OtaStudio
{
    public class AppConfig
    {
        public string DownloadRoot { get; set; } = "";
        public string LastRegion { get; set; } = "CN";
        public string LastBrand { get; set; } = "OPPO";
        public int MaxConcurrent { get; set; } = 1;
        public string Theme { get; set; } = "system";
        public int NdmPort { get; set; } = 10007;
        public string NdmDatabase { get; set; } = "";
        public string ReferenceCatalogUrl { get; set; } = "https://roms.danielspringer.at/api/ota.php";
        public bool UseReferenceFallback { get; set; } = true;
        public bool AutoUpdateSources { get; set; } = true;
        public string LvdaoPath { get; set; } = "";
        public string LvdaoArgsTemplate { get; set; } = "\"{input}\" --output \"{output}\" --all";
        public bool AutoUnpack { get; set; }
        public double WindowWidth { get; set; } = 1260;
        public double WindowHeight { get; set; } = 820;

        [ScriptIgnore]
        public static string DataDirectory
        {
            get
            {
                var overridden = Environment.GetEnvironmentVariable("OTA_STUDIO_DATA_DIR");
                var path = !string.IsNullOrWhiteSpace(overridden)
                    ? overridden
                    : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "OTA Studio");
                Directory.CreateDirectory(path);
                return path;
            }
        }

        [ScriptIgnore]
        public string TasksFile => Path.Combine(DataDirectory, "tasks.json");

        [ScriptIgnore]
        public string ConfigFile => Path.Combine(DataDirectory, "config.json");

        public static AppConfig Load()
        {
            var file = Path.Combine(DataDirectory, "config.json");
            if (File.Exists(file))
            {
                try
                {
                    var config = Json.Serializer.Deserialize<AppConfig>(File.ReadAllText(file));
                    config.Normalize();
                    return config;
                }
                catch { }
            }
            var created = new AppConfig();
            created.Normalize();
            return created;
        }

        public void Normalize()
        {
            if (string.IsNullOrWhiteSpace(DownloadRoot))
            {
                var downloads = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
                DownloadRoot = Path.Combine(downloads, "OTA Studio");
            }
            if (string.IsNullOrWhiteSpace(NdmDatabase))
                NdmDatabase = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "NeatDM", "NeatDB.db");
            if (string.IsNullOrWhiteSpace(Theme)) Theme = "system";
            if (LastBrand != "OPPO" && LastBrand != "OnePlus" && LastBrand != "realme" && LastBrand != "all")
                LastBrand = "OPPO";
            MaxConcurrent = Math.Max(1, Math.Min(8, MaxConcurrent));
            if (NdmPort < 1 || NdmPort > 65535) NdmPort = 10007;
        }

        public void Save()
        {
            Directory.CreateDirectory(DataDirectory);
            var temp = ConfigFile + ".tmp";
            File.WriteAllText(temp, Json.Serializer.Serialize(this));
            if (File.Exists(ConfigFile)) File.Delete(ConfigFile);
            File.Move(temp, ConfigFile);
        }
    }
}

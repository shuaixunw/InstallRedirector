using System;
using System.IO;
using System.Web.Script.Serialization;

namespace InstallRedirector
{
    public class AppConfig
    {
        public int ConfigVersion { get; set; }
        public string Language { get; set; } // "auto", "zh", "en"
        public string TargetDirectory { get; set; }
        public bool AutoEnableOnStartup { get; set; }
        public bool EnableRegistryRedirect { get; set; }
        public bool EnableUserProgramFilesRedirect { get; set; }
        public bool EnableUiPathWatcher { get; set; }
        public bool EnableCDriveMonitor { get; set; }
        public bool AutoCreateCompatLinks { get; set; }
        public bool AutoLinkProgramData { get; set; }
        public bool SeparateX86Folder { get; set; }
        public int AutoRestoreMinutes { get; set; } // 0 = disabled

        public AppConfig()
        {
            ConfigVersion = 2;
            Language = "auto";
            TargetDirectory = @"D:\Software";
            AutoEnableOnStartup = true;
            EnableRegistryRedirect = true;
            EnableUserProgramFilesRedirect = true;
            EnableUiPathWatcher = true;
            EnableCDriveMonitor = true;
            AutoCreateCompatLinks = true;
            AutoLinkProgramData = true;
            SeparateX86Folder = false;
            AutoRestoreMinutes = 30;
        }

        public static string DataDirectory
        {
            get
            {
                string baseDir = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                    "InstallRedirector");
                if (!Directory.Exists(baseDir))
                {
                    Directory.CreateDirectory(baseDir);
                }
                return baseDir;
            }
        }

        public static string ConfigFilePath
        {
            get { return Path.Combine(DataDirectory, "config.json"); }
        }

        public static string BackupFilePath
        {
            get { return Path.Combine(DataDirectory, "backup_state.json"); }
        }

        public static string MigrationsFilePath
        {
            get { return Path.Combine(DataDirectory, "migrations.json"); }
        }

        public static string CompatLinksFilePath
        {
            get { return Path.Combine(DataDirectory, "compat_links.json"); }
        }

        public static string EmergencyRegPath
        {
            get { return Path.Combine(DataDirectory, "Restore-Default-Registry.reg"); }
        }

        public string GetTargetForX64()
        {
            return NormalizeTargetDir(TargetDirectory);
        }

        public string GetTargetForX86()
        {
            string baseTarget = NormalizeTargetDir(TargetDirectory);
            return SeparateX86Folder ? baseTarget + " (x86)" : baseTarget;
        }

        public static string NormalizeTargetDir(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return @"D:\Software";
            }
            string cleaned = path.Trim().Replace('/', '\\');
            while (cleaned.Length > 3 && cleaned.EndsWith("\\"))
            {
                cleaned = cleaned.Substring(0, cleaned.Length - 1);
            }
            return cleaned;
        }

        public static AppConfig Load(string customPath = null)
        {
            string file = customPath ?? ConfigFilePath;
            try
            {
                if (File.Exists(file))
                {
                    string json = File.ReadAllText(file);
                    var ser = new JavaScriptSerializer();
                    var cfg = ser.Deserialize<AppConfig>(json);
                    if (cfg != null)
                    {
                        cfg.TargetDirectory = NormalizeTargetDir(cfg.TargetDirectory);
                        // Migrate v1 configs (which had no ConfigVersion and could have had checkboxes cleared during initial UI binding)
                        if (!json.Contains("\"ConfigVersion\"") || cfg.ConfigVersion < 2)
                        {
                            cfg.ConfigVersion = 2;
                            cfg.EnableUserProgramFilesRedirect = true;
                            cfg.EnableUiPathWatcher = true;
                            cfg.EnableCDriveMonitor = true;
                            cfg.AutoCreateCompatLinks = true;
                            cfg.AutoLinkProgramData = true;
                            if (customPath == null) cfg.Save();
                        }
                        return cfg;
                    }
                }
            }
            catch
            {
                // Fall back to default config on corruption
            }
            return new AppConfig();
        }

        public void Save()
        {
            try
            {
                TargetDirectory = NormalizeTargetDir(TargetDirectory);
                var ser = new JavaScriptSerializer();
                string json = ser.Serialize(this);
                string tmp = ConfigFilePath + ".tmp";
                File.WriteAllText(tmp, json);
                if (File.Exists(ConfigFilePath))
                {
                    File.Delete(ConfigFilePath);
                }
                File.Move(tmp, ConfigFilePath);
            }
            catch
            {
                // Non-fatal
            }
        }
    }
}

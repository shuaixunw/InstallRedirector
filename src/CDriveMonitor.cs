using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;

namespace InstallRedirector
{
    public class DetectedNewFolder
    {
        public string FolderName { get; set; }
        public string FullPath { get; set; }
        public string Category { get; set; }
        public long SizeBytes { get; set; }
        public bool IsAlreadyJunction { get; set; }
    }

    public class JunctionMigrationRecord
    {
        public string OriginalCPath { get; set; }
        public string TargetDPath { get; set; }
        public string MigratedAt { get; set; }
    }

    /// <summary>
    /// Tracks newly created directories on C: while redirect mode is active and offers
    /// lossless cross-volume migration to D:\Software via NTFS Directory Junction (mklink /J).
    /// </summary>
    public class CDriveMonitor
    {
        private static readonly HashSet<string> LocalAppDataIgnoreNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Temp", "Microsoft", "Packages", "Programs", "CrashDumps", "D3DSCache",
            "NVIDIA", "NVIDIA Corporation", "AMD", "Intel", "Google", "Mozilla",
            "ElevatedDiagnostics", "IconCache.db", "ConnectedDevicesPlatform",
            "Comms", "PeerDistRepub", "Publishers", "PlaceholderTileLogoFolder",
            "SquirrelTemp", "ToastNotificationManagerCompat", "Windows", "cache",
            "pip", "uv", "npm-cache", "Yarn", "NuGet"
        };

        private readonly Dictionary<string, HashSet<string>> _snapshots = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        private List<string> _watchedRoots;

        public event Action<string> OnLog;

        public bool HasSnapshot { get { return _snapshots.Count > 0; } }

        public CDriveMonitor(IEnumerable<string> customRoots = null)
        {
            if (customRoots != null)
            {
                _watchedRoots = customRoots.ToList();
            }
            else
            {
                string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                string programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
                _watchedRoots = new List<string>
                {
                    @"C:\Program Files",
                    @"C:\Program Files (x86)",
                    Path.Combine(localAppData, "Programs"),
                    localAppData,
                    programData
                };
            }
        }

        public void TakeSnapshot()
        {
            _snapshots.Clear();
            foreach (string root in _watchedRoots)
            {
                var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                if (Directory.Exists(root))
                {
                    try
                    {
                        foreach (string dir in Directory.GetDirectories(root))
                        {
                            set.Add(Path.GetFileName(dir));
                        }
                    }
                    catch { }
                }
                _snapshots[root] = set;
            }
            Log(L.T(
                "[C盘监控] 已记录当前 C 盘程序目录快照，安装结束后可一键检测新增目录。",
                "[CDriveMonitor] Baseline snapshot of C: program folders captured."));
        }

        public List<DetectedNewFolder> ScanNewFolders(bool includeJunctions = false)
        {
            var results = new List<DetectedNewFolder>();
            if (_snapshots.Count == 0) return results;

            string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string programData = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);

            foreach (string root in _watchedRoots)
            {
                if (!Directory.Exists(root)) continue;
                HashSet<string> baseline;
                if (!_snapshots.TryGetValue(root, out baseline)) continue;

                bool isLocalAppDataRoot = string.Equals(root, localAppData, StringComparison.OrdinalIgnoreCase);
                bool isProgramDataRoot = string.Equals(root, programData, StringComparison.OrdinalIgnoreCase);

                try
                {
                    foreach (string dir in Directory.GetDirectories(root))
                    {
                        string name = Path.GetFileName(dir);
                        if (string.IsNullOrEmpty(name)) continue;
                        if (baseline.Contains(name)) continue;
                        if (isLocalAppDataRoot && LocalAppDataIgnoreNames.Contains(name)) continue;
                        if (isProgramDataRoot && (LocalAppDataIgnoreNames.Contains(name) || AutoLinkManager.IsIgnoredTempFolderName(name) || name.Equals("Package Cache", StringComparison.OrdinalIgnoreCase))) continue;

                        bool isReparse = IsJunctionOrSymlink(dir);
                        if (isReparse && !includeJunctions) continue;

                        results.Add(new DetectedNewFolder
                        {
                            FolderName = name,
                            FullPath = dir,
                            Category = root,
                            SizeBytes = isReparse ? 0 : SafeComputeDirectorySize(dir, 5000),
                            IsAlreadyJunction = isReparse
                        });
                    }
                }
                catch { }
            }

            return results;
        }

        public static bool IsJunctionOrSymlink(string path)
        {
            try
            {
                var attrs = File.GetAttributes(path);
                return (attrs & FileAttributes.ReparsePoint) != 0;
            }
            catch
            {
                return false;
            }
        }

        public bool MigrateToJunction(
            string sourceFolder,
            string targetRoot,
            out string targetFolder,
            out string error,
            string migrationsFilePath = null)
        {
            targetFolder = null;
            error = null;

            if (string.IsNullOrWhiteSpace(sourceFolder) || !Directory.Exists(sourceFolder))
            {
                error = L.T("源目录不存在：", "Source folder does not exist: ") + sourceFolder;
                return false;
            }

            if (IsJunctionOrSymlink(sourceFolder))
            {
                error = L.T("该目录已经是软链接/目录联接，无需重复迁移。", "This folder is already a junction/symlink.");
                return false;
            }

            string cleanRoot = AppConfig.NormalizeTargetDir(targetRoot);
            if (!Directory.Exists(cleanRoot))
            {
                Directory.CreateDirectory(cleanRoot);
            }

            string folderName = Path.GetFileName(sourceFolder.TrimEnd('\\', '/'));
            if (string.IsNullOrEmpty(folderName))
            {
                error = L.T("无效的源目录名称。", "Invalid source folder name.");
                return false;
            }

            // Safety check: refuse migrating critical system roots
            string fullSource = Path.GetFullPath(sourceFolder).TrimEnd('\\');
            if (fullSource.Equals(@"C:\Program Files", StringComparison.OrdinalIgnoreCase) ||
                fullSource.Equals(@"C:\Program Files (x86)", StringComparison.OrdinalIgnoreCase) ||
                fullSource.Equals(@"C:\Windows", StringComparison.OrdinalIgnoreCase) ||
                fullSource.Equals(@"C:\Users", StringComparison.OrdinalIgnoreCase))
            {
                error = L.T("禁止直接迁移系统根目录，请选择具体的软件子目录。", "Refusing to migrate a protected system root directory. Please select an individual app subfolder.");
                return false;
            }

            // Check if any process is currently running from inside sourceFolder
            var runningProcs = FindProcessesRunningFrom(fullSource);
            if (runningProcs.Count > 0)
            {
                error = L.T("检测到以下程序正在运行并占用该目录，请先退出后再迁移：\n", "The following running processes are using this folder. Please close them first:\n") + string.Join(", ", runningProcs);
                return false;
            }

            // For C:\ProgramData\<App>, place real files cleanly into <TargetDrive>:\ProgramData\<App>
            // so apps checking <InstallDrive>:\ProgramData\<App> (like Logitech G HUB) also work seamlessly!
            string programDataRoot = Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            bool isProgramDataItem = !string.IsNullOrEmpty(programDataRoot) &&
                fullSource.StartsWith(programDataRoot.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);

            string destBase = cleanRoot;
            if (isProgramDataItem)
            {
                string driveRoot = Path.GetPathRoot(cleanRoot);
                if (!string.IsNullOrWhiteSpace(driveRoot))
                {
                    destBase = Path.Combine(driveRoot, "ProgramData");
                    if (!Directory.Exists(destBase)) Directory.CreateDirectory(destBase);
                }
            }

            targetFolder = Path.Combine(destBase, folderName);
            bool removedTemporaryReverseJunction = false;
            if (Directory.Exists(targetFolder))
            {
                // If AutoLinkManager had placed a temporary reverse junction (e.g. D:\ProgramData\LGHUB -> C:\ProgramData\LGHUB),
                // remove only the junction entry first so we can move the real files directly into D:\ProgramData\LGHUB!
                if (IsJunctionOrSymlink(targetFolder))
                {
                    try
                    {
                        Directory.Delete(targetFolder, false);
                        removedTemporaryReverseJunction = true;
                        // Remove stale compat link entry if tracked
                        string removedLinkPath = targetFolder;
                        var compatList = AutoLinkManager.LoadCompatLinks();
                        compatList.RemoveAll(r => string.Equals(r.LinkPath, removedLinkPath, StringComparison.OrdinalIgnoreCase));
                        AutoLinkManager.SaveCompatLinks(AppConfig.CompatLinksFilePath, compatList);
                    }
                    catch { }
                }

                if (Directory.Exists(targetFolder))
                {
                    // Avoid overwriting an existing real folder with the same name
                    int suffix = 2;
                    while (Directory.Exists(targetFolder + "_" + suffix)) suffix++;
                    targetFolder = targetFolder + "_" + suffix;
                }
            }

            string backupOldPath = fullSource + ".__redir_bak_" + DateTime.Now.ToString("HHmmss");

            try
            {
                Log(L.F("[软链接搬家] 正在复制 {0} -> {1} ...", "[Migration] Copying {0} -> {1} ...", fullSource, targetFolder));
                CopyDirectoryRecursive(fullSource, targetFolder);

                // Rename original directory first (atomic check that nothing locks the folder!)
                Directory.Move(fullSource, backupOldPath);

                // Create NTFS Directory Junction at original path pointing to D:\Software\...
                string mkErr;
                if (!CreateJunction(fullSource, targetFolder, out mkErr))
                {
                    // Roll back rename immediately
                    Directory.Move(backupOldPath, fullSource);
                    TryDeleteDirectory(targetFolder);
                    if (removedTemporaryReverseJunction)
                    {
                        string _;
                        CreateJunction(targetFolder, fullSource, out _);
                    }
                    error = L.T("创建目录联接 (Junction) 失败：", "Failed to create NTFS Directory Junction: ") + mkErr;
                    return false;
                }

                // Delete backup copy on C:
                TryDeleteDirectory(backupOldPath);

                // Record migration
                var records = LoadMigrations(migrationsFilePath ?? AppConfig.MigrationsFilePath);
                records.Add(new JunctionMigrationRecord
                {
                    OriginalCPath = fullSource,
                    TargetDPath = targetFolder,
                    MigratedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")
                });
                SaveMigrations(migrationsFilePath ?? AppConfig.MigrationsFilePath, records);

                Log(L.F("[软链接搬家] 迁移成功！{0} ==> {1}", "[Migration] Migrated successfully! {0} ==> {1}", fullSource, targetFolder));
                return true;
            }
            catch (Exception ex)
            {
                // Roll back cleanly if original was renamed
                if (!Directory.Exists(fullSource) && Directory.Exists(backupOldPath))
                {
                    try { Directory.Move(backupOldPath, fullSource); } catch { }
                }
                if (Directory.Exists(targetFolder))
                {
                    TryDeleteDirectory(targetFolder);
                }
                if (removedTemporaryReverseJunction && !Directory.Exists(targetFolder) && Directory.Exists(fullSource))
                {
                    string ignoredErr;
                    CreateJunction(targetFolder, fullSource, out ignoredErr);
                }
                error = L.T("迁移失败（已自动回滚，未丢失任何文件）：", "Migration failed (rolled back safely, no files lost): ") + ex.Message;
                return false;
            }
        }

        public bool RevertMigration(JunctionMigrationRecord record, out string error, string migrationsFilePath = null)
        {
            error = null;
            if (record == null)
            {
                error = L.T("记录为空。", "Record is null.");
                return false;
            }

            if (!Directory.Exists(record.TargetDPath))
            {
                error = L.T("目标目录不存在，无法还原：", "Target folder does not exist, cannot revert: ") + record.TargetDPath;
                return false;
            }

            var runningProcs = FindProcessesRunningFrom(record.OriginalCPath);
            runningProcs.AddRange(FindProcessesRunningFrom(record.TargetDPath));
            if (runningProcs.Count > 0)
            {
                error = L.T("请先关闭正在使用该目录的程序：\n", "Please close running programs using this folder first:\n") + string.Join(", ", runningProcs.Distinct());
                return false;
            }

            try
            {
                if (Directory.Exists(record.OriginalCPath))
                {
                    if (!IsJunctionOrSymlink(record.OriginalCPath))
                    {
                        error = L.T("原路径已不是软链接目录，为防止覆盖已取消操作。", "Original path is no longer a junction; canceled to prevent overwriting data.");
                        return false;
                    }
                    // Deleting a junction removes only the reparse point, NOT target files
                    Directory.Delete(record.OriginalCPath, false);
                }

                CopyDirectoryRecursive(record.TargetDPath, record.OriginalCPath);
                TryDeleteDirectory(record.TargetDPath);

                string storePath = migrationsFilePath ?? AppConfig.MigrationsFilePath;
                var records = LoadMigrations(storePath);
                records.RemoveAll(r => string.Equals(r.OriginalCPath, record.OriginalCPath, StringComparison.OrdinalIgnoreCase));
                SaveMigrations(storePath, records);

                Log(L.F("[还原搬家] 已将 {0} 完整还原回 {1}", "[Revert] Restored {0} back to {1}", record.TargetDPath, record.OriginalCPath));
                return true;
            }
            catch (Exception ex)
            {
                // Re-create junction if copy failed mid-way
                if (!Directory.Exists(record.OriginalCPath) && Directory.Exists(record.TargetDPath))
                {
                    string _;
                    CreateJunction(record.OriginalCPath, record.TargetDPath, out _);
                }
                error = L.T("还原失败：", "Revert failed: ") + ex.Message;
                return false;
            }
        }

        public static List<JunctionMigrationRecord> LoadMigrations(string path = null)
        {
            string file = path ?? AppConfig.MigrationsFilePath;
            try
            {
                if (File.Exists(file))
                {
                    string json = File.ReadAllText(file, Encoding.UTF8);
                    var ser = new JavaScriptSerializer();
                    return ser.Deserialize<List<JunctionMigrationRecord>>(json) ?? new List<JunctionMigrationRecord>();
                }
            }
            catch { }
            return new List<JunctionMigrationRecord>();
        }

        public static void SaveMigrations(string path, List<JunctionMigrationRecord> records)
        {
            string dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }
            var ser = new JavaScriptSerializer();
            File.WriteAllText(path, ser.Serialize(records), Encoding.UTF8);
        }

        public static bool CreateJunction(string linkPath, string targetPath, out string error)
        {
            error = null;
            try
            {
                var psi = new ProcessStartInfo
                {
                    FileName = "cmd.exe",
                    Arguments = string.Format("/c mklink /J \"{0}\" \"{1}\"", linkPath, targetPath),
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardError = true,
                    RedirectStandardOutput = true
                };
                using (var p = Process.Start(psi))
                {
                    string err = p.StandardError.ReadToEnd();
                    string output = p.StandardOutput.ReadToEnd();
                    p.WaitForExit(10000);
                    if (p.ExitCode == 0 && Directory.Exists(linkPath) && IsJunctionOrSymlink(linkPath))
                    {
                        return true;
                    }
                    error = string.IsNullOrWhiteSpace(err) ? output : err;
                    return false;
                }
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        private static List<string> FindProcessesRunningFrom(string folderPath)
        {
            var found = new List<string>();
            string prefix = folderPath.TrimEnd('\\') + "\\";
            foreach (var proc in Process.GetProcesses())
            {
                try
                {
                    string img = NativeMethods.GetProcessImagePath((uint)proc.Id);
                    if (!string.IsNullOrEmpty(img) && img.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    {
                        found.Add(proc.ProcessName + " (PID " + proc.Id + ")");
                    }
                }
                catch { }
                finally
                {
                    try { proc.Dispose(); } catch { }
                }
            }
            return found;
        }

        private static void CopyDirectoryRecursive(string sourceDir, string destDir)
        {
            Directory.CreateDirectory(destDir);
            foreach (string file in Directory.GetFiles(sourceDir))
            {
                string destFile = Path.Combine(destDir, Path.GetFileName(file));
                File.Copy(file, destFile, true);
            }
            foreach (string subDir in Directory.GetDirectories(sourceDir))
            {
                string name = Path.GetFileName(subDir);
                string destSub = Path.Combine(destDir, name);
                if (IsJunctionOrSymlink(subDir))
                {
                    // Avoid infinite recursion on nested reparse points
                    continue;
                }
                CopyDirectoryRecursive(subDir, destSub);
            }
        }

        private static void TryDeleteDirectory(string path)
        {
            try
            {
                if (!Directory.Exists(path)) return;
                // Clear read-only attributes that sometimes block deletion
                foreach (string file in Directory.GetFiles(path, "*", SearchOption.AllDirectories))
                {
                    try { File.SetAttributes(file, FileAttributes.Normal); } catch { }
                }
                Directory.Delete(path, true);
            }
            catch { }
        }

        private static long SafeComputeDirectorySize(string dir, int maxFiles)
        {
            long total = 0;
            int count = 0;
            var stack = new Stack<string>();
            stack.Push(dir);

            while (stack.Count > 0 && count < maxFiles)
            {
                string current = stack.Pop();
                try
                {
                    foreach (string f in Directory.GetFiles(current))
                    {
                        try
                        {
                            total += new FileInfo(f).Length;
                        }
                        catch { }
                        count++;
                        if (count >= maxFiles) break;
                    }
                    foreach (string sub in Directory.GetDirectories(current))
                    {
                        if (!IsJunctionOrSymlink(sub))
                        {
                            stack.Push(sub);
                        }
                    }
                }
                catch { }
            }
            return total;
        }

        public static string FormatBytes(long bytes)
        {
            if (bytes < 1024) return bytes + " B";
            double kb = bytes / 1024.0;
            if (kb < 1024) return kb.ToString("0.0") + " KB";
            double mb = kb / 1024.0;
            if (mb < 1024) return mb.ToString("0.0") + " MB";
            return (mb / 1024.0).ToString("0.00") + " GB";
        }

        private void Log(string msg)
        {
            var handler = OnLog;
            if (handler != null) handler(msg);
        }
    }
}

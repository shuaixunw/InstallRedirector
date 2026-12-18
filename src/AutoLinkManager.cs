using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace InstallRedirector
{
    public class CompatLinkRecord
    {
        public string LinkPath { get; set; }
        public string TargetPath { get; set; }
        public string Category { get; set; } // "ProgramFiles", "ProgramFilesX86", "UserPrograms", "ProgramData", "CustomHint"
        public string CreatedAt { get; set; }
    }

    public enum FolderArch
    {
        Unknown,
        X64,
        X86,
        Mixed
    }

    /// <summary>
    /// Automatically detects newly installed software folders in the redirect target (e.g. D:\Software\<App>)
    /// during an active redirect session and creates 0-byte compatibility NTFS Directory Junctions
    /// (e.g. C:\Program Files\<App> -> D:\Software\<App>, plus matching D:\ProgramData\<App> -> C:\ProgramData\<App>)
    /// so apps that hardcode %ProgramFiles% or <InstallDrive>:\ProgramData work seamlessly immediately
    /// and after InstallRedirector closes.
    /// </summary>
    public class AutoLinkManager : IDisposable
    {
        private static readonly HashSet<string> ProgramDataIgnoreNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "Microsoft", "Package Cache", "Packages", "Windows", "InstallRedirector",
            "USOShared", "USOPrivate", "regid.1991-06.com.microsoft", "Temp",
            "WindowsHolographicDevices", "ssh", "Application Data", "Desktop",
            "Documents", "Start Menu", "Templates"
        };

        private readonly string _cProgramFiles;
        private readonly string _cProgramFilesX86;
        private readonly string _cProgramData;
        private readonly string _cUserPrograms;
        private readonly string _storageFilePath;

        private readonly object _lock = new object();
        private readonly object _scanLock = new object();
        private readonly Dictionary<string, HashSet<string>> _targetBaselines = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _programDataBaseline = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, DateTime> _firstSeenUtc = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _processedTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _sessionNewAppNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly List<CompatLinkRecord> _sessionCreatedLinks = new List<CompatLinkRecord>();

        // Maps redirected target folder path -> original C-drive path captured by UI watcher
        private readonly Dictionary<string, string> _uiRewriteHints = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        private string _targetX64 = @"D:\Software";
        private string _targetX86 = @"D:\Software";
        private bool _separateX86;
        private bool _enableProgramFilesLinks = true;
        private bool _enableProgramDataLinks = true;
        private readonly int _debounceMs;
        private readonly int _pollIntervalMs;

        private Thread _workerThread;
        private volatile bool _running;

        public event Action<string> OnLog;
        public event Action<CompatLinkRecord> OnLinkCreated;

        public bool IsRunning { get { return _running; } }

        public int SessionCreatedCount
        {
            get
            {
                lock (_lock) { return _sessionCreatedLinks.Count; }
            }
        }

        public AutoLinkManager(
            string cProgramFiles = null,
            string cProgramFilesX86 = null,
            string cProgramData = null,
            string cUserPrograms = null,
            string storageFilePath = null,
            int debounceMs = 2000,
            int pollIntervalMs = 1500)
        {
            _cProgramFiles = cProgramFiles ?? @"C:\Program Files";
            _cProgramFilesX86 = cProgramFilesX86 ?? @"C:\Program Files (x86)";
            _cProgramData = cProgramData ?? Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData);
            _cUserPrograms = cUserPrograms ?? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Programs");
            _storageFilePath = storageFilePath ?? AppConfig.CompatLinksFilePath;
            _debounceMs = Math.Max(0, debounceMs);
            _pollIntervalMs = Math.Max(200, pollIntervalMs);
        }

        public void StartSession(AppConfig config)
        {
            StartSession(
                config.GetTargetForX64(),
                config.GetTargetForX86(),
                config.SeparateX86Folder,
                config.AutoCreateCompatLinks,
                config.AutoLinkProgramData);
        }

        public void StartSession(
            string targetX64,
            string targetX86,
            bool separateX86,
            bool enableProgramFilesLinks,
            bool enableProgramDataLinks)
        {
            StopAndFinalize(runFinalSweep: false);

            lock (_lock)
            {
                _targetX64 = AppConfig.NormalizeTargetDir(targetX64);
                _targetX86 = AppConfig.NormalizeTargetDir(targetX86);
                _separateX86 = separateX86;
                _enableProgramFilesLinks = enableProgramFilesLinks;
                _enableProgramDataLinks = enableProgramDataLinks;

                _targetBaselines.Clear();
                _programDataBaseline.Clear();
                _firstSeenUtc.Clear();
                _processedTargets.Clear();
                _sessionNewAppNames.Clear();
                _sessionCreatedLinks.Clear();
                _uiRewriteHints.Clear();

                CaptureDirBaseline(_targetX64);
                if (!string.Equals(_targetX86, _targetX64, StringComparison.OrdinalIgnoreCase))
                {
                    CaptureDirBaseline(_targetX86);
                }

                if (Directory.Exists(_cProgramData))
                {
                    try
                    {
                        foreach (string dir in Directory.GetDirectories(_cProgramData))
                        {
                            string name = Path.GetFileName(dir);
                            if (!string.IsNullOrEmpty(name)) _programDataBaseline.Add(name);
                        }
                    }
                    catch { }
                }
            }

            if (!_enableProgramFilesLinks && !_enableProgramDataLinks)
            {
                return;
            }

            _running = true;
            _workerThread = new Thread(WatchLoop)
            {
                IsBackground = true,
                Name = "AutoLinkManagerThread"
            };
            _workerThread.Start();
            Log(L.T(
                "[自动软链接] 已启动实时目录监控：新安装到目标盘的软件将自动在 C 盘补建 0 字节兼容软链接。",
                "[AutoLink] Real-time watcher started: newly installed apps on target drive will automatically get 0-byte compatibility junctions on C:."));
        }

        public void UpdateTargets(string targetX64, string targetX86, bool separateX86)
        {
            lock (_lock)
            {
                _targetX64 = AppConfig.NormalizeTargetDir(targetX64);
                _targetX86 = AppConfig.NormalizeTargetDir(targetX86);
                _separateX86 = separateX86;
                if (!_targetBaselines.ContainsKey(_targetX64)) CaptureDirBaseline(_targetX64);
                if (!_targetBaselines.ContainsKey(_targetX86)) CaptureDirBaseline(_targetX86);
            }
        }

        public void RegisterUiRewriteHint(string originalCPath, string rewrittenTargetPath)
        {
            if (string.IsNullOrWhiteSpace(originalCPath) || string.IsNullOrWhiteSpace(rewrittenTargetPath))
            {
                return;
            }
            string cleanOrig = originalCPath.Trim().Trim('"').Replace('/', '\\').TrimEnd('\\');
            string cleanTarget = rewrittenTargetPath.Trim().Trim('"').Replace('/', '\\').TrimEnd('\\');
            if (cleanOrig.Length <= 3 || cleanTarget.Length <= 3) return;

            lock (_lock)
            {
                _uiRewriteHints[cleanTarget] = cleanOrig;
            }
        }

        public int StopAndFinalize(bool runFinalSweep = true)
        {
            _running = false;
            try
            {
                if (_workerThread != null && _workerThread.IsAlive)
                {
                    _workerThread.Join(1500);
                }
            }
            catch { }
            _workerThread = null;

            int createdInFinal = 0;
            if (runFinalSweep && (_enableProgramFilesLinks || _enableProgramDataLinks))
            {
                try
                {
                    createdInFinal = ScanAndCreateLinks(ignoreDebounce: true);
                    CleanupDanglingSessionLinks();
                }
                catch { }
            }
            return createdInFinal;
        }

        private void WatchLoop()
        {
            while (_running)
            {
                try
                {
                    ScanAndCreateLinks(ignoreDebounce: false);
                }
                catch
                {
                    // Never crash background watcher
                }

                int slept = 0;
                while (_running && slept < _pollIntervalMs)
                {
                    Thread.Sleep(100);
                    slept += 100;
                }
            }
        }

        /// <summary>
        /// Scans redirect targets and C:\ProgramData for newly created folders and automatically
        /// establishes 0-byte compatibility Junctions. Exposed publicly for deterministic testing.
        /// </summary>
        public int ScanAndCreateLinks(bool ignoreDebounce = false)
        {
            lock (_scanLock)
            {
                int createdCount = 0;

                string targetX64;
                string targetX86;
                bool separateX86;
                bool doPfLinks;
                bool doPdLinks;

                lock (_lock)
                {
                    targetX64 = _targetX64;
                    targetX86 = _targetX86;
                    separateX86 = _separateX86;
                    doPfLinks = _enableProgramFilesLinks;
                    doPdLinks = _enableProgramDataLinks;
                }

                if (doPfLinks)
                {
                    createdCount += ScanTargetRoot(targetX64, isExplicitX86Root: false, separateX86: separateX86, ignoreDebounce: ignoreDebounce);
                    if (!string.Equals(targetX86, targetX64, StringComparison.OrdinalIgnoreCase))
                    {
                        createdCount += ScanTargetRoot(targetX86, isExplicitX86Root: true, separateX86: separateX86, ignoreDebounce: ignoreDebounce);
                    }

                    // Also inspect nested UI-rewritten hints (e.g. C:\Program Files (x86)\Vendor\App -> D:\Software\Vendor\App)
                    createdCount += ScanUiHints(ignoreDebounce);
                }

                if (doPdLinks)
                {
                    createdCount += ScanNewProgramData(targetX64, ignoreDebounce);
                }

                return createdCount;
            }
        }

        private int ScanTargetRoot(string targetRoot, bool isExplicitX86Root, bool separateX86, bool ignoreDebounce)
        {
            if (string.IsNullOrWhiteSpace(targetRoot) || !Directory.Exists(targetRoot)) return 0;

            HashSet<string> baseline;
            lock (_lock)
            {
                if (!_targetBaselines.TryGetValue(targetRoot, out baseline))
                {
                    CaptureDirBaseline(targetRoot);
                    return 0;
                }
                baseline = new HashSet<string>(baseline, StringComparer.OrdinalIgnoreCase);
            }

            int created = 0;
            string[] dirs;
            try { dirs = Directory.GetDirectories(targetRoot); }
            catch { return 0; }

            foreach (string fullDir in dirs)
            {
                string name = Path.GetFileName(fullDir);
                if (string.IsNullOrEmpty(name)) continue;
                if (baseline.Contains(name)) continue;
                if (IsIgnoredTempFolderName(name)) continue;
                if (CDriveMonitor.IsJunctionOrSymlink(fullDir)) continue;

                // Record newly installed app name even before debounce finishes so ProgramData matching sees it
                lock (_lock)
                {
                    _sessionNewAppNames.Add(name);
                }

                if (!IsReadyForLinking(fullDir, ignoreDebounce)) continue;

                bool alreadyProcessed;
                lock (_lock) { alreadyProcessed = _processedTargets.Contains(fullDir); }
                if (alreadyProcessed) continue;

                // Determine exact C-drive link path(s) to create
                var desiredLinks = DetermineCompatLinksForFolder(fullDir, name, isExplicitX86Root, separateX86);
                foreach (var spec in desiredLinks)
                {
                    if (TryCreateAndRecordCompatLink(spec.Item1, fullDir, spec.Item2, recordInSession: true))
                    {
                        created++;
                    }
                }

                lock (_lock) { _processedTargets.Add(fullDir); }
            }

            return created;
        }

        private int ScanUiHints(bool ignoreDebounce)
        {
            List<KeyValuePair<string, string>> hints;
            lock (_lock)
            {
                if (_uiRewriteHints.Count == 0) return 0;
                hints = _uiRewriteHints.ToList();
            }

            int created = 0;
            foreach (var kv in hints)
            {
                string targetDir = kv.Key;
                string origCPath = kv.Value;

                if (!Directory.Exists(targetDir)) continue;
                if (CDriveMonitor.IsJunctionOrSymlink(targetDir)) continue;

                string folderName = Path.GetFileName(targetDir);
                if (!string.IsNullOrEmpty(folderName) && !IsIgnoredTempFolderName(folderName))
                {
                    lock (_lock) { _sessionNewAppNames.Add(folderName); }
                }

                if (!IsReadyForLinking(targetDir, ignoreDebounce)) continue;

                string category = ClassifyLinkCategory(origCPath);
                if (TryCreateAndRecordCompatLink(origCPath, targetDir, category, recordInSession: true))
                {
                    created++;
                }
            }

            return created;
        }

        private int ScanNewProgramData(string targetRoot, bool ignoreDebounce)
        {
            if (string.IsNullOrWhiteSpace(_cProgramData) || !Directory.Exists(_cProgramData)) return 0;

            string targetDriveRoot = Path.GetPathRoot(targetRoot);
            string cDriveRoot = Path.GetPathRoot(_cProgramData);
            // Only needed when target install drive differs from C:\ (e.g. D:\ vs C:\)
            if (string.IsNullOrWhiteSpace(targetDriveRoot) ||
                string.Equals(targetDriveRoot, cDriveRoot, StringComparison.OrdinalIgnoreCase))
            {
                return 0;
            }

            HashSet<string> baseline;
            List<string> newAppNames;
            lock (_lock)
            {
                baseline = new HashSet<string>(_programDataBaseline, StringComparer.OrdinalIgnoreCase);
                newAppNames = _sessionNewAppNames.ToList();
            }

            if (newAppNames.Count == 0) return 0;

            string targetProgramDataRoot = Path.Combine(targetDriveRoot, "ProgramData");
            int created = 0;

            string[] dirs;
            try { dirs = Directory.GetDirectories(_cProgramData); }
            catch { return 0; }

            foreach (string cPdDir in dirs)
            {
                string name = Path.GetFileName(cPdDir);
                if (string.IsNullOrEmpty(name)) continue;
                if (baseline.Contains(name)) continue;
                if (ProgramDataIgnoreNames.Contains(name)) continue;
                if (IsIgnoredTempFolderName(name)) continue;
                if (CDriveMonitor.IsJunctionOrSymlink(cPdDir)) continue;

                // Match against any app folder newly installed onto D:\ during this session
                if (!MatchesAnySessionApp(name, newAppNames)) continue;
                if (!IsReadyForLinking(cPdDir, ignoreDebounce)) continue;

                string targetPdLink = Path.Combine(targetProgramDataRoot, name);
                if (TryCreateAndRecordCompatLink(targetPdLink, cPdDir, "ProgramData", recordInSession: true))
                {
                    created++;
                }
            }

            return created;
        }

        /// <summary>
        /// One-click manual helper for fixing an ALREADY-installed folder in D:\Software\<App>
        /// (e.g., an app installed before AutoLinkManager existed).
        /// </summary>
        public List<CompatLinkRecord> CreateCompatLinksForExistingFolder(
            string targetAppFolder,
            bool alsoLinkX86,
            bool alsoLinkProgramData,
            out string message)
        {
            var created = new List<CompatLinkRecord>();
            message = null;

            if (string.IsNullOrWhiteSpace(targetAppFolder) || !Directory.Exists(targetAppFolder))
            {
                message = L.T("所选目录不存在：", "Selected folder does not exist: ") + targetAppFolder;
                return created;
            }

            string cleanTarget = Path.GetFullPath(targetAppFolder).TrimEnd('\\');
            string folderName = Path.GetFileName(cleanTarget);
            if (string.IsNullOrWhiteSpace(folderName))
            {
                message = L.T(
                    "请选择具体的软件子目录（例如 D:\\Software\\MyApp），不要直接选根目录。",
                    "Please select a specific app subfolder (e.g. D:\\Software\\MyApp), not a drive root.");
                return created;
            }

            if (CDriveMonitor.IsJunctionOrSymlink(cleanTarget))
            {
                message = L.T("该目录本身已经是软链接。", "This folder is already a symlink/junction.");
                return created;
            }

            FolderArch arch = DetectFolderArchitecture(cleanTarget);
            var specs = new List<Tuple<string, string>>();
            specs.Add(Tuple.Create(Path.Combine(_cProgramFiles, folderName), "ProgramFiles"));
            if (alsoLinkX86 || arch == FolderArch.X86 || arch == FolderArch.Mixed)
            {
                specs.Add(Tuple.Create(Path.Combine(_cProgramFilesX86, folderName), "ProgramFilesX86"));
            }

            foreach (var sp in specs)
            {
                CompatLinkRecord rec;
                if (TryCreateAndRecordCompatLink(sp.Item1, cleanTarget, sp.Item2, recordInSession: false, createdRecord: out rec))
                {
                    created.Add(rec);
                }
            }

            if (alsoLinkProgramData && Directory.Exists(_cProgramData))
            {
                string targetDriveRoot = Path.GetPathRoot(cleanTarget);
                string cDriveRoot = Path.GetPathRoot(_cProgramData);
                if (!string.IsNullOrWhiteSpace(targetDriveRoot) &&
                    !string.Equals(targetDriveRoot, cDriveRoot, StringComparison.OrdinalIgnoreCase))
                {
                    string targetPdRoot = Path.Combine(targetDriveRoot, "ProgramData");
                    try
                    {
                        foreach (string cPdDir in Directory.GetDirectories(_cProgramData))
                        {
                            string pdName = Path.GetFileName(cPdDir);
                            if (string.IsNullOrEmpty(pdName) || ProgramDataIgnoreNames.Contains(pdName)) continue;
                            if (CDriveMonitor.IsJunctionOrSymlink(cPdDir)) continue;
                            if (MatchesAppName(pdName, folderName))
                            {
                                string linkPath = Path.Combine(targetPdRoot, pdName);
                                CompatLinkRecord rec;
                                if (TryCreateAndRecordCompatLink(linkPath, cPdDir, "ProgramData", recordInSession: false, createdRecord: out rec))
                                {
                                    created.Add(rec);
                                }
                            }
                        }
                    }
                    catch { }
                }
            }

            if (created.Count == 0)
            {
                message = L.T(
                    "未新建任何软链接（可能 C 盘同名目录或软链接已存在，或缺少管理员权限）。",
                    "No new junctions created (a matching C: folder/junction may already exist, or Administrator permission is missing).");
            }
            else
            {
                message = L.F(
                    "已成功为 {0} 创建 {1} 个 0 字节兼容软链接！",
                    "Successfully created {1} 0-byte compatibility junction(s) for {0}!",
                    folderName, created.Count);
            }
            return created;
        }

        private List<Tuple<string, string>> DetermineCompatLinksForFolder(
            string targetFullDir, string folderName, bool isExplicitX86Root, bool separateX86)
        {
            var result = new List<Tuple<string, string>>();

            // 1. If UI Watcher recorded an exact original C-drive path for this folder, prioritize it!
            string hintedOrig;
            lock (_lock)
            {
                _uiRewriteHints.TryGetValue(targetFullDir.TrimEnd('\\'), out hintedOrig);
            }
            if (!string.IsNullOrWhiteSpace(hintedOrig))
            {
                result.Add(Tuple.Create(hintedOrig, ClassifyLinkCategory(hintedOrig)));
                return result;
            }

            // 2. Separate x86 target root -> link in C:\Program Files (x86)
            if (isExplicitX86Root)
            {
                result.Add(Tuple.Create(Path.Combine(_cProgramFilesX86, folderName), "ProgramFilesX86"));
                return result;
            }

            // 3. Inspect PE binary bitness to link the right Program Files directory cleanly
            FolderArch arch = DetectFolderArchitecture(targetFullDir);
            if (arch == FolderArch.X86 && !separateX86)
            {
                // 32-bit app installed into unified D:\Software: link BOTH Program Files (x86) and Program Files
                // (both are 0-byte junctions) so both 32-bit and 64-bit lookups succeed
                result.Add(Tuple.Create(Path.Combine(_cProgramFilesX86, folderName), "ProgramFilesX86"));
                result.Add(Tuple.Create(Path.Combine(_cProgramFiles, folderName), "ProgramFiles"));
            }
            else if (arch == FolderArch.Mixed && !separateX86)
            {
                result.Add(Tuple.Create(Path.Combine(_cProgramFiles, folderName), "ProgramFiles"));
                result.Add(Tuple.Create(Path.Combine(_cProgramFilesX86, folderName), "ProgramFilesX86"));
            }
            else
            {
                // Standard 64-bit or data-only folder -> link C:\Program Files\<Name>
                result.Add(Tuple.Create(Path.Combine(_cProgramFiles, folderName), "ProgramFiles"));
            }

            return result;
        }

        private bool TryCreateAndRecordCompatLink(string linkPath, string targetPath, string category, bool recordInSession)
        {
            CompatLinkRecord ignored;
            return TryCreateAndRecordCompatLink(linkPath, targetPath, category, recordInSession, out ignored);
        }

        private bool TryCreateAndRecordCompatLink(
            string linkPath, string targetPath, string category, bool recordInSession, out CompatLinkRecord createdRecord)
        {
            createdRecord = null;
            if (string.IsNullOrWhiteSpace(linkPath) || string.IsNullOrWhiteSpace(targetPath)) return false;

            string cleanLink = Path.GetFullPath(linkPath).TrimEnd('\\');
            string cleanTarget = Path.GetFullPath(targetPath).TrimEnd('\\');

            if (string.Equals(cleanLink, cleanTarget, StringComparison.OrdinalIgnoreCase)) return false;

            // Never overwrite an existing file, real folder, or existing junction
            if (Directory.Exists(cleanLink) || File.Exists(cleanLink))
            {
                return false;
            }

            try
            {
                string parent = Path.GetDirectoryName(cleanLink);
                if (!string.IsNullOrEmpty(parent) && !Directory.Exists(parent))
                {
                    Directory.CreateDirectory(parent);
                }

                string err;
                if (!CDriveMonitor.CreateJunction(cleanLink, cleanTarget, out err))
                {
                    Log(L.F("[自动软链接/提示] 未能创建 {0} -> {1}：{2}", "[AutoLink/Info] Could not create {0} -> {1}: {2}", cleanLink, cleanTarget, err));
                    return false;
                }

                var rec = new CompatLinkRecord
                {
                    LinkPath = cleanLink,
                    TargetPath = cleanTarget,
                    Category = category,
                    CreatedAt = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")
                };

                var all = LoadCompatLinks(_storageFilePath);
                all.RemoveAll(r => string.Equals(r.LinkPath, cleanLink, StringComparison.OrdinalIgnoreCase));
                all.Add(rec);
                SaveCompatLinks(_storageFilePath, all);

                if (recordInSession)
                {
                    lock (_lock) { _sessionCreatedLinks.Add(rec); }
                }

                createdRecord = rec;
                Log(L.F(
                    "[自动软链接/{0}] 已自动创建 0 字节兼容软链接：{1}  ==>  {2}",
                    "[AutoLink/{0}] Created 0-byte compatibility junction: {1}  ==>  {2}",
                    category, cleanLink, cleanTarget));
                var handler = OnLinkCreated;
                if (handler != null) handler(rec);
                return true;
            }
            catch (Exception ex)
            {
                Log(L.F("[自动软链接/提示] 创建 {0} 时发生异常：{1}", "[AutoLink/Info] Error creating {0}: {1}", cleanLink, ex.Message));
                return false;
            }
        }

        private void CleanupDanglingSessionLinks()
        {
            List<CompatLinkRecord> sessionCopy;
            lock (_lock) { sessionCopy = _sessionCreatedLinks.ToList(); }
            if (sessionCopy.Count == 0) return;

            foreach (var rec in sessionCopy)
            {
                if (!Directory.Exists(rec.TargetPath) && Directory.Exists(rec.LinkPath) && CDriveMonitor.IsJunctionOrSymlink(rec.LinkPath))
                {
                    string _;
                    if (RemoveCompatLink(rec, out _, _storageFilePath))
                    {
                        Log(L.T(
                            "[自动软链接/清理] 安装临时目录已消失，自动清理空软链接：",
                            "[AutoLink/Cleanup] Removed dangling temporary junction: ") + rec.LinkPath);
                    }
                }
            }
        }

        public bool RemoveCompatLink(CompatLinkRecord rec, out string error, string storageFilePath = null)
        {
            error = null;
            if (rec == null || string.IsNullOrWhiteSpace(rec.LinkPath))
            {
                error = L.T("记录为空。", "Record is null.");
                return false;
            }

            try
            {
                lock (_scanLock)
                {
                    if (Directory.Exists(rec.LinkPath))
                    {
                        if (!CDriveMonitor.IsJunctionOrSymlink(rec.LinkPath))
                        {
                            error = L.T(
                                "安全拦截：该路径是真实文件夹而非软链接，已拒绝删除以保护数据！",
                                "Safety block: path is a real folder rather than a junction; deletion refused to protect data.");
                            return false;
                        }
                        // Non-recursive Directory.Delete removes ONLY the NTFS Junction reparse point, NEVER target files!
                        Directory.Delete(rec.LinkPath, false);
                    }

                    string path = storageFilePath ?? _storageFilePath;
                    var all = LoadCompatLinks(path);
                    all.RemoveAll(r => string.Equals(r.LinkPath, rec.LinkPath, StringComparison.OrdinalIgnoreCase));
                    SaveCompatLinks(path, all);
                }

                Log(L.T(
                    "[软链接管理] 已移除兼容软链接（软件本体保留未动）：",
                    "[CompatLink] Removed compatibility junction (app files untouched): ") + rec.LinkPath);
                return true;
            }
            catch (Exception ex)
            {
                error = L.T("删除软链接失败：", "Failed to remove junction: ") + ex.Message;
                return false;
            }
        }

        public int CleanupBrokenLinks(string storageFilePath = null)
        {
            string path = storageFilePath ?? _storageFilePath;
            var all = LoadCompatLinks(path);
            int cleaned = 0;

            foreach (var rec in all.ToList())
            {
                bool targetMissing = !Directory.Exists(rec.TargetPath);
                bool linkMissing = !Directory.Exists(rec.LinkPath);
                if (targetMissing || linkMissing)
                {
                    if (!linkMissing && CDriveMonitor.IsJunctionOrSymlink(rec.LinkPath))
                    {
                        try { Directory.Delete(rec.LinkPath, false); } catch { }
                    }
                    all.RemoveAll(r => string.Equals(r.LinkPath, rec.LinkPath, StringComparison.OrdinalIgnoreCase));
                    cleaned++;
                }
            }

            if (cleaned > 0)
            {
                SaveCompatLinks(path, all);
                Log(L.F("[软链接管理] 已清理 {0} 条失效软链接记录。", "[CompatLink] Cleaned up {0} broken junction record(s).", cleaned));
            }
            return cleaned;
        }

        public static List<CompatLinkRecord> LoadCompatLinks(string path = null)
        {
            string file = path ?? AppConfig.CompatLinksFilePath;
            try
            {
                if (File.Exists(file))
                {
                    string json = File.ReadAllText(file, Encoding.UTF8);
                    var ser = new JavaScriptSerializer();
                    return ser.Deserialize<List<CompatLinkRecord>>(json) ?? new List<CompatLinkRecord>();
                }
            }
            catch { }
            return new List<CompatLinkRecord>();
        }

        public static void SaveCompatLinks(string path, List<CompatLinkRecord> records)
        {
            string dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }
            var ser = new JavaScriptSerializer();
            File.WriteAllText(path, ser.Serialize(records), Encoding.UTF8);
        }

        private bool IsReadyForLinking(string dirPath, bool ignoreDebounce)
        {
            // Must contain at least 1 file or subfolder so we don't link empty transient folders
            bool hasContent = false;
            try
            {
                hasContent = Directory.EnumerateFileSystemEntries(dirPath).Any();
            }
            catch
            {
                return false;
            }
            if (!hasContent) return false;

            if (ignoreDebounce || _debounceMs == 0) return true;

            DateTime now = DateTime.UtcNow;
            lock (_lock)
            {
                DateTime first;
                if (!_firstSeenUtc.TryGetValue(dirPath, out first))
                {
                    _firstSeenUtc[dirPath] = now;
                    return false;
                }
                return (now - first).TotalMilliseconds >= _debounceMs;
            }
        }

        private void CaptureDirBaseline(string rootDir)
        {
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (!string.IsNullOrWhiteSpace(rootDir) && Directory.Exists(rootDir))
            {
                try
                {
                    foreach (string dir in Directory.GetDirectories(rootDir))
                    {
                        string name = Path.GetFileName(dir);
                        if (!string.IsNullOrEmpty(name)) set.Add(name);
                    }
                }
                catch { }
            }
            _targetBaselines[rootDir] = set;
        }

        private string ClassifyLinkCategory(string cPath)
        {
            if (cPath.StartsWith(_cProgramFilesX86, StringComparison.OrdinalIgnoreCase)) return "ProgramFilesX86";
            if (cPath.StartsWith(_cProgramFiles, StringComparison.OrdinalIgnoreCase)) return "ProgramFiles";
            if (cPath.StartsWith(_cUserPrograms, StringComparison.OrdinalIgnoreCase)) return "UserPrograms";
            if (cPath.StartsWith(_cProgramData, StringComparison.OrdinalIgnoreCase)) return "ProgramData";
            return "CustomHint";
        }

        internal static bool IsIgnoredTempFolderName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return true;
            if (name.StartsWith(".") || name.StartsWith("~") || name.StartsWith("$") || name.StartsWith("__")) return true;
            if (name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase) ||
                name.EndsWith(".temp", StringComparison.OrdinalIgnoreCase) ||
                name.EndsWith(".bak", StringComparison.OrdinalIgnoreCase) ||
                name.Contains(".__redir_bak_") ||
                name.Contains(".__bak_"))
            {
                return true;
            }
            if (name.StartsWith("is-", StringComparison.OrdinalIgnoreCase) && name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
            return false;
        }

        internal static bool MatchesAnySessionApp(string programDataName, IEnumerable<string> appNames)
        {
            foreach (string app in appNames)
            {
                if (MatchesAppName(programDataName, app)) return true;
            }
            return false;
        }

        internal static bool MatchesAppName(string programDataName, string appFolderName)
        {
            if (string.IsNullOrWhiteSpace(programDataName) || string.IsNullOrWhiteSpace(appFolderName)) return false;
            string a = NormalizeMatchToken(programDataName);
            string b = NormalizeMatchToken(appFolderName);
            if (a.Length < 3 || b.Length < 3) return false;
            if (a.Equals(b, StringComparison.OrdinalIgnoreCase)) return true;
            // Match e.g. "LGHUBData" <-> "LGHUB" or "Logitech Gaming" <-> "Logitech"
            if (a.StartsWith(b, StringComparison.OrdinalIgnoreCase) || b.StartsWith(a, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
            return false;
        }

        private static string NormalizeMatchToken(string s)
        {
            var sb = new StringBuilder(s.Length);
            foreach (char c in s)
            {
                if (char.IsLetterOrDigit(c)) sb.Append(char.ToLowerInvariant(c));
            }
            return sb.ToString();
        }

        /// <summary>
        /// Inspects up to 12 .exe files in top two directory levels via PE Optional Header Magic
        /// (0x010B = PE32/32-bit, 0x020B = PE32+/64-bit) to determine app bitness.
        /// </summary>
        public static FolderArch DetectFolderArchitecture(string folderPath)
        {
            bool found32 = false;
            bool found64 = false;
            int inspected = 0;

            try
            {
                var exes = new List<string>();
                exes.AddRange(Directory.GetFiles(folderPath, "*.exe", SearchOption.TopDirectoryOnly));
                foreach (string sub in Directory.GetDirectories(folderPath))
                {
                    if (exes.Count >= 12) break;
                    if (CDriveMonitor.IsJunctionOrSymlink(sub)) continue;
                    try { exes.AddRange(Directory.GetFiles(sub, "*.exe", SearchOption.TopDirectoryOnly)); } catch { }
                }

                foreach (string exe in exes)
                {
                    if (inspected >= 12) break;
                    inspected++;
                    FolderArch a = ReadPeBitness(exe);
                    if (a == FolderArch.X64) found64 = true;
                    else if (a == FolderArch.X86) found32 = true;
                    if (found64 && found32) return FolderArch.Mixed;
                }
            }
            catch { }

            if (found64) return FolderArch.X64;
            if (found32) return FolderArch.X86;
            return FolderArch.Unknown;
        }

        public static FolderArch ReadPeBitness(string exePath)
        {
            try
            {
                using (var fs = new FileStream(exePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (var br = new BinaryReader(fs))
                {
                    if (fs.Length < 0x40) return FolderArch.Unknown;
                    if (br.ReadUInt16() != 0x5A4D) return FolderArch.Unknown; // "MZ"
                    fs.Seek(0x3C, SeekOrigin.Begin);
                    int peOffset = br.ReadInt32();
                    if (peOffset < 0 || peOffset + 26 > fs.Length) return FolderArch.Unknown;
                    fs.Seek(peOffset, SeekOrigin.Begin);
                    if (br.ReadUInt32() != 0x00004550) return FolderArch.Unknown; // "PE\0\0"
                    // Skip COFF File Header (20 bytes) -> Optional Header Magic (2 bytes)
                    fs.Seek(20, SeekOrigin.Current);
                    ushort magic = br.ReadUInt16();
                    if (magic == 0x020B) return FolderArch.X64;
                    if (magic == 0x010B) return FolderArch.X86;
                }
            }
            catch { }
            return FolderArch.Unknown;
        }

        private void Log(string msg)
        {
            var handler = OnLog;
            if (handler != null) handler(msg);
        }

        public void Dispose()
        {
            StopAndFinalize(runFinalSweep: false);
        }
    }
}

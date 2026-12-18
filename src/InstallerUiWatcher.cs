using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Windows.Automation;

namespace InstallRedirector
{
    public class RewriteRecord
    {
        public DateTime Timestamp { get; set; }
        public string WindowTitle { get; set; }
        public string ProcessName { get; set; }
        public string OriginalPath { get; set; }
        public string RewrittenPath { get; set; }
        public string Method { get; set; } // "Win32" or "UIA"
    }

    /// <summary>
    /// Monitors newly opened installer wizard windows and automatically rewrites default C-drive
    /// installation paths inside editable path controls to the configured D:\Software target.
    /// Rewrites each control at most once so manual user edits are always respected.
    /// </summary>
    public class InstallerUiWatcher : IDisposable
    {
        private static readonly HashSet<string> DeniedProcesses = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "explorer", "cmd", "powershell", "pwsh", "windowsterminal", "wt", "conhost",
            "code", "cursor", "devenv", "rider64", "idea64", "pycharm64", "sublime_text",
            "notepad", "notepad++", "wordpad", "antigravity",
            "chrome", "msedge", "firefox", "brave", "opera", "vivaldi", "arc", "iexplore",
            "winword", "excel", "powerpnt", "outlook", "onenote", "wps", "et", "wpp",
            "wechat", "weixin", "qq", "tim", "dingtalk", "feishu", "lark", "slack", "discord", "teams", "telegram",
            "regedit", "mmc", "taskmgr", "control", "systemsettings", "searchhost", "searchapp",
            "shellexperiencehost", "startmenuexperiencehost", "applicationframehost", "lockapp",
            "textinputhost", "dwm", "csrss", "lsass", "svchost", "services", "winlogon",
            "everything", "totalcmd", "totalcmd64", "7zfm", "winrar"
        };

        private static readonly string[] InstallerProcessKeywords =
        {
            "setup", "install", "installer", "msiexec", "nsis", "inno", "wix",
            "bootstrapper", "deploy", "unins", "安装"
        };

        private static readonly string[] InstallerTitleKeywords =
        {
            "安装", "安装向导", "安装程序", "选择目标位置", "选择安装位置", "自定义安装",
            "setup", "install", "installer", "wizard", "destination folder",
            "installation folder", "target directory", "choose install location"
        };

        private static readonly string[] InstallerChildActionKeywords =
        {
            "立即安装", "开始安装", "自定义安装", "更改目录", "更改路径", "选择目录", "浏览",
            "安装位置", "安装路径", "目标文件夹", "下一步",
            "install", "browse", "destination folder", "install location", "next >", "next"
        };

        private readonly int _ownPid = Process.GetCurrentProcess().Id;
        private readonly ConcurrentDictionary<uint, byte> _trackedInstallerPids = new ConcurrentDictionary<uint, byte>();
        private readonly HashSet<string> _rewrittenWin32Controls = new HashSet<string>();
        private readonly HashSet<string> _rewrittenUiaControls = new HashSet<string>();
        private readonly Dictionary<uint, ProcessClassification> _procCache = new Dictionary<uint, ProcessClassification>();

        private Thread _workerThread;
        private volatile bool _running;
        private string _targetX64 = @"D:\Software";
        private string _targetX86 = @"D:\Software";
        private readonly int _pollIntervalMs;

        public event Action<string> OnLog;
        public event Action<RewriteRecord> OnRewritten;

        public bool IsRunning { get { return _running; } }

        public InstallerUiWatcher(int pollIntervalMs = 500)
        {
            _pollIntervalMs = Math.Max(150, pollIntervalMs);
        }

        public void TrackInstallerProcess(int pid)
        {
            if (pid > 0)
            {
                _trackedInstallerPids[(uint)pid] = 1;
            }
        }

        public void UpdateTargets(string targetX64, string targetX86)
        {
            _targetX64 = AppConfig.NormalizeTargetDir(targetX64);
            _targetX86 = AppConfig.NormalizeTargetDir(targetX86);
        }

        public void Start(string targetX64, string targetX86)
        {
            UpdateTargets(targetX64, targetX86);
            if (_running) return;

            _running = true;
            _workerThread = new Thread(WatchLoop)
            {
                IsBackground = true,
                Name = "InstallerUiWatcherThread"
            };
            // UI Automation works cleanly from MTA thread
            _workerThread.SetApartmentState(ApartmentState.MTA);
            _workerThread.Start();
            Log(L.T("[界面监控] 已启动安装向导路径框实时监控。", "[UIWatcher] Real-time installer path textbox monitoring started."));
        }

        public void Stop()
        {
            if (!_running) return;
            _running = false;
            try
            {
                if (_workerThread != null && _workerThread.IsAlive)
                {
                    _workerThread.Join(1200);
                }
            }
            catch { }
            _workerThread = null;
            Log(L.T("[界面监控] 已停止安装向导路径框监控。", "[UIWatcher] Real-time installer path monitoring stopped."));
        }

        public void ResetRewrittenHistory()
        {
            lock (_rewrittenWin32Controls)
            {
                _rewrittenWin32Controls.Clear();
                _rewrittenUiaControls.Clear();
            }
        }

        private void WatchLoop()
        {
            int tickCount = 0;
            while (_running)
            {
                try
                {
                    ScanTopLevelWindows();
                    tickCount++;
                    // Periodically prune dead PID cache every ~30 seconds
                    if (tickCount % 60 == 0)
                    {
                        _procCache.Clear();
                    }
                }
                catch
                {
                    // Never crash background watcher
                }

                int slept = 0;
                while (_running && slept < _pollIntervalMs)
                {
                    Thread.Sleep(50);
                    slept += 50;
                }
            }
        }

        /// <summary>
        /// Performs a single synchronous scan pass across all visible top-level windows.
        /// Exposed internally for deterministic testing.
        /// </summary>
        public int ScanTopLevelWindows()
        {
            int rewrittenThisPass = 0;
            var candidates = new List<WindowCandidate>();

            NativeMethods.EnumWindows((hWnd, lParam) =>
            {
                if (!_running && _workerThread != null) return false;
                if (!NativeMethods.IsWindowVisible(hWnd) || NativeMethods.IsIconic(hWnd)) return true;

                uint pid;
                NativeMethods.GetWindowThreadProcessId(hWnd, out pid);
                if (pid == 0 || pid == (uint)_ownPid) return true;

                var procInfo = ClassifyProcess(pid);
                if (procInfo.IsDenied) return true;

                string title = NativeMethods.SafeGetWindowText(hWnd);
                string className = NativeMethods.SafeGetClassName(hWnd);

                bool isTracked = _trackedInstallerPids.ContainsKey(pid);
                bool titleLooksInstaller = ContainsAny(title, InstallerTitleKeywords);
                bool procLooksInstaller = procInfo.LooksLikeInstaller;

                if (isTracked || procLooksInstaller || titleLooksInstaller)
                {
                    candidates.Add(new WindowCandidate
                    {
                        Hwnd = hWnd,
                        Pid = pid,
                        Title = title,
                        ClassName = className,
                        ProcessName = procInfo.ProcessName,
                        HighConfidence = true
                    });
                    return true;
                }

                // Secondary heuristic: non-maximized dialog windows (e.g. branded Chinese installers
                // whose title is just the app name without "安装")
                if (!string.IsNullOrEmpty(title))
                {
                    uint style = (uint)NativeMethods.GetWindowLong(hWnd, NativeMethods.GWL_STYLE);
                    bool isDialogLike =
                        (style & NativeMethods.WS_MAXIMIZE) == 0 &&
                        (className == "#32770" ||
                         (style & NativeMethods.WS_POPUP) != 0 ||
                         procInfo.LaunchedFromTempOrDownloads);

                    if (isDialogLike)
                    {
                        candidates.Add(new WindowCandidate
                        {
                            Hwnd = hWnd,
                            Pid = pid,
                            Title = title,
                            ClassName = className,
                            ProcessName = procInfo.ProcessName,
                            HighConfidence = false
                        });
                    }
                }

                return true;
            }, IntPtr.Zero);

            foreach (var cand in candidates)
            {
                int win32Hits = TryRewriteWin32Controls(cand);
                rewrittenThisPass += win32Hits;

                // Only invoke heavier UI Automation scan on high-confidence installer windows
                // when Win32 controls did not already handle the window (e.g. WPF / Qt / Duilib / Electron)
                if (cand.HighConfidence && win32Hits == 0)
                {
                    rewrittenThisPass += TryRewriteUiaControls(cand);
                }
            }

            return rewrittenThisPass;
        }

        private int TryRewriteWin32Controls(WindowCandidate cand)
        {
            var editControls = new List<IntPtr>();
            bool foundInstallerChildCue = cand.HighConfidence;

            NativeMethods.EnumChildWindows(cand.Hwnd, (child, lParam) =>
            {
                if (!NativeMethods.IsWindowVisible(child)) return true;

                string cls = NativeMethods.SafeGetClassName(child);
                if (IsEditableWin32Class(cls))
                {
                    if (NativeMethods.IsWindowEnabled(child))
                    {
                        int style = NativeMethods.GetWindowLong(child, NativeMethods.GWL_STYLE);
                        if ((style & NativeMethods.ES_READONLY) == 0)
                        {
                            editControls.Add(child);
                        }
                    }
                }
                else if (!foundInstallerChildCue)
                {
                    string childText = NativeMethods.SafeGetWindowText(child);
                    if (!string.IsNullOrEmpty(childText) && ContainsAny(childText, InstallerChildActionKeywords))
                    {
                        foundInstallerChildCue = true;
                    }
                }

                return true;
            }, IntPtr.Zero);

            if (!foundInstallerChildCue || editControls.Count == 0)
            {
                return 0;
            }

            int rewritten = 0;
            foreach (IntPtr editHwnd in editControls)
            {
                string key = cand.Pid + ":" + editHwnd.ToInt64();
                lock (_rewrittenWin32Controls)
                {
                    if (_rewrittenWin32Controls.Contains(key)) continue;
                }

                string current = NativeMethods.SafeGetControlText(editHwnd);
                if (string.IsNullOrWhiteSpace(current)) continue;

                string rewrittenPath = PathRewriter.TryRewritePath(current, _targetX64, _targetX86);
                if (rewrittenPath == null) continue;

                if (NativeMethods.SafeSetControlText(editHwnd, rewrittenPath))
                {
                    lock (_rewrittenWin32Controls)
                    {
                        _rewrittenWin32Controls.Add(key);
                    }
                    rewritten++;
                    EmitRewrite(cand, current.Trim(), rewrittenPath, "Win32");
                }
            }

            return rewritten;
        }

        private int TryRewriteUiaControls(WindowCandidate cand)
        {
            int rewritten = 0;
            try
            {
                AutomationElement root = AutomationElement.FromHandle(cand.Hwnd);
                if (root == null) return 0;

                var condition = new AndCondition(
                    new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit),
                    new PropertyCondition(AutomationElement.IsEnabledProperty, true),
                    new PropertyCondition(AutomationElement.IsOffscreenProperty, false));

                AutomationElementCollection edits = root.FindAll(TreeScope.Descendants, condition);
                if (edits == null || edits.Count == 0) return 0;

                // Safety cap: avoid walking gigantic grids/documents
                int limit = Math.Min(edits.Count, 24);
                for (int i = 0; i < limit; i++)
                {
                    AutomationElement el = edits[i];
                    if (el == null) continue;

                    string runtimeKey = BuildUiaKey(cand.Pid, el);
                    int nativeHwnd = 0;
                    try { nativeHwnd = el.Current.NativeWindowHandle; } catch { }
                    string win32Key = nativeHwnd != 0 ? (cand.Pid + ":" + nativeHwnd) : null;

                    lock (_rewrittenWin32Controls)
                    {
                        if (_rewrittenUiaControls.Contains(runtimeKey)) continue;
                        if (win32Key != null && _rewrittenWin32Controls.Contains(win32Key)) continue;
                    }

                    object patternObj;
                    if (!el.TryGetCurrentPattern(ValuePattern.Pattern, out patternObj)) continue;
                    var vp = patternObj as ValuePattern;
                    if (vp == null || vp.Current.IsReadOnly) continue;

                    string current = vp.Current.Value;
                    if (string.IsNullOrWhiteSpace(current)) continue;

                    string rewrittenPath = PathRewriter.TryRewritePath(current, _targetX64, _targetX86);
                    if (rewrittenPath == null) continue;

                    vp.SetValue(rewrittenPath);
                    lock (_rewrittenWin32Controls)
                    {
                        _rewrittenUiaControls.Add(runtimeKey);
                        if (win32Key != null) _rewrittenWin32Controls.Add(win32Key);
                    }
                    rewritten++;
                    EmitRewrite(cand, current.Trim(), rewrittenPath, "UIAutomation");
                }
            }
            catch
            {
                // Window may have closed or not expose UIA patterns cleanly
            }

            return rewritten;
        }

        private static string BuildUiaKey(uint pid, AutomationElement el)
        {
            try
            {
                int[] rid = el.GetRuntimeId();
                if (rid != null && rid.Length > 0)
                {
                    return pid + ":" + string.Join(".", rid);
                }
            }
            catch { }
            return pid + ":" + el.GetHashCode();
        }

        private static bool IsEditableWin32Class(string className)
        {
            if (string.IsNullOrEmpty(className)) return false;
            return className.Equals("Edit", StringComparison.OrdinalIgnoreCase) ||
                   className.Equals("TEdit", StringComparison.OrdinalIgnoreCase) ||
                   className.Equals("TNewEdit", StringComparison.OrdinalIgnoreCase) || // Inno Setup!
                   className.IndexOf("RichEdit", StringComparison.OrdinalIgnoreCase) >= 0 ||
                   className.IndexOf("WindowsForms10.EDIT", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private ProcessClassification ClassifyProcess(uint pid)
        {
            ProcessClassification cached;
            if (_procCache.TryGetValue(pid, out cached))
            {
                return cached;
            }

            var info = new ProcessClassification { ProcessName = string.Empty };
            try
            {
                string imagePath = NativeMethods.GetProcessImagePath(pid);
                if (!string.IsNullOrEmpty(imagePath))
                {
                    info.ImagePath = imagePath;
                    info.ProcessName = Path.GetFileNameWithoutExtension(imagePath) ?? string.Empty;

                    if (DeniedProcesses.Contains(info.ProcessName))
                    {
                        info.IsDenied = true;
                    }
                    else
                    {
                        string lowerPath = imagePath.ToLowerInvariant();
                        string tempPath = Path.GetTempPath().ToLowerInvariant();
                        info.LaunchedFromTempOrDownloads =
                            lowerPath.StartsWith(tempPath) ||
                            lowerPath.Contains(@"\download\") ||
                            lowerPath.Contains(@"\downloads\");

                        info.LooksLikeInstaller =
                            ContainsAny(info.ProcessName, InstallerProcessKeywords) ||
                            lowerPath.Contains(@"\is-") && lowerPath.Contains(".tmp"); // Inno Setup extracted temp child!

                        if (!info.LooksLikeInstaller)
                        {
                            try
                            {
                                var fvi = FileVersionInfo.GetVersionInfo(imagePath);
                                string desc = (fvi.FileDescription ?? "") + " " + (fvi.ProductName ?? "");
                                if (ContainsAny(desc, InstallerProcessKeywords))
                                {
                                    info.LooksLikeInstaller = true;
                                }
                            }
                            catch { }
                        }
                    }
                }
            }
            catch
            {
                // Access denied or exited
            }

            _procCache[pid] = info;
            return info;
        }

        private static bool ContainsAny(string haystack, string[] needles)
        {
            if (string.IsNullOrEmpty(haystack)) return false;
            foreach (string needle in needles)
            {
                if (haystack.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    return true;
                }
            }
            return false;
        }

        private void EmitRewrite(WindowCandidate cand, string originalPath, string rewrittenPath, string method)
        {
            var rec = new RewriteRecord
            {
                Timestamp = DateTime.Now,
                WindowTitle = cand.Title,
                ProcessName = cand.ProcessName,
                OriginalPath = originalPath,
                RewrittenPath = rewrittenPath,
                Method = method
            };

            Log(L.F(
                "[界面自动改写/{0}]「{1}」：{2}  -->  {3}",
                "[UIRewrite/{0}] \"{1}\": {2}  -->  {3}",
                method,
                string.IsNullOrEmpty(cand.Title) ? cand.ProcessName : cand.Title,
                originalPath,
                rewrittenPath));

            var handler = OnRewritten;
            if (handler != null) handler(rec);
        }

        private void Log(string msg)
        {
            var handler = OnLog;
            if (handler != null) handler(msg);
        }

        public void Dispose()
        {
            Stop();
        }

        private class ProcessClassification
        {
            public string ProcessName { get; set; }
            public string ImagePath { get; set; }
            public bool IsDenied { get; set; }
            public bool LooksLikeInstaller { get; set; }
            public bool LaunchedFromTempOrDownloads { get; set; }
        }

        private class WindowCandidate
        {
            public IntPtr Hwnd { get; set; }
            public uint Pid { get; set; }
            public string Title { get; set; }
            public string ClassName { get; set; }
            public string ProcessName { get; set; }
            public bool HighConfidence { get; set; }
        }
    }
}

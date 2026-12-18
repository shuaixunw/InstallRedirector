using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace InstallRedirector
{
    public enum InstallerKind
    {
        Unknown,
        Msi,
        InnoSetup,
        Nsis,
        WixBurn,
        InstallShield,
        SquirrelOrElectron,
        SevenZipSfx
    }

    public class InstallerAnalysis
    {
        public string FilePath { get; set; }
        public InstallerKind Kind { get; set; }
        public string KindDisplayName { get; set; }
        public string ProductName { get; set; }
        public string SuggestedSubFolder { get; set; }
        public bool SupportsNativeDirFlag { get; set; }
    }

    public static class InstallerLauncher
    {
        private const string ExeContextKey = @"Software\Classes\exefile\shell\InstallRedirector";
        private const string MsiContextKey = @"Software\Classes\Msi.Package\shell\InstallRedirector";

        public static InstallerAnalysis Analyze(string filePath)
        {
            var result = new InstallerAnalysis
            {
                FilePath = filePath,
                Kind = InstallerKind.Unknown,
                KindDisplayName = L.T("通用 EXE 安装程序", "Generic EXE Installer")
            };

            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            {
                return result;
            }

            string ext = Path.GetExtension(filePath) ?? string.Empty;
            if (ext.Equals(".msi", StringComparison.OrdinalIgnoreCase))
            {
                result.Kind = InstallerKind.Msi;
                result.KindDisplayName = "Windows Installer (MSI)";
                result.SuggestedSubFolder = CleanFolderName(Path.GetFileNameWithoutExtension(filePath));
                result.SupportsNativeDirFlag = false;
                return result;
            }

            // Read version info
            try
            {
                var fvi = FileVersionInfo.GetVersionInfo(filePath);
                if (!string.IsNullOrWhiteSpace(fvi.ProductName))
                {
                    result.ProductName = fvi.ProductName.Trim();
                }
                else if (!string.IsNullOrWhiteSpace(fvi.FileDescription))
                {
                    result.ProductName = fvi.FileDescription.Trim();
                }

                string meta = ((fvi.FileDescription ?? "") + " " + (fvi.Comments ?? "") + " " + (fvi.InternalName ?? "") + " " + (fvi.LegalCopyright ?? "")).ToLowerInvariant();
                if (meta.Contains("inno setup"))
                {
                    result.Kind = InstallerKind.InnoSetup;
                }
                else if (meta.Contains("nullsoft"))
                {
                    result.Kind = InstallerKind.Nsis;
                }
                else if (meta.Contains("installshield"))
                {
                    result.Kind = InstallerKind.InstallShield;
                }
                else if (meta.Contains("squirrel"))
                {
                    result.Kind = InstallerKind.SquirrelOrElectron;
                }
            }
            catch { }

            if (result.Kind == InstallerKind.Unknown)
            {
                result.Kind = ScanBinarySignature(filePath);
            }

            switch (result.Kind)
            {
                case InstallerKind.InnoSetup:
                    result.KindDisplayName = L.T("Inno Setup 安装程序（支持 /DIR 参数）", "Inno Setup Installer (supports /DIR)");
                    result.SupportsNativeDirFlag = true;
                    break;
                case InstallerKind.Nsis:
                    result.KindDisplayName = L.T("NSIS 安装程序（支持 /D 参数）", "NSIS Installer (supports /D)");
                    result.SupportsNativeDirFlag = true;
                    break;
                case InstallerKind.WixBurn:
                    result.KindDisplayName = L.T("WiX Burn 安装程序", "WiX Burn Installer");
                    break;
                case InstallerKind.InstallShield:
                    result.KindDisplayName = L.T("InstallShield 安装程序", "InstallShield Installer");
                    break;
                case InstallerKind.SquirrelOrElectron:
                    result.KindDisplayName = L.T("Squirrel / Electron 静默安装包（建议使用软链接搬家配合）", "Squirrel / Electron Installer (use C-Drive Migrator if needed)");
                    break;
                case InstallerKind.SevenZipSfx:
                    result.KindDisplayName = L.T("7-Zip 自解压安装包", "7-Zip SFX Installer");
                    break;
                default:
                    result.KindDisplayName = L.T("通用 EXE 安装程序", "Generic EXE Installer");
                    break;
            }

            string rawName = !string.IsNullOrWhiteSpace(result.ProductName)
                ? result.ProductName
                : Path.GetFileNameWithoutExtension(filePath);
            result.SuggestedSubFolder = CleanFolderName(rawName);
            return result;
        }

        private static InstallerKind ScanBinarySignature(string filePath)
        {
            // Fast bounded scan: first 3 MB and last 256 KB to keep large installers instant
            try
            {
                using (var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                {
                    long len = fs.Length;
                    int headLen = (int)Math.Min(len, 3 * 1024 * 1024);
                    byte[] head = new byte[headLen];
                    int read = fs.Read(head, 0, headLen);
                    string headAscii = Encoding.ASCII.GetString(head, 0, read);

                    var detected = DetectFromText(headAscii);
                    if (detected != InstallerKind.Unknown) return detected;

                    if (len > headLen)
                    {
                        int tailLen = (int)Math.Min(len - headLen, 256 * 1024);
                        fs.Seek(len - tailLen, SeekOrigin.Begin);
                        byte[] tail = new byte[tailLen];
                        int tailRead = fs.Read(tail, 0, tailLen);
                        string tailAscii = Encoding.ASCII.GetString(tail, 0, tailRead);
                        detected = DetectFromText(tailAscii);
                        if (detected != InstallerKind.Unknown) return detected;
                    }
                }
            }
            catch { }
            return InstallerKind.Unknown;
        }

        internal static InstallerKind DetectFromText(string text)
        {
            if (string.IsNullOrEmpty(text)) return InstallerKind.Unknown;
            if (text.IndexOf("Inno Setup Setup Data", StringComparison.OrdinalIgnoreCase) >= 0 ||
                text.IndexOf("Inno Setup Messages", StringComparison.OrdinalIgnoreCase) >= 0 ||
                text.IndexOf("JR.Inno.Setup", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return InstallerKind.InnoSetup;
            }
            if (text.IndexOf("NullsoftInst", StringComparison.Ordinal) >= 0 ||
                text.IndexOf("Nullsoft.NSIS", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return InstallerKind.Nsis;
            }
            if (text.IndexOf("WixBurn", StringComparison.OrdinalIgnoreCase) >= 0 ||
                text.IndexOf(".wixburn", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return InstallerKind.WixBurn;
            }
            if (text.IndexOf("InstallShield", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return InstallerKind.InstallShield;
            }
            if (text.IndexOf("SquirrelAwareVersion", StringComparison.OrdinalIgnoreCase) >= 0 ||
                text.IndexOf("Squirrel.Windows", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                return InstallerKind.SquirrelOrElectron;
            }
            if (text.IndexOf(";!@Install@!UTF-8!", StringComparison.Ordinal) >= 0)
            {
                return InstallerKind.SevenZipSfx;
            }
            return InstallerKind.Unknown;
        }

        public static string BuildCustomArguments(InstallerAnalysis analysis, string targetRoot, string subFolderName, bool forceDirFlag)
        {
            if (!forceDirFlag || analysis == null || !analysis.SupportsNativeDirFlag)
            {
                return string.Empty;
            }

            string cleanSub = CleanFolderName(subFolderName);
            string fullDir = string.IsNullOrWhiteSpace(cleanSub)
                ? AppConfig.NormalizeTargetDir(targetRoot)
                : Path.Combine(AppConfig.NormalizeTargetDir(targetRoot), cleanSub);

            if (analysis.Kind == InstallerKind.InnoSetup)
            {
                return string.Format("/DIR=\"{0}\"", fullDir);
            }
            if (analysis.Kind == InstallerKind.Nsis)
            {
                // NSIS specification requires /D= to be the last parameter and NEVER wrapped in quotes even with spaces
                return "/D=" + fullDir;
            }
            return string.Empty;
        }

        public static Process LaunchWithRedirectedEnv(
            string installerPath,
            AppConfig config,
            InstallerAnalysis analysis,
            bool forceDirFlag,
            string customSubFolder,
            out string launchedSummary)
        {
            string targetX64 = config.GetTargetForX64();
            string targetX86 = config.GetTargetForX86();

            if (!Directory.Exists(targetX64)) Directory.CreateDirectory(targetX64);
            if (!Directory.Exists(targetX86)) Directory.CreateDirectory(targetX86);

            var psi = new ProcessStartInfo
            {
                UseShellExecute = false,
                WorkingDirectory = Path.GetDirectoryName(installerPath) ?? Environment.CurrentDirectory
            };

            string extraArgs = BuildCustomArguments(analysis, targetX64, customSubFolder, forceDirFlag);

            if (analysis != null && analysis.Kind == InstallerKind.Msi)
            {
                psi.FileName = Path.Combine(Environment.SystemDirectory, "msiexec.exe");
                psi.Arguments = string.Format("/i \"{0}\"", installerPath);
            }
            else
            {
                psi.FileName = installerPath;
                psi.Arguments = extraArgs;
            }

            // Override ProgramFiles environment variables for this child installer process tree
            psi.EnvironmentVariables["ProgramFiles"] = targetX64;
            psi.EnvironmentVariables["ProgramFiles(x86)"] = targetX86;
            psi.EnvironmentVariables["ProgramW6432"] = targetX64;

            Process proc = Process.Start(psi);
            launchedSummary = string.IsNullOrWhiteSpace(extraArgs)
                ? L.F(
                    "已代理启动 {0}（已注入 ProgramFiles={1} 环境变量）",
                    "Launched {0} with injected ProgramFiles={1} environment",
                    Path.GetFileName(installerPath), targetX64)
                : L.F(
                    "已代理启动 {0}（环境变量 + 参数 {1}）",
                    "Launched {0} with injected env + args {1}",
                    Path.GetFileName(installerPath), extraArgs);

            return proc;
        }

        public static string CleanFolderName(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
            string s = raw.Trim();
            // Convert separators to spaces first so \b word boundaries match tokens like "_Setup_v1.2.3_x64"
            s = Regex.Replace(s, @"[_\-]+", " ");
            s = Regex.Replace(s, @"(?i)\b(setup|installer|install|x64|x86|amd64|win64|win32|v?\d+(\.\d+){1,3})\b", " ");
            s = Regex.Replace(s, @"\s+", " ").Trim();
            foreach (char c in Path.GetInvalidFileNameChars())
            {
                s = s.Replace(c.ToString(), string.Empty);
            }
            s = s.Trim(' ', '.');
            if (string.IsNullOrWhiteSpace(s))
            {
                // Fallback to sanitized original
                s = raw.Trim();
                foreach (char c in Path.GetInvalidFileNameChars())
                {
                    s = s.Replace(c.ToString(), string.Empty);
                }
            }
            return s;
        }

        public static bool IsContextMenuRegistered()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(ExeContextKey, false))
                {
                    return key != null;
                }
            }
            catch
            {
                return false;
            }
        }

        public static void RegisterContextMenu(string exePath, string targetDir)
        {
            string label = L.F(
                "安装到 {0} (InstallRedirector)",
                "Install to {0} (InstallRedirector)",
                AppConfig.NormalizeTargetDir(targetDir));
            string cmd = string.Format("\"{0}\" --launch \"%1\"", exePath);

            RegisterSingleMenu(ExeContextKey, label, exePath, cmd);
            RegisterSingleMenu(MsiContextKey, label, exePath, cmd);
        }

        public static void UnregisterContextMenu()
        {
            try { Registry.CurrentUser.DeleteSubKeyTree(ExeContextKey, false); } catch { }
            try { Registry.CurrentUser.DeleteSubKeyTree(MsiContextKey, false); } catch { }
        }

        private static void RegisterSingleMenu(string keyPath, string label, string iconPath, string command)
        {
            using (var key = Registry.CurrentUser.CreateSubKey(keyPath))
            {
                key.SetValue(null, label);
                key.SetValue("Icon", iconPath);
            }
            using (var cmdKey = Registry.CurrentUser.CreateSubKey(keyPath + @"\command"))
            {
                cmdKey.SetValue(null, command);
            }
        }
    }
}

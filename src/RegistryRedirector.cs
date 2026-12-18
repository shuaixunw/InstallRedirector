using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Principal;
using System.Text;
using System.Web.Script.Serialization;
using Microsoft.Win32;

namespace InstallRedirector
{
    public class RegistryValueBackup
    {
        public string Hive { get; set; }      // "HKLM" or "HKCU"
        public string View { get; set; }      // "64", "32", "Default"
        public string SubKey { get; set; }
        public string ValueName { get; set; }
        public bool Existed { get; set; }
        public string ValueKind { get; set; } // "String", "ExpandString"
        public string OriginalValue { get; set; }
    }

    public class RedirectBackupState
    {
        public bool IsActive { get; set; }
        public string ActivatedAtUtc { get; set; }
        public string TargetX64 { get; set; }
        public string TargetX86 { get; set; }
        public bool RedirectedSystemRegistry { get; set; }
        public bool RedirectedUserProgramFiles { get; set; }
        public string OriginalUserProgramFilesKnownFolder { get; set; }
        public List<RegistryValueBackup> Entries { get; set; }

        public RedirectBackupState()
        {
            Entries = new List<RegistryValueBackup>();
        }
    }

    public class LiveRegistryRow
    {
        public string Label { get; set; }
        public string Location { get; set; }
        public string CurrentValue { get; set; }
        public bool IsRedirected { get; set; }
    }

    public class RegistryRedirector
    {
        private const string CurrentVersionSubKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion";
        private const string UserShellFoldersSubKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders";
        private const string UserProgramFilesGuid = "{5CD7AEE2-2219-4A67-B85D-6C9CE15660CB}";

        public event Action<string> OnLog;

        public bool IsActive { get; private set; }

        public static bool IsAdministrator()
        {
            try
            {
                using (WindowsIdentity id = WindowsIdentity.GetCurrent())
                {
                    WindowsPrincipal principal = new WindowsPrincipal(id);
                    return principal.IsInRole(WindowsBuiltInRole.Administrator);
                }
            }
            catch
            {
                return false;
            }
        }

        public bool HasDirtyBackup()
        {
            var state = LoadBackupState(AppConfig.BackupFilePath);
            return state != null && state.IsActive;
        }

        public RedirectBackupState GetSavedBackupState()
        {
            return LoadBackupState(AppConfig.BackupFilePath);
        }

        public bool Activate(AppConfig config, out string error)
        {
            error = null;
            string targetX64 = config.GetTargetForX64();
            string targetX86 = config.GetTargetForX86();

            try
            {
                if (!Directory.Exists(targetX64))
                {
                    Directory.CreateDirectory(targetX64);
                }
                if (!Directory.Exists(targetX86))
                {
                    Directory.CreateDirectory(targetX86);
                }
            }
            catch (Exception ex)
            {
                error = L.T("无法创建目标安装目录：", "Failed to create target directory: ") + ex.Message;
                return false;
            }

            // Preserve any existing active backup so we NEVER overwrite original values with redirected values
            RedirectBackupState backup = LoadBackupState(AppConfig.BackupFilePath);
            if (backup == null || !backup.IsActive || backup.Entries == null || backup.Entries.Count == 0)
            {
                backup = CaptureCurrentState(targetX64, targetX86);
            }

            backup.IsActive = true;
            backup.ActivatedAtUtc = DateTime.UtcNow.ToString("o");
            backup.TargetX64 = targetX64;
            backup.TargetX86 = targetX86;
            backup.RedirectedSystemRegistry = false;
            backup.RedirectedUserProgramFiles = false;

            // Save backup & emergency .reg BEFORE mutating anything
            SaveBackupState(AppConfig.BackupFilePath, backup);
            WriteEmergencyRegFiles(backup);

            var warnings = new List<string>();

            if (config.EnableRegistryRedirect)
            {
                if (!IsAdministrator())
                {
                    warnings.Add(L.T(
                        "未以管理员身份运行，已跳过系统级 ProgramFilesDir 注册表修改",
                        "Not running as Administrator; skipped HKLM ProgramFilesDir registry redirection"));
                }
                else
                {
                    try
                    {
                        SetRegValue(RegistryHive.LocalMachine, RegistryView.Registry64, CurrentVersionSubKey, "ProgramFilesDir", targetX64, RegistryValueKind.String);
                        SetRegValue(RegistryHive.LocalMachine, RegistryView.Registry64, CurrentVersionSubKey, "ProgramFilesDir (x86)", targetX86, RegistryValueKind.String);
                        SetRegValue(RegistryHive.LocalMachine, RegistryView.Registry64, CurrentVersionSubKey, "ProgramW6432Dir", targetX64, RegistryValueKind.String);

                        SetRegValue(RegistryHive.LocalMachine, RegistryView.Registry32, CurrentVersionSubKey, "ProgramFilesDir", targetX86, RegistryValueKind.String);
                        SetRegValue(RegistryHive.LocalMachine, RegistryView.Registry32, CurrentVersionSubKey, "ProgramFilesDir (x86)", targetX86, RegistryValueKind.String);
                        SetRegValue(RegistryHive.LocalMachine, RegistryView.Registry32, CurrentVersionSubKey, "ProgramW6432Dir", targetX64, RegistryValueKind.String);

                        backup.RedirectedSystemRegistry = true;
                        Log(L.F(
                            "[注册表] 已临时重定向系统默认安装目录 -> {0}（x86 -> {1}）",
                            "[Registry] Temporarily redirected ProgramFilesDir -> {0} (x86 -> {1})",
                            targetX64, targetX86));
                    }
                    catch (Exception ex)
                    {
                        error = L.T("写入 HKLM 注册表失败：", "Failed to write HKLM registry: ") + ex.Message;
                        // Roll back any partial writes
                        string ignoredErr;
                        Restore(out ignoredErr);
                        return false;
                    }
                }
            }

            if (config.EnableUserProgramFilesRedirect)
            {
                try
                {
                    Guid g = NativeMethods.FOLDERID_UserProgramFiles;
                    int hr = NativeMethods.SHSetKnownFolderPath(ref g, 0, IntPtr.Zero, targetX64);
                    if (hr != 0)
                    {
                        // Fallback to User Shell Folders registry entry directly
                        SetRegValue(RegistryHive.CurrentUser, RegistryView.Default, UserShellFoldersSubKey, UserProgramFilesGuid, targetX64, RegistryValueKind.ExpandString);
                        Log(L.F(
                            "[用户目录] SHSetKnownFolderPath 返回 0x{0:X}，已通过 User Shell Folders 写入 UserProgramFiles -> {1}",
                            "[UserFolder] SHSetKnownFolderPath returned 0x{0:X}; redirected UserProgramFiles via User Shell Folders -> {1}",
                            hr, targetX64));
                    }
                    else
                    {
                        Log(L.F(
                            "[用户目录] 已通过官方 API 临时重定向 UserProgramFiles -> {0}",
                            "[UserFolder] Temporarily redirected UserProgramFiles via Shell API -> {0}",
                            targetX64));
                    }
                    backup.RedirectedUserProgramFiles = true;
                }
                catch (Exception ex)
                {
                    warnings.Add(L.T("重定向 UserProgramFiles 失败：", "Failed to redirect UserProgramFiles: ") + ex.Message);
                }
            }

            SaveBackupState(AppConfig.BackupFilePath, backup);
            NativeMethods.BroadcastEnvironmentChange();
            IsActive = true;

            foreach (string w in warnings)
            {
                Log(L.T("[提示] ", "[Info] ") + w);
            }
            return true;
        }

        public bool Restore(out string error)
        {
            error = null;
            RedirectBackupState backup = LoadBackupState(AppConfig.BackupFilePath);
            if (backup == null || backup.Entries == null || backup.Entries.Count == 0)
            {
                IsActive = false;
                return true;
            }

            var errors = new List<string>();

            foreach (var entry in backup.Entries)
            {
                try
                {
                    if (entry.Hive == "HKLM" && !IsAdministrator())
                    {
                        if (backup.RedirectedSystemRegistry)
                        {
                            errors.Add(L.T("需要管理员权限才能恢复 HKLM\\", "Administrator privileges required to restore HKLM\\") + entry.SubKey + "\\" + entry.ValueName);
                        }
                        continue;
                    }

                    RegistryHive hive = entry.Hive == "HKCU" ? RegistryHive.CurrentUser : RegistryHive.LocalMachine;
                    RegistryView view = ParseView(entry.View);

                    if (entry.Hive == "HKCU" && entry.ValueName == UserProgramFilesGuid)
                    {
                        // First call SHSetKnownFolderPath back to original folder so shell cache refreshes cleanly
                        string restoreKnownPath = backup.OriginalUserProgramFilesKnownFolder;
                        if (string.IsNullOrWhiteSpace(restoreKnownPath))
                        {
                            restoreKnownPath = Path.Combine(
                                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                                "Programs");
                        }
                        Guid g = NativeMethods.FOLDERID_UserProgramFiles;
                        try
                        {
                            if (!Directory.Exists(restoreKnownPath))
                            {
                                Directory.CreateDirectory(restoreKnownPath);
                            }
                            NativeMethods.SHSetKnownFolderPath(ref g, 0, IntPtr.Zero, restoreKnownPath);
                        }
                        catch { }

                        if (!entry.Existed)
                        {
                            DeleteRegValueIfExists(hive, view, entry.SubKey, entry.ValueName);
                        }
                        else
                        {
                            SetRegValue(hive, view, entry.SubKey, entry.ValueName, entry.OriginalValue, ParseKind(entry.ValueKind));
                        }
                        continue;
                    }

                    if (!entry.Existed)
                    {
                        DeleteRegValueIfExists(hive, view, entry.SubKey, entry.ValueName);
                    }
                    else
                    {
                        SetRegValue(hive, view, entry.SubKey, entry.ValueName, entry.OriginalValue, ParseKind(entry.ValueKind));
                    }
                }
                catch (Exception ex)
                {
                    errors.Add(entry.ValueName + ": " + ex.Message);
                }
            }

            NativeMethods.BroadcastEnvironmentChange();

            if (errors.Count > 0)
            {
                error = string.Join("; ", errors);
                Log(L.T("[警告] 恢复注册表时出现部分错误：", "[Warning] Partial errors while restoring registry: ") + error);
                return false;
            }

            backup.IsActive = false;
            SaveBackupState(AppConfig.BackupFilePath, backup);
            IsActive = false;
            Log(L.T("[注册表] 已完整恢复系统原始默认安装目录设置。", "[Registry] Original system default install directory settings restored."));
            return true;
        }

        public bool ForceRestoreWindowsDefaults(out string error)
        {
            error = null;
            if (!IsAdministrator())
            {
                error = L.T("强制恢复系统默认设置需要管理员权限。", "Administrator privileges are required to force-restore Windows defaults.");
                return false;
            }

            try
            {
                string pf64 = @"C:\Program Files";
                string pf86 = @"C:\Program Files (x86)";
                string userPf = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs");

                SetRegValue(RegistryHive.LocalMachine, RegistryView.Registry64, CurrentVersionSubKey, "ProgramFilesDir", pf64, RegistryValueKind.String);
                SetRegValue(RegistryHive.LocalMachine, RegistryView.Registry64, CurrentVersionSubKey, "ProgramFilesDir (x86)", pf86, RegistryValueKind.String);
                SetRegValue(RegistryHive.LocalMachine, RegistryView.Registry64, CurrentVersionSubKey, "ProgramW6432Dir", pf64, RegistryValueKind.String);

                SetRegValue(RegistryHive.LocalMachine, RegistryView.Registry32, CurrentVersionSubKey, "ProgramFilesDir", pf86, RegistryValueKind.String);
                SetRegValue(RegistryHive.LocalMachine, RegistryView.Registry32, CurrentVersionSubKey, "ProgramFilesDir (x86)", pf86, RegistryValueKind.String);
                SetRegValue(RegistryHive.LocalMachine, RegistryView.Registry32, CurrentVersionSubKey, "ProgramW6432Dir", pf64, RegistryValueKind.String);

                try
                {
                    Guid g = NativeMethods.FOLDERID_UserProgramFiles;
                    if (!Directory.Exists(userPf)) Directory.CreateDirectory(userPf);
                    NativeMethods.SHSetKnownFolderPath(ref g, 0, IntPtr.Zero, userPf);
                }
                catch { }
                DeleteRegValueIfExists(RegistryHive.CurrentUser, RegistryView.Default, UserShellFoldersSubKey, UserProgramFilesGuid);

                var state = LoadBackupState(AppConfig.BackupFilePath);
                if (state != null)
                {
                    state.IsActive = false;
                    SaveBackupState(AppConfig.BackupFilePath, state);
                }

                NativeMethods.BroadcastEnvironmentChange();
                IsActive = false;
                Log(L.T(
                    "[安全恢复] 已强制恢复 Windows 标准默认路径（C:\\Program Files 与 C:\\Program Files (x86)）。",
                    "[Recovery] Force-restored standard Windows defaults (C:\\Program Files & C:\\Program Files (x86))."));
                return true;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return false;
            }
        }

        public List<LiveRegistryRow> GetLiveStatusRows()
        {
            var rows = new List<LiveRegistryRow>();

            string v1 = ReadRegValueString(RegistryHive.LocalMachine, RegistryView.Registry64, CurrentVersionSubKey, "ProgramFilesDir");
            string v2 = ReadRegValueString(RegistryHive.LocalMachine, RegistryView.Registry64, CurrentVersionSubKey, "ProgramFilesDir (x86)");
            string v3 = ReadRegValueString(RegistryHive.LocalMachine, RegistryView.Registry64, CurrentVersionSubKey, "ProgramW6432Dir");
            string v4 = ReadRegValueString(RegistryHive.LocalMachine, RegistryView.Registry32, CurrentVersionSubKey, "ProgramFilesDir");
            string v5 = NativeMethods.GetKnownFolderPath(NativeMethods.FOLDERID_UserProgramFiles) ?? L.T("(未知)", "(Unknown)");
            string unset = L.T("(未设置)", "(Not set)");

            rows.Add(new LiveRegistryRow
            {
                Label = L.T("64位默认安装目录 (ProgramFilesDir)", "64-bit ProgramFilesDir"),
                Location = @"HKLM\SOFTWARE\...\CurrentVersion",
                CurrentValue = v1 ?? unset,
                IsRedirected = !string.Equals(v1, @"C:\Program Files", StringComparison.OrdinalIgnoreCase)
            });
            rows.Add(new LiveRegistryRow
            {
                Label = L.T("32位默认安装目录 (ProgramFilesDir x86)", "32-bit ProgramFilesDir (x86)"),
                Location = @"HKLM\SOFTWARE\...\CurrentVersion",
                CurrentValue = v2 ?? unset,
                IsRedirected = !string.Equals(v2, @"C:\Program Files (x86)", StringComparison.OrdinalIgnoreCase)
            });
            rows.Add(new LiveRegistryRow
            {
                Label = L.T("ProgramW6432Dir (64位视图)", "ProgramW6432Dir (64-bit view)"),
                Location = @"HKLM\SOFTWARE\...\CurrentVersion",
                CurrentValue = v3 ?? unset,
                IsRedirected = !string.Equals(v3, @"C:\Program Files", StringComparison.OrdinalIgnoreCase)
            });
            rows.Add(new LiveRegistryRow
            {
                Label = L.T("WOW6432Node ProgramFilesDir (32位视图)", "WOW6432Node ProgramFilesDir (32-bit view)"),
                Location = @"HKLM\SOFTWARE\WOW6432Node\...\CurrentVersion",
                CurrentValue = v4 ?? unset,
                IsRedirected = !string.Equals(v4, @"C:\Program Files (x86)", StringComparison.OrdinalIgnoreCase)
            });
            string defaultUserPf = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs");
            rows.Add(new LiveRegistryRow
            {
                Label = L.T("用户级程序目录 (UserProgramFiles)", "Per-User Programs (UserProgramFiles)"),
                Location = "Shell KnownFolder / HKCU",
                CurrentValue = v5,
                IsRedirected = !string.Equals(v5, defaultUserPf, StringComparison.OrdinalIgnoreCase)
            });

            return rows;
        }

        private RedirectBackupState CaptureCurrentState(string targetX64, string targetX86)
        {
            var state = new RedirectBackupState();
            string defaultUserPf = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs");
            string currentKnown = NativeMethods.GetKnownFolderPath(NativeMethods.FOLDERID_UserProgramFiles);
            state.OriginalUserProgramFilesKnownFolder =
                (string.IsNullOrWhiteSpace(currentKnown) || string.Equals(currentKnown, targetX64, StringComparison.OrdinalIgnoreCase))
                    ? defaultUserPf
                    : currentKnown;

            state.Entries.Add(ReadEntryOrSanitizedDefault("HKLM", "64", CurrentVersionSubKey, "ProgramFilesDir", targetX64, targetX86, @"C:\Program Files"));
            state.Entries.Add(ReadEntryOrSanitizedDefault("HKLM", "64", CurrentVersionSubKey, "ProgramFilesDir (x86)", targetX64, targetX86, @"C:\Program Files (x86)"));
            state.Entries.Add(ReadEntryOrSanitizedDefault("HKLM", "64", CurrentVersionSubKey, "ProgramW6432Dir", targetX64, targetX86, @"C:\Program Files"));

            state.Entries.Add(ReadEntryOrSanitizedDefault("HKLM", "32", CurrentVersionSubKey, "ProgramFilesDir", targetX64, targetX86, @"C:\Program Files (x86)"));
            state.Entries.Add(ReadEntryOrSanitizedDefault("HKLM", "32", CurrentVersionSubKey, "ProgramFilesDir (x86)", targetX64, targetX86, @"C:\Program Files (x86)"));
            state.Entries.Add(ReadEntryOrSanitizedDefault("HKLM", "32", CurrentVersionSubKey, "ProgramW6432Dir", targetX64, targetX86, @"C:\Program Files"));

            var userEntry = ReadBackupEntry("HKCU", "Default", UserShellFoldersSubKey, UserProgramFilesGuid);
            if (userEntry.Existed &&
                (string.Equals(userEntry.OriginalValue, targetX64, StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(userEntry.OriginalValue, targetX86, StringComparison.OrdinalIgnoreCase)))
            {
                userEntry.Existed = false;
                userEntry.OriginalValue = null;
            }
            state.Entries.Add(userEntry);

            return state;
        }

        private RegistryValueBackup ReadEntryOrSanitizedDefault(
            string hive, string view, string subKey, string valueName,
            string targetX64, string targetX86, string fallbackDefault)
        {
            var entry = ReadBackupEntry(hive, view, subKey, valueName);
            // Guard: if the registry already points to our redirect target (e.g. backup file deleted while active),
            // do NOT record the redirect target as the "original" value.
            if (entry.Existed &&
                (string.Equals(entry.OriginalValue, targetX64, StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(entry.OriginalValue, targetX86, StringComparison.OrdinalIgnoreCase)))
            {
                Log(L.F(
                    "[安全检查] 发现 {0} 当前已指向目标目录，自动以 Windows 默认值 {1} 作为还原备份。",
                    "[SafetyCheck] {0} already points to the target directory; using standard Windows default {1} as restore backup.",
                    valueName, fallbackDefault));
                entry.OriginalValue = fallbackDefault;
                entry.ValueKind = "String";
            }
            return entry;
        }

        private RegistryValueBackup ReadBackupEntry(string hiveName, string viewName, string subKey, string valueName)
        {
            var entry = new RegistryValueBackup
            {
                Hive = hiveName,
                View = viewName,
                SubKey = subKey,
                ValueName = valueName,
                Existed = false,
                ValueKind = "String",
                OriginalValue = null
            };

            RegistryHive hive = hiveName == "HKCU" ? RegistryHive.CurrentUser : RegistryHive.LocalMachine;
            RegistryView view = ParseView(viewName);

            using (RegistryKey baseKey = RegistryKey.OpenBaseKey(hive, view))
            using (RegistryKey key = baseKey.OpenSubKey(subKey, false))
            {
                if (key == null) return entry;
                object raw = key.GetValue(valueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
                if (raw != null)
                {
                    entry.Existed = true;
                    entry.OriginalValue = raw.ToString();
                    entry.ValueKind = key.GetValueKind(valueName) == RegistryValueKind.ExpandString ? "ExpandString" : "String";
                }
            }
            return entry;
        }

        public static string BuildEmergencyRegContent(RedirectBackupState backup)
        {
            var sb = new StringBuilder();
            sb.AppendLine("Windows Registry Editor Version 5.00");
            sb.AppendLine("; InstallRedirector Emergency Registry Recovery File");
            sb.AppendLine("; Double-click this file to restore original default ProgramFilesDir settings if needed.");
            sb.AppendLine();

            var grouped = new Dictionary<string, List<RegistryValueBackup>>(StringComparer.OrdinalIgnoreCase);
            foreach (var e in backup.Entries)
            {
                string fullPath;
                if (e.Hive == "HKCU")
                {
                    fullPath = @"HKEY_CURRENT_USER\" + e.SubKey;
                }
                else if (e.View == "32")
                {
                    // Rewrite SOFTWARE\... -> SOFTWARE\WOW6432Node\...
                    string sub = e.SubKey.StartsWith(@"SOFTWARE\", StringComparison.OrdinalIgnoreCase)
                        ? @"SOFTWARE\WOW6432Node\" + e.SubKey.Substring(@"SOFTWARE\".Length)
                        : e.SubKey;
                    fullPath = @"HKEY_LOCAL_MACHINE\" + sub;
                }
                else
                {
                    fullPath = @"HKEY_LOCAL_MACHINE\" + e.SubKey;
                }

                if (!grouped.ContainsKey(fullPath))
                {
                    grouped[fullPath] = new List<RegistryValueBackup>();
                }
                grouped[fullPath].Add(e);
            }

            foreach (var kv in grouped)
            {
                sb.AppendLine("[" + kv.Key + "]");
                foreach (var e in kv.Value)
                {
                    if (!e.Existed)
                    {
                        sb.AppendLine(string.Format("\"{0}\"=-", EscapeRegString(e.ValueName)));
                    }
                    else if (e.ValueKind == "ExpandString")
                    {
                        byte[] bytes = Encoding.Unicode.GetBytes((e.OriginalValue ?? string.Empty) + "\0");
                        var hex = new StringBuilder();
                        for (int i = 0; i < bytes.Length; i++)
                        {
                            if (i > 0) hex.Append(",");
                            hex.Append(bytes[i].ToString("x2"));
                        }
                        sb.AppendLine(string.Format("\"{0}\"=hex(2):{1}", EscapeRegString(e.ValueName), hex));
                    }
                    else
                    {
                        sb.AppendLine(string.Format("\"{0}\"=\"{1}\"", EscapeRegString(e.ValueName), EscapeRegString(e.OriginalValue ?? string.Empty)));
                    }
                }
                sb.AppendLine();
            }

            return sb.ToString();
        }

        public static void SaveBackupState(string filePath, RedirectBackupState state)
        {
            string dir = Path.GetDirectoryName(filePath);
            if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
            {
                Directory.CreateDirectory(dir);
            }
            var ser = new JavaScriptSerializer();
            string json = ser.Serialize(state);
            string tmp = filePath + ".tmp";
            File.WriteAllText(tmp, json, Encoding.UTF8);
            if (File.Exists(filePath)) File.Delete(filePath);
            File.Move(tmp, filePath);
        }

        public static RedirectBackupState LoadBackupState(string filePath)
        {
            try
            {
                if (!File.Exists(filePath)) return null;
                string json = File.ReadAllText(filePath, Encoding.UTF8);
                var ser = new JavaScriptSerializer();
                return ser.Deserialize<RedirectBackupState>(json);
            }
            catch
            {
                return null;
            }
        }

        private void WriteEmergencyRegFiles(RedirectBackupState backup)
        {
            try
            {
                string content = BuildEmergencyRegContent(backup);
                // Write UTF-16 LE with BOM as expected by Windows Registry Editor
                File.WriteAllText(AppConfig.EmergencyRegPath, content, Encoding.Unicode);

                string localPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Restore-Default-Registry.reg");
                try
                {
                    File.WriteAllText(localPath, content, Encoding.Unicode);
                }
                catch { }
            }
            catch { }
        }

        private static string EscapeRegString(string s)
        {
            return s.Replace("\\", "\\\\").Replace("\"", "\\\"");
        }

        private static RegistryView ParseView(string view)
        {
            if (view == "64") return RegistryView.Registry64;
            if (view == "32") return RegistryView.Registry32;
            return RegistryView.Default;
        }

        private static RegistryValueKind ParseKind(string kind)
        {
            return kind == "ExpandString" ? RegistryValueKind.ExpandString : RegistryValueKind.String;
        }

        private static string ReadRegValueString(RegistryHive hive, RegistryView view, string subKey, string valueName)
        {
            try
            {
                using (RegistryKey baseKey = RegistryKey.OpenBaseKey(hive, view))
                using (RegistryKey key = baseKey.OpenSubKey(subKey, false))
                {
                    if (key == null) return null;
                    object val = key.GetValue(valueName);
                    return val != null ? val.ToString() : null;
                }
            }
            catch
            {
                return null;
            }
        }

        private static void SetRegValue(RegistryHive hive, RegistryView view, string subKey, string valueName, string value, RegistryValueKind kind)
        {
            using (RegistryKey baseKey = RegistryKey.OpenBaseKey(hive, view))
            using (RegistryKey key = baseKey.OpenSubKey(subKey, true))
            {
                if (key == null) throw new InvalidOperationException(L.T("注册表项不存在：", "Registry key not found: ") + subKey);
                key.SetValue(valueName, value, kind);
            }
        }

        private static void DeleteRegValueIfExists(RegistryHive hive, RegistryView view, string subKey, string valueName)
        {
            using (RegistryKey baseKey = RegistryKey.OpenBaseKey(hive, view))
            using (RegistryKey key = baseKey.OpenSubKey(subKey, true))
            {
                if (key != null && key.GetValue(valueName) != null)
                {
                    key.DeleteValue(valueName, false);
                }
            }
        }

        private void Log(string msg)
        {
            var handler = OnLog;
            if (handler != null) handler(msg);
        }
    }
}

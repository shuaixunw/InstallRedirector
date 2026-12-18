using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using InstallRedirector;

namespace InstallRedirectorTests
{
    internal static class TestRunner
    {
        private static int _passed;
        private static int _failed;

        static int Main(string[] args)
        {
            string mockExe = args.Length > 0 ? args[0] : null;
            Console.WriteLine("=== InstallRedirector Automated Verification Suite ===");

            RunTest("Localization: Bilingual Mode Switching (auto / zh / en)", TestLocalization);
            RunTest("PathRewriter: Standard C:\\Program Files & (x86) & UserProgramFiles", TestPathRewriter);
            RunTest("InstallerLauncher: Signature Detection & CLI Argument Formatting", TestInstallerAnalysis);
            RunTest("InstallerLauncher: Child Process Environment Variable Injection", TestEnvInjection);
            RunTest("RegistryRedirector: Backup Serialization & Emergency .reg Generation", TestRegistryBackupAndRegGen);
            RunTest("CDriveMonitor: Snapshot Diff, NTFS Junction Migration & Clean Revert", TestCDriveMonitorAndJunction);
            RunTest("AutoLinkManager: One-Step Auto Compat Junctions, PE Bitness & Safe Removal", TestAutoLinkManagerEndToEnd);

            if (!string.IsNullOrEmpty(mockExe) && File.Exists(mockExe))
            {
                RunTest("InstallerUiWatcher: Live Mock Installer Rewrite + Respect Manual Edit + Ignore Non-Installer", () => TestLiveUiWatcher(mockExe));
            }
            else
            {
                Console.WriteLine("[SKIP] Live UI watcher test (mock exe not provided)");
            }

            Console.WriteLine();
            Console.WriteLine(string.Format("TOTAL: {0} passed, {1} failed", _passed, _failed));
            return _failed == 0 ? 0 : 1;
        }

        private static void RunTest(string name, Action test)
        {
            try
            {
                test();
                _passed++;
                Console.WriteLine("[PASS] " + name);
            }
            catch (Exception ex)
            {
                _failed++;
                Console.WriteLine("[FAIL] " + name + " -> " + ex.Message);
            }
        }

        private static void AssertEqual(string expected, string actual, string label)
        {
            if (!string.Equals(expected, actual, StringComparison.Ordinal))
            {
                throw new Exception(string.Format("{0}: expected '{1}', got '{2}'", label, expected ?? "<null>", actual ?? "<null>"));
            }
        }

        private static void AssertTrue(bool cond, string label)
        {
            if (!cond) throw new Exception("Assertion failed: " + label);
        }

        private static void TestLocalization()
        {
            L.SetLanguage("en");
            AssertTrue(!L.IsChinese && L.Mode == "en", "English mode set");
            AssertEqual("Start Redirection", L.T("开启安装重定向", "Start Redirection"), "English T()");
            AssertEqual("Target: D:\\Software", L.F("目标：{0}", "Target: {0}", @"D:\Software"), "English F()");

            L.SetLanguage("zh");
            AssertTrue(L.IsChinese && L.Mode == "zh", "Chinese mode set");
            AssertEqual("开启安装重定向", L.T("开启安装重定向", "Start Redirection"), "Chinese T()");

            L.SetLanguage("auto");
            AssertTrue(L.Mode == "auto", "Auto mode set");
        }

        private static void TestPathRewriter()
        {
            string fakeLocal = @"C:\Users\TestUser\AppData\Local";
            AssertEqual(@"D:\Software\7-Zip",
                PathRewriter.TryRewritePath(@"C:\Program Files\7-Zip", @"D:\Software", @"D:\Software", fakeLocal), "64-bit PF");
            AssertEqual(@"D:\Software\7-Zip\",
                PathRewriter.TryRewritePath(@"C:\Program Files\7-Zip\", @"D:\Software", @"D:\Software", fakeLocal), "Trailing slash");
            AssertEqual(@"D:\Software\Tencent\QQ",
                PathRewriter.TryRewritePath(@"C:\Program Files (x86)\Tencent\QQ", @"D:\Software", @"D:\Software", fakeLocal), "x86 unified");
            AssertEqual(@"D:\Software (x86)\Tencent\QQ",
                PathRewriter.TryRewritePath(@"C:\Program Files (x86)\Tencent\QQ", @"D:\Software", @"D:\Software (x86)", fakeLocal), "x86 separate");
            AssertEqual(@"D:/Software/Git",
                PathRewriter.TryRewritePath(@"C:/Program Files/Git", @"D:\Software", @"D:\Software", fakeLocal), "Forward slash");
            AssertEqual("\"D:\\Software\\My App\"",
                PathRewriter.TryRewritePath("\"C:\\Program Files\\My App\"", @"D:\Software", @"D:\Software", fakeLocal), "Quoted path");
            AssertEqual(@"D:\Software\VSCode",
                PathRewriter.TryRewritePath(@"C:\Users\TestUser\AppData\Local\Programs\VSCode", @"D:\Software", @"D:\Software", fakeLocal), "UserProgramFiles");

            // Negative / protected cases
            AssertEqual(null, PathRewriter.TryRewritePath(@"C:\Program Files\Common Files\Shared", @"D:\Software", @"D:\Software", fakeLocal), "Common Files protected");
            AssertEqual(null, PathRewriter.TryRewritePath(@"C:\Program Files\WindowsApps\App", @"D:\Software", @"D:\Software", fakeLocal), "WindowsApps protected");
            AssertEqual(null, PathRewriter.TryRewritePath(@"D:\Software\Existing", @"D:\Software", @"D:\Software", fakeLocal), "Already D:\\Software");
            AssertEqual(null, PathRewriter.TryRewritePath(@"C:\Windows\System32", @"D:\Software", @"D:\Software", fakeLocal), "Windows folder");
            AssertEqual(null, PathRewriter.TryRewritePath("C:\\Program Files\\App\r\nsecond line", @"D:\Software", @"D:\Software", fakeLocal), "Multiline rejected");
        }

        private static void TestInstallerAnalysis()
        {
            string tmpDir = Path.Combine(Path.GetTempPath(), "InstallRedirectorTest_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tmpDir);
            try
            {
                string innoFile = Path.Combine(tmpDir, "CoolApp_Setup_v1.2.3_x64.exe");
                File.WriteAllText(innoFile, "MZ...dummy...Inno Setup Setup Data (6.2.0)...");
                var aInno = InstallerLauncher.Analyze(innoFile);
                AssertTrue(aInno.Kind == InstallerKind.InnoSetup, "Detect Inno Setup");
                AssertEqual("CoolApp", aInno.SuggestedSubFolder, "Clean folder name");
                AssertEqual("/DIR=\"D:\\Software\\CoolApp\"",
                    InstallerLauncher.BuildCustomArguments(aInno, @"D:\Software", aInno.SuggestedSubFolder, true), "Inno /DIR arg");
                AssertEqual("",
                    InstallerLauncher.BuildCustomArguments(aInno, @"D:\Software", aInno.SuggestedSubFolder, false), "Inno no forced arg");

                string nsisFile = Path.Combine(tmpDir, "My Tool Installer.exe");
                File.WriteAllText(nsisFile, "MZ...dummy...NullsoftInst...");
                var aNsis = InstallerLauncher.Analyze(nsisFile);
                AssertTrue(aNsis.Kind == InstallerKind.Nsis, "Detect NSIS");
                AssertEqual("/D=D:\\Software\\My Tool",
                    InstallerLauncher.BuildCustomArguments(aNsis, @"D:\Software", aNsis.SuggestedSubFolder, true), "NSIS /D arg unquoted");

                string msiFile = Path.Combine(tmpDir, "NodeJS.msi");
                File.WriteAllText(msiFile, "MSI dummy");
                var aMsi = InstallerLauncher.Analyze(msiFile);
                AssertTrue(aMsi.Kind == InstallerKind.Msi, "Detect MSI");

                string sqFile = Path.Combine(tmpDir, "ElectronApp.exe");
                File.WriteAllText(sqFile, "MZ...SquirrelAwareVersion...");
                var aSq = InstallerLauncher.Analyze(sqFile);
                AssertTrue(aSq.Kind == InstallerKind.SquirrelOrElectron, "Detect Squirrel");
            }
            finally
            {
                Directory.Delete(tmpDir, true);
            }
        }

        private static void TestEnvInjection()
        {
            string tmpDir = Path.Combine(Path.GetTempPath(), "InstallRedirectorEnv_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tmpDir);
            try
            {
                string outFile = Path.Combine(tmpDir, "env_out.txt");
                string batFile = Path.Combine(tmpDir, "echo_env.cmd");
                File.WriteAllText(batFile, "@echo %ProgramFiles%^|%ProgramFiles(x86)%^|%ProgramW6432% > \"" + outFile + "\"\r\n");

                var cfg = new AppConfig { TargetDirectory = @"D:\Software", SeparateX86Folder = false };
                var analysis = new InstallerAnalysis { FilePath = batFile, Kind = InstallerKind.Unknown };
                string summary;
                using (var proc = InstallerLauncher.LaunchWithRedirectedEnv(batFile, cfg, analysis, false, null, out summary))
                {
                    AssertTrue(proc != null, "Process started");
                    proc.WaitForExit(5000);
                }

                AssertTrue(File.Exists(outFile), "Env output file created");
                string line = File.ReadAllText(outFile).Trim();
                AssertEqual(@"D:\Software|D:\Software|D:\Software", line, "Injected ProgramFiles env vars");
            }
            finally
            {
                Directory.Delete(tmpDir, true);
            }
        }

        private static void TestRegistryBackupAndRegGen()
        {
            string tmpDir = Path.Combine(Path.GetTempPath(), "InstallRedirectorReg_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tmpDir);
            try
            {
                var backup = new RedirectBackupState
                {
                    IsActive = true,
                    TargetX64 = @"D:\Software",
                    TargetX86 = @"D:\Software",
                    OriginalUserProgramFilesKnownFolder = @"C:\Users\Test\AppData\Local\Programs"
                };
                backup.Entries.Add(new RegistryValueBackup
                {
                    Hive = "HKLM", View = "64", SubKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion",
                    ValueName = "ProgramFilesDir", Existed = true, ValueKind = "String", OriginalValue = @"C:\Program Files"
                });
                backup.Entries.Add(new RegistryValueBackup
                {
                    Hive = "HKLM", View = "32", SubKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion",
                    ValueName = "ProgramFilesDir", Existed = true, ValueKind = "String", OriginalValue = @"C:\Program Files (x86)"
                });
                backup.Entries.Add(new RegistryValueBackup
                {
                    Hive = "HKCU", View = "Default", SubKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\User Shell Folders",
                    ValueName = "{5CD7AEE2-2219-4A67-B85D-6C9CE15660CB}", Existed = false, ValueKind = "ExpandString", OriginalValue = null
                });

                string jsonPath = Path.Combine(tmpDir, "backup.json");
                RegistryRedirector.SaveBackupState(jsonPath, backup);
                var loaded = RegistryRedirector.LoadBackupState(jsonPath);
                AssertTrue(loaded != null && loaded.IsActive && loaded.Entries.Count == 3, "Backup JSON round-trip");

                string reg = RegistryRedirector.BuildEmergencyRegContent(loaded);
                AssertTrue(reg.Contains("Windows Registry Editor Version 5.00"), "Reg header");
                AssertTrue(reg.Contains(@"[HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows\CurrentVersion]"), "HKLM 64 key");
                AssertTrue(reg.Contains(@"[HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion]"), "HKLM WOW6432Node key");
                AssertTrue(reg.Contains("\"ProgramFilesDir\"=\"C:\\\\Program Files\""), "Escaped ProgramFilesDir");
                AssertTrue(reg.Contains("\"{5CD7AEE2-2219-4A67-B85D-6C9CE15660CB}\"=-"), "Delete absent HKCU key");
            }
            finally
            {
                Directory.Delete(tmpDir, true);
            }
        }

        private static void TestCDriveMonitorAndJunction()
        {
            string tmpDir = Path.Combine(Path.GetTempPath(), "InstallRedirectorJunc_" + Guid.NewGuid().ToString("N"));
            string fakeC = Path.Combine(tmpDir, "FakeC_Programs");
            string fakeD = Path.Combine(tmpDir, "FakeD_Software");
            string migrationsFile = Path.Combine(tmpDir, "migrations.json");
            Directory.CreateDirectory(fakeC);
            Directory.CreateDirectory(fakeD);
            Directory.CreateDirectory(Path.Combine(fakeC, "PreExistingApp"));

            try
            {
                var mon = new CDriveMonitor(new[] { fakeC });
                mon.TakeSnapshot();

                // Simulate stubborn installer writing into FakeC_Programs\StubbornApp
                string stubbornApp = Path.Combine(fakeC, "StubbornApp");
                Directory.CreateDirectory(Path.Combine(stubbornApp, "bin"));
                File.WriteAllText(Path.Combine(stubbornApp, "bin", "app.txt"), "hello-junction-world");

                var detected = mon.ScanNewFolders();
                AssertTrue(detected.Count == 1, "Exactly 1 new folder detected");
                AssertEqual("StubbornApp", detected[0].FolderName, "Detected folder name");
                AssertTrue(detected[0].SizeBytes > 0, "Detected folder size > 0");

                // Migrate to FakeD_Software via NTFS Junction
                string movedTarget;
                string err;
                bool ok = mon.MigrateToJunction(stubbornApp, fakeD, out movedTarget, out err, migrationsFile);
                AssertTrue(ok, "MigrateToJunction succeeded: " + err);
                AssertTrue(CDriveMonitor.IsJunctionOrSymlink(stubbornApp), "Original path is now a Junction");
                AssertTrue(File.Exists(Path.Combine(movedTarget, "bin", "app.txt")), "File exists in target D folder");
                AssertEqual("hello-junction-world", File.ReadAllText(Path.Combine(stubbornApp, "bin", "app.txt")), "Transparent read via Junction");

                var recs = CDriveMonitor.LoadMigrations(migrationsFile);
                AssertTrue(recs.Count == 1, "Migration recorded");

                // Revert back to original location
                bool revOk = mon.RevertMigration(recs[0], out err, migrationsFile);
                AssertTrue(revOk, "RevertMigration succeeded: " + err);
                AssertTrue(!CDriveMonitor.IsJunctionOrSymlink(stubbornApp), "Original path is regular dir again");
                AssertTrue(!Directory.Exists(movedTarget), "Target D folder cleaned up");
                AssertEqual("hello-junction-world", File.ReadAllText(Path.Combine(stubbornApp, "bin", "app.txt")), "File intact after revert");
                AssertTrue(CDriveMonitor.LoadMigrations(migrationsFile).Count == 0, "Migration record removed");
            }
            finally
            {
                try { Directory.Delete(tmpDir, true); } catch { }
            }
        }

        private static void TestAutoLinkManagerEndToEnd()
        {
            // Verify v1 config migration restores default engine toggles while keeping TargetDirectory
            string v1CfgFile = Path.Combine(Path.GetTempPath(), "InstallRedirector_v1cfg_" + Guid.NewGuid().ToString("N") + ".json");
            try
            {
                File.WriteAllText(v1CfgFile, "{\"TargetDirectory\":\"E:\\\\MyApps\",\"AutoEnableOnStartup\":true,\"EnableRegistryRedirect\":true,\"EnableUserProgramFilesRedirect\":false,\"EnableUiPathWatcher\":false,\"EnableCDriveMonitor\":false,\"SeparateX86Folder\":true,\"AutoRestoreMinutes\":60}");
                var migratedCfg = AppConfig.Load(v1CfgFile);
                AssertEqual(@"E:\MyApps", migratedCfg.TargetDirectory, "Preserve TargetDirectory on v1 upgrade");
                AssertTrue(migratedCfg.ConfigVersion == 2, "Upgraded to ConfigVersion 2");
                AssertTrue(migratedCfg.AutoCreateCompatLinks && migratedCfg.AutoLinkProgramData, "Auto compat link toggles enabled on upgrade");
                AssertTrue(migratedCfg.EnableUiPathWatcher && migratedCfg.EnableUserProgramFilesRedirect && migratedCfg.EnableCDriveMonitor, "Core engines restored on v1 upgrade");
                AssertTrue(migratedCfg.SeparateX86Folder && migratedCfg.AutoRestoreMinutes == 60, "Preserve user preferences on v1 upgrade");
            }
            finally
            {
                try { File.Delete(v1CfgFile); } catch { }
            }

            // Verify PE bitness detection on real Windows binaries
            if (File.Exists(@"C:\Windows\System32\notepad.exe"))
            {
                AssertTrue(AutoLinkManager.ReadPeBitness(@"C:\Windows\System32\notepad.exe") == FolderArch.X64, "64-bit PE detection");
            }
            if (File.Exists(@"C:\Windows\SysWOW64\notepad.exe"))
            {
                AssertTrue(AutoLinkManager.ReadPeBitness(@"C:\Windows\SysWOW64\notepad.exe") == FolderArch.X86, "32-bit PE detection");
            }

            // Verify ProgramData matching rules (Logitech G HUB scenario!)
            AssertTrue(AutoLinkManager.MatchesAppName("LGHUB", "LGHUB"), "Exact match LGHUB");
            AssertTrue(AutoLinkManager.MatchesAppName("LGHUBData", "LGHUB"), "Prefix match LGHUBData");
            AssertTrue(!AutoLinkManager.MatchesAppName("RandomService", "LGHUB"), "Unrelated name rejected");
            AssertTrue(AutoLinkManager.IsIgnoredTempFolderName("is-12345.tmp"), "Inno temp folder ignored");

            string tmpDir = Path.Combine(Path.GetTempPath(), "InstallRedirectorAutoLink_" + Guid.NewGuid().ToString("N"));
            string fakeCPf = Path.Combine(tmpDir, "FakeC_PF");
            string fakeCPf86 = Path.Combine(tmpDir, "FakeC_PF86");
            string fakeCPd = Path.Combine(tmpDir, "FakeC_PD");
            string fakeCUser = Path.Combine(tmpDir, "FakeC_User");
            string fakeDSoft = Path.Combine(tmpDir, "FakeD_Software");
            string storageJson = Path.Combine(tmpDir, "compat_links.json");

            Directory.CreateDirectory(fakeCPf);
            Directory.CreateDirectory(fakeCPf86);
            Directory.CreateDirectory(fakeCPd);
            Directory.CreateDirectory(fakeCUser);
            Directory.CreateDirectory(fakeDSoft);
            Directory.CreateDirectory(Path.Combine(fakeDSoft, "AlreadyInstalledBefore"));

            try
            {
                using (var mgr = new AutoLinkManager(fakeCPf, fakeCPf86, fakeCPd, fakeCUser, storageJson, debounceMs: 0, pollIntervalMs: 500))
                {
                    mgr.StartSession(fakeDSoft, fakeDSoft, separateX86: false, enableProgramFilesLinks: true, enableProgramDataLinks: false);

                    // 1. Standard new app installed into FakeD_Software\SuperApp
                    string superAppD = Path.Combine(fakeDSoft, "SuperApp");
                    Directory.CreateDirectory(superAppD);
                    File.WriteAllText(Path.Combine(superAppD, "hello.txt"), "one-step-auto-link");

                    // 2. UI-rewritten x86 app hint -> must link under FakeC_PF86
                    string legacyAppD = Path.Combine(fakeDSoft, "LegacyApp");
                    string legacyAppC86 = Path.Combine(fakeCPf86, "LegacyApp");
                    mgr.RegisterUiRewriteHint(legacyAppC86, legacyAppD);
                    Directory.CreateDirectory(legacyAppD);
                    File.WriteAllText(Path.Combine(legacyAppD, "legacy.txt"), "x86-hint-works");

                    // 3. Temp installer folder must be ignored
                    string tempFolder = Path.Combine(fakeDSoft, "is-99999.tmp");
                    Directory.CreateDirectory(tempFolder);
                    File.WriteAllText(Path.Combine(tempFolder, "tmp.dat"), "ignore-me");

                    // 4. Transient folder that gets deleted before StopAndFinalize -> dangling junction must auto-clean
                    string transientD = Path.Combine(fakeDSoft, "TransientApp");
                    Directory.CreateDirectory(transientD);
                    File.WriteAllText(Path.Combine(transientD, "t.txt"), "bye");

                    mgr.ScanAndCreateLinks(ignoreDebounce: true);
                    AssertTrue(mgr.SessionCreatedCount >= 3, "At least 3 compat links created automatically (got " + mgr.SessionCreatedCount + ")");

                    string superAppC = Path.Combine(fakeCPf, "SuperApp");
                    AssertTrue(CDriveMonitor.IsJunctionOrSymlink(superAppC), "SuperApp compat junction created in PF");
                    AssertEqual("one-step-auto-link", File.ReadAllText(Path.Combine(superAppC, "hello.txt")), "Transparent read via auto compat junction");

                    AssertTrue(CDriveMonitor.IsJunctionOrSymlink(legacyAppC86), "LegacyApp compat junction created in PF(x86) via UI hint");
                    AssertEqual("x86-hint-works", File.ReadAllText(Path.Combine(legacyAppC86, "legacy.txt")), "Transparent read via x86 compat junction");

                    AssertTrue(!Directory.Exists(Path.Combine(fakeCPf, "is-99999.tmp")), "Temp folder NOT linked");
                    AssertTrue(!Directory.Exists(Path.Combine(fakeCPf, "AlreadyInstalledBefore")), "Pre-existing D folder NOT linked");

                    // Delete transient folder before stopping -> StopAndFinalize must auto-clean its dangling junction
                    string transientC = Path.Combine(fakeCPf, "TransientApp");
                    AssertTrue(CDriveMonitor.IsJunctionOrSymlink(transientC), "TransientApp linked initially");
                    Directory.Delete(transientD, true);
                    mgr.StopAndFinalize(runFinalSweep: true);
                    AssertTrue(!Directory.Exists(transientC), "Dangling transient junction auto-cleaned on stop");

                    // Safe removal of SuperApp junction MUST keep target files on D: 100% intact
                    var stored = AutoLinkManager.LoadCompatLinks(storageJson);
                    var superRec = stored.Find(r => string.Equals(r.LinkPath, superAppC, StringComparison.OrdinalIgnoreCase));
                    AssertTrue(superRec != null, "SuperApp link persisted in compat_links.json");
                    string err;
                    AssertTrue(mgr.RemoveCompatLink(superRec, out err, storageJson), "RemoveCompatLink succeeded: " + err);
                    AssertTrue(!Directory.Exists(superAppC), "Junction removed");
                    AssertEqual("one-step-auto-link", File.ReadAllText(Path.Combine(superAppD, "hello.txt")), "Target files on D: untouched after removing junction");

                    // Manual one-click repair helper for an already-installed folder
                    string msg;
                    var manual = mgr.CreateCompatLinksForExistingFolder(superAppD, alsoLinkX86: false, alsoLinkProgramData: false, message: out msg);
                    AssertTrue(manual.Count == 1 && CDriveMonitor.IsJunctionOrSymlink(superAppC), "Manual one-click compat link succeeded");
                }
            }
            finally
            {
                try { Directory.Delete(tmpDir, true); } catch { }
            }
        }

        private static void TestLiveUiWatcher(string mockExe)
        {
            string tmpDir = Path.Combine(Path.GetTempPath(), "InstallRedirectorUi_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tmpDir);
            string installerState = Path.Combine(tmpDir, "inst.state");
            string normalState = Path.Combine(tmpDir, "norm.state");

            Process pInstaller = null;
            Process pNormal = null;

            try
            {
                pInstaller = Process.Start(new ProcessStartInfo
                {
                    FileName = mockExe,
                    Arguments = string.Format("\"MockApp 安装向导\" \"C:\\Program Files\\MockApp\" \"立即安装\" \"{0}\"", installerState),
                    UseShellExecute = false
                });
                pNormal = Process.Start(new ProcessStartInfo
                {
                    FileName = mockExe,
                    Arguments = string.Format("\"日常备忘录\" \"C:\\Program Files\\DoNotTouch\" \"保存\" \"{0}\"", normalState),
                    UseShellExecute = false
                });

                // Wait for both mock windows to render and write initial state
                WaitForFile(installerState, 5000);
                WaitForFile(normalState, 5000);
                Thread.Sleep(250);

                using (var watcher = new InstallerUiWatcher(200))
                {
                    watcher.UpdateTargets(@"D:\Software", @"D:\Software");
                    int hits = watcher.ScanTopLevelWindows();
                    AssertTrue(hits >= 1, "Watcher rewrote at least 1 installer edit box");

                    Thread.Sleep(250);
                    string[] instParts = File.ReadAllText(installerState).Split('|');
                    AssertEqual(@"D:\Software\MockApp", instParts[0], "Installer path rewritten to D:\\Software\\MockApp");
                    AssertTrue(int.Parse(instParts[1]) >= 1, "Installer received EN_CHANGE / TextChanged");

                    string[] normParts = File.ReadAllText(normalState).Split('|');
                    AssertEqual(@"C:\Program Files\DoNotTouch", normParts[0], "Non-installer window untouched");

                    // Simulate user manually overriding the path in installer: watcher MUST NOT fight the user
                    File.WriteAllText(installerState + ".cmd", @"SET:C:\Program Files\UserForcedBack");
                    Thread.Sleep(350);
                    watcher.ScanTopLevelWindows();
                    Thread.Sleep(250);
                    string[] afterManual = File.ReadAllText(installerState).Split('|');
                    AssertEqual(@"C:\Program Files\UserForcedBack", afterManual[0], "Manual user edit respected (rewrite only once)");
                }
            }
            finally
            {
                try { File.WriteAllText(installerState + ".cmd", "EXIT"); } catch { }
                try { File.WriteAllText(normalState + ".cmd", "EXIT"); } catch { }
                Thread.Sleep(250);
                if (pInstaller != null && !pInstaller.HasExited) { try { pInstaller.Kill(); } catch { } }
                if (pNormal != null && !pNormal.HasExited) { try { pNormal.Kill(); } catch { } }
                try { Directory.Delete(tmpDir, true); } catch { }
            }
        }

        private static void WaitForFile(string path, int timeoutMs)
        {
            int waited = 0;
            while (!File.Exists(path) && waited < timeoutMs)
            {
                Thread.Sleep(50);
                waited += 50;
            }
            if (!File.Exists(path)) throw new Exception("Timed out waiting for " + path);
        }
    }
}

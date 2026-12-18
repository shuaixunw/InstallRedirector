<div align="center">

# InstallRedirector

**One-step Windows default install directory redirector (`C:\Program Files` → `D:\Software`) with automatic 0-byte compatibility junctions & crash-safe auto-restore.**

[![License: MIT](https://img.shields.io/badge/License-MIT-emerald.svg)](LICENSE)
[![Platform](https://img.shields.io/badge/Platform-Windows%2010%20%2F%2011%20(x64)-blue.svg)](#quick-start)
[![Dependencies](https://img.shields.io/badge/Dependencies-Zero%20(~148%20KB)-brightgreen.svg)](#build-from-source)
[![Release](https://img.shields.io/github/v/release/shuaixunw/InstallRedirector?label=Download)](https://github.com/shuaixunw/InstallRedirector/releases/latest)
[![UI](https://img.shields.io/badge/UI-English%20%2F%20%E7%AE%80%E4%BD%93%E4%B8%AD%E6%96%87-purple.svg)](#quick-start)

**English** | [简体中文](README_zh.md)

<br />

<img src="docs/screenshot_en.png" alt="InstallRedirector Main UI (English)" width="840" />

</div>

---

## Why InstallRedirector?

Many Windows installers default to `C:\Program Files`, `C:\Program Files (x86)`, or `C:\Users\<User>\AppData\Local\Programs`—and some even hide the install path picker completely.

Common workarounds each have painful flaws:
- **Permanently editing `ProgramFilesDir` in the Registry** breaks Windows Update, Microsoft Store, and future OS upgrades.
- **Installing to `D:\` directly** often causes apps that hardcode `%ProgramFiles%\<App>` or `<InstallDrive>:\ProgramData\<App>` (for example, Logitech G HUB) to crash or report *"installation is damaged"* right after installation.
- **Post-install movers (e.g. FreeMove)** require letting the app bloat `C:` first and manually hunting down folders afterward.

**InstallRedirector solves all three in one workflow:**
Open `InstallRedirector.exe` → install any software as usual → close `InstallRedirector.exe`.
Your app lands cleanly in `D:\Software`, **0-byte compatibility NTFS junctions** are automatically created so it launches reliably, and your **system registry is restored automatically on exit**.

---

## Comparison

| Capability | Permanent `ProgramFilesDir` Hack | Post-Install Movers (`FreeMove`) | **InstallRedirector** |
| :--- | :---: | :---: | :---: |
| Redirects MSI / Inno / NSIS / standard installers before files touch `C:` | ✅ | ❌ | ✅ |
| Automatically restores system registry on close / timeout / crash | ❌ (breaks Windows Update) | N/A | ✅ |
| Real-time UI path textbox auto-rewriter (for hardcoded GUI installers) | ❌ | ❌ | ✅ |
| Auto-creates 0-byte `C:\Program Files` compatibility junctions (prevents broken launches) | ❌ | Manual after install | ✅ **Automatic** |
| Auto-handles cross-drive `D:\ProgramData` ↔ `C:\ProgramData` checks (e.g., G HUB) | ❌ | ❌ | ✅ **Automatic** |
| Catches silent/stubborn `C:` installers & migrates via NTFS Junction | ❌ | Manual | ✅ Built-in |
| Zero runtime dependencies (~148 KB single bilingual executable, auto EN / 中文) | ✅ | ✅ | ✅ |

---

## How It Works (5-Layer Engine)

```mermaid
flowchart LR
    A["Open InstallRedirector"] --> B["1. Temp Registry Redirect\nProgramFilesDir / WOW6432Node"]
    A --> C["2. Temp Shell KnownFolder\nUserProgramFiles API"]
    A --> D["3. Live UI Path Watcher\nWin32 + UI Automation"]
    A --> E["4. Proxy Launcher\nDrag & Drop / Context Menu"]
    B & C & D & E --> F["Software Installs to\nD:\\Software\\&lt;App&gt;"]
    F --> G["5. AutoLinkManager\n0-Byte Compat Junctions\nC:\\Program Files\\&lt;App&gt; + ProgramData"]
    G --> H["Close InstallRedirector\nAuto-Restore System Registry"]
```

1. **Temporary System Registry Redirection (Crash-Safe)**
   - Temporarily points `ProgramFilesDir`, `ProgramFilesDir (x86)`, and `ProgramW6432Dir` (both 64-bit and `WOW6432Node` 32-bit views) to your target directory (default `D:\Software`). Leaves `CommonFilesDir` untouched.
2. **Per-User Programs Redirection (`UserProgramFiles`)**
   - Uses the official Windows `SHSetKnownFolderPath` API to temporarily redirect `FOLDERID_UserProgramFiles` (`%LOCALAPPDATA%\Programs`), catching modern per-user installers cleanly without touching user app data.
3. **Real-Time Installer UI Path Rewriter (`Win32` + `UI Automation`)**
   - Monitors newly opened installer wizard windows and automatically rewrites pre-filled `C:\Program Files\...`, `C:\Program Files (x86)\...`, and `AppData\Local\Programs\...` textboxes to `D:\Software\...` (preserving the app subfolder name). Rewrites each control at most once so manual user edits are always respected, and ignores browsers/editors/terminals.
4. **Automatic 0-Byte Compatibility Junctions (`AutoLinkManager`)**
   - Watches newly installed folders in `D:\Software`, inspects PE headers (`PE32` vs `PE32+`) and exact UI-rewritten paths, and automatically creates **0-byte NTFS Directory Junctions** under `C:\Program Files` / `C:\Program Files (x86)` / `AppData\Local\Programs`.
   - Also detects matching newly created `C:\ProgramData\<App>` directories and creates a 0-byte `<TargetDrive>:\ProgramData\<App>` compatibility link so apps that derive `ProgramData` from their executable drive letter launch on the first try.
   - Includes a one-click **Repair Existing `D:\Software` App** button for apps installed previously, plus safe link removal (deletes only the junction entry, never touches actual files on `D:`).
5. **Proxy Launcher + Stubborn C-Drive Snapshot Migrator**
   - Drag & drop any `.exe` / `.msi` installer (or enable the optional Explorer right-click menu) to launch installers with injected `ProgramFiles` child environment variables and Inno Setup / NSIS engine detection.
   - Snapshots `C:\Program Files`, `C:\Program Files (x86)`, `%LOCALAPPDATA%\Programs`, `%LOCALAPPDATA%`, and `C:\ProgramData` so silent installers that ignore every OS setting can still be moved to `D:` with an NTFS Junction in one click (and reverted anytime).

---

## Safety & Auto-Recovery

- **Backup before every write**: Captures exact original registry values and value kinds to `%ProgramData%\InstallRedirector\backup_state.json` and writes a double-clickable emergency `Restore-Default-Registry.reg` file before making any change.
- **Multi-layered auto-restore**: Original settings are restored automatically when you:
  1. Click **Stop & Restore**,
  2. Close the window,
  3. Shut down / restart / log off Windows (`SessionEnding`),
  4. Hit the configurable safety countdown (default **30 minutes**), or
  5. Reopen the app after an unexpected crash or power loss.
- **Full transparency**: Live registry & KnownFolder values are displayed in the Settings tab, along with a one-click **Force Restore Windows Defaults (`C:\Program Files`)** button.

---

## Quick Start

1. Download **`InstallRedirector.exe`** from the [Latest Release](https://github.com/shuaixunw/InstallRedirector/releases/latest) *(single bilingual binary: auto-detects system language and includes a one-click `EN` / `中文` toggle)*.
2. Run `InstallRedirector.exe` and accept the UAC Administrator prompt *(required to temporarily update `HKLM` registry, rewrite elevated installer UI textboxes past UIPI, and create junctions inside `C:\Program Files`)*.
3. Redirect mode activates automatically by default (green status banner: `-> D:\Software`).
4. Run your software installer normally—or drag & drop the `.exe` / `.msi` onto the window for even stronger environment-variable injection.
5. Close `InstallRedirector.exe` when finished; your system registry restores immediately and your newly installed app is ready to launch.

---

## Build from Source & Run Tests

Zero external SDKs or NuGet packages required—compiles directly with the `.NET Framework 4.x` C# compiler (`csc.exe`) built into Windows 10/11:

```powershell
# Compile standalone InstallRedirector.exe (~148 KB)
powershell -ExecutionPolicy Bypass -File .\build.ps1

# Run the automated verification suite (8 tests including localization, live WinForms UI watcher & NTFS junction tests)
powershell -ExecutionPolicy Bypass -File .\tests\run_tests.ps1
```

---

## FAQ

**Why does it require Administrator privileges?**
Three Windows security boundaries require elevation: modifying `HKLM\...\ProgramFilesDir`, interacting with elevated installer wizard textboxes across Windows UIPI, and creating NTFS Directory Junctions inside `C:\Program Files`.

**Do compatibility junctions take up extra space on `C:`?**
No. NTFS Directory Junctions are filesystem pointers that take **0 bytes** on `C:`. All actual software files live strictly on `D:\Software`.

**What happens if I uninstall a redirected app later?**
The uninstaller removes the app from `D:\Software`. You can click **Clean Up Broken Links** in the Compatibility Links tab to clear any leftover empty 0-byte junction entries.

---

## Contributing & Compatibility Reports

Found an installer that worked great—or a stubborn one that needs special handling?
Please open a [Compatibility Report](https://github.com/shuaixunw/InstallRedirector/issues/new/choose) or submit a Pull Request! See [CONTRIBUTING.md](CONTRIBUTING.md) for guidelines.

## License

Released under the [MIT License](LICENSE).

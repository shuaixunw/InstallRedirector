<div align="center">

# InstallRedirector（安装目录重定向助手）

**一步到位解决 Windows 软件默认装在 C 盘、改装到 D 盘后又打不开的痛点：临时重定向默认安装目录 + 实时自动补建 C 盘 0 字节兼容软链接 + 退出自动恢复系统注册表。**

[![License: MIT](https://img.shields.io/badge/License-MIT-emerald.svg)](LICENSE)
[![Platform](https://img.shields.io/badge/Platform-Windows%2010%20%2F%2011%20(x64)-blue.svg)](#快速上手)
[![Dependencies](https://img.shields.io/badge/Dependencies-零依赖%20(~148%20KB)-brightgreen.svg)](#从源码编译与测试)
[![Release](https://img.shields.io/github/v/release/shuaixunw/InstallRedirector?label=直接下载%20EXE)](https://github.com/shuaixunw/InstallRedirector/releases/latest)
[![UI](https://img.shields.io/badge/UI-%E7%AE%80%E4%BD%93%E4%B8%AD%E6%96%87%20%2F%20English-purple.svg)](#快速上手)

[English](README.md) | **简体中文**

<br />

<img src="docs/screenshot.png" alt="InstallRedirector 主界面截图" width="840" />

</div>

---

## 为什么要做这个工具？

很多 Windows 软件安装时会默认装进 `C:\Program Files`、`C:\Program Files (x86)` 或 `C:\Users\<用户名>\AppData\Local\Programs`，甚至压根不提供目录选择界面。

常见的几种土办法各有明显短板：
- **永久修改注册表 `ProgramFilesDir`**：微软官方明确不支持，长期修改容易导致 Windows 更新、Microsoft Store 或系统升级异常；
- **强行改到 D 盘安装**：不少商业软件（例如 **罗技 G HUB**）会在运行时硬编码检查 `%ProgramFiles%\<软件名>` 或 `<安装盘符>:\ProgramData\<软件名>`，结果装在 D 盘后直接报错打不开；
- **事后搬家工具（如 FreeMove）**：必须先让软件写进 C 盘，装完再手动找目录搬家，每次都很麻烦。

**InstallRedirector 把“改默认安装目录”和“建兼容软链接”整合成一步：**
打开 `InstallRedirector.exe` → 照常安装软件 → 装完关掉本软件。
软件本体直接落入 `D:\Software`，C 盘自动补建 **0 字节兼容软链接**确保装完就能打开，系统原始注册表在关闭时**自动无痕恢复**。

---

## 方案对比

| 能力 | 永久修改 `ProgramFilesDir` | 事后搬家工具（如 FreeMove） | **InstallRedirector** |
| :--- | :---: | :---: | :---: |
| 安装前直接拦截 MSI / Inno / NSIS 等标准安装包落入 D 盘 | ✅ | ❌ | ✅ |
| 关闭/超时/意外断电自动恢复系统默认注册表（不影响系统更新） | ❌ | 无需 | ✅ |
| 实时监控安装向导路径输入框并自动改写为 `D:\Software` | ❌ | ❌ | ✅ |
| 自动为新装软件补建 C 盘 0 字节兼容软链接（防装在 D 盘打不开） | ❌ | 需事后手动 | ✅ **全自动** |
| 自动兼容跨盘 `D:\ProgramData` ↔ `C:\ProgramData`（如罗技 G HUB） | ❌ | ❌ | ✅ **全自动** |
| 检测强制写 C 盘的流氓/静默软件并一键无损搬家（支持还原） | ❌ | 需手动 | ✅ 内置 |
| 零第三方依赖、原生双语单文件（自动跟随系统语言 + 一键中/英切换，约 148 KB） | ✅ | ✅ | ✅ |

---

## 工作原理（五重一步到位引擎）

```mermaid
flowchart LR
    A["打开 InstallRedirector"] --> B["1. 临时系统注册表重定向\nProgramFilesDir / WOW6432Node"]
    A --> C["2. 临时用户程序目录\nUserProgramFiles 官方 API"]
    A --> D["3. 实时向导路径改写\nWin32 + UI Automation"]
    A --> E["4. 代理启动器\n拖拽安装包 / 右键菜单"]
    B & C & D & E --> F["软件自动安装到\nD:\\Software\\&lt;软件名&gt;"]
    F --> G["5. AutoLinkManager\n自动补建 0 字节兼容软链接\nC:\\Program Files\\&lt;软件名&gt; + ProgramData"]
    G --> H["关闭 InstallRedirector\n自动恢复系统原始注册表"]
```

1. **临时系统注册表重定向（先备份后修改）**
   - 临时将 64 位与 32 位 (`WOW6432Node`) 视图的 `ProgramFilesDir`、`ProgramFilesDir (x86)`、`ProgramW6432Dir` 指向目标目录（默认 `D:\Software`），绝不触碰 `CommonFilesDir`。
2. **用户级程序目录重定向（`UserProgramFiles`）**
   - 调用 Windows 官方 `SHSetKnownFolderPath` API 临时重定向 `FOLDERID_UserProgramFiles`（原 `%LOCALAPPDATA%\Programs`），干净拦截现代用户级安装程序。
3. **安装向导路径输入框实时自动改写（Win32 + UI Automation）**
   - 监控新弹出的安装向导窗口，将预填为 `C:\Program Files\...`、`C:\Program Files (x86)\...`、`AppData\Local\Programs\...` 的路径框自动改为 `D:\Software\...`（保留原软件子目录名）。每个输入框只自动改写一次，尊重用户后续手动修改，并严格排除浏览器、编辑器、终端等日常窗口。
4. **自动补建 0 字节兼容软链接（`AutoLinkManager`）**
   - 实时监控目标目录中新安装的软件，自动解析 `.exe` 的 PE 头判断 64/32 位，并结合界面改写记录的原路径，在 `C:\Program Files` / `C:\Program Files (x86)` / `AppData\Local\Programs` 自动创建 **0 字节 NTFS 软链接（Junction）**。
   - 同步检测本次安装期间在 `C:\ProgramData` 生成的同名数据目录，并在目标盘建立 `D:\ProgramData\<目录名>` 映射软链接，直接解决类似罗技 G HUB 的跨盘自检报错。
   - 支持在「兼容软链接 (防打不开)」标签页为**之前已装在 D 盘的旧软件一键补建软链接**、一键清理已卸载软件的失效链接、安全删除软链接（仅删链接本身，绝不删 D 盘软件文件）。
5. **代理启动器 + 顽固软件 C 盘搬家**
   - 支持直接把 `.exe` / `.msi` 安装包拖入窗口（或启用右键菜单），启动时注入 `ProgramFiles=D:\Software` 子进程环境变量，并识别 Inno Setup (`/DIR`) / NSIS (`/D`)。
   - 若遇到完全无视系统设置、强制静默写进 C 盘（含 `C:\ProgramData`）的顽固软件，装完后可一键扫描并无损迁移到 D 盘建软链接，且随时可还原。

---

## 安全与自动恢复机制

- **写前完整备份**：每次修改前都会把原始注册表键值及类型原子写入 `%ProgramData%\InstallRedirector\backup_state.json`，并同步导出可随时双击还原的 `Restore-Default-Registry.reg`。
- **五重自动恢复触发**：点击「停止并恢复」、关闭主窗口、Windows 关机/注销、达到安全倒计时（默认 **30 分钟**，可调），或遇到断电/崩溃后下次启动，均会自动恢复系统原始设置。
- **完全透明可查**：「设置与安全恢复」页实时展示当前注册表与 KnownFolder 状态，并提供一键「强制恢复 Windows 默认 (`C:\Program Files`)」。

---

## 快速上手

1. 前往 [Releases 页面](https://github.com/shuaixunw/InstallRedirector/releases/latest) 下载最新的 **`InstallRedirector.exe`**（仅约 148 KB，内置中英双语自动识别，顶部支持一键 `EN / 中文` 切换）。
2. 双击运行并点击 UAC 管理员授权。
3. 软件打开后默认自动开启重定向与自动软链接（顶部显示绿色状态栏 `-> D:\Software`）。
4. 像平时一样双击运行安装包（或把 `.exe`/`.msi` 拖入窗口代理启动）。
5. 装完后直接**关闭本窗口**：系统注册表立即还原，新软件已稳妥装在 D 盘并自带兼容软链接，可直接打开使用。

---

## 从源码编译与测试

无需安装 Visual Studio 或 .NET SDK，直接使用 Windows 10/11 自带的 `.NET Framework 4.x` (`csc.exe`) 编译：

```powershell
# 编译单文件 InstallRedirector.exe
powershell -ExecutionPolicy Bypass -File .\build.ps1

# 运行全部 8 项自动化验证测试（含双语切换、真实 WinForms 模拟向导改写、自动兼容软链接与 NTFS Junction 迁移测试）
powershell -ExecutionPolicy Bypass -File .\tests\run_tests.ps1
```

---

## 常见问题

**为什么必须以管理员权限运行？**
因为涉及三项受 Windows 保护的系统操作：临时修改 `HKLM` 注册表、跨 UIPI 改写以管理员身份运行的安装向导路径框，以及在 `C:\Program Files` 下创建 0 字节兼容软链接。

**在 C 盘建兼容软链接会占用 C 盘空间吗？**
不会。NTFS 目录联接（Junction）只是文件系统指针，在 C 盘仅占 **0 字节**，软件本体文件全部实实在在存放在 `D:\Software`。

**以后卸载软件怎么办？**
正常从控制面板/设置里卸载即可；卸载后可在「兼容软链接」标签页点一下「清理失效软链接」，一键清空已卸载软件留下的空链接。

---

## 反馈与贡献

欢迎提交 [软件兼容性反馈](https://github.com/shuaixunw/InstallRedirector/issues/new/choose)（分享哪些软件一次成功、哪些顽固安装包需要专门适配），也欢迎直接提交 PR！详见 [CONTRIBUTING.md](CONTRIBUTING.md)。

## 开源协议

基于 [MIT License](LICENSE) 开源。

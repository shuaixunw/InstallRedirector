using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

namespace InstallRedirector
{
    public class MainForm : Form
    {
        private readonly AppConfig _config;
        private readonly RegistryRedirector _registry;
        private readonly InstallerUiWatcher _watcher;
        private readonly CDriveMonitor _cMonitor;
        private readonly AutoLinkManager _autoLinker;
        private readonly string _initialLaunchFile;

        private float _dpiScale = 1.0f;
        private bool _redirectActive;
        private DateTime _activatedAt;
        private bool _forceExiting;
        private bool _isBindingConfig;
        private int _rewriteCount;
        private int _compatLinkCount;

        // Top hero banner
        private TableLayoutPanel _heroPanel;
        private Panel _statusDot;
        private Label _lblStatusTitle;
        private Label _lblStatusSub;
        private Button _btnToggle;
        private Button _btnMinimizeTray;
        private Button _btnLangSwitch;

        // Target path bar
        private Label _lblTarget;
        private TextBox _txtTargetDir;
        private Button _btnBrowseTarget;
        private Button _btnOpenTarget;

        // Tabs
        private TabControl _tabs;
        private TabPage _tabIntercept;
        private TabPage _tabCompat;
        private TabPage _tabMigration;
        private TabPage _tabSettings;

        // Tab 1: Intercept & Proxy Launch
        private Panel _dropPanel;
        private Label _lblDropTitle;
        private Label _lblDropSub;
        private Button _btnPickInstaller;
        private CheckBox _chkForceDirFlag;
        private TextBox _txtCustomSubFolder;
        private Label _lblHintSub;
        private Label _lblDetectedKind;
        private GroupBox _grpEngines;
        private CheckBox _chkRegRedirect;
        private CheckBox _chkUserPfRedirect;
        private CheckBox _chkUiWatcher;
        private CheckBox _chkAutoCompatLinks;
        private CheckBox _chkAutoProgramData;
        private CheckBox _chkCDriveMon;
        private Label _lblLogTitle;
        private Button _btnClearLog;
        private RichTextBox _logBox;

        // Tab 2: Compatibility Links (0-byte auto symlinks)
        private Label _lblCompatInfo;
        private Label _lblCompatListTitle;
        private ListView _lvCompatLinks;
        private Button _btnAddCompatForExisting;
        private Button _btnScanCompatNow;
        private Button _btnCleanupBrokenLinks;
        private Button _btnRemoveCompatLink;

        // Tab 3: C-Drive Monitor & Junction Migration
        private Label _lblMigInfo;
        private Label _lblNewFoldersTitle;
        private Label _lblMigrationsTitle;
        private ListView _lvNewFolders;
        private ListView _lvMigrations;
        private Button _btnScanCDrive;
        private Button _btnMigrateSelected;
        private Button _btnManualMigrate;
        private Button _btnRevertSelected;

        // Tab 4: Settings & Recovery
        private GroupBox _grpSettings;
        private GroupBox _grpRecovery;
        private CheckBox _chkAutoStart;
        private CheckBox _chkSeparateX86;
        private Label _lblTimeout;
        private ComboBox _cmbTimeout;
        private Label _lblLanguage;
        private ComboBox _cmbLanguage;
        private Button _btnContextMenu;
        private Button _btnRestoreBackup;
        private Button _btnForceDefault;
        private Button _btnOpenRegDir;
        private Label _lblLiveRegTitle;
        private Button _btnRefreshReg;
        private ListView _lvLiveReg;

        // Tray & timers
        private NotifyIcon _trayIcon;
        private ContextMenuStrip _trayMenu;
        private ToolStripMenuItem _trayShowItem;
        private ToolStripMenuItem _trayToggleItem;
        private ToolStripMenuItem _trayExitItem;
        private Timer _countdownTimer;
        private Icon _iconOn;
        private Icon _iconOff;

        private readonly Color _colGreen = Color.FromArgb(16, 152, 94);
        private readonly Color _colGreenBg = Color.FromArgb(236, 253, 245);
        private readonly Color _colSlate = Color.FromArgb(71, 85, 105);
        private readonly Color _colSlateBg = Color.FromArgb(241, 245, 249);
        private readonly Color _colBlue = Color.FromArgb(37, 99, 235);
        private readonly Color _colRed = Color.FromArgb(220, 38, 38);
        private readonly Color _colBg = Color.FromArgb(246, 248, 251);
        private readonly Color _colBorder = Color.FromArgb(203, 213, 225);

        public MainForm(string initialLaunchFile = null)
        {
            _initialLaunchFile = initialLaunchFile;
            _dpiScale = DetectDpiScale();
            _config = AppConfig.Load();
            L.SetLanguage(_config.Language);

            _registry = new RegistryRedirector();
            _watcher = new InstallerUiWatcher(500);
            _cMonitor = new CDriveMonitor();
            _autoLinker = new AutoLinkManager();

            _registry.OnLog += AppendLog;
            _watcher.OnLog += AppendLog;
            _watcher.OnRewritten += HandleUiRewritten;
            _cMonitor.OnLog += AppendLog;
            _autoLinker.OnLog += AppendLog;
            _autoLinker.OnLinkCreated += HandleCompatLinkCreated;

            _iconOn = CreateStatusIcon(_colGreen);
            _iconOff = CreateStatusIcon(_colSlate);

            InitializeUi();
            InitializeTray();
            BindConfigToControls();
            ApplyLanguageToUi();

            SystemEvents.SessionEnding += OnSystemSessionEnding;
        }

        private static float DetectDpiScale()
        {
            try
            {
                using (Graphics g = Graphics.FromHwnd(IntPtr.Zero))
                {
                    if (g.DpiX > 0) return Math.Max(1.0f, g.DpiX / 96.0f);
                }
            }
            catch { }
            return 1.0f;
        }

        private int S(int px)
        {
            return (int)Math.Round(px * _dpiScale);
        }

        private string UiFontFamily()
        {
            return L.IsChinese ? "Microsoft YaHei UI" : "Segoe UI";
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            NativeMethods.AllowElevatedDragDrop(this.Handle);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == NativeMethods.WM_DROPFILES)
            {
                HandleWmDropFiles(m.WParam);
                return;
            }
            base.WndProc(ref m);
        }

        private void HandleWmDropFiles(IntPtr hDrop)
        {
            try
            {
                uint count = NativeMethods.DragQueryFile(hDrop, 0xFFFFFFFF, null, 0);
                var files = new List<string>();
                for (uint i = 0; i < count; i++)
                {
                    uint len = NativeMethods.DragQueryFile(hDrop, i, null, 0);
                    if (len > 0)
                    {
                        var sb = new StringBuilder((int)len + 2);
                        NativeMethods.DragQueryFile(hDrop, i, sb, (uint)sb.Capacity);
                        files.Add(sb.ToString());
                    }
                }
                if (files.Count > 0)
                {
                    HandleInstallerFileInput(files[0], autoLaunch: true);
                }
            }
            finally
            {
                NativeMethods.DragFinish(hDrop);
            }
        }

        private void InitializeUi()
        {
            SuspendLayout();

            AutoScaleMode = AutoScaleMode.None;
            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            int targetW = Math.Min(S(980), (int)(wa.Width * 0.92));
            int targetH = Math.Min(S(740), (int)(wa.Height * 0.90));
            int minW = Math.Min(S(820), (int)(wa.Width * 0.85));
            int minH = Math.Min(S(600), (int)(wa.Height * 0.82));
            Size = new Size(targetW, targetH);
            MinimumSize = new Size(minW, minH);
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = _colBg;
            Font = new Font(UiFontFamily(), 9F, FontStyle.Regular);
            Icon = _iconOff;

            // --- 1. Hero Status Banner (5 cols: Dot, Status, Toggle, Tray, Lang) ---
            _heroPanel = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 5,
                RowCount = 1,
                BackColor = _colSlateBg,
                Padding = new Padding(S(16), S(12), S(16), S(12)),
                Margin = new Padding(0)
            };
            _heroPanel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            _heroPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            _heroPanel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            _heroPanel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            _heroPanel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            _heroPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            _heroPanel.Paint += (s, e) =>
            {
                using (var pen = new Pen(Color.FromArgb(220, 226, 234), 1))
                {
                    e.Graphics.DrawLine(pen, 0, _heroPanel.Height - 1, _heroPanel.Width, _heroPanel.Height - 1);
                }
            };

            _statusDot = new Panel
            {
                Size = new Size(S(14), S(14)),
                Anchor = AnchorStyles.Left,
                Margin = new Padding(0, S(6), S(10), 0),
                BackColor = Color.Transparent
            };
            _statusDot.Paint += (s, e) =>
            {
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                using (var brush = new SolidBrush(_redirectActive ? _colGreen : _colSlate))
                {
                    e.Graphics.FillEllipse(brush, 1, 1, _statusDot.Width - 3, _statusDot.Height - 3);
                }
            };

            var heroTextStack = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 1,
                RowCount = 2,
                BackColor = Color.Transparent,
                Margin = new Padding(0, 0, S(12), 0)
            };
            heroTextStack.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            heroTextStack.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            heroTextStack.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            _lblStatusTitle = new Label
            {
                AutoSize = true,
                Dock = DockStyle.Fill,
                UseMnemonic = false,
                Font = new Font(UiFontFamily(), 12F, FontStyle.Bold),
                ForeColor = _colSlate,
                Margin = new Padding(0, 0, 0, S(3))
            };

            _lblStatusSub = new Label
            {
                AutoSize = true,
                Dock = DockStyle.Fill,
                UseMnemonic = false,
                Font = new Font(UiFontFamily(), 8.8F),
                ForeColor = Color.FromArgb(90, 102, 120),
                Margin = new Padding(0)
            };
            heroTextStack.Controls.Add(_lblStatusTitle, 0, 0);
            heroTextStack.Controls.Add(_lblStatusSub, 0, 1);

            _btnToggle = MakeResponsiveButton("", _colGreen, Color.White, true, S(38), S(16));
            _btnToggle.Anchor = AnchorStyles.Right;
            _btnToggle.Margin = new Padding(S(6), 0, S(8), 0);
            _btnToggle.Click += (s, e) => ToggleRedirect();

            _btnMinimizeTray = MakeResponsiveButton("", Color.White, Color.FromArgb(60, 72, 88), false, S(38), S(12), _colBorder);
            _btnMinimizeTray.Anchor = AnchorStyles.Right;
            _btnMinimizeTray.Margin = new Padding(0, 0, S(8), 0);
            _btnMinimizeTray.Click += (s, e) => MinimizeToTray();

            _btnLangSwitch = MakeResponsiveButton("EN", Color.White, _colBlue, true, S(38), S(10), _colBorder);
            _btnLangSwitch.Anchor = AnchorStyles.Right;
            _btnLangSwitch.Margin = new Padding(0);
            _btnLangSwitch.Click += (s, e) => QuickToggleLanguage();

            _heroPanel.Controls.Add(_statusDot, 0, 0);
            _heroPanel.Controls.Add(heroTextStack, 1, 0);
            _heroPanel.Controls.Add(_btnToggle, 2, 0);
            _heroPanel.Controls.Add(_btnMinimizeTray, 3, 0);
            _heroPanel.Controls.Add(_btnLangSwitch, 4, 0);

            // --- 2. Target Directory Bar ---
            var targetBar = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 4,
                RowCount = 1,
                BackColor = Color.White,
                Padding = new Padding(S(16), S(9), S(16), S(9)),
                Margin = new Padding(0)
            };
            targetBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            targetBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            targetBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            targetBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            targetBar.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            targetBar.Paint += (s, e) =>
            {
                using (var pen = new Pen(Color.FromArgb(226, 232, 240), 1))
                {
                    e.Graphics.DrawLine(pen, 0, targetBar.Height - 1, targetBar.Width, targetBar.Height - 1);
                }
            };

            _lblTarget = new Label
            {
                AutoSize = true,
                Anchor = AnchorStyles.Left,
                Font = new Font(UiFontFamily(), 9.2F, FontStyle.Bold),
                ForeColor = Color.FromArgb(30, 41, 59),
                Margin = new Padding(0, 0, S(8), 0)
            };

            _txtTargetDir = new TextBox
            {
                Dock = DockStyle.Fill,
                Anchor = AnchorStyles.Left | AnchorStyles.Right,
                Font = new Font("Consolas", 10F),
                Margin = new Padding(0, S(2), S(10), S(2))
            };
            _txtTargetDir.Leave += (s, e) => ApplyTargetDirChange();

            _btnBrowseTarget = MakeResponsiveButton("", Color.FromArgb(248, 250, 252), Color.FromArgb(30, 41, 59), false, S(28), S(12), _colBorder);
            _btnBrowseTarget.Margin = new Padding(0, 0, S(8), 0);
            _btnBrowseTarget.Click += OnBrowseTargetClick;

            _btnOpenTarget = MakeResponsiveButton("", Color.FromArgb(248, 250, 252), Color.FromArgb(30, 41, 59), false, S(28), S(12), _colBorder);
            _btnOpenTarget.Margin = new Padding(0);
            _btnOpenTarget.Click += (s, e) => OpenTargetDirectory();

            targetBar.Controls.Add(_lblTarget, 0, 0);
            targetBar.Controls.Add(_txtTargetDir, 1, 0);
            targetBar.Controls.Add(_btnBrowseTarget, 2, 0);
            targetBar.Controls.Add(_btnOpenTarget, 3, 0);

            // --- 3. TabControl ---
            _tabs = new TabControl
            {
                Dock = DockStyle.Fill,
                Padding = new Point(S(12), S(6)),
                Font = new Font(UiFontFamily(), 9F)
            };

            _tabIntercept = BuildInterceptTab();
            _tabCompat = BuildCompatLinksTab();
            _tabMigration = BuildMigrationTab();
            _tabSettings = BuildSettingsTab();

            _tabs.TabPages.Add(_tabIntercept);
            _tabs.TabPages.Add(_tabCompat);
            _tabs.TabPages.Add(_tabMigration);
            _tabs.TabPages.Add(_tabSettings);

            var bodyPanel = new Panel
            {
                Dock = DockStyle.Fill,
                Padding = new Padding(S(12), S(10), S(12), S(12)),
                BackColor = _colBg
            };
            bodyPanel.Controls.Add(_tabs);

            Controls.Add(bodyPanel);
            Controls.Add(targetBar);
            Controls.Add(_heroPanel);

            _countdownTimer = new Timer { Interval = 1000 };
            _countdownTimer.Tick += OnCountdownTick;

            Load += OnMainFormLoad;
            FormClosing += OnMainFormClosing;

            ResumeLayout(true);
        }

        private TabPage BuildInterceptTab()
        {
            var tab = new TabPage
            {
                BackColor = Color.White,
                Padding = new Padding(S(12))
            };

            // 1. Drag & Drop Zone Card
            _dropPanel = new Panel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                BackColor = Color.FromArgb(248, 250, 255),
                Padding = new Padding(S(14), S(10), S(14), S(10)),
                Cursor = Cursors.Hand
            };
            _dropPanel.Paint += (s, e) =>
            {
                using (var pen = new Pen(Color.FromArgb(147, 197, 253), 1.5f))
                {
                    pen.DashStyle = DashStyle.Dash;
                    e.Graphics.DrawRectangle(pen, 1, 1, _dropPanel.Width - 3, _dropPanel.Height - 3);
                }
            };
            _dropPanel.Click += (s, e) => PickAndLaunchInstaller();

            var dropGrid = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 2,
                RowCount = 1,
                BackColor = Color.Transparent,
                Margin = new Padding(0)
            };
            dropGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            dropGrid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            dropGrid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            dropGrid.Click += (s, e) => PickAndLaunchInstaller();

            var dropTexts = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 1,
                RowCount = 3,
                BackColor = Color.Transparent,
                Margin = new Padding(0, 0, S(12), 0)
            };
            dropTexts.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            dropTexts.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            dropTexts.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            dropTexts.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            _lblDropTitle = new Label
            {
                AutoSize = true,
                Dock = DockStyle.Fill,
                UseMnemonic = false,
                Font = new Font(UiFontFamily(), 9.2F, FontStyle.Bold),
                ForeColor = Color.FromArgb(30, 64, 175),
                Margin = new Padding(0, 0, 0, S(4))
            };
            _lblDropTitle.Click += (s, e) => PickAndLaunchInstaller();

            _lblDropSub = new Label
            {
                AutoSize = true,
                Dock = DockStyle.Fill,
                UseMnemonic = false,
                ForeColor = Color.FromArgb(71, 85, 105),
                Font = new Font(UiFontFamily(), 8.5F),
                Margin = new Padding(0, 0, 0, S(4))
            };
            _lblDropSub.Click += (s, e) => PickAndLaunchInstaller();

            _lblDetectedKind = new Label
            {
                AutoSize = true,
                Dock = DockStyle.Fill,
                UseMnemonic = false,
                ForeColor = Color.FromArgb(100, 116, 139),
                Font = new Font(UiFontFamily(), 8.3F),
                Margin = new Padding(0)
            };
            _lblDetectedKind.Click += (s, e) => PickAndLaunchInstaller();

            dropTexts.Controls.Add(_lblDropTitle, 0, 0);
            dropTexts.Controls.Add(_lblDropSub, 0, 1);
            dropTexts.Controls.Add(_lblDetectedKind, 0, 2);

            _btnPickInstaller = MakeResponsiveButton("", _colBlue, Color.White, true, S(36), S(14));
            _btnPickInstaller.Anchor = AnchorStyles.Right;
            _btnPickInstaller.Click += (s, e) => PickAndLaunchInstaller();

            dropGrid.Controls.Add(dropTexts, 0, 0);
            dropGrid.Controls.Add(_btnPickInstaller, 1, 0);
            _dropPanel.Controls.Add(dropGrid);

            // 2. Proxy extra option row
            var proxyOptPanel = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 3,
                RowCount = 1,
                Padding = new Padding(0, S(8), 0, S(6)),
                Margin = new Padding(0)
            };
            proxyOptPanel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            proxyOptPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            proxyOptPanel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            proxyOptPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            _chkForceDirFlag = new CheckBox
            {
                AutoSize = true,
                Anchor = AnchorStyles.Left,
                ForeColor = Color.FromArgb(51, 65, 85),
                Margin = new Padding(0, S(2), S(8), S(2))
            };
            _txtCustomSubFolder = new TextBox
            {
                Dock = DockStyle.Fill,
                Anchor = AnchorStyles.Left | AnchorStyles.Right,
                MinimumSize = new Size(S(110), 0),
                Text = "",
                Enabled = false,
                Margin = new Padding(0, S(1), S(8), S(1))
            };
            _chkForceDirFlag.CheckedChanged += (s, e) => _txtCustomSubFolder.Enabled = _chkForceDirFlag.Checked;

            _lblHintSub = new Label
            {
                AutoSize = true,
                Anchor = AnchorStyles.Left,
                ForeColor = Color.Gray,
                Font = new Font(UiFontFamily(), 8.2F),
                Margin = new Padding(0, S(2), 0, S(2))
            };
            proxyOptPanel.Controls.Add(_chkForceDirFlag, 0, 0);
            proxyOptPanel.Controls.Add(_txtCustomSubFolder, 1, 0);
            proxyOptPanel.Controls.Add(_lblHintSub, 2, 0);

            // 3. 6-Engine Checkboxes
            _grpEngines = new GroupBox
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ForeColor = Color.FromArgb(30, 41, 59),
                Padding = new Padding(S(10), S(6), S(10), S(8))
            };

            var engineGrid = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 2,
                RowCount = 3,
                Margin = new Padding(0)
            };
            engineGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50F));
            engineGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50F));
            engineGrid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            engineGrid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            engineGrid.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            _chkRegRedirect = MakeEngineCheckBox();
            _chkUserPfRedirect = MakeEngineCheckBox();
            _chkUiWatcher = MakeEngineCheckBox();
            _chkAutoCompatLinks = MakeEngineCheckBox();
            _chkAutoCompatLinks.ForeColor = Color.FromArgb(6, 95, 70);
            _chkAutoCompatLinks.Font = new Font(UiFontFamily(), 8.8F, FontStyle.Bold);
            _chkAutoProgramData = MakeEngineCheckBox();
            _chkAutoProgramData.ForeColor = Color.FromArgb(6, 95, 70);
            _chkCDriveMon = MakeEngineCheckBox();

            EventHandler saveEngineCheck = (s, e) =>
            {
                if (_isBindingConfig) return;
                _config.EnableRegistryRedirect = _chkRegRedirect.Checked;
                _config.EnableUserProgramFilesRedirect = _chkUserPfRedirect.Checked;
                _config.EnableUiPathWatcher = _chkUiWatcher.Checked;
                _config.AutoCreateCompatLinks = _chkAutoCompatLinks.Checked;
                _config.AutoLinkProgramData = _chkAutoProgramData.Checked;
                _config.EnableCDriveMonitor = _chkCDriveMon.Checked;
                _config.Save();
            };
            _chkRegRedirect.CheckedChanged += saveEngineCheck;
            _chkUserPfRedirect.CheckedChanged += saveEngineCheck;
            _chkUiWatcher.CheckedChanged += saveEngineCheck;
            _chkAutoCompatLinks.CheckedChanged += saveEngineCheck;
            _chkAutoProgramData.CheckedChanged += saveEngineCheck;
            _chkCDriveMon.CheckedChanged += saveEngineCheck;

            engineGrid.Controls.Add(_chkRegRedirect, 0, 0);
            engineGrid.Controls.Add(_chkUserPfRedirect, 1, 0);
            engineGrid.Controls.Add(_chkUiWatcher, 0, 1);
            engineGrid.Controls.Add(_chkAutoCompatLinks, 1, 1);
            engineGrid.Controls.Add(_chkAutoProgramData, 0, 2);
            engineGrid.Controls.Add(_chkCDriveMon, 1, 2);
            _grpEngines.Controls.Add(engineGrid);

            // 4. Log Header
            var logHeader = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 2,
                RowCount = 1,
                Padding = new Padding(0, S(8), 0, S(4)),
                Margin = new Padding(0)
            };
            logHeader.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            logHeader.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            logHeader.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            _lblLogTitle = new Label
            {
                AutoSize = true,
                Anchor = AnchorStyles.Left,
                Font = new Font(UiFontFamily(), 9F, FontStyle.Bold),
                ForeColor = Color.FromArgb(51, 65, 85),
                Margin = new Padding(0)
            };
            _btnClearLog = MakeResponsiveButton("", Color.FromArgb(248, 250, 252), Color.FromArgb(51, 65, 85), false, S(24), S(10), _colBorder);
            _btnClearLog.Font = new Font(UiFontFamily(), 8.2F);
            _btnClearLog.Click += (s, e) => _logBox.Clear();
            logHeader.Controls.Add(_lblLogTitle, 0, 0);
            logHeader.Controls.Add(_btnClearLog, 1, 0);

            _logBox = new RichTextBox
            {
                Dock = DockStyle.Fill,
                ReadOnly = true,
                BackColor = Color.FromArgb(15, 23, 42),
                ForeColor = Color.FromArgb(226, 232, 240),
                Font = new Font("Consolas", 9.2F),
                BorderStyle = BorderStyle.FixedSingle
            };

            tab.Controls.Add(_logBox);
            tab.Controls.Add(logHeader);
            tab.Controls.Add(_grpEngines);
            tab.Controls.Add(proxyOptPanel);
            tab.Controls.Add(_dropPanel);
            return tab;
        }

        private TabPage BuildCompatLinksTab()
        {
            var tab = new TabPage
            {
                BackColor = Color.White,
                Padding = new Padding(S(12))
            };

            _lblCompatInfo = MakeWrapInfoLabel();

            var actionBar = new FlowLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                WrapContents = true,
                Padding = new Padding(0, S(6), 0, S(6))
            };

            _btnAddCompatForExisting = MakeResponsiveButton("", _colGreen, Color.White, true, S(32), S(12));
            _btnAddCompatForExisting.Margin = new Padding(0, 0, S(8), S(6));
            _btnAddCompatForExisting.Click += (s, e) => ManualCreateCompatLinkForExistingApp();

            _btnScanCompatNow = MakeResponsiveButton("", _colBlue, Color.White, false, S(32), S(12));
            _btnScanCompatNow.Margin = new Padding(0, 0, S(8), S(6));
            _btnScanCompatNow.Click += (s, e) =>
            {
                if (!_redirectActive)
                {
                    MessageBox.Show(
                        L.T("当前未开启重定向监控。若要给之前已装好的软件补建软链接，请点左侧绿色按钮。",
                            "Redirection is not currently active. To add compatibility junctions for an existing app, click the green button on the left."),
                        L.T("提示", "Notice"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
                int n = _autoLinker.ScanAndCreateLinks(ignoreDebounce: true);
                RefreshCompatLinksList();
                AppendLog(n > 0
                    ? L.F("[自动软链接] 手动触发补齐完成，本次新建 {0} 个兼容软链接。", "[AutoLink] Manual sync finished: created {0} compatibility junction(s).", n)
                    : L.T("[自动软链接] 已检查完毕：当前没有待补建的新增目录。", "[AutoLink] Scan complete: no pending new folders found."));
            };

            _btnCleanupBrokenLinks = MakeResponsiveButton("", Color.FromArgb(248, 250, 252), Color.FromArgb(30, 41, 59), false, S(32), S(12), _colBorder);
            _btnCleanupBrokenLinks.Margin = new Padding(0, 0, S(8), S(6));
            _btnCleanupBrokenLinks.Click += (s, e) =>
            {
                int cleaned = _autoLinker.CleanupBrokenLinks();
                RefreshCompatLinksList();
                MessageBox.Show(
                    cleaned > 0
                        ? L.F("已清理 {0} 条目标已卸载/失效的软链接。", "Cleaned up {0} broken/uninstalled junction(s).", cleaned)
                        : L.T("所有兼容软链接均处于正常状态。", "All compatibility junctions are healthy."),
                    L.T("清理完成", "Cleanup Complete"), MessageBoxButtons.OK, MessageBoxIcon.Information);
            };

            _btnRemoveCompatLink = MakeResponsiveButton("", Color.FromArgb(254, 242, 242), _colRed, false, S(32), S(12), Color.FromArgb(252, 165, 165));
            _btnRemoveCompatLink.Margin = new Padding(0, 0, 0, S(6));
            _btnRemoveCompatLink.Click += (s, e) => RemoveSelectedCompatLink();

            actionBar.Controls.AddRange(new Control[] { _btnAddCompatForExisting, _btnScanCompatNow, _btnCleanupBrokenLinks, _btnRemoveCompatLink });

            _lblCompatListTitle = new Label
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                Padding = new Padding(0, S(4), 0, S(6)),
                Font = new Font(UiFontFamily(), 8.8F, FontStyle.Bold),
                ForeColor = Color.FromArgb(30, 41, 59)
            };

            _lvCompatLinks = new ListView
            {
                Dock = DockStyle.Fill,
                View = View.Details,
                FullRowSelect = true,
                GridLines = true,
                MultiSelect = false
            };
            _lvCompatLinks.Columns.Add("", S(280));
            _lvCompatLinks.Columns.Add("", S(250));
            _lvCompatLinks.Columns.Add("", S(120));
            _lvCompatLinks.Columns.Add("", S(85));
            _lvCompatLinks.Columns.Add("", S(145));

            tab.Controls.Add(_lvCompatLinks);
            tab.Controls.Add(_lblCompatListTitle);
            tab.Controls.Add(actionBar);
            tab.Controls.Add(_lblCompatInfo);
            return tab;
        }

        private TabPage BuildMigrationTab()
        {
            var tab = new TabPage
            {
                BackColor = Color.White,
                Padding = new Padding(S(12))
            };

            _lblMigInfo = MakeWrapInfoLabel();

            var actionBar = new FlowLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                WrapContents = true,
                Padding = new Padding(0, S(6), 0, S(6))
            };

            _btnScanCDrive = MakeResponsiveButton("", _colBlue, Color.White, false, S(32), S(12));
            _btnScanCDrive.Margin = new Padding(0, 0, S(8), S(6));
            _btnScanCDrive.Click += (s, e) => ScanNewCDriveFolders();

            _btnMigrateSelected = MakeResponsiveButton("", _colGreen, Color.White, true, S(32), S(12));
            _btnMigrateSelected.Margin = new Padding(0, 0, S(8), S(6));
            _btnMigrateSelected.Click += (s, e) => MigrateSelectedNewFolder();

            _btnManualMigrate = MakeResponsiveButton("", Color.FromArgb(248, 250, 252), Color.FromArgb(30, 41, 59), false, S(32), S(12), _colBorder);
            _btnManualMigrate.Margin = new Padding(0, 0, 0, S(6));
            _btnManualMigrate.Click += (s, e) => ManualMigrateFolder();

            actionBar.Controls.AddRange(new Control[] { _btnScanCDrive, _btnMigrateSelected, _btnManualMigrate });

            var split = new SplitContainer
            {
                Dock = DockStyle.Fill,
                Orientation = Orientation.Horizontal,
                SplitterDistance = S(180)
            };

            _lblNewFoldersTitle = new Label
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                Padding = new Padding(0, S(2), 0, S(5)),
                Font = new Font(UiFontFamily(), 8.8F, FontStyle.Bold),
                ForeColor = Color.FromArgb(30, 41, 59)
            };
            _lvNewFolders = new ListView
            {
                Dock = DockStyle.Fill,
                View = View.Details,
                FullRowSelect = true,
                GridLines = true,
                MultiSelect = false
            };
            _lvNewFolders.Columns.Add("", S(170));
            _lvNewFolders.Columns.Add("", S(400));
            _lvNewFolders.Columns.Add("", S(105));
            _lvNewFolders.Columns.Add("", S(115));
            split.Panel1.Controls.Add(_lvNewFolders);
            split.Panel1.Controls.Add(_lblNewFoldersTitle);

            var bottomHeader = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 2,
                RowCount = 1,
                Padding = new Padding(0, S(6), 0, S(4))
            };
            bottomHeader.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            bottomHeader.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            bottomHeader.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            _lblMigrationsTitle = new Label
            {
                AutoSize = true,
                Anchor = AnchorStyles.Left,
                Font = new Font(UiFontFamily(), 8.8F, FontStyle.Bold),
                ForeColor = Color.FromArgb(30, 41, 59),
                Margin = new Padding(0)
            };
            _btnRevertSelected = MakeResponsiveButton("", Color.FromArgb(254, 242, 242), _colRed, false, S(26), S(10), Color.FromArgb(252, 165, 165));
            _btnRevertSelected.Font = new Font(UiFontFamily(), 8.4F);
            _btnRevertSelected.Click += (s, e) => RevertSelectedMigration();
            bottomHeader.Controls.Add(_lblMigrationsTitle, 0, 0);
            bottomHeader.Controls.Add(_btnRevertSelected, 1, 0);

            _lvMigrations = new ListView
            {
                Dock = DockStyle.Fill,
                View = View.Details,
                FullRowSelect = true,
                GridLines = true,
                MultiSelect = false
            };
            _lvMigrations.Columns.Add("", S(330));
            _lvMigrations.Columns.Add("", S(310));
            _lvMigrations.Columns.Add("", S(155));

            split.Panel2.Controls.Add(_lvMigrations);
            split.Panel2.Controls.Add(bottomHeader);

            tab.Controls.Add(split);
            tab.Controls.Add(actionBar);
            tab.Controls.Add(_lblMigInfo);
            return tab;
        }

        private TabPage BuildSettingsTab()
        {
            var tab = new TabPage
            {
                BackColor = Color.White,
                Padding = new Padding(S(12))
            };

            _grpSettings = new GroupBox
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Padding = new Padding(S(12), S(6), S(12), S(10))
            };

            var setGrid = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 1,
                RowCount = 4,
                Margin = new Padding(0)
            };
            setGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            setGrid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            setGrid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            setGrid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            setGrid.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            _chkAutoStart = new CheckBox
            {
                AutoSize = true,
                Margin = new Padding(0, S(4), 0, S(4))
            };
            _chkSeparateX86 = new CheckBox
            {
                AutoSize = true,
                Margin = new Padding(0, S(2), 0, S(6))
            };

            var rowTimeout = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                WrapContents = true,
                Margin = new Padding(0, 0, 0, S(4))
            };

            _lblTimeout = new Label
            {
                AutoSize = true,
                Margin = new Padding(0, S(6), S(6), S(4))
            };

            _cmbTimeout = new ComboBox
            {
                Width = S(220),
                DropDownStyle = ComboBoxStyle.DropDownList,
                Margin = new Padding(0, S(3), S(14), S(4))
            };

            _lblLanguage = new Label
            {
                AutoSize = true,
                Margin = new Padding(0, S(6), S(6), S(4))
            };

            _cmbLanguage = new ComboBox
            {
                Width = S(165),
                DropDownStyle = ComboBoxStyle.DropDownList,
                Margin = new Padding(0, S(3), 0, S(4))
            };

            var rowMenu = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                WrapContents = true,
                Margin = new Padding(0)
            };

            _btnContextMenu = MakeResponsiveButton("", Color.FromArgb(248, 250, 252), _colBlue, false, S(28), S(12), _colBorder);
            _btnContextMenu.Margin = new Padding(0, S(2), 0, S(2));
            _btnContextMenu.Click += OnToggleContextMenuClick;
            rowMenu.Controls.Add(_btnContextMenu);

            _chkAutoStart.CheckedChanged += (s, e) =>
            {
                if (_isBindingConfig) return;
                _config.AutoEnableOnStartup = _chkAutoStart.Checked;
                _config.Save();
            };
            _chkSeparateX86.CheckedChanged += (s, e) =>
            {
                if (_isBindingConfig) return;
                _config.SeparateX86Folder = _chkSeparateX86.Checked;
                _config.Save();
                if (_redirectActive) ReapplyActiveRedirect();
            };
            _cmbTimeout.SelectedIndexChanged += (s, e) =>
            {
                if (_isBindingConfig) return;
                int[] mins = { 15, 30, 60, 0 };
                if (_cmbTimeout.SelectedIndex >= 0 && _cmbTimeout.SelectedIndex < mins.Length)
                {
                    _config.AutoRestoreMinutes = mins[_cmbTimeout.SelectedIndex];
                    _config.Save();
                }
            };
            _cmbLanguage.SelectedIndexChanged += (s, e) =>
            {
                if (_isBindingConfig) return;
                string[] modes = { "auto", "zh", "en" };
                if (_cmbLanguage.SelectedIndex >= 0 && _cmbLanguage.SelectedIndex < modes.Length)
                {
                    ChangeLanguageMode(modes[_cmbLanguage.SelectedIndex]);
                }
            };

            rowTimeout.Controls.AddRange(new Control[] { _lblTimeout, _cmbTimeout, _lblLanguage, _cmbLanguage });
            setGrid.Controls.Add(_chkAutoStart, 0, 0);
            setGrid.Controls.Add(_chkSeparateX86, 0, 1);
            setGrid.Controls.Add(rowTimeout, 0, 2);
            setGrid.Controls.Add(rowMenu, 0, 3);
            _grpSettings.Controls.Add(setGrid);

            _grpRecovery = new GroupBox
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Padding = new Padding(S(12), S(8), S(12), S(10))
            };

            var flowRec = new FlowLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                WrapContents = true,
                Padding = new Padding(0, S(4), 0, 0)
            };

            _btnRestoreBackup = MakeResponsiveButton("", _colBlue, Color.White, false, S(32), S(12));
            _btnRestoreBackup.Margin = new Padding(0, 0, S(8), S(4));
            _btnRestoreBackup.Click += (s, e) =>
            {
                StopRedirect();
                string err;
                if (_registry.Restore(out err))
                {
                    RefreshLiveRegistryView();
                    MessageBox.Show(
                        L.T("已从备份恢复系统原始注册表设置。", "Original registry settings restored from backup."),
                        L.T("恢复成功", "Restored"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                else
                {
                    MessageBox.Show(L.T("恢复失败：", "Restore failed: ") + err, L.T("错误", "Error"), MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            };

            _btnForceDefault = MakeResponsiveButton("", _colRed, Color.White, false, S(32), S(12));
            _btnForceDefault.Margin = new Padding(0, 0, S(8), S(4));
            _btnForceDefault.Click += (s, e) =>
            {
                if (MessageBox.Show(
                    L.T("确定要强制将系统 ProgramFilesDir 恢复为标准 Windows 默认值（C:\\Program Files 与 C:\\Program Files (x86)）吗？",
                        "Force-restore ProgramFilesDir to standard Windows defaults (C:\\Program Files and C:\\Program Files (x86))?"),
                    L.T("确认强制恢复", "Confirm Force Restore"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;

                _watcher.Stop();
                _autoLinker.StopAndFinalize(runFinalSweep: false);
                _redirectActive = false;
                string err;
                if (_registry.ForceRestoreWindowsDefaults(out err))
                {
                    UpdateUiState();
                    RefreshLiveRegistryView();
                    MessageBox.Show(
                        L.T("已强制恢复为 Windows 标准默认设置。", "Windows default paths have been restored."),
                        L.T("完成", "Done"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                else
                {
                    MessageBox.Show(L.T("操作失败：", "Operation failed: ") + err, L.T("错误", "Error"), MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            };

            _btnOpenRegDir = MakeResponsiveButton("", Color.FromArgb(248, 250, 252), Color.FromArgb(30, 41, 59), false, S(32), S(12), _colBorder);
            _btnOpenRegDir.Margin = new Padding(0, 0, 0, S(4));
            _btnOpenRegDir.Click += (s, e) =>
            {
                try { Process.Start("explorer.exe", AppConfig.DataDirectory); } catch { }
            };

            flowRec.Controls.AddRange(new Control[] { _btnRestoreBackup, _btnForceDefault, _btnOpenRegDir });
            _grpRecovery.Controls.Add(flowRec);

            var liveHeader = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 2,
                RowCount = 1,
                Padding = new Padding(0, S(8), 0, S(4))
            };
            liveHeader.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F));
            liveHeader.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            liveHeader.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            _lblLiveRegTitle = new Label
            {
                AutoSize = true,
                Anchor = AnchorStyles.Left,
                Font = new Font(UiFontFamily(), 8.8F, FontStyle.Bold),
                ForeColor = Color.FromArgb(30, 41, 59),
                Margin = new Padding(0)
            };
            _btnRefreshReg = MakeResponsiveButton("", Color.FromArgb(248, 250, 252), Color.FromArgb(51, 65, 85), false, S(24), S(10), _colBorder);
            _btnRefreshReg.Font = new Font(UiFontFamily(), 8.2F);
            _btnRefreshReg.Click += (s, e) => RefreshLiveRegistryView();
            liveHeader.Controls.Add(_lblLiveRegTitle, 0, 0);
            liveHeader.Controls.Add(_btnRefreshReg, 1, 0);

            _lvLiveReg = new ListView
            {
                Dock = DockStyle.Fill,
                View = View.Details,
                FullRowSelect = true,
                GridLines = true
            };
            _lvLiveReg.Columns.Add("", S(255));
            _lvLiveReg.Columns.Add("", S(275));
            _lvLiveReg.Columns.Add("", S(95));
            _lvLiveReg.Columns.Add("", S(220));

            tab.Controls.Add(_lvLiveReg);
            tab.Controls.Add(liveHeader);
            tab.Controls.Add(_grpRecovery);
            tab.Controls.Add(_grpSettings);
            return tab;
        }

        private void QuickToggleLanguage()
        {
            string next = L.IsChinese ? "en" : "zh";
            ChangeLanguageMode(next);
        }

        private void ChangeLanguageMode(string mode)
        {
            L.SetLanguage(mode);
            _config.Language = L.Mode;
            _config.Save();
            if (InstallerLauncher.IsContextMenuRegistered())
            {
                try { InstallerLauncher.RegisterContextMenu(Application.ExecutablePath, _config.GetTargetForX64()); } catch { }
            }
            ApplyLanguageToUi();
        }

        public void ApplyLanguageToUi()
        {
            SuspendLayout();
            _isBindingConfig = true;
            try
            {
                string ff = UiFontFamily();
                Font = new Font(ff, 9F, FontStyle.Regular);
                _tabs.Font = new Font(ff, 9F, FontStyle.Regular);
                _lblStatusTitle.Font = new Font(ff, 12F, FontStyle.Bold);
                _lblStatusSub.Font = new Font(ff, 8.8F, FontStyle.Regular);
                _lblTarget.Font = new Font(ff, 9.2F, FontStyle.Bold);
                _lblDropTitle.Font = new Font(ff, 9.2F, FontStyle.Bold);
                _lblDropSub.Font = new Font(ff, 8.5F, FontStyle.Regular);
                _lblDetectedKind.Font = new Font(ff, 8.3F, FontStyle.Regular);
                _chkAutoCompatLinks.Font = new Font(ff, 8.8F, FontStyle.Bold);
                _lblLogTitle.Font = new Font(ff, 9F, FontStyle.Bold);
                _lblCompatListTitle.Font = new Font(ff, 8.8F, FontStyle.Bold);
                _lblNewFoldersTitle.Font = new Font(ff, 8.8F, FontStyle.Bold);
                _lblMigrationsTitle.Font = new Font(ff, 8.8F, FontStyle.Bold);
                _lblLiveRegTitle.Font = new Font(ff, 8.8F, FontStyle.Bold);

                Text = L.F(
                    "安装目录重定向助手 (InstallRedirector) - 默认安装到 {0}",
                    "InstallRedirector - Default Install Path -> {0}",
                    _config.GetTargetForX64());

                // Hero & target bar
                _btnMinimizeTray.Text = L.T("最小化到托盘", "Hide to Tray");
                _btnLangSwitch.Text = L.IsChinese ? "EN" : "中文";
                _lblTarget.Text = L.T("目标默认安装目录：", "Target Install Dir:");
                _btnBrowseTarget.Text = L.T("浏览...", "Browse...");
                _btnOpenTarget.Text = L.T("打开目录", "Open Folder");

                // Tabs
                _tabIntercept.Text = L.T("实时拦截与代理安装", "Redirect & Proxy Launch");
                _tabCompat.Text = L.T("兼容软链接 (防打不开)", "Compat Junctions (0-Byte)");
                _tabMigration.Text = L.T("顽固软件搬家 (C盘检测)", "C-Drive Migrator");
                _tabSettings.Text = L.T("设置与安全恢复", "Settings & Recovery");

                // Tab 1
                _lblDropTitle.Text = L.T(
                    "方式 A：开启本软件后直接双击任意安装包   |   方式 B（更强）：把 .exe / .msi 拖到这里代理启动",
                    "Mode A: Run any installer directly while active   |   Mode B (Stronger): Drag & drop .exe / .msi here");
                _lblDropSub.Text = L.F(
                    "代理启动会额外为安装进程注入 ProgramFiles={0} 环境变量，即使不重启资源管理器也能拦截读取环境变量的安装包。",
                    "Proxy launch injects ProgramFiles={0} into the installer process tree without restarting Explorer.",
                    _config.GetTargetForX64());
                _lblDetectedKind.Text = L.T(
                    "提示：安装完成后关闭本软件，系统默认注册表会自动恢复，新装软件已带 0 字节兼容软链接可直接打开。",
                    "Tip: Close this window after installing—registry auto-restores and 0-byte compatibility junctions keep new apps working.");
                _btnPickInstaller.Text = L.T("选择安装包并启动...", "Select Installer...");
                _chkForceDirFlag.Text = L.T(
                    "代理启动 Inno/NSIS 时强制附加目录参数 (/DIR 或 /D)，子目录：",
                    "Force /DIR or /D flag for Inno/NSIS, subfolder:");
                _lblHintSub.Text = L.T("（留空自动识别软件名）", "(blank = auto-detect)");

                _grpEngines.Text = L.T(
                    "一步到位拦截与自动软链接引擎（开启重定向时生效，关闭或退出后自动还原注册表）",
                    "One-Step Redirection && Auto-Junction Engines (auto-restores registry on stop/exit)");
                _chkRegRedirect.Text = L.T(
                    "临时修改系统 ProgramFilesDir 注册表（MSI / NSIS / Inno）",
                    "Temp ProgramFilesDir registry redirect (MSI / NSIS / Inno)");
                _chkUserPfRedirect.Text = L.T(
                    "临时重定向 UserProgramFiles（拦截 AppData\\Local\\Programs）",
                    "Temp UserProgramFiles redirect (AppData\\Local\\Programs)");
                _chkUiWatcher.Text = L.T(
                    "实时监控安装向导路径框并自动改为目标盘",
                    "Live installer wizard path textbox auto-rewriter (Win32 / UIA)");
                _chkAutoCompatLinks.Text = L.T(
                    "自动为新装软件建 C 盘 0 字节兼容软链接（防打不开）",
                    "Auto-create 0-byte C: compatibility junctions (prevents broken apps)");
                _chkAutoProgramData.Text = L.T(
                    "自动兼容跨盘 ProgramData（解决 G HUB 等盘符报错）",
                    "Auto-link cross-drive ProgramData (fixes G HUB & similar apps)");
                _chkCDriveMon.Text = L.T(
                    "记录 C 盘目录快照（安装后可检测顽固软件无损搬家）",
                    "Snapshot C: folders to detect & migrate stubborn silent installs");

                _lblLogTitle.Text = L.T("实时拦截日志", "Live Activity Log");
                _btnClearLog.Text = L.T("清空日志", "Clear Log");

                // Tab 2: Compat Links
                _lblCompatInfo.Text = L.F(
                    "很多软件安装到 {0} 后，运行时仍会硬编码读取 C:\\Program Files\\<软件名> 或目标盘 ProgramData（如罗技 G HUB）。开启重定向安装新软件时，本工具会自动补建 0 字节兼容软链接（不占 C 盘空间），实现改目录 + 建软链接一步到位！以前装好的旧软件也可点下方绿色按钮一键补建。",
                    "Many apps installed to {0} still check C:\\Program Files\\<App> or <Drive>:\\ProgramData\\<App> at runtime (e.g., Logitech G HUB). InstallRedirector automatically creates 0-byte NTFS junctions so redirected apps launch cleanly. You can also fix previously installed apps below.",
                    _config.GetTargetForX64());
                _btnAddCompatForExisting.Text = L.T("为目标盘已有软件补建软链接...", "Add Compat Junction for Existing App...");
                _btnScanCompatNow.Text = L.T("立即补齐本次安装软链接", "Sync Session Junctions Now");
                _btnCleanupBrokenLinks.Text = L.T("清理失效软链接", "Clean Up Broken Links");
                _btnRemoveCompatLink.Text = L.T("删除选中软链接 (不删软件)", "Remove Link (Keep App Files)");
                _lblCompatListTitle.Text = L.T("由本工具自动/手动创建的 0 字节兼容软链接列表：", "Managed 0-Byte Compatibility Junctions:");
                _lvCompatLinks.Columns[0].Text = L.T("兼容软链接路径 (0 字节)", "Junction Path (0 Bytes)");
                _lvCompatLinks.Columns[1].Text = L.T("实际指向目录", "Target Folder");
                _lvCompatLinks.Columns[2].Text = L.T("类型", "Category");
                _lvCompatLinks.Columns[3].Text = L.T("状态", "Status");
                _lvCompatLinks.Columns[4].Text = L.T("创建时间", "Created At");

                // Tab 3: Migration
                _lblMigInfo.Text = L.T(
                    "少数静默/强制安装软件（如部分 Electron / Chrome / Squirrel 类安装包）会完全无视默认路径直接写入 C 盘。安装完成后点击“扫描本次新增 C 盘目录”，可将实体目录（含 C:\\ProgramData）无损迁移到目标盘并创建 NTFS 软链接，原快捷方式与更新均不受影响。",
                    "Stubborn silent installers (e.g., Squirrel / Electron / Chrome-style) may still write directly to C:. Scan newly created folders (including C:\\ProgramData) and move them to your target drive with transparent NTFS junctions—reversible anytime.");
                _btnScanCDrive.Text = L.T("扫描本次新增 C 盘目录", "Scan New C: Folders");
                _btnMigrateSelected.Text = L.T("一键迁移选中目录到目标盘 (无损软链接)", "Migrate Selected to Target (Junction)");
                _btnManualMigrate.Text = L.T("手动选择 C 盘目录迁移...", "Pick Any C: Folder to Migrate...");
                _lblNewFoldersTitle.Text = L.T("本次拦截期间检测到的 C 盘新增实体目录：", "New Physical Folders Detected on C: During Session:");
                _lvNewFolders.Columns[0].Text = L.T("软件/目录名", "Folder Name");
                _lvNewFolders.Columns[1].Text = L.T("C 盘完整路径", "Full C: Path");
                _lvNewFolders.Columns[2].Text = L.T("估算大小", "Est. Size");
                _lvNewFolders.Columns[3].Text = L.T("状态", "Status");
                _lblMigrationsTitle.Text = L.T("已通过本工具无损迁移的软链接目录（可随时还原回 C 盘）：", "Migrated Junction Folders (Reversible):");
                _btnRevertSelected.Text = L.T("还原选中目录回 C 盘", "Revert Selected to C:");
                _lvMigrations.Columns[0].Text = L.T("原 C 盘路径 (软链接)", "Original C: Path (Junction)");
                _lvMigrations.Columns[1].Text = L.T("实际存放路径", "Actual Target Path");
                _lvMigrations.Columns[2].Text = L.T("迁移时间", "Migrated At");

                // Tab 4: Settings
                _grpSettings.Text = L.T("常规与集成设置", "General && Integration Settings");
                _chkAutoStart.Text = L.T(
                    "打开本软件时自动开启安装重定向（实现“开软件 -> 装软件 -> 关软件自动恢复”）",
                    "Auto-enable redirection on startup (Open -> Install -> Close to restore)");
                _chkSeparateX86.Text = L.T(
                    "将 32 位软件单独重定向到“目标目录 (x86)”（不勾选则 64/32 位统一放到目标目录）",
                    "Put 32-bit apps into \"<Target> (x86)\" separately (unchecked = unified folder)");
                _lblTimeout.Text = L.T("安全自动恢复倒计时：", "Safety Auto-Restore:");
                _lblLanguage.Text = L.T("界面语言：", "Language:");

                _cmbTimeout.Items.Clear();
                _cmbTimeout.Items.AddRange(new object[]
                {
                    L.T("15 分钟后自动恢复", "Auto-restore after 15 min"),
                    L.T("30 分钟后自动恢复（推荐）", "Auto-restore after 30 min (Recommended)"),
                    L.T("60 分钟后自动恢复", "Auto-restore after 60 min"),
                    L.T("不自动超时（仅手动/退出恢复）", "No timeout (Manual / on exit only)")
                });
                switch (_config.AutoRestoreMinutes)
                {
                    case 15: _cmbTimeout.SelectedIndex = 0; break;
                    case 30: _cmbTimeout.SelectedIndex = 1; break;
                    case 60: _cmbTimeout.SelectedIndex = 2; break;
                    default: _cmbTimeout.SelectedIndex = 3; break;
                }

                _cmbLanguage.Items.Clear();
                _cmbLanguage.Items.AddRange(new object[]
                {
                    L.T("跟随系统 (Auto)", "Auto (System)"),
                    "简体中文",
                    "English"
                });
                if (L.Mode == "zh") _cmbLanguage.SelectedIndex = 1;
                else if (L.Mode == "en") _cmbLanguage.SelectedIndex = 2;
                else _cmbLanguage.SelectedIndex = 0;

                _grpRecovery.Text = L.T("安全恢复与紧急还原", "Safety && Emergency Recovery");
                _btnRestoreBackup.Text = L.T("从备份恢复原始设置", "Restore Original Backup");
                _btnForceDefault.Text = L.T("强制恢复 Windows 默认 (C:\\Program Files)", "Force Restore Windows Defaults (C:\\Program Files)");
                _btnOpenRegDir.Text = L.T("打开紧急恢复 .reg 目录", "Open Emergency .reg Folder");
                _lblLiveRegTitle.Text = L.T("当前系统注册表与目录实时状态（完全透明可查）：", "Live Registry && Shell KnownFolder Status:");
                _btnRefreshReg.Text = L.T("刷新状态", "Refresh");
                _lvLiveReg.Columns[0].Text = L.T("系统项", "System Entry");
                _lvLiveReg.Columns[1].Text = L.T("当前值", "Current Value");
                _lvLiveReg.Columns[2].Text = L.T("状态", "Status");
                _lvLiveReg.Columns[3].Text = L.T("注册表位置", "Registry Location");

                // Tray
                if (_trayShowItem != null) _trayShowItem.Text = L.T("显示主窗口", "Show Window");
                if (_trayExitItem != null) _trayExitItem.Text = L.T("恢复系统设置并退出", "Restore Settings && Exit");

                UpdateContextMenuButton();
                UpdateUiState();
                RefreshCompatLinksList();
                RefreshLiveRegistryView();
            }
            finally
            {
                _isBindingConfig = false;
                ResumeLayout(true);
            }
        }

        private CheckBox MakeEngineCheckBox()
        {
            return new CheckBox
            {
                AutoSize = true,
                Dock = DockStyle.Fill,
                UseMnemonic = false,
                Margin = new Padding(S(2), S(3), S(10), S(3))
            };
        }

        private Label MakeWrapInfoLabel()
        {
            var lbl = new Label
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                UseMnemonic = false,
                ForeColor = Color.FromArgb(71, 85, 105),
                Font = new Font(UiFontFamily(), 8.6F),
                Padding = new Padding(0, 0, 0, S(6))
            };
            lbl.ParentChanged += (s, e) =>
            {
                if (lbl.Parent != null)
                {
                    lbl.Parent.SizeChanged += (ps, pe) =>
                    {
                        int maxW = Math.Max(S(300), lbl.Parent.ClientSize.Width - lbl.Parent.Padding.Horizontal - S(8));
                        lbl.MaximumSize = new Size(maxW, 0);
                    };
                }
            };
            return lbl;
        }

        private Button MakeResponsiveButton(
            string text, Color back, Color fore, bool bold, int minHeight, int hPad, Color? border = null)
        {
            var btn = new Button
            {
                Text = text,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                UseMnemonic = false,
                MinimumSize = new Size(0, minHeight),
                Padding = new Padding(hPad, S(3), hPad, S(3)),
                FlatStyle = FlatStyle.Flat,
                BackColor = back,
                ForeColor = fore,
                Font = new Font(UiFontFamily(), bold ? 9F : 8.8F, bold ? FontStyle.Bold : FontStyle.Regular),
                Cursor = Cursors.Hand
            };
            if (border.HasValue)
            {
                btn.FlatAppearance.BorderSize = 1;
                btn.FlatAppearance.BorderColor = border.Value;
            }
            else
            {
                btn.FlatAppearance.BorderSize = 0;
            }
            return btn;
        }

        private void InitializeTray()
        {
            _trayMenu = new ContextMenuStrip();
            _trayShowItem = new ToolStripMenuItem("", null, (s, e) => RestoreFromTray());
            _trayToggleItem = new ToolStripMenuItem("", null, (s, e) => ToggleRedirect());
            _trayExitItem = new ToolStripMenuItem("", null, (s, e) =>
            {
                _forceExiting = true;
                Close();
            });
            _trayMenu.Items.AddRange(new ToolStripItem[] { _trayShowItem, _trayToggleItem, new ToolStripSeparator(), _trayExitItem });

            _trayIcon = new NotifyIcon
            {
                Icon = _iconOff,
                ContextMenuStrip = _trayMenu,
                Visible = true
            };
            _trayIcon.DoubleClick += (s, e) => RestoreFromTray();
        }

        private void BindConfigToControls()
        {
            _isBindingConfig = true;
            try
            {
                _txtTargetDir.Text = _config.TargetDirectory;
                _chkRegRedirect.Checked = _config.EnableRegistryRedirect;
                _chkUserPfRedirect.Checked = _config.EnableUserProgramFilesRedirect;
                _chkUiWatcher.Checked = _config.EnableUiPathWatcher;
                _chkAutoCompatLinks.Checked = _config.AutoCreateCompatLinks;
                _chkAutoProgramData.Checked = _config.AutoLinkProgramData;
                _chkCDriveMon.Checked = _config.EnableCDriveMonitor;
                _chkAutoStart.Checked = _config.AutoEnableOnStartup;
                _chkSeparateX86.Checked = _config.SeparateX86Folder;
            }
            finally
            {
                _isBindingConfig = false;
            }

            RefreshMigrationsList();
        }

        private void OnMainFormLoad(object sender, EventArgs e)
        {
            AppendLog(L.F(
                "[系统] InstallRedirector 已启动（管理员权限：{0}）。",
                "[System] InstallRedirector started (Administrator: {0}).",
                RegistryRedirector.IsAdministrator() ? L.T("是", "Yes") : L.T("否", "No")));

            if (_registry.HasDirtyBackup())
            {
                AppendLog(L.T(
                    "[安全自检] 检测到上次运行可能异常退出导致注册表尚未恢复，正在自动恢复原始备份...",
                    "[SafetyCheck] Previous session ended unexpectedly; auto-restoring original registry backup..."));
                string err;
                if (_registry.Restore(out err))
                {
                    AppendLog(L.T("[安全自检] 上次残留状态已自动恢复正常。", "[SafetyCheck] Original registry settings recovered cleanly."));
                }
                else
                {
                    AppendLog(L.T("[安全自检] 自动恢复遇到问题：", "[SafetyCheck] Auto-recovery issue: ") + err);
                }
                RefreshLiveRegistryView();
            }

            if (!string.IsNullOrWhiteSpace(_initialLaunchFile) && File.Exists(_initialLaunchFile))
            {
                StartRedirect();
                HandleInstallerFileInput(_initialLaunchFile, autoLaunch: true);
            }
            else if (_config.AutoEnableOnStartup)
            {
                StartRedirect();
            }
            else
            {
                UpdateUiState();
            }
        }

        private void OnMainFormClosing(object sender, FormClosingEventArgs e)
        {
            if (_redirectActive)
            {
                StopRedirect();
            }
            SystemEvents.SessionEnding -= OnSystemSessionEnding;
            if (_trayIcon != null)
            {
                _trayIcon.Visible = false;
                _trayIcon.Dispose();
            }
            _autoLinker.Dispose();
            _watcher.Dispose();
        }

        private void OnSystemSessionEnding(object sender, SessionEndingEventArgs e)
        {
            if (_redirectActive || _registry.IsActive)
            {
                try
                {
                    _watcher.Stop();
                    _autoLinker.StopAndFinalize(runFinalSweep: false);
                    string ignoredErr;
                    _registry.Restore(out ignoredErr);
                }
                catch { }
            }
        }

        public void HandleExternalLaunchRequest(string filePath)
        {
            if (InvokeRequired)
            {
                BeginInvoke(new Action<string>(HandleExternalLaunchRequest), filePath);
                return;
            }
            RestoreFromTray();
            if (!string.IsNullOrWhiteSpace(filePath) && File.Exists(filePath))
            {
                HandleInstallerFileInput(filePath, autoLaunch: true);
            }
        }

        private void ToggleRedirect()
        {
            if (_redirectActive) StopRedirect();
            else StartRedirect();
        }

        private void StartRedirect()
        {
            ApplyTargetDirChange(reapplyIfActive: false);

            if (!RegistryRedirector.IsAdministrator() && _config.EnableRegistryRedirect)
            {
                AppendLog(L.T(
                    "[提示] 当前未获得管理员权限，系统级注册表拦截将跳过，仅启用用户目录与非提权界面监控。",
                    "[Info] Running without Admin rights: HKLM registry redirect skipped; user-folder & non-elevated UI watcher active."));
            }

            string err;
            if (!_registry.Activate(_config, out err))
            {
                MessageBox.Show(L.T("开启重定向失败：\n", "Failed to activate redirection:\n") + err,
                    L.T("错误", "Error"), MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }

            if (_config.EnableUiPathWatcher)
            {
                _watcher.ResetRewrittenHistory();
                _watcher.Start(_config.GetTargetForX64(), _config.GetTargetForX86());
            }

            if (_config.EnableCDriveMonitor)
            {
                _cMonitor.TakeSnapshot();
            }

            if (_config.AutoCreateCompatLinks || _config.AutoLinkProgramData)
            {
                _autoLinker.StartSession(_config);
            }

            _redirectActive = true;
            _activatedAt = DateTime.Now;
            _rewriteCount = 0;
            _compatLinkCount = 0;
            _countdownTimer.Start();

            UpdateUiState();
            RefreshLiveRegistryView();
            AppendLog(L.F(
                "[就绪] 安装重定向与自动软链接已全面开启！新软件将安装到 {0} 并自动补建 C 盘 0 字节兼容软链接。",
                "[Ready] Redirection & auto-junctions active! New installs target {0} with automatic 0-byte compatibility junctions.",
                _config.GetTargetForX64()));
        }

        private void StopRedirect()
        {
            _countdownTimer.Stop();
            _watcher.Stop();

            int finalLinks = _autoLinker.StopAndFinalize(runFinalSweep: true);
            int totalSessionLinks = _autoLinker.SessionCreatedCount;

            string err;
            if (!_registry.Restore(out err))
            {
                AppendLog(L.T("[警告] 恢复注册表时发生异常：", "[Warning] Error restoring registry: ") + err);
            }

            _redirectActive = false;
            UpdateUiState();
            RefreshCompatLinksList();
            RefreshLiveRegistryView();

            if (totalSessionLinks > 0)
            {
                AppendLog(L.F(
                    "[一步到位完成] 本次安装共自动创建 {0} 个 0 字节兼容软链接（收尾补齐 {1} 个），新软件可直接正常启动！",
                    "[Done] Created {0} 0-byte compatibility junction(s) ({1} in final sweep); newly installed apps are ready to launch!",
                    totalSessionLinks, finalLinks));
            }

            if (_cMonitor.HasSnapshot && !_forceExiting)
            {
                var newlyAdded = _cMonitor.ScanNewFolders(includeJunctions: false);
                if (newlyAdded.Count > 0)
                {
                    PopulateNewFoldersList(newlyAdded);
                    AppendLog(L.F(
                        "[C盘检测] 发现 {0} 个直接写入 C 盘的实体目录，可在“顽固软件搬家”标签页一键无损迁移到 {1}。",
                        "[CDriveMonitor] Found {0} physical folder(s) written directly to C:; check C-Drive Migrator tab to move them to {1}.",
                        newlyAdded.Count, _config.GetTargetForX64()));
                }
            }
        }

        private void ReapplyActiveRedirect()
        {
            if (!_redirectActive) return;
            string err;
            if (_registry.Activate(_config, out err))
            {
                _watcher.UpdateTargets(_config.GetTargetForX64(), _config.GetTargetForX86());
                _autoLinker.UpdateTargets(_config.GetTargetForX64(), _config.GetTargetForX86(), _config.SeparateX86Folder);
                UpdateUiState();
                RefreshLiveRegistryView();
                AppendLog(L.T("[更新] 已实时切换目标安装目录为：", "[Updated] Target install directory switched to: ") + _config.GetTargetForX64());
            }
            else
            {
                AppendLog(L.T("[警告] 切换目标目录失败：", "[Warning] Failed to switch target directory: ") + err);
            }
        }

        private void ApplyTargetDirChange(bool reapplyIfActive = true)
        {
            string normalized = AppConfig.NormalizeTargetDir(_txtTargetDir.Text);
            if (!string.Equals(normalized, _config.TargetDirectory, StringComparison.OrdinalIgnoreCase))
            {
                _config.TargetDirectory = normalized;
                _config.Save();
                _txtTargetDir.Text = normalized;
                Text = L.F(
                    "安装目录重定向助手 (InstallRedirector) - 默认安装到 {0}",
                    "InstallRedirector - Default Install Path -> {0}",
                    normalized);
                if (InstallerLauncher.IsContextMenuRegistered())
                {
                    InstallerLauncher.RegisterContextMenu(Application.ExecutablePath, normalized);
                }
                if (reapplyIfActive && _redirectActive)
                {
                    ReapplyActiveRedirect();
                }
            }
            else
            {
                _txtTargetDir.Text = normalized;
            }
        }

        private void UpdateUiState()
        {
            if (_redirectActive)
            {
                _heroPanel.BackColor = _colGreenBg;
                _lblStatusTitle.ForeColor = Color.FromArgb(6, 95, 70);
                _lblStatusTitle.Text = L.F(
                    "拦截已开启 · 默认安装目录 -> {0}",
                    "Redirection Active · Default Install Dir -> {0}",
                    _config.GetTargetForX64());
                UpdateCountdownText();

                _btnToggle.Text = L.T("停止并恢复系统设置", "Stop & Restore");
                _btnToggle.BackColor = _colRed;
                Icon = _iconOn;
                if (_trayIcon != null)
                {
                    _trayIcon.Icon = _iconOn;
                    string tip = L.F("安装重定向已开启 -> {0}", "Redirect Active -> {0}", _config.GetTargetForX64());
                    _trayIcon.Text = tip.Length > 63 ? tip.Substring(0, 63) : tip;
                }
                if (_trayToggleItem != null) _trayToggleItem.Text = L.T("停止并恢复系统设置", "Stop && Restore Settings");
            }
            else
            {
                _heroPanel.BackColor = _colSlateBg;
                _lblStatusTitle.ForeColor = _colSlate;
                _lblStatusTitle.Text = L.T(
                    "重定向未开启 · 当前为系统默认 C:\\Program Files",
                    "Redirection Inactive · Using Windows Default C:\\Program Files");
                _lblStatusSub.Text = L.T(
                    "点击右侧绿色按钮开启后，即可直接运行任意安装包；关闭本窗口自动恢复系统默认。",
                    "Click Start Redirection before running installers; closing this window auto-restores defaults.");

                _btnToggle.Text = L.T("开启安装重定向", "Start Redirection");
                _btnToggle.BackColor = _colGreen;
                Icon = _iconOff;
                if (_trayIcon != null)
                {
                    _trayIcon.Icon = _iconOff;
                    _trayIcon.Text = L.T("安装目录重定向助手 (未开启)", "InstallRedirector (Inactive)");
                }
                if (_trayToggleItem != null) _trayToggleItem.Text = L.T("开启安装重定向", "Start Redirection");
            }
            _statusDot.Invalidate();
        }

        private void OnCountdownTick(object sender, EventArgs e)
        {
            if (!_redirectActive) return;

            if (_config.AutoRestoreMinutes > 0)
            {
                TimeSpan elapsed = DateTime.Now - _activatedAt;
                TimeSpan limit = TimeSpan.FromMinutes(_config.AutoRestoreMinutes);
                if (elapsed >= limit)
                {
                    AppendLog(L.F(
                        "[安全超时] 已达到 {0} 分钟自动恢复时限，正在自动还原系统注册表设置。",
                        "[Timeout] Reached {0}-minute safety limit; auto-restoring system registry.",
                        _config.AutoRestoreMinutes));
                    StopRedirect();
                    if (!Visible)
                    {
                        _trayIcon.ShowBalloonTip(4000,
                            L.T("已自动恢复系统设置", "System Settings Auto-Restored"),
                            L.T("重定向安全倒计时结束，已恢复 C 盘默认注册表。", "Safety countdown elapsed; default C: registry settings restored."),
                            ToolTipIcon.Info);
                    }
                    return;
                }
            }
            UpdateCountdownText();
        }

        private void UpdateCountdownText()
        {
            if (!_redirectActive) return;
            string stats = "";
            if (_rewriteCount > 0) stats += L.F(" | 改写路径 {0} 次", " | UI Rewrites: {0}", _rewriteCount);
            if (_compatLinkCount > 0) stats += L.F(" | 自动软链接 {0} 个", " | Auto Junctions: {0}", _compatLinkCount);
            if (_config.AutoRestoreMinutes > 0)
            {
                TimeSpan remain = TimeSpan.FromMinutes(_config.AutoRestoreMinutes) - (DateTime.Now - _activatedAt);
                if (remain < TimeSpan.Zero) remain = TimeSpan.Zero;
                _lblStatusSub.Text = L.F(
                    "新装软件自动改到目标盘并建兼容软链接  |  倒计时：{0:00}:{1:00}{2}",
                    "New apps redirect & get 0-byte compat junctions  |  Auto-restore in {0:00}:{1:00}{2}",
                    (int)remain.TotalMinutes, remain.Seconds, stats);
            }
            else
            {
                _lblStatusSub.Text = L.T(
                    "新装软件自动改到目标盘并建兼容软链接；关闭窗口自动恢复系统默认",
                    "New apps redirect & get 0-byte compat junctions; closing window auto-restores defaults") + stats;
            }
        }

        private void HandleUiRewritten(RewriteRecord rec)
        {
            _autoLinker.RegisterUiRewriteHint(rec.OriginalPath, rec.RewrittenPath);

            if (InvokeRequired)
            {
                BeginInvoke(new Action<RewriteRecord>(HandleUiRewritten), rec);
                return;
            }
            _rewriteCount++;
            UpdateCountdownText();
        }

        private void HandleCompatLinkCreated(CompatLinkRecord rec)
        {
            if (InvokeRequired)
            {
                BeginInvoke(new Action<CompatLinkRecord>(HandleCompatLinkCreated), rec);
                return;
            }
            _compatLinkCount++;
            UpdateCountdownText();
            RefreshCompatLinksList();
        }

        private void RefreshCompatLinksList()
        {
            if (_lvCompatLinks == null) return;
            _lvCompatLinks.Items.Clear();
            foreach (var r in AutoLinkManager.LoadCompatLinks())
            {
                bool linkExists = Directory.Exists(r.LinkPath) && CDriveMonitor.IsJunctionOrSymlink(r.LinkPath);
                bool targetExists = Directory.Exists(r.TargetPath);
                string status = (linkExists && targetExists)
                    ? L.T("正常", "Healthy")
                    : (!targetExists ? L.T("目标已卸载", "Uninstalled") : L.T("链接缺失", "Missing"));

                var lvi = new ListViewItem(r.LinkPath);
                lvi.SubItems.Add(r.TargetPath);
                lvi.SubItems.Add(FormatCompatCategory(r.Category));
                lvi.SubItems.Add(status);
                lvi.SubItems.Add(r.CreatedAt ?? "");
                lvi.ForeColor = (linkExists && targetExists) ? Color.FromArgb(6, 95, 70) : Color.FromArgb(180, 83, 9);
                lvi.Tag = r;
                _lvCompatLinks.Items.Add(lvi);
            }
        }

        private static string FormatCompatCategory(string cat)
        {
            switch (cat)
            {
                case "ProgramFiles": return "Program Files";
                case "ProgramFilesX86": return "Program Files (x86)";
                case "UserPrograms": return L.T("用户程序目录", "UserProgramFiles");
                case "ProgramData": return L.T("跨盘 ProgramData", "ProgramData");
                default: return L.T("自定义路径兼容", "Custom Path");
            }
        }

        private void ManualCreateCompatLinkForExistingApp()
        {
            using (var fbd = new FolderBrowserDialog())
            {
                fbd.Description = L.T(
                    "选择已安装在 D:\\Software 下的某个软件子目录，自动为其创建 C 盘 0 字节兼容软链接",
                    "Select an existing app subfolder in your target directory to create 0-byte compatibility junctions on C:");
                string defDir = _config.GetTargetForX64();
                if (Directory.Exists(defDir)) fbd.SelectedPath = defDir;
                if (fbd.ShowDialog(this) != DialogResult.OK) return;

                string msg;
                var created = _autoLinker.CreateCompatLinksForExistingFolder(
                    fbd.SelectedPath,
                    alsoLinkX86: false,
                    alsoLinkProgramData: true,
                    message: out msg);

                RefreshCompatLinksList();
                MessageBox.Show(msg,
                    created.Count > 0 ? L.T("补建成功", "Success") : L.T("提示", "Notice"),
                    MessageBoxButtons.OK, created.Count > 0 ? MessageBoxIcon.Information : MessageBoxIcon.Warning);
            }
        }

        private void RemoveSelectedCompatLink()
        {
            if (_lvCompatLinks.SelectedItems.Count == 0)
            {
                MessageBox.Show(L.T("请先在列表中选中一条兼容软链接记录。", "Please select a junction record first."),
                    L.T("提示", "Notice"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            var rec = _lvCompatLinks.SelectedItems[0].Tag as CompatLinkRecord;
            if (rec == null) return;

            if (MessageBox.Show(L.F(
                "确定移除以下 0 字节兼容软链接吗？\n\n软链接：{0}\n（放心：不会删除实际软件目录 {1} 中的任何文件）",
                "Remove this 0-byte compatibility junction?\n\nJunction: {0}\n(Your actual app files in {1} will NOT be touched.)",
                rec.LinkPath, rec.TargetPath),
                L.T("确认移除软链接", "Confirm Remove Junction"), MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            {
                return;
            }

            string err;
            if (_autoLinker.RemoveCompatLink(rec, out err))
            {
                RefreshCompatLinksList();
            }
            else
            {
                MessageBox.Show(err, L.T("移除失败", "Remove Failed"), MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void PickAndLaunchInstaller()
        {
            using (var ofd = new OpenFileDialog())
            {
                ofd.Title = L.T("选择要安装的软件包 (.exe / .msi)", "Select Software Installer (.exe / .msi)");
                ofd.Filter = L.T("安装包 (*.exe;*.msi)|*.exe;*.msi|所有文件 (*.*)|*.*", "Installers (*.exe;*.msi)|*.exe;*.msi|All Files (*.*)|*.*");
                if (ofd.ShowDialog(this) == DialogResult.OK)
                {
                    HandleInstallerFileInput(ofd.FileName, autoLaunch: true);
                }
            }
        }

        private void HandleInstallerFileInput(string filePath, bool autoLaunch)
        {
            if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath)) return;

            string ext = Path.GetExtension(filePath) ?? string.Empty;
            if (!ext.Equals(".exe", StringComparison.OrdinalIgnoreCase) &&
                !ext.Equals(".msi", StringComparison.OrdinalIgnoreCase))
            {
                MessageBox.Show(
                    L.T("请拖入或选择 .exe 或 .msi 格式的安装包文件。", "Please drop or choose a .exe or .msi installer file."),
                    L.T("不支持的文件类型", "Unsupported File"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            var analysis = InstallerLauncher.Analyze(filePath);
            _lblDetectedKind.Text = L.F(
                "已识别：{0}  |  类型：{1}  |  推荐子目录：{2}",
                "Detected: {0}  |  Engine: {1}  |  Subfolder: {2}",
                Path.GetFileName(filePath), analysis.KindDisplayName, analysis.SuggestedSubFolder);

            if (!autoLaunch) return;

            if (!_redirectActive)
            {
                StartRedirect();
            }

            try
            {
                string subName = string.IsNullOrWhiteSpace(_txtCustomSubFolder.Text)
                    ? analysis.SuggestedSubFolder
                    : _txtCustomSubFolder.Text.Trim();

                string summary;
                Process proc = InstallerLauncher.LaunchWithRedirectedEnv(
                    filePath, _config, analysis, _chkForceDirFlag.Checked, subName, out summary);

                if (proc != null)
                {
                    _watcher.TrackInstallerProcess(proc.Id);
                }
                AppendLog(L.T("[代理启动] ", "[ProxyLaunch] ") + summary);
            }
            catch (Exception ex)
            {
                AppendLog(L.T("[错误] 启动安装包失败：", "[Error] Failed to launch installer: ") + ex.Message);
                MessageBox.Show(L.T("启动安装包失败：\n", "Failed to launch installer:\n") + ex.Message,
                    L.T("错误", "Error"), MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void ScanNewCDriveFolders()
        {
            if (!_cMonitor.HasSnapshot)
            {
                _cMonitor.TakeSnapshot();
                MessageBox.Show(
                    L.T("刚刚为你建立了初始 C 盘目录快照。\n请先完成软件安装，再点击“扫描本次新增 C 盘目录”。",
                        "Initial C: folder baseline captured.\nFinish installing your software, then click 'Scan New C: Folders'."),
                    L.T("已建立快照", "Snapshot Taken"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            _btnScanCDrive.Enabled = false;
            _btnScanCDrive.Text = L.T("正在扫描...", "Scanning...");
            Task.Run(() => _cMonitor.ScanNewFolders(includeJunctions: false)).ContinueWith(t =>
            {
                BeginInvoke(new Action(() =>
                {
                    _btnScanCDrive.Enabled = true;
                    _btnScanCDrive.Text = L.T("扫描本次新增 C 盘目录", "Scan New C: Folders");
                    if (t.Exception != null) return;
                    PopulateNewFoldersList(t.Result);
                    if (t.Result.Count == 0)
                    {
                        AppendLog(L.T(
                            "[C盘检测] 扫描完成：未发现新增的 C 盘实体目录（说明安装已成功落入目标盘）。",
                            "[CDriveMonitor] Scan complete: no new physical folders found on C:."));
                    }
                    else
                    {
                        AppendLog(L.F(
                            "[C盘检测] 扫描完成：发现 {0} 个新增 C 盘实体目录。",
                            "[CDriveMonitor] Scan complete: found {0} new physical folder(s) on C:.",
                            t.Result.Count));
                    }
                }));
            });
        }

        private void PopulateNewFoldersList(List<DetectedNewFolder> items)
        {
            _lvNewFolders.Items.Clear();
            foreach (var f in items)
            {
                var lvi = new ListViewItem(f.FolderName);
                lvi.SubItems.Add(f.FullPath);
                lvi.SubItems.Add(f.IsAlreadyJunction ? "-" : CDriveMonitor.FormatBytes(f.SizeBytes));
                lvi.SubItems.Add(f.IsAlreadyJunction ? L.T("已是软链接", "Junction") : L.T("位于 C 盘", "On C:"));
                lvi.Tag = f;
                _lvNewFolders.Items.Add(lvi);
            }
        }

        private void MigrateSelectedNewFolder()
        {
            if (_lvNewFolders.SelectedItems.Count == 0)
            {
                MessageBox.Show(L.T("请先在上方列表中选中一个要迁移的 C 盘目录。", "Please select a C: folder to migrate first."),
                    L.T("提示", "Notice"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            var item = _lvNewFolders.SelectedItems[0].Tag as DetectedNewFolder;
            if (item == null) return;
            RunMigrationDialog(item.FullPath);
        }

        private void ManualMigrateFolder()
        {
            using (var fbd = new FolderBrowserDialog())
            {
                fbd.Description = L.T(
                    "选择要迁移到目标盘并创建软链接的 C 盘软件安装目录（请选择具体的软件子目录）",
                    "Select an app subfolder on C: to move to your target drive with an NTFS junction");
                fbd.SelectedPath = @"C:\Program Files";
                if (fbd.ShowDialog(this) == DialogResult.OK)
                {
                    RunMigrationDialog(fbd.SelectedPath);
                }
            }
        }

        private void RunMigrationDialog(string sourceFolder)
        {
            string targetRoot = _config.GetTargetForX64();
            string msg = L.F(
                "即将把以下目录无损迁移到目标盘，并在原位置创建 NTFS 目录联接 (Junction)：\n\n源目录：{1}\n目标根目录：{0}\n\n迁移前请确保该软件已完全退出。是否继续？",
                "Move the following folder to the target drive and create a transparent NTFS junction at the original path?\n\nSource: {1}\nTarget Root: {0}\n\nPlease make sure the app is fully closed first.",
                targetRoot, sourceFolder);

            if (MessageBox.Show(msg, L.T("确认无损迁移", "Confirm Migration"), MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            {
                return;
            }

            _btnMigrateSelected.Enabled = false;
            _btnManualMigrate.Enabled = false;

            Task.Run(() =>
            {
                string targetFolder;
                string err;
                bool ok = _cMonitor.MigrateToJunction(sourceFolder, targetRoot, out targetFolder, out err);
                return Tuple.Create(ok, targetFolder, err);
            }).ContinueWith(t =>
            {
                BeginInvoke(new Action(() =>
                {
                    _btnMigrateSelected.Enabled = true;
                    _btnManualMigrate.Enabled = true;
                    if (t.Result.Item1)
                    {
                        RefreshMigrationsList();
                        RefreshCompatLinksList();
                        if (_cMonitor.HasSnapshot) PopulateNewFoldersList(_cMonitor.ScanNewFolders(includeJunctions: false));
                        MessageBox.Show(L.F(
                            "迁移成功！\n\n实际文件已移至：\n{0}\n\n原 C 盘路径已创建透明软链接，软件可照常运行。",
                            "Migration succeeded!\n\nActual files moved to:\n{0}\n\nA transparent NTFS junction is now in place at the original path.",
                            t.Result.Item2),
                            L.T("迁移成功", "Migration Complete"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                    }
                    else
                    {
                        MessageBox.Show(t.Result.Item3, L.T("迁移失败", "Migration Failed"), MessageBoxButtons.OK, MessageBoxIcon.Error);
                    }
                }));
            });
        }

        private void RevertSelectedMigration()
        {
            if (_lvMigrations.SelectedItems.Count == 0)
            {
                MessageBox.Show(L.T("请先选中一条已迁移记录。", "Please select a migrated record first."),
                    L.T("提示", "Notice"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            var rec = _lvMigrations.SelectedItems[0].Tag as JunctionMigrationRecord;
            if (rec == null) return;

            if (MessageBox.Show(L.F(
                "确定将目录还原回原位置吗？\n\n从：{0}\n还原至：{1}",
                "Revert this folder back to its original location?\n\nFrom: {0}\nTo: {1}",
                rec.TargetDPath, rec.OriginalCPath),
                L.T("确认还原", "Confirm Revert"), MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
            {
                return;
            }

            _btnRevertSelected.Enabled = false;
            Task.Run(() =>
            {
                string err;
                bool ok = _cMonitor.RevertMigration(rec, out err);
                return Tuple.Create(ok, err);
            }).ContinueWith(t =>
            {
                BeginInvoke(new Action(() =>
                {
                    _btnRevertSelected.Enabled = true;
                    if (t.Result.Item1)
                    {
                        RefreshMigrationsList();
                        MessageBox.Show(L.T("已成功还原回原 C 盘路径。", "Folder restored back to original C: path."),
                            L.T("还原成功", "Revert Complete"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                    }
                    else
                    {
                        MessageBox.Show(t.Result.Item2, L.T("还原失败", "Revert Failed"), MessageBoxButtons.OK, MessageBoxIcon.Error);
                    }
                }));
            });
        }

        private void RefreshMigrationsList()
        {
            _lvMigrations.Items.Clear();
            foreach (var r in CDriveMonitor.LoadMigrations())
            {
                var lvi = new ListViewItem(r.OriginalCPath);
                lvi.SubItems.Add(r.TargetDPath);
                lvi.SubItems.Add(r.MigratedAt ?? "");
                lvi.Tag = r;
                _lvMigrations.Items.Add(lvi);
            }
        }

        private void RefreshLiveRegistryView()
        {
            if (_lvLiveReg == null) return;
            _lvLiveReg.Items.Clear();
            foreach (var row in _registry.GetLiveStatusRows())
            {
                var lvi = new ListViewItem(row.Label);
                lvi.SubItems.Add(row.CurrentValue);
                lvi.SubItems.Add(row.IsRedirected ? L.T("已重定向", "Redirected") : L.T("系统默认", "Default"));
                lvi.SubItems.Add(row.Location);
                lvi.ForeColor = row.IsRedirected ? Color.FromArgb(6, 95, 70) : Color.FromArgb(51, 65, 85);
                _lvLiveReg.Items.Add(lvi);
            }
        }

        private void OnBrowseTargetClick(object sender, EventArgs e)
        {
            using (var fbd = new FolderBrowserDialog())
            {
                fbd.Description = L.T(
                    "选择希望软件默认安装到的目标根目录（例如 D:\\Software）",
                    "Choose target root directory for redirected installs (e.g. D:\\Software)");
                if (Directory.Exists(_txtTargetDir.Text)) fbd.SelectedPath = _txtTargetDir.Text;
                if (fbd.ShowDialog(this) == DialogResult.OK)
                {
                    _txtTargetDir.Text = fbd.SelectedPath;
                    ApplyTargetDirChange();
                }
            }
        }

        private void OpenTargetDirectory()
        {
            string dir = _config.GetTargetForX64();
            try
            {
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                Process.Start("explorer.exe", dir);
            }
            catch (Exception ex)
            {
                MessageBox.Show(L.T("无法打开目录：", "Cannot open folder: ") + ex.Message,
                    L.T("提示", "Notice"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private void OnToggleContextMenuClick(object sender, EventArgs e)
        {
            try
            {
                if (InstallerLauncher.IsContextMenuRegistered())
                {
                    InstallerLauncher.UnregisterContextMenu();
                    AppendLog(L.T("[系统集成] 已移除右键菜单项。", "[Integration] Explorer context menu removed."));
                }
                else
                {
                    InstallerLauncher.RegisterContextMenu(Application.ExecutablePath, _config.GetTargetForX64());
                    AppendLog(L.F(
                        "[系统集成] 已添加到右键菜单：右键任意 .exe / .msi 安装包即可选择“安装到 {0}”。",
                        "[Integration] Added Explorer context menu: right-click any .exe / .msi -> 'Install to {0}'.",
                        _config.GetTargetForX64()));
                }
                UpdateContextMenuButton();
            }
            catch (Exception ex)
            {
                MessageBox.Show(L.T("修改右键菜单失败：", "Failed to update context menu: ") + ex.Message,
                    L.T("错误", "Error"), MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void UpdateContextMenuButton()
        {
            bool reg = InstallerLauncher.IsContextMenuRegistered();
            _btnContextMenu.Text = reg
                ? L.T("移除资源管理器右键菜单", "Remove Explorer Right-Click Menu")
                : L.T("添加到右键菜单（右键安装包直装）", "Add Explorer Right-Click Menu (.exe / .msi)");
            _btnContextMenu.ForeColor = reg ? _colRed : _colBlue;
        }

        private void MinimizeToTray()
        {
            Hide();
            if (_redirectActive)
            {
                _trayIcon.ShowBalloonTip(2500,
                    L.T("仍在后台拦截默认安装路径", "InstallRedirector Running in Tray"),
                    L.F("默认安装目录当前指向 {0}。双击托盘图标可恢复窗口。",
                        "Default install dir is redirected to {0}. Double-click tray icon to restore.",
                        _config.GetTargetForX64()),
                    ToolTipIcon.Info);
            }
        }

        private void RestoreFromTray()
        {
            Show();
            WindowState = FormWindowState.Normal;
            Activate();
            NativeMethods.SetForegroundWindow(Handle);
        }

        private void AppendLog(string message)
        {
            if (IsDisposed) return;
            if (InvokeRequired)
            {
                try { BeginInvoke(new Action<string>(AppendLog), message); } catch { }
                return;
            }

            string line = string.Format("[{0:HH:mm:ss}] {1}{2}", DateTime.Now, message, Environment.NewLine);
            Color color = Color.FromArgb(226, 232, 240);
            if (message.StartsWith("[界面自动改写") || message.StartsWith("[就绪]") || message.StartsWith("[软链接搬家]") ||
                message.StartsWith("[自动软链接/") || message.StartsWith("[一步到位完成]") ||
                message.StartsWith("[UIRewrite/") || message.StartsWith("[Ready]") || message.StartsWith("[Migration]") ||
                message.StartsWith("[AutoLink/") || message.StartsWith("[Done]"))
                color = Color.FromArgb(110, 231, 183);
            else if (message.StartsWith("[代理启动]") || message.StartsWith("[注册表]") || message.StartsWith("[用户目录]") ||
                     message.StartsWith("[自动软链接]") || message.StartsWith("[ProxyLaunch]") ||
                     message.StartsWith("[Registry]") || message.StartsWith("[UserFolder]") || message.StartsWith("[AutoLink]"))
                color = Color.FromArgb(147, 197, 253);
            else if (message.StartsWith("[警告]") || message.StartsWith("[错误]") || message.StartsWith("[安全超时]") ||
                     message.StartsWith("[Warning]") || message.StartsWith("[Error]") || message.StartsWith("[Timeout]"))
                color = Color.FromArgb(252, 165, 165);
            else if (message.StartsWith("[提示]") || message.StartsWith("[安全自检]") || message.StartsWith("[C盘检测]") ||
                     message.StartsWith("[Info]") || message.StartsWith("[SafetyCheck]") || message.StartsWith("[CDriveMonitor]"))
                color = Color.FromArgb(253, 224, 71);

            _logBox.SelectionStart = _logBox.TextLength;
            _logBox.SelectionLength = 0;
            _logBox.SelectionColor = color;
            _logBox.AppendText(line);
            _logBox.ScrollToCaret();
        }

        private static Icon CreateStatusIcon(Color accent)
        {
            using (var bmp = new Bitmap(32, 32))
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);

                using (var bg = new SolidBrush(accent))
                {
                    g.FillEllipse(bg, 2, 2, 28, 28);
                }
                using (var pen = new Pen(Color.White, 2.8f))
                {
                    pen.StartCap = LineCap.Round;
                    pen.EndCap = LineCap.Round;
                    pen.LineJoin = LineJoin.Round;
                    g.DrawLine(pen, 10, 16, 22, 16);
                    g.DrawLine(pen, 17, 10, 23, 16);
                    g.DrawLine(pen, 17, 22, 23, 16);
                }
                IntPtr hIcon = bmp.GetHicon();
                return Icon.FromHandle(hIcon);
            }
        }
    }
}

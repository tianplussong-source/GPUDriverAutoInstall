// ============================================================================
// GPUDriverAutoInstallGUI - WinForms GUI for GPU driver auto installation
// Uses GPUDriverAutoInstall.Core.cs (same logic as the console version)
// Build: build_gui.bat (auto-build enabled)
// ============================================================================
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace GPUDriverAutoInstall
{
    internal static class GuiProgram
    {
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool FreeConsole();

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr GetConsoleWindow();

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint GetConsoleProcessList(uint[] processList, uint processCount);

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        [STAThread]
        private static int Main(string[] args)
        {
            CliCommands.Options cli;
            if (CliCommands.TryParse(args, out cli))
            {
                int code = CliCommands.Run(cli);
                try { Console.Out.Flush(); Console.Error.Flush(); } catch { }
                return code;
            }

            // GUI mode: the exe is built for the console subsystem so cmd.exe,
            // PowerShell and scripts wait for CLI commands to finish. When Windows
            // created a brand-new console just for this GUI launch (double-click or
            // shortcut), hide and release it so no black window stays behind.
            try
            {
                uint[] list = new uint[8];
                uint count = GetConsoleProcessList(list, (uint)list.Length);
                if (count <= 1)
                {
                    IntPtr h = GetConsoleWindow();
                    if (h != IntPtr.Zero) ShowWindow(h, 0);
                    FreeConsole();
                }
            }
            catch { }

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.Run(new MainForm(args));
            return 0;
        }
    }

    internal sealed class MainForm : Form
    {
        private const string Version = "1.0.0.20261226"; // 构建日期 2026-12-26 已编入版本号
        private readonly string _configPath;
        private readonly bool _autoRun;

        // Palette - unified modern flat design
        private static readonly Color CHeader = Color.FromArgb(27, 54, 93);
        private static readonly Color CHeaderLine = Color.FromArgb(58, 95, 145);
        private static readonly Color CAccent = Color.FromArgb(37, 99, 235);
        private static readonly Color CAccentDark = Color.FromArgb(29, 78, 216);
        private static readonly Color CAccentSoft = Color.FromArgb(219, 234, 254);
        private static readonly Color CBg = Color.FromArgb(241, 245, 249);
        private static readonly Color CCard = Color.White;
        private static readonly Color CSubtle = Color.FromArgb(248, 250, 252);
        private static readonly Color CText = Color.FromArgb(15, 23, 42);
        private static readonly Color CMuted = Color.FromArgb(100, 116, 139);
        private static readonly Color CBorder = Color.FromArgb(226, 232, 240);
        private static readonly Color CBorderStrong = Color.FromArgb(203, 213, 225);
        private static readonly Color CDangerBg = Color.FromArgb(254, 242, 242);
        private static readonly Color CSuccess = Color.FromArgb(22, 163, 74);
        private static readonly Color CSuccessBg = Color.FromArgb(220, 252, 231);
        private static readonly Color CDanger = Color.FromArgb(220, 38, 38);
        private static readonly Color CWarn = Color.FromArgb(180, 83, 9);
        private static readonly Color CWarnBg = Color.FromArgb(254, 243, 199);

        // Header
        private Label _lblAdmin;
        private Label _lblShareState;

        // Tab 1: detection & selection
        private TableLayoutPanel _detectLayout;
        private TableLayoutPanel _leftLayout;
        private TableLayoutPanel _rightLayout;
        private TableLayoutPanel _planInner;
        private ImageList _rowImages;
        private int _rowImageHeight;
        private ListView _lvGpu;
        private ListView _lvShare;
        private Panel _panelPlan;
        private Label _lblEmptyGpu;
        private Label _lblEmptyShare;
        private Label _lblEmptyPlan;
        private Label _lblPlanCount;
        private Label _lblSharePath;
        private Label _lblAuto;
        private Label _lblLocalPath;
        private Panel _autoBanner;
        private ListView _lvLocal;
        private Label _lblEmptyLocal;
        private RichTextBox _rtbLive;
        private Button _btnInstall;
        private Button _btnCopyOnly;
        private Button _btnInstallOnly;
        private Button _btnStop;

        // Tab 2: settings
        private TextBox _txtShare;
        private TextBox _txtLocal;
        private TextBox _txtRemoteLog;
        private TextBox _txtLogName;
        private CheckBox _chkUploadLog;
        private TextBox _txtTimeout;
        private TextBox _txtRetries;
        private TextBox _txtLegacyMax;
        private TextBox _txtUhd750Max;
        private TextBox _txtArcMin;
        private readonly Dictionary<string, TextBox> _argBoxes = new Dictionary<string, TextBox>(StringComparer.OrdinalIgnoreCase);

        // Tab 3: log
        private RichTextBox _rtbLog;

        // Navigation
        private Button[] _navButtons;
        private Panel[] _navIndicators;
        private Panel[] _navPages;

        // Status bar
        private Label _lblStatus;
        private Label _lblDetail;
        private ProgressBar _progress;

        private readonly BackgroundWorker _scanWorker = new BackgroundWorker();
        private readonly BackgroundWorker _installWorker = new BackgroundWorker();
        private readonly Timer _autoTimer = new Timer();
        private readonly ToolTip _tip = new ToolTip();
        private volatile bool _cancelRequested;

        private List<DriverCandidate> _candidates = new List<DriverCandidate>();
        private List<DetectedGpu> _gpus = new List<DetectedGpu>();
        private List<DriverCandidate> _selected = new List<DriverCandidate>();
        private readonly List<PlanChoice> _planChoices = new List<PlanChoice>();
        private readonly List<DriverCandidate> _localDrivers = new List<DriverCandidate>();
        private readonly Dictionary<string, string> _lastChoiceVersion = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private bool _shareAvailable;
        private bool _buildingPlan;
        private bool _autoArmed;
        private bool _autoInitialized;
        private DateTime _autoDeadline;
        private Point _lastMouse;
        private string _runMode = "Full";
        private volatile int _lastLoggedPct = -1;

        private sealed class VersionOption
        {
            public DriverCandidate Candidate;
            public bool Compatible;
            public bool IsBest;
            public override string ToString()
            {
                string tag = !Compatible ? "（超出兼容范围）" : IsBest ? "（最新兼容）" : "";
                return "v" + Candidate.VersionText + "  (" + FormatSizeMb(Candidate.Size) + ")" + tag;
            }
        }

        private sealed class PlanChoice
        {
            public DetectedGpu Gpu;
            public Panel Row;
            public CheckBox Check;
            public ComboBox Combo;
            public Label FileLabel;
            public Label WarnLabel;
            public List<VersionOption> Options = new List<VersionOption>();
            public string Key
            {
                get { return Gpu.VendorId + ":" + Gpu.DeviceId; }
            }
            public DriverCandidate SelectedDriver
            {
                get
                {
                    VersionOption opt = Combo.SelectedItem as VersionOption;
                    return opt == null ? null : opt.Candidate;
                }
            }
            public bool Compatible
            {
                get
                {
                    VersionOption opt = Combo.SelectedItem as VersionOption;
                    return opt != null && opt.Compatible;
                }
            }
        }

        private sealed class RunJob
        {
            public string Mode;
            public List<DriverCandidate> Items;
        }

        private static string FormatSizeMb(long bytes)
        {
            return (bytes / (1024.0 * 1024.0)).ToString("0", CultureInfo.InvariantCulture) + " MB";
        }

        public MainForm(string[] args)
        {
            _configPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "GPUDriverAutoInstall.ini");
            _autoRun = args != null && args.Any(a => a.Equals("/auto", StringComparison.OrdinalIgnoreCase));

            Text = "GPU 驱动自动安装程序";
            Rectangle area = Screen.PrimaryScreen != null
                ? Screen.PrimaryScreen.WorkingArea : new Rectangle(0, 0, 1440, 900);
            Size = new Size(
                Math.Min(1480, Math.Max(1120, area.Width - 120)),
                Math.Min(940, Math.Max(760, area.Height - 80)));
            MinimumSize = new Size(1024, 700);
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = CBg;
            Font = new Font("Microsoft YaHei UI", 9F);
            Icon = SystemIcons.Application;
            try
            {
                Icon appIcon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
                if (appIcon != null) Icon = appIcon;
            }
            catch { }

            BuildUi();
            WireWorkers();
            LoadConfigToForm();
            _autoTimer.Interval = 100;
            _autoTimer.Tick += delegate { AutoTimer_Tick(); };
            Resize += delegate { ApplyCompactLayout(); };
            BindActivityCancel(Controls);
            SetStatus("就绪", "正在检测显卡与共享目录...", false);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            ApplyCompactLayout();
            RefreshData();
        }

        // Keep every list showing ~3.5 rows while adapting to common window sizes.
        // Row height is driven by a shared 1px-wide ImageList.
        private void ApplyCompactLayout()
        {
            if (_detectLayout == null || _leftLayout == null || _rightLayout == null) return;
            if (_lvGpu == null || _lvShare == null || _lvLocal == null || _planInner == null) return;

            int totalH = _detectLayout.ClientSize.Height;
            if (totalH < 420) return;
            const int gap = 10;
            int rowH = Math.Max(20, Math.Min(24, (totalH - 3 * gap - 150 - 230) / 7));

            if (rowH != _rowImageHeight)
            {
                _rowImageHeight = rowH;
                ImageList imgs = new ImageList();
                imgs.ImageSize = new Size(1, rowH);
                _lvGpu.SmallImageList = imgs;
                _lvShare.SmallImageList = imgs;
                _lvLocal.SmallImageList = imgs;
                if (_rowImages != null) _rowImages.Dispose();
                _rowImages = imgs;
            }

            // GPU card hugs the detected GPU rows (2..3.5). Plan card hugs plan rows (1..3, scrolls beyond).
            // Shared-directory list takes all remaining left-column height, so no blank block is left at bottom-left.
            double gpuRows = Math.Max(2.0, Math.Min(3.5, (double)_gpus.Count));
            int gpuH = 34 + 22 + (int)Math.Round(gpuRows * rowH) + 14;
            int planCount = _planChoices.Count > 0 ? _planChoices.Count : 2;
            int planRows = Math.Max(1, Math.Min(3, planCount));
            int planH = 128 + planRows * 86;
            int minShareH = 34 + 22 + (int)Math.Round(3.5 * rowH) + 14;
            int shareH = totalH - gpuH - planH;
            if (shareH < minShareH)
            {
                shareH = minShareH;
                planH = totalH - gpuH - shareH;
                if (planH < 214)
                {
                    planH = 214;
                    shareH = totalH - gpuH - planH;
                }
            }

            _leftLayout.RowStyles[0].Height = gpuH;
            _leftLayout.RowStyles[1].Height = shareH;
            _leftLayout.RowStyles[2].Height = planH;
            _rightLayout.RowStyles[0].Height = gpuH;
            _planInner.RowStyles[0].Height = Math.Max(110, planH - 124);
        }

        // ------------------------------- UI build ------------------------------

        private void BuildUi()
        {
            TableLayoutPanel root = new TableLayoutPanel();
            root.Dock = DockStyle.Fill;
            root.ColumnCount = 1;
            root.RowCount = 3;
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 72));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));
            root.BackColor = CBg;
            Controls.Add(root);

            root.Controls.Add(BuildHeader(), 0, 0);
            root.Controls.Add(BuildTabs(), 0, 1);
            root.Controls.Add(BuildStatusBar(), 0, 2);
        }

        private Panel BuildHeader()
        {
            Panel header = new Panel();
            header.Dock = DockStyle.Fill;
            header.BackColor = CHeader;

            Panel badge = new Panel();
            badge.Location = new Point(20, 18);
            badge.Size = new Size(36, 36);
            badge.BackColor = CAccent;
            Label badgeText = new Label();
            badgeText.Text = "GPU";
            badgeText.Dock = DockStyle.Fill;
            badgeText.TextAlign = ContentAlignment.MiddleCenter;
            badgeText.ForeColor = Color.White;
            badgeText.Font = new Font("Segoe UI", 9F, FontStyle.Bold);
            badge.Controls.Add(badgeText);
            header.Controls.Add(badge);

            Label title = new Label();
            title.Text = "GPU 驱动自动安装程序";
            title.Font = new Font("Microsoft YaHei UI", 15F, FontStyle.Bold);
            title.ForeColor = Color.White;
            title.AutoSize = true;
            title.Location = new Point(68, 15);
            header.Controls.Add(title);

            Label sub = new Label();
            sub.Text = "自动识别显卡 · 选择共享目录最新兼容驱动 · 静默安装    v" + Version;
            sub.ForeColor = Color.FromArgb(191, 210, 235);
            sub.Font = new Font("Microsoft YaHei UI", 8.5F);
            sub.AutoSize = true;
            sub.Location = new Point(68, 43);
            header.Controls.Add(sub);

            FlowLayoutPanel flags = new FlowLayoutPanel();
            flags.FlowDirection = FlowDirection.RightToLeft;
            flags.WrapContents = false;
            flags.AutoSize = true;
            flags.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            flags.Location = new Point(header.Width - 20, 20);
            header.Controls.Add(flags);

            _lblAdmin = MakeStatusPill("权限: 普通用户（安装时需提权）");
            _lblShareState = MakeStatusPill("共享目录: 待检测");
            flags.Controls.Add(_lblAdmin);
            flags.Controls.Add(_lblShareState);

            header.Resize += delegate { flags.Location = new Point(header.Width - flags.Width - 20, 20); };
            Panel line = new Panel();
            line.Dock = DockStyle.Bottom;
            line.Height = 1;
            line.BackColor = CHeaderLine;
            header.Controls.Add(line);
            UpdateHeaderFlags();
            return header;
        }

        private static Label MakeStatusPill(string text)
        {
            Label l = new Label();
            l.Text = text;
            l.AutoSize = true;
            l.Padding = new Padding(10, 5, 10, 5);
            l.Margin = new Padding(8, 0, 0, 0);
            l.Font = new Font("Microsoft YaHei UI", 8.5F, FontStyle.Bold);
            l.BackColor = Color.FromArgb(38, 71, 114);
            l.ForeColor = Color.FromArgb(203, 213, 225);
            return l;
        }

        // Custom navigation bar avoids TabControl's DPI-dependent tab-width clipping.
        private Panel BuildTabs()
        {
            Panel host = new Panel();
            host.Dock = DockStyle.Fill;
            host.BackColor = CBg;

            Panel content = new Panel();
            content.Dock = DockStyle.Fill;
            content.BackColor = CBg;
            host.Controls.Add(content);

            Panel nav = new Panel();
            nav.Dock = DockStyle.Top;
            nav.Height = 44;
            nav.BackColor = CCard;
            nav.Paint += delegate(object sender, PaintEventArgs e)
            {
                using (Pen p = new Pen(CBorder))
                    e.Graphics.DrawLine(p, 0, nav.Height - 1, nav.Width, nav.Height - 1);
            };
            FlowLayoutPanel navFlow = new FlowLayoutPanel();
            navFlow.Dock = DockStyle.Fill;
            navFlow.FlowDirection = FlowDirection.LeftToRight;
            navFlow.WrapContents = false;
            navFlow.Padding = new Padding(14, 0, 0, 0);
            nav.Controls.Add(navFlow);
            host.Controls.Add(nav);

            string[] titles = new string[] { "检测与选型", "配置设置", "运行日志" };
            _navPages = new Panel[] { BuildDetectTab(), BuildSettingsTab(), BuildLogTab() };
            _navButtons = new Button[titles.Length];
            _navIndicators = new Panel[titles.Length];

            for (int i = 0; i < titles.Length; i++)
            {
                Panel slot = new Panel();
                slot.Width = 136;
                slot.Height = 44;
                slot.Margin = new Padding(0, 0, 6, 0);

                Button b = new Button();
                b.Text = titles[i];
                b.Dock = DockStyle.Fill;
                b.FlatStyle = FlatStyle.Flat;
                b.FlatAppearance.BorderSize = 0;
                b.BackColor = CCard;
                b.Font = new Font("Microsoft YaHei UI", 9.5F, FontStyle.Regular);
                b.Cursor = Cursors.Hand;
                int idx = i;
                b.Click += delegate { SelectNavPage(idx); };
                slot.Controls.Add(b);

                Panel bar = new Panel();
                bar.Dock = DockStyle.Bottom;
                bar.Height = 3;
                bar.BackColor = CAccent;
                bar.Visible = false;
                slot.Controls.Add(bar);

                _navButtons[i] = b;
                _navIndicators[i] = bar;
                navFlow.Controls.Add(slot);

                Panel page = _navPages[i];
                page.Dock = DockStyle.Fill;
                content.Controls.Add(page);
            }
            SelectNavPage(0);
            return host;
        }

        private void SelectNavPage(int index)
        {
            if (_navPages == null || index < 0 || index >= _navPages.Length) return;
            for (int i = 0; i < _navPages.Length; i++)
            {
                bool active = i == index;
                _navPages[i].Visible = active;
                _navButtons[i].Font = new Font("Microsoft YaHei UI", 9.5F,
                    active ? FontStyle.Bold : FontStyle.Regular);
                _navButtons[i].ForeColor = active ? CAccent : CMuted;
                _navIndicators[i].Visible = active;
            }
        }

        private Panel BuildDetectTab()
        {
            Panel page = new Panel();
            page.BackColor = CBg;
            page.Padding = new Padding(12, 10, 12, 10);

            // Two columns: left = detection / share / selection, right = local drivers / live log
            _detectLayout = new TableLayoutPanel();
            _detectLayout.Dock = DockStyle.Fill;
            _detectLayout.ColumnCount = 2;
            _detectLayout.RowCount = 1;
            _detectLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 60));
            _detectLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 40));
            _detectLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            _detectLayout.Resize += delegate { ApplyCompactLayout(); };
            page.Controls.Add(_detectLayout);

            _leftLayout = new TableLayoutPanel();
            _leftLayout.Dock = DockStyle.Fill;
            _leftLayout.ColumnCount = 1;
            _leftLayout.RowCount = 3;
            _leftLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            _leftLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 150));
            _leftLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 150));
            _leftLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 360));
            _leftLayout.Margin = new Padding(0, 0, 6, 0);
            _detectLayout.Controls.Add(_leftLayout, 0, 0);

            _rightLayout = new TableLayoutPanel();
            _rightLayout.Dock = DockStyle.Fill;
            _rightLayout.ColumnCount = 1;
            _rightLayout.RowCount = 2;
            _rightLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            _rightLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 150));
            _rightLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            _rightLayout.Margin = new Padding(6, 0, 0, 0);
            _detectLayout.Controls.Add(_rightLayout, 1, 0);

            // --- Card 1: detected GPUs ---
            Panel gGpu = MakeCard();
            _leftLayout.Controls.Add(gGpu, 0, 0);
            Button btnRefreshGpu = MakeMiniButton("重新检测");
            btnRefreshGpu.Click += delegate { RefreshData(); };
            Panel gpuTop = MakeCardHeader("显卡检测",
                MakeSubtitle("按 PCI VEN / DEV 自动识别型号与兼容分支"), btnRefreshGpu);
            _lvGpu = MakeListView(new int[] { 26, 24, 14, 16, 20 },
                "设备名称", "VEN / DEV", "当前驱动", "分类", "兼容版本范围");
            _lvGpu.Dock = DockStyle.Fill;
            _lvGpu.Margin = new Padding(8, 4, 8, 6);
            _lblEmptyGpu = MakeEmptyLabel("未检测到受支持的 PCI 显卡。请确认显卡已启用，虚拟显示设备会被自动忽略。");
            gGpu.Controls.Add(_lvGpu);
            gGpu.Controls.Add(_lblEmptyGpu);
            gGpu.Controls.Add(gpuTop);

            // --- Card 2: share inventory ---
            Panel gShare = MakeCard();
            _leftLayout.Controls.Add(gShare, 0, 1);
            _lblSharePath = MakeSubtitle("共享路径检测中...");
            Button btnScan = MakeMiniButton("刷新扫描");
            btnScan.Click += delegate { RefreshData(); };
            Panel shareTop = MakeCardHeader("共享目录驱动包", _lblSharePath, btnScan);
            _lvShare = MakeListView(new int[] { 14, 7, 17, 8, 54 },
                "驱动家族", "版本", "修改时间", "大小(MB)", "文件名");
            _lvShare.Dock = DockStyle.Fill;
            _lvShare.Margin = new Padding(8, 4, 8, 6);
            _lblEmptyShare = MakeEmptyLabel("共享目录中未找到匹配的驱动安装包。");
            gShare.Controls.Add(_lvShare);
            gShare.Controls.Add(_lblEmptyShare);
            gShare.Controls.Add(shareTop);

            // --- Card 3: plan & install ---
            Panel gPlan = MakeCard();
            _leftLayout.Controls.Add(gPlan, 0, 2);
            _lblPlanCount = new Label();
            _lblPlanCount.Text = "已选 0 项";
            _lblPlanCount.AutoSize = true;
            _lblPlanCount.Font = new Font("Microsoft YaHei UI", 8.5F, FontStyle.Bold);
            _lblPlanCount.ForeColor = CAccent;
            _lblPlanCount.BackColor = CAccentSoft;
            _lblPlanCount.Padding = new Padding(8, 3, 8, 3);
            _lblPlanCount.Margin = new Padding(4, 5, 0, 5);
            Panel planTop = MakeCardHeader("安装方案与版本选择",
                MakeSubtitle("勾选需要安装的显卡，可切换版本"), _lblPlanCount);

            _planInner = new TableLayoutPanel();
            _planInner.Dock = DockStyle.Fill;
            _planInner.ColumnCount = 1;
            _planInner.RowCount = 3;
            _planInner.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            _planInner.RowStyles.Add(new RowStyle(SizeType.Absolute, 240));
            _planInner.RowStyles.Add(new RowStyle(SizeType.Absolute, 52));
            _planInner.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
            _planInner.Margin = new Padding(0);

            _panelPlan = new Panel();
            _panelPlan.Dock = DockStyle.Fill;
            _panelPlan.Margin = new Padding(10, 6, 10, 0);
            _panelPlan.AutoScroll = true;
            _panelPlan.BackColor = CCard;
            _lblEmptyPlan = MakeEmptyLabel("暂无可安装的驱动方案。请先确保共享目录可访问并检测到显卡。");

            Label planHint = new Label();
            planHint.Text = "提示：安装期间屏幕可能短暂闪烁或黑屏，请保存正在编辑的文件。";
            planHint.ForeColor = CMuted;
            planHint.Font = new Font("Microsoft YaHei UI", 8.5F);
            planHint.Dock = DockStyle.Fill;
            planHint.TextAlign = ContentAlignment.MiddleLeft;
            planHint.Margin = new Padding(12, 0, 0, 0);

            Panel actions = new Panel();
            actions.Dock = DockStyle.Fill;
            actions.BackColor = CSubtle;
            actions.Margin = new Padding(0);
            actions.Padding = new Padding(12, 0, 12, 0);
            Panel actionsLine = new Panel();
            actionsLine.Dock = DockStyle.Top;
            actionsLine.Height = 1;
            actionsLine.BackColor = CBorder;
            actions.Controls.Add(actionsLine);

            Label actionHint = new Label();
            actionHint.Text = "安装 / 复制进度将同步写入实时日志";
            actionHint.ForeColor = CMuted;
            actionHint.Font = new Font("Microsoft YaHei UI", 8.5F);
            actionHint.AutoSize = true;
            actionHint.Location = new Point(12, 17);
            actions.Controls.Add(actionHint);

            _btnStop = MakeButton("停止", false);
            _btnStop.Dock = DockStyle.Right;
            _btnStop.Width = 72;
            _btnStop.Margin = new Padding(0, 9, 8, 9);
            _btnStop.Enabled = false;
            _btnStop.Click += delegate { _cancelRequested = true; SetStatus("正在停止...", "将在当前步骤结束后中止", false); };
            _btnInstallOnly = MakeButton("仅安装驱动", false);
            _btnInstallOnly.Dock = DockStyle.Right;
            _btnInstallOnly.Width = 108;
            _btnInstallOnly.Margin = new Padding(0, 9, 8, 9);
            _btnInstallOnly.Click += delegate { StartInstallOnly(); };
            _btnCopyOnly = MakeButton("仅复制驱动", false);
            _btnCopyOnly.Dock = DockStyle.Right;
            _btnCopyOnly.Width = 108;
            _btnCopyOnly.Margin = new Padding(0, 9, 8, 9);
            _btnCopyOnly.Click += delegate { StartCopyOnly(); };
            _btnInstall = MakeButton("开始安装", true);
            _btnInstall.Dock = DockStyle.Right;
            _btnInstall.Width = 132;
            _btnInstall.Margin = new Padding(0, 9, 10, 9);
            _btnInstall.Click += delegate { StartInstall(false); };
            actions.Controls.Add(_btnStop);
            actions.Controls.Add(_btnInstallOnly);
            actions.Controls.Add(_btnCopyOnly);
            actions.Controls.Add(_btnInstall);

            _planInner.Controls.Add(planHint, 0, 2);
            _planInner.Controls.Add(_panelPlan, 0, 0);
            _planInner.Controls.Add(_lblEmptyPlan, 0, 0);
            _planInner.Controls.Add(actions, 0, 1);
            gPlan.Controls.Add(_planInner);
            gPlan.Controls.Add(planTop);

            // --- Card 4: local Drivers folder ---
            Panel gLocal = MakeCard();
            _rightLayout.Controls.Add(gLocal, 0, 0);
            Button btnRefreshLocal = MakeMiniButton("刷新本机");
            btnRefreshLocal.Click += delegate { PopulateLocalDrivers(); };
            _lblLocalPath = MakeSubtitle("本机目录检测中...");
            Panel localTop = MakeCardHeader("本机 Drivers 现有驱动", _lblLocalPath, btnRefreshLocal);
            _lvLocal = MakeListView(new int[] { 60, 12, 28 }, "本机驱动文件名", "大小(MB)", "修改时间");
            _lvLocal.Dock = DockStyle.Fill;
            _lvLocal.Margin = new Padding(8, 4, 8, 6);
            _lvLocal.MultiSelect = true;
            ContextMenuStrip localMenu = new ContextMenuStrip();
            ToolStripMenuItem mInstallLocal = new ToolStripMenuItem("单独安装选中驱动");
            mInstallLocal.Click += delegate { InstallLocalSelected(); };
            ToolStripMenuItem mOpenLocalDir = new ToolStripMenuItem("打开本机 Drivers 文件夹");
            mOpenLocalDir.Click += delegate
            {
                try
                {
                    string dir = Environment.ExpandEnvironmentVariables(AppConfig.Load(_configPath).LocalDir);
                    if (Directory.Exists(dir)) Process.Start("explorer.exe", "\"" + dir + "\"");
                }
                catch { }
            };
            localMenu.Items.Add(mInstallLocal);
            localMenu.Items.Add(new ToolStripSeparator());
            localMenu.Items.Add(mOpenLocalDir);
            localMenu.Opening += delegate
            {
                Point p = _lvLocal.PointToClient(Cursor.Position);
                ListViewItem hit = _lvLocal.GetItemAt(p.X, p.Y);
                if (hit != null && !hit.Selected)
                {
                    _lvLocal.SelectedItems.Clear();
                    hit.Selected = true;
                }
                mInstallLocal.Enabled = _lvLocal.SelectedIndices.Count > 0
                    && !_installWorker.IsBusy && !_scanWorker.IsBusy;
            };
            _lvLocal.ContextMenuStrip = localMenu;
            _lvLocal.MouseDoubleClick += delegate { InstallLocalSelected(); };
            _lblEmptyLocal = MakeEmptyLabel("本机 Drivers 文件夹暂无驱动安装包。可点击「仅复制驱动」从共享目录复制；右键驱动包可单独安装。");
            gLocal.Controls.Add(_lvLocal);
            gLocal.Controls.Add(_lblEmptyLocal);
            gLocal.Controls.Add(localTop);

            // --- Card 5: live progress log ---
            Panel gLive = MakeCard();
            _rightLayout.Controls.Add(gLive, 0, 1);
            Button btnClearLive = MakeMiniButton("清空日志");
            btnClearLive.Click += delegate { _rtbLive.Clear(); };
            Panel liveTop = MakeCardHeader("实时进度日志",
                MakeSubtitle("与「运行日志」同步输出"), btnClearLive);
            _rtbLive = new RichTextBox();
            _rtbLive.Dock = DockStyle.Fill;
            _rtbLive.ReadOnly = true;
            _rtbLive.BackColor = CCard;
            _rtbLive.BorderStyle = BorderStyle.None;
            _rtbLive.Font = new Font("Consolas", 9F);
            _rtbLive.ScrollBars = RichTextBoxScrollBars.Vertical;
            _rtbLive.Margin = new Padding(10, 6, 10, 8);
            _rtbLive.Text = "检测、复制与安装进度会在此实时显示。";
            gLive.Controls.Add(_rtbLive);
            gLive.Controls.Add(liveTop);

            // Auto-start countdown banner (docked last so it sits above the layout)
            _autoBanner = new Panel();
            _autoBanner.Dock = DockStyle.Top;
            _autoBanner.Height = 40;
            _autoBanner.BackColor = CWarnBg;
            _autoBanner.Padding = new Padding(12, 6, 12, 6);
            _autoBanner.Visible = false;
            Label autoAccent = new Label();
            autoAccent.Dock = DockStyle.Left;
            autoAccent.Width = 3;
            autoAccent.BackColor = CWarn;
            _autoBanner.Controls.Add(autoAccent);
            Button btnCancelAuto = new Button();
            btnCancelAuto.Text = "取消自动开始";
            btnCancelAuto.Dock = DockStyle.Right;
            btnCancelAuto.Width = 108;
            btnCancelAuto.FlatStyle = FlatStyle.Flat;
            btnCancelAuto.FlatAppearance.BorderColor = CWarn;
            btnCancelAuto.BackColor = CCard;
            btnCancelAuto.ForeColor = CWarn;
            btnCancelAuto.Cursor = Cursors.Hand;
            btnCancelAuto.Click += delegate
            {
                _autoArmed = false;
                _autoTimer.Stop();
                _autoBanner.Visible = false;
                SetStatus("已取消自动开始", "请手动选择版本并点击「开始安装」", false);
            };
            _lblAuto = new Label();
            _lblAuto.Dock = DockStyle.Fill;
            _lblAuto.TextAlign = ContentAlignment.MiddleLeft;
            _lblAuto.Font = new Font("Microsoft YaHei UI", 9.5F, FontStyle.Bold);
            _lblAuto.ForeColor = CWarn;
            _lblAuto.Padding = new Padding(10, 0, 0, 0);
            _autoBanner.Controls.Add(_lblAuto);
            _autoBanner.Controls.Add(btnCancelAuto);
            page.Controls.Add(_autoBanner);

            return page;
        }

        private Panel BuildSettingsTab()
        {
            Panel page = new Panel();
            page.BackColor = CBg;
            page.Padding = new Padding(10);
            FlowLayoutPanel flow = new FlowLayoutPanel();
            flow.Dock = DockStyle.Fill;
            flow.FlowDirection = FlowDirection.TopDown;
            flow.WrapContents = false;
            flow.AutoScroll = true;
            flow.Padding = new Padding(4, 4, 24, 4);
            page.Controls.Add(flow);

            Panel buttons = new Panel();
            buttons.Width = 1040;
            buttons.Height = 42;
            buttons.Margin = new Padding(0, 0, 0, 8);
            flow.Controls.Add(buttons);
            Button btnSave = MakeButton("保存配置", true);
            btnSave.Dock = DockStyle.Left;
            btnSave.Width = 130;
            btnSave.Click += delegate { SaveConfigFromForm(); };
            Button btnReset = MakeButton("恢复默认", false);
            btnReset.Dock = DockStyle.Left;
            btnReset.Width = 110;
            btnReset.Margin = new Padding(10, 0, 0, 0);
            btnReset.Click += delegate
            {
                if (MessageBox.Show(this, "恢复默认配置并覆盖当前配置文件？", "确认",
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
                {
                    AppConfig.Save(new AppConfig(), _configPath);
                    LoadConfigToForm();
                    RefreshData();
                    SetStatus("已恢复默认配置", "配置文件: " + _configPath, false);
                }
            };
            buttons.Controls.Add(btnReset);
            buttons.Controls.Add(btnSave);

            Panel gPath = MakeGroup("路径与日志");
            gPath.Dock = DockStyle.None;
            gPath.Width = 1040;
            gPath.Height = 228;
            flow.Controls.Add(gPath);
            TableLayoutPanel t1 = MakeFormTable(3);
            gPath.Controls.Add(t1);
            _txtShare = AddPathField(t1, "共享驱动目录", "浏览共享...", BrowseFolder,
                "例如 \\\\gjs\\技术共享文件夹\\_Drivers\\GPU");
            _txtLocal = AddPathField(t1, "本地暂存目录", "浏览本地...", BrowseFolder,
                "例如 %USERPROFILE%\\Desktop\\Drivers");
            _txtRemoteLog = AddTextField(t1, "共享日志路径", 460, "留空则不上传日志");
            _txtLogName = AddTextField(t1, "本地日志文件名", 260, "Install GPU Driver.log.txt");
            AddCheckBoxField(t1, "回传日志到共享目录", out _chkUploadLog);
            FinalizeCard(gPath);

            Panel gRun = MakeGroup("运行参数");
            gRun.Dock = DockStyle.None;
            gRun.Width = 1040;
            gRun.Height = 122;
            flow.Controls.Add(gRun);
            TableLayoutPanel t2 = MakeFormTable();
            gRun.Controls.Add(t2);
            _txtTimeout = AddTextField(t2, "单个安装超时(分钟)", 120, "1 - 240");
            _txtRetries = AddTextField(t2, "复制重试次数", 120, "1 - 10");
            FinalizeCard(gRun);

            Panel gIntel = MakeGroup("Intel 兼容版本范围（14_win_101.7xxx / arc_win_101.9xxx）");
            gIntel.Dock = DockStyle.None;
            gIntel.Width = 1040;
            gIntel.Height = 154;
            flow.Controls.Add(gIntel);
            TableLayoutPanel t3 = MakeFormTable();
            gIntel.Controls.Add(t3);
            _txtLegacyMax = AddTextField(t3, "老平台 UHD/HD 最高版本", 160, "例如 101.2140");
            _txtUhd750Max = AddTextField(t3, "11-14代核显最高版本", 160, "例如 101.8999（7xxx 线，如 14_win_101.7095.exe）");
            _txtArcMin = AddTextField(t3, "Arc / Core Ultra 最低版本", 160, "例如 101.9000（9xxx 线，如 arc_win_101.9261.exe）");
            FinalizeCard(gIntel);

            Panel gArgs = MakeGroup("各厂商静默安装参数（沿用原脚本）");
            gArgs.Dock = DockStyle.None;
            gArgs.Width = 1040;
            gArgs.Height = 258;
            flow.Controls.Add(gArgs);
            TableLayoutPanel t4 = MakeFormTable();
            gArgs.Controls.Add(t4);
            _argBoxes["Nvidia"] = AddTextField(t4, "NVIDIA", 420, "-s -noreboot");
            _argBoxes["AMD_A"] = AddTextField(t4, "AMD RDNA1/2 显卡 (A包)", 420, "-INSTALL");
            _argBoxes["AMD_B"] = AddTextField(t4, "AMD RDNA3/4 显卡 (B包)", 420, "-INSTALL");
            _argBoxes["AMD_Vega"] = AddTextField(t4, "AMD Vega/Polaris (旧平台)", 420, "-INSTALL");
            _argBoxes["AMD_6500XT"] = AddTextField(t4, "AMD 6500XT/7650GRE", 420, "-INSTALL");
            _argBoxes["Intel"] = AddTextField(t4, "Intel 显卡", 420, "-o -s -f --outputFullLog --terminateProcesses");
            FinalizeCard(gArgs);

            flow.Resize += delegate
            {
                int w = Math.Max(600, flow.ClientSize.Width - 28);
                foreach (Control c in flow.Controls) c.Width = w;
            };
            return page;
        }

        private Panel BuildLogTab()
        {
            Panel page = new Panel();
            page.BackColor = CBg;
            page.Padding = new Padding(10);

            Panel bar = new Panel();
            bar.Dock = DockStyle.Top;
            bar.Height = 42;
            Button btnClear = MakeButton("清空显示", false);
            btnClear.Dock = DockStyle.Left;
            btnClear.Click += delegate { _rtbLog.Clear(); };
            Button btnOpen = MakeButton("打开日志文件夹", false);
            btnOpen.Dock = DockStyle.Left;
            btnOpen.Margin = new Padding(10, 0, 0, 0);
            btnOpen.Click += delegate
            {
                AppConfig cfg = AppConfig.Load(_configPath);
                string dir = Environment.ExpandEnvironmentVariables(cfg.LocalDir);
                if (Directory.Exists(dir)) Process.Start("explorer.exe", "\"" + dir + "\"");
                else MessageBox.Show(this, "本地日志目录尚不存在: " + dir, "提示", MessageBoxButtons.OK, MessageBoxIcon.Information);
            };
            Button btnSync = MakeButton("同步日志到共享目录", false);
            btnSync.Dock = DockStyle.Left;
            btnSync.Margin = new Padding(10, 0, 0, 0);
            btnSync.Click += delegate
            {
                AppConfig cfg = AppConfig.Load(_configPath);
                string logFile = InstallerCore.GetLocalLogPath(cfg);
                if (!File.Exists(logFile))
                {
                    MessageBox.Show(this, "本地日志文件尚不存在，请先运行一次检测或安装。", "提示",
                        MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
                InstallerCore.AppendRemoteLog(cfg, logFile, AppendLogText);
            };
            bar.Controls.Add(btnSync);
            bar.Controls.Add(btnOpen);
            bar.Controls.Add(btnClear);

            _rtbLog = new RichTextBox();
            _rtbLog.Dock = DockStyle.Fill;
            _rtbLog.ReadOnly = true;
            _rtbLog.BackColor = Color.White;
            _rtbLog.Font = new Font("Consolas", 9.5F);
            _rtbLog.BorderStyle = BorderStyle.FixedSingle;
            _rtbLog.ScrollBars = RichTextBoxScrollBars.Vertical;
            _rtbLog.Text = "日志将在此实时显示。点击“检测与选型”中的“开始安装”后，复制进度与安装结果会逐步记录。";
            page.Controls.Add(_rtbLog);
            page.Controls.Add(bar);
            return page;
        }

        private Panel BuildStatusBar()
        {
            Panel bar = new Panel();
            bar.Dock = DockStyle.Fill;
            bar.BackColor = CCard;

            Panel line = new Panel();
            line.Dock = DockStyle.Top;
            line.Height = 1;
            line.BackColor = CBorder;
            bar.Controls.Add(line);

            _progress = new ProgressBar();
            _progress.Dock = DockStyle.Right;
            _progress.Width = 180;
            _progress.Height = 12;
            _progress.Margin = new Padding(16, 0, 16, 0);
            _progress.Style = ProgressBarStyle.Blocks;
            _progress.Value = 0;
            bar.Controls.Add(_progress);

            FlowLayoutPanel flow = new FlowLayoutPanel();
            flow.Dock = DockStyle.Fill;
            flow.FlowDirection = FlowDirection.LeftToRight;
            flow.WrapContents = false;
            flow.Padding = new Padding(16, 0, 8, 0);
            flow.Margin = new Padding(0);

            _lblStatus = new Label();
            _lblStatus.AutoSize = true;
            _lblStatus.Font = new Font("Microsoft YaHei UI", 9.5F, FontStyle.Bold);
            _lblStatus.ForeColor = CAccent;
            _lblStatus.Margin = new Padding(0, 8, 14, 0);
            flow.Controls.Add(_lblStatus);

            _lblDetail = new Label();
            _lblDetail.AutoSize = true;
            _lblDetail.ForeColor = CMuted;
            _lblDetail.Margin = new Padding(0, 9, 0, 0);
            flow.Controls.Add(_lblDetail);

            bar.Controls.Add(flow);
            return bar;
        }

        // ------------------------------ UI helpers -----------------------------

        private static Panel MakeCard()
        {
            Panel p = new Panel();
            p.Dock = DockStyle.Fill;
            p.Margin = new Padding(0, 0, 0, 10);
            p.BackColor = CCard;
            p.Padding = new Padding(1, 0, 1, 1);
            p.Paint += delegate(object s, PaintEventArgs pe)
            {
                using (Pen pen = new Pen(CBorder))
                    pe.Graphics.DrawRectangle(pen, 0, 0, p.Width - 1, p.Height - 1);
            };
            return p;
        }

        private static Panel MakeGroup(string text)
        {
            Panel g = MakeCard();
            g.Margin = new Padding(0, 0, 0, 10);
            g.Controls.Add(MakeCardHeader(text, null));
            return g;
        }

        private static Label MakeSubtitle(string text)
        {
            Label l = new Label();
            l.Text = text;
            l.ForeColor = CMuted;
            l.Font = new Font("Microsoft YaHei UI", 8.5F);
            l.AutoEllipsis = true;
            l.Dock = DockStyle.Fill;
            l.TextAlign = ContentAlignment.MiddleLeft;
            l.Margin = new Padding(2, 0, 8, 0);
            return l;
        }

        private static Panel MakeCardHeader(string title, Label subtitle, params Control[] rightControls)
        {
            Panel h = new Panel();
            h.Dock = DockStyle.Top;
            h.Height = 34;
            h.BackColor = CSubtle;
            h.Margin = new Padding(0);
            h.Padding = new Padding(0, 0, 8, 0);

            Label accent = new Label();
            accent.Dock = DockStyle.Left;
            accent.Width = 3;
            accent.BackColor = CAccent;
            h.Controls.Add(accent);

            TableLayoutPanel bar = new TableLayoutPanel();
            bar.Dock = DockStyle.Fill;
            bar.ColumnCount = 3;
            bar.RowCount = 1;
            bar.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            bar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            bar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            bar.Margin = new Padding(0);

            Label t = new Label();
            t.Text = title;
            t.Font = new Font("Microsoft YaHei UI", 9.5F, FontStyle.Bold);
            t.ForeColor = CText;
            t.AutoSize = true;
            t.Margin = new Padding(12, 0, 10, 0);
            bar.Controls.Add(t, 0, 0);
            bar.Controls.Add(subtitle ?? new Label(), 1, 0);

            FlowLayoutPanel acts = new FlowLayoutPanel();
            acts.FlowDirection = FlowDirection.RightToLeft;
            acts.WrapContents = false;
            acts.AutoSize = true;
            acts.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            acts.Margin = new Padding(0);
            acts.Padding = new Padding(0);
            for (int i = 0; i < rightControls.Length; i++)
                acts.Controls.Add(rightControls[i]);
            bar.Controls.Add(acts, 2, 0);

            h.Controls.Add(bar);
            return h;
        }

        private static Button MakeButton(string text, bool primary)
        {
            Button b = new Button();
            b.Text = text;
            b.AutoSize = false;
            b.Size = new Size(100, 32);
            b.MinimumSize = new Size(72, 30);
            b.FlatStyle = FlatStyle.Flat;
            b.FlatAppearance.BorderSize = primary ? 0 : 1;
            b.FlatAppearance.BorderColor = primary ? CAccent : CBorderStrong;
            b.FlatAppearance.MouseOverBackColor = primary ? CAccentDark : CSubtle;
            b.FlatAppearance.MouseDownBackColor = primary ? CAccentDark : CBorder;
            b.BackColor = primary ? CAccent : CCard;
            b.ForeColor = primary ? Color.White : CText;
            b.Font = new Font("Microsoft YaHei UI", 9F, primary ? FontStyle.Bold : FontStyle.Regular);
            b.Cursor = Cursors.Hand;
            b.Margin = new Padding(0, 0, 8, 0);
            return b;
        }

        private static Button MakeMiniButton(string text)
        {
            Button b = new Button();
            b.Text = text;
            b.AutoSize = false;
            b.Size = new Size(78, 24);
            b.FlatStyle = FlatStyle.Flat;
            b.FlatAppearance.BorderColor = CBorderStrong;
            b.FlatAppearance.MouseOverBackColor = CSubtle;
            b.BackColor = CCard;
            b.ForeColor = CText;
            b.Font = new Font("Microsoft YaHei UI", 8.5F);
            b.Cursor = Cursors.Hand;
            b.Margin = new Padding(4, 5, 0, 5);
            return b;
        }

        private static ListView MakeListView(int[] weights, params string[] headers)
        {
            ListView lv = new ListView();
            lv.View = View.Details;
            lv.FullRowSelect = true;
            lv.GridLines = false;
            lv.HideSelection = false;
            lv.MultiSelect = false;
            lv.Scrollable = true;
            lv.ShowItemToolTips = true;
            lv.BackColor = CCard;
            lv.ForeColor = CText;
            lv.Font = new Font("Microsoft YaHei UI", 9F);
            lv.BorderStyle = BorderStyle.None;
            foreach (string h in headers) lv.Columns.Add(h, 120);
            lv.Tag = weights;
            lv.Resize += delegate { FitListViewColumns(lv); };
            return lv;
        }

        // Size every column to its real content, then distribute remaining space.
        // Keeps headers and full file names readable instead of the 60px default.
        private static void FitListViewColumns(ListView lv)
        {
            int[] weights = lv.Tag as int[];
            int count = lv.Columns.Count;
            if (weights == null || weights.Length != count) return;
            int avail = lv.ClientSize.Width - SystemInformation.VerticalScrollBarWidth - 8;
            if (avail < 240) return;

            int[] natural = new int[count];
            int[] headerMin = new int[count];
            using (Graphics g = lv.CreateGraphics())
            {
                for (int i = 0; i < count; i++)
                {
                    int hw = TextRenderer.MeasureText(g, lv.Columns[i].Text, lv.Font).Width + 18;
                    if (lv.Columns[i].Text.IndexOf("时间", StringComparison.Ordinal) >= 0 && hw < 112)
                        hw = 112;
                    headerMin[i] = hw;
                    int nw = hw;
                    foreach (ListViewItem item in lv.Items)
                    {
                        if (i < item.SubItems.Count)
                        {
                            int tw = TextRenderer.MeasureText(g, item.SubItems[i].Text, lv.Font).Width + 18;
                            if (tw > nw) nw = tw;
                        }
                    }
                    natural[i] = nw;
                }
            }

            int cap = (int)(avail * 0.42);
            int sum = 0;
            for (int i = 0; i < count; i++)
            {
                if (i < count - 1 && natural[i] > cap) natural[i] = cap;
                sum += natural[i];
            }

            int[] widths = new int[count];
            if (sum <= avail)
            {
                int totalWeight = 0;
                for (int i = 0; i < count; i++) totalWeight += weights[i];
                int extra = avail - sum;
                for (int i = 0; i < count; i++)
                    widths[i] = natural[i] + (int)Math.Round((double)extra * weights[i] / totalWeight);
            }
            else
            {
                double scale = (double)avail / sum;
                for (int i = 0; i < count; i++)
                    widths[i] = Math.Max(headerMin[i], (int)(natural[i] * scale));
                int used = 0;
                for (int i = 0; i < count; i++) used += widths[i];
                widths[count - 1] += avail - used;
                if (widths[count - 1] < headerMin[count - 1]) widths[count - 1] = headerMin[count - 1];
            }

            lv.BeginUpdate();
            for (int i = 0; i < count; i++)
                if (lv.Columns[i].Width != widths[i]) lv.Columns[i].Width = widths[i];
            lv.EndUpdate();
        }

        private static Label MakeEmptyLabel(string text)
        {
            Label l = new Label();
            l.Text = text;
            l.Dock = DockStyle.Fill;
            l.TextAlign = ContentAlignment.MiddleCenter;
            l.ForeColor = CMuted;
            l.BackColor = Color.White;
            l.Font = new Font("Microsoft YaHei UI", 9.5F);
            l.Visible = false;
            return l;
        }

        private static void FinalizeCard(Panel card)
        {
            // Move the header to the end of z-order so it docks Top before Fill content.
            if (card.Controls.Count > 1)
                card.Controls.SetChildIndex(card.Controls[0], card.Controls.Count - 1);
        }

        private static TableLayoutPanel MakeFormTable(int columns)
        {
            TableLayoutPanel t = new TableLayoutPanel();
            t.Dock = DockStyle.Fill;
            t.ColumnCount = columns;
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 220));
            t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            if (columns >= 3) t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 102));
            t.RowCount = 0;
            t.Padding = new Padding(8, 2, 8, 4);
            return t;
        }

        private static TableLayoutPanel MakeFormTable()
        {
            return MakeFormTable(2);
        }

        private static int AddAutoRow(TableLayoutPanel table)
        {
            int row = table.RowCount;
            table.RowCount = row + 1;
            if (table.RowStyles.Count <= row) table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            else table.RowStyles[row] = new RowStyle(SizeType.AutoSize);
            return row;
        }

        private static Label MakeFormLabel(string text)
        {
            Label l = new Label();
            l.Text = text;
            l.AutoSize = true;
            l.Anchor = AnchorStyles.Left;
            l.ForeColor = CText;
            l.Margin = new Padding(2, 8, 10, 2);
            return l;
        }

        private static TextBox AddTextField(TableLayoutPanel table, string label, int width, string hint)
        {
            int row = AddAutoRow(table);
            table.Controls.Add(MakeFormLabel(label), 0, row);

            TextBox tb = new TextBox();
            tb.Width = width;
            tb.MaximumSize = new Size(width, 26);
            tb.Margin = new Padding(0, 4, 4, 4);
            tb.Anchor = AnchorStyles.Left;
            tb.TextChanged += delegate { tb.BackColor = Color.White; };
            if (table.ColumnCount >= 3) table.SetColumnSpan(tb, 2);
            table.Controls.Add(tb, 1, row);
            if (!string.IsNullOrEmpty(hint))
            {
                ToolTip tip = new ToolTip();
                tip.SetToolTip(tb, hint);
            }
            return tb;
        }

        private static TextBox AddPathField(TableLayoutPanel table, string label, string buttonText,
            Action<TextBox> onBrowse, string hint)
        {
            int row = AddAutoRow(table);
            table.Controls.Add(MakeFormLabel(label), 0, row);

            // Flat 3-column row: label | path textbox | browse button
            // No nested containers, so every path row has identical height and alignment.
            TextBox tb = new TextBox();
            tb.Dock = DockStyle.Top;
            tb.Height = 26;
            tb.Margin = new Padding(0, 4, 4, 4);
            tb.TextChanged += delegate { tb.BackColor = Color.White; };
            table.Controls.Add(tb, 1, row);

            Button btn = MakeMiniButton(buttonText);
            btn.Size = new Size(96, 26);
            btn.Margin = new Padding(6, 4, 0, 4);
            btn.Click += delegate { onBrowse(tb); };
            table.Controls.Add(btn, 2, row);

            if (!string.IsNullOrEmpty(hint))
            {
                ToolTip tip = new ToolTip();
                tip.SetToolTip(tb, hint);
            }
            return tb;
        }

        private static void AddCheckBoxField(TableLayoutPanel table, string label, out CheckBox check)
        {
            int row = AddAutoRow(table);
            table.Controls.Add(new Label(), 0, row);
            check = new CheckBox();
            check.Text = label;
            check.AutoSize = true;
            check.Margin = new Padding(0, 6, 4, 4);
            if (table.ColumnCount >= 3) table.SetColumnSpan(check, 2);
            table.Controls.Add(check, 1, row);
        }

        private static void BrowseFolder(TextBox target)
        {
            using (FolderBrowserDialog dlg = new FolderBrowserDialog())
            {
                dlg.Description = "选择目录（网络共享目录可直接手动输入 UNC 路径）";
                string current = Environment.ExpandEnvironmentVariables(target.Text.Trim());
                if (Directory.Exists(current)) dlg.SelectedPath = current;
                if (dlg.ShowDialog() == DialogResult.OK) target.Text = dlg.SelectedPath;
            }
        }

        private void SetStatus(string status, string detail, bool error)
        {
            if (InvokeRequired) { BeginInvoke(new Action(() => SetStatus(status, detail, error))); return; }
            _lblStatus.Text = status;
            _lblStatus.ForeColor = error ? CDanger : (status == "就绪" ? CSuccess : CAccent);
            _lblDetail.Text = detail ?? "";
        }

        private void AppendLogText(string line)
        {
            if (InvokeRequired) { BeginInvoke(new Action(() => AppendLogText(line))); return; }
            if (_rtbLog.Text.StartsWith("日志将在此实时显示"))
                _rtbLog.Clear();
            _rtbLog.AppendText(line + Environment.NewLine);
            _rtbLog.SelectionStart = _rtbLog.TextLength;
            _rtbLog.ScrollToCaret();
            if (_rtbLive != null)
            {
                if (_rtbLive.Text.StartsWith("检测、复制与安装进度会在此实时显示"))
                    _rtbLive.Clear();
                if (_rtbLive.TextLength > 200000)
                {
                    _rtbLive.Select(0, _rtbLive.TextLength - 100000);
                    _rtbLive.SelectedText = "";
                }
                _rtbLive.AppendText(line + Environment.NewLine);
                _rtbLive.SelectionStart = _rtbLive.TextLength;
                _rtbLive.ScrollToCaret();
            }
        }

        private void UpdateHeaderFlags()
        {
            bool admin = InstallerCore.IsElevated();
            _lblAdmin.Text = admin ? "权限: 管理员" : "权限: 普通用户（安装时需提权）";
            _lblAdmin.ForeColor = admin ? Color.FromArgb(187, 247, 208) : Color.FromArgb(254, 240, 138);
            _lblAdmin.BackColor = admin ? Color.FromArgb(20, 83, 68) : Color.FromArgb(113, 79, 28);

            _lblShareState.Text = _shareAvailable ? "共享目录: 已连接" : "共享目录: 未连接/待检测";
            _lblShareState.ForeColor = _shareAvailable ? Color.FromArgb(187, 247, 208) : Color.FromArgb(254, 240, 138);
            _lblShareState.BackColor = _shareAvailable ? Color.FromArgb(20, 83, 68) : Color.FromArgb(113, 79, 28);
        }

        private static void SetEmpty(Control lv, Label empty, bool isEmpty, string message)
        {
            lv.Visible = !isEmpty;
            empty.Visible = isEmpty;
            if (isEmpty) empty.Text = message;
        }

        // ---------------------------- Config handling --------------------------

        private void LoadConfigToForm()
        {
            AppConfig cfg = AppConfig.Load(_configPath);
            _txtShare.Text = cfg.SharePath;
            _txtLocal.Text = cfg.LocalDir;
            _txtRemoteLog.Text = cfg.RemoteLog;
            _txtLogName.Text = cfg.LogName;
            _chkUploadLog.Checked = cfg.UploadLog;
            _txtTimeout.Text = cfg.InstallTimeoutMinutes.ToString(CultureInfo.InvariantCulture);
            _txtRetries.Text = cfg.CopyRetries.ToString(CultureInfo.InvariantCulture);
            _txtLegacyMax.Text = VersionUtil.FormatVersion(cfg.IntelLegacyMax);
            _txtUhd750Max.Text = VersionUtil.FormatVersion(cfg.IntelUhd750Max);
            _txtArcMin.Text = VersionUtil.FormatVersion(cfg.IntelArcMin);
            foreach (KeyValuePair<string, TextBox> kv in _argBoxes)
            {
                kv.Value.Text = cfg.Args.ContainsKey(kv.Key) ? cfg.Args[kv.Key] : "";
            }
        }

        private void SaveConfigFromForm()
        {
            AppConfig cfg = new AppConfig();
            cfg.SharePath = _txtShare.Text.Trim();
            cfg.LocalDir = _txtLocal.Text.Trim();
            cfg.RemoteLog = _txtRemoteLog.Text.Trim();
            cfg.LogName = _txtLogName.Text.Trim();
            cfg.UploadLog = _chkUploadLog.Checked;
            cfg.PingHost = "gjs";

            if (!ValidateRequired(_txtShare, "共享驱动目录不能为空。")) return;
            if (!ValidatePath(_txtShare)) return;
            if (!ValidateRequired(_txtLocal, "本地暂存目录不能为空。")) return;
            if (!ValidatePath(_txtLocal)) return;
            if (cfg.UploadLog && !ValidateRequired(_txtRemoteLog, "启用日志回传时，共享日志路径不能为空。")) return;
            if (!ValidateRequired(_txtLogName, "本地日志文件名不能为空。")) return;
            if (cfg.LogName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            {
                Fail(_txtLogName, "日志文件名包含非法字符。");
                return;
            }

            int timeout, retries;
            if (!int.TryParse(_txtTimeout.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out timeout) || timeout < 1 || timeout > 240)
            {
                Fail(_txtTimeout, "安装超时须为 1 - 240 之间的整数。");
                return;
            }
            cfg.InstallTimeoutMinutes = timeout;
            if (!int.TryParse(_txtRetries.Text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out retries) || retries < 1 || retries > 10)
            {
                Fail(_txtRetries, "复制重试次数须为 1 - 10 之间的整数。");
                return;
            }
            cfg.CopyRetries = retries;

            if (!ValidateVersion(_txtLegacyMax, "老平台 UHD/HD 最高版本")) return;
            if (!ValidateVersion(_txtUhd750Max, "11-14代核显最高版本")) return;
            if (!ValidateVersion(_txtArcMin, "Arc / Core Ultra 最低版本")) return;
            cfg.IntelLegacyMax = VersionUtil.ParseVersion(_txtLegacyMax.Text.Trim());
            cfg.IntelUhd750Max = VersionUtil.ParseVersion(_txtUhd750Max.Text.Trim());
            cfg.IntelArcMin = VersionUtil.ParseVersion(_txtArcMin.Text.Trim());

            cfg.Args.Clear();
            foreach (KeyValuePair<string, TextBox> kv in _argBoxes)
                cfg.Args[kv.Key] = kv.Value.Text.Trim();

            try
            {
                AppConfig.Save(cfg, _configPath);
                AppendLogText("[" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "]   配置已保存: " + _configPath);
                MessageBox.Show(this, "配置已保存并立即生效。", "保存成功", MessageBoxButtons.OK, MessageBoxIcon.Information);
                RefreshData();
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "保存配置失败: " + ex.Message, "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private bool ValidateRequired(TextBox tb, string message)
        {
            if (string.IsNullOrWhiteSpace(tb.Text)) return Fail(tb, message);
            return true;
        }

        private bool ValidatePath(TextBox tb)
        {
            string v = tb.Text.Trim();
            if (v.IndexOfAny(Path.GetInvalidPathChars()) >= 0)
                return Fail(tb, "路径包含非法字符。");
            if (!v.StartsWith(@"\\", StringComparison.Ordinal) && !Path.IsPathRooted(Environment.ExpandEnvironmentVariables(v)))
                return Fail(tb, "请填写完整的 UNC 路径（\\\\服务器\\共享\\目录）或本机绝对路径。");
            return true;
        }

        private bool ValidateVersion(TextBox tb, string field)
        {
            if (!Regex.IsMatch(tb.Text.Trim(), @"^\d+(?:\.\d+)+$"))
                return Fail(tb, field + "格式应为 数字.数字，例如 101.2140。");
            return true;
        }

        private bool Fail(TextBox tb, string message)
        {
            tb.BackColor = CDangerBg;
            tb.Focus();
            MessageBox.Show(this, message, "输入校验失败", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return false;
        }

        // ------------------------------ Workers -------------------------------

        private void WireWorkers()
        {
            _scanWorker.WorkerSupportsCancellation = true;
            _scanWorker.DoWork += ScanWorker_DoWork;
            _scanWorker.RunWorkerCompleted += ScanWorker_Completed;

            _installWorker.WorkerReportsProgress = true;
            _installWorker.WorkerSupportsCancellation = true;
            _installWorker.DoWork += InstallWorker_DoWork;
            _installWorker.ProgressChanged += InstallWorker_Progress;
            _installWorker.RunWorkerCompleted += InstallWorker_Completed;
        }

        private void RefreshData()
        {
            if (_installWorker.IsBusy || _scanWorker.IsBusy) return;
            AppConfig cfg = AppConfig.Load(_configPath);
            _lblSharePath.Text = "共享路径: " + Environment.ExpandEnvironmentVariables(cfg.SharePath);
            SetStatus("检测中...", "正在读取共享目录与本机显卡信息", false);
            _btnInstall.Enabled = false;
            _btnCopyOnly.Enabled = false;
            _btnInstallOnly.Enabled = false;
            AppendLogText("[" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "] 开始检测显卡与共享目录驱动包...");
            _scanWorker.RunWorkerAsync();
        }

        private void ScanWorker_DoWork(object sender, DoWorkEventArgs e)
        {
            AppConfig cfg = AppConfig.Load(_configPath);
            string share = Environment.ExpandEnvironmentVariables(cfg.SharePath);
            bool ok = Directory.Exists(share);
            List<DriverCandidate> cands = ok ? InstallerCore.ScanShare(cfg) : new List<DriverCandidate>();
            List<DetectedGpu> gpus = InstallerCore.DetectGpus(cfg);
            List<DriverCandidate> sel = InstallerCore.SelectDrivers(cfg, cands, gpus, null);
            AppendLogText("[" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "] 检测完成: 共享目录" +
                (ok ? "已连接" : "不可访问") + "，识别 " + cands.Count + " 个驱动包，显卡 " + gpus.Count + " 块");
            e.Result = new object[] { ok, cands, gpus, sel };
        }

        private void ScanWorker_Completed(object sender, RunWorkerCompletedEventArgs e)
        {
            if (e.Error != null)
            {
                _shareAvailable = false;
                UpdateHeaderFlags();
                SetStatus("检测失败", e.Error.Message, true);
                MessageBox.Show(this, "检测失败: " + e.Error.Message, "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
            object[] res = (object[])e.Result;
            _shareAvailable = (bool)res[0];
            _candidates = (List<DriverCandidate>)res[1];
            _gpus = (List<DetectedGpu>)res[2];
            _selected = (List<DriverCandidate>)res[3];
            PopulateViews();
            UpdateHeaderFlags();
            if (!_autoInitialized)
            {
                _autoInitialized = true;
                if (_autoRun)
                {
                    if (!InstallerCore.IsElevated())
                    {
                        MessageBox.Show(this, "自动安装需要管理员权限，请右键以管理员身份运行本程序。",
                            "权限不足", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    }
                    else
                    {
                        StartInstall(true);
                    }
                }
                else
                {
                    ArmAutoCountdown();
                }
            }
        }

        private void PopulateViews()
        {
            _lvGpu.BeginUpdate();
            _lvGpu.Items.Clear();
            foreach (DetectedGpu g in _gpus)
            {
                string range = g.MinVersion != null || g.MaxVersion != null
                    ? VersionUtil.FormatVersion(g.MinVersion) + " ~ " + VersionUtil.FormatVersion(g.MaxVersion) : "不限";
                string[] cells = new string[] {
                    g.Name, "VEN_" + g.VendorId + " / DEV_" + g.DeviceId,
                    g.DriverVersion, g.TierLabel, range
                };
                ListViewItem item = new ListViewItem(cells);
                item.ToolTipText = string.Join("   |   ", cells);
                _lvGpu.Items.Add(item);
            }
            SetEmpty(_lvGpu, _lblEmptyGpu, _gpus.Count == 0,
                "未检测到受支持的 PCI 显卡。请确认显卡已启用，虚拟显示设备会被自动忽略。");
            _lvGpu.EndUpdate();
            FitListViewColumns(_lvGpu);

            _lvShare.BeginUpdate();
            _lvShare.Items.Clear();
            foreach (DriverCandidate c in _candidates.OrderBy(x => x.Family)
                .ThenByDescending(x => x.Version, VersionComparer.Instance)
                .ThenByDescending(x => x.LastWriteUtc))
            {
                string[] cells = new string[] {
                    c.Label, "v" + c.VersionText, c.LastWriteUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm"),
                    (c.Size / (1024.0 * 1024.0)).ToString("0", CultureInfo.InvariantCulture), c.FileName
                };
                ListViewItem item = new ListViewItem(cells);
                item.ToolTipText = string.Join("   |   ", cells);
                _lvShare.Items.Add(item);
            }
            SetEmpty(_lvShare, _lblEmptyShare, _candidates.Count == 0,
                !_shareAvailable
                    ? "无法访问共享目录 " + Environment.ExpandEnvironmentVariables(AppConfig.Load(_configPath).SharePath) + "，请检查网络连接与共享权限。"
                    : "共享目录中未找到可识别的驱动安装包（支持 NVIDIA / AMD / Intel 命名格式）。");
            _lvShare.EndUpdate();
            FitListViewColumns(_lvShare);

            PopulatePlan();
            PopulateLocalDrivers();
        }

        private static string ArgsForFamily(AppConfig cfg, string family)
        {
            if (string.IsNullOrEmpty(family)) return "";
            if (cfg.Args.ContainsKey(family)) return cfg.Args[family];
            foreach (KeyValuePair<string, string> kv in cfg.Args)
            {
                if (kv.Key.Equals(family, StringComparison.OrdinalIgnoreCase)) return kv.Value;
            }
            return "";
        }

        private static string GuessFamilyKey(string fileName)
        {
            if (fileName.IndexOf("gfx_win", StringComparison.OrdinalIgnoreCase) >= 0 ||
                fileName.IndexOf("intel", StringComparison.OrdinalIgnoreCase) >= 0) return "Intel";
            if (fileName.IndexOf("6500", StringComparison.OrdinalIgnoreCase) >= 0) return "AMD_6500XT";
            if (fileName.IndexOf("vega", StringComparison.OrdinalIgnoreCase) >= 0) return "AMD_Vega";
            if (fileName.IndexOf("-win11-b", StringComparison.OrdinalIgnoreCase) >= 0) return "AMD_B";
            if (fileName.IndexOf("-win11-a", StringComparison.OrdinalIgnoreCase) >= 0) return "AMD_A";
            if (fileName.IndexOf("amd", StringComparison.OrdinalIgnoreCase) >= 0 ||
                fileName.IndexOf("adrenalin", StringComparison.OrdinalIgnoreCase) >= 0) return "AMD_A";
            if (Regex.IsMatch(fileName, @"^\d{3}\.\d{2}-desktop", RegexOptions.IgnoreCase) ||
                fileName.IndexOf("nvidia", StringComparison.OrdinalIgnoreCase) >= 0) return "Nvidia";
            return "";
        }

        private void PopulateLocalDrivers()
        {
            AppConfig cfg = AppConfig.Load(_configPath);
            string dir = Environment.ExpandEnvironmentVariables(cfg.LocalDir);
            _lblLocalPath.Text = "本机目录: " + dir;
            _localDrivers.Clear();
            _lvLocal.BeginUpdate();
            _lvLocal.Items.Clear();

            if (Directory.Exists(dir))
            {
                string[] files = Directory.GetFiles(dir, "*.exe");
                Array.Sort(files, StringComparer.OrdinalIgnoreCase);
                foreach (string path in files)
                {
                    FileInfo fi = new FileInfo(path);
                    DriverCandidate match = _candidates.FirstOrDefault(
                        x => x.FileName.Equals(fi.Name, StringComparison.OrdinalIgnoreCase));
                    DriverCandidate local = match != null ? match.Clone() : new DriverCandidate();
                    if (match == null)
                    {
                        local.FileName = fi.Name;
                        local.FullPath = path;
                        local.Size = fi.Length;
                        local.LastWriteUtc = fi.LastWriteTimeUtc;
                        string guessed = GuessFamilyKey(fi.Name);
                        local.Family = guessed;
                        local.Label = string.IsNullOrEmpty(guessed) ? "本地驱动" : guessed;
                        local.VersionText = "-";
                    }
                    local.Args = ArgsForFamily(cfg, local.Family);
                    _localDrivers.Add(local);
                    string[] cells = new string[] {
                        local.FileName,
                        (local.Size / (1024.0 * 1024.0)).ToString("0", CultureInfo.InvariantCulture),
                        fi.LastWriteTime.ToString("yyyy-MM-dd HH:mm")
                    };
                    ListViewItem item = new ListViewItem(cells);
                    item.ToolTipText = local.FileName + "  |  " + FormatSizeMb(local.Size) +
                        "  |  右键可单独安装";
                    _lvLocal.Items.Add(item);
                }
            }
            SetEmpty(_lvLocal, _lblEmptyLocal, _localDrivers.Count == 0,
                "本机 Drivers 文件夹暂无驱动安装包。可点击「仅复制驱动」从共享目录复制；右键驱动包可单独安装。");
            _lvLocal.EndUpdate();
            FitListViewColumns(_lvLocal);
            UpdateActionButtons();
        }

        private void InstallLocalSelected()
        {
            if (_installWorker.IsBusy || _scanWorker.IsBusy) return;
            AppConfig cfg = AppConfig.Load(_configPath);
            string dir = Environment.ExpandEnvironmentVariables(cfg.LocalDir);
            List<DriverCandidate> items = new List<DriverCandidate>();
            foreach (int idx in _lvLocal.SelectedIndices)
            {
                if (idx < 0 || idx >= _localDrivers.Count) continue;
                DriverCandidate c = _localDrivers[idx].Clone();
                c.FullPath = Path.Combine(dir, c.FileName);
                if (!File.Exists(c.FullPath)) continue;
                if (string.IsNullOrEmpty(c.Args)) c.Args = ArgsForFamily(cfg, c.Family);
                items.Add(c);
            }
            if (items.Count == 0)
            {
                MessageBox.Show(this, "请先选中要单独安装的本机驱动包。", "提示",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            _autoArmed = false;
            _autoTimer.Stop();
            _autoBanner.Visible = false;
            _cancelRequested = false;
            _runMode = "LocalFile";
            _btnStop.Enabled = true;
            SetStatus("准备安装...", "正在安装选中的本机驱动包（" + items.Count + " 项）", false);
            _installWorker.RunWorkerAsync(new RunJob { Mode = "LocalFile", Items = items });
        }

        private void PopulatePlan()
        {
            _buildingPlan = true;
            _planChoices.Clear();
            _panelPlan.Controls.Clear();
            AppConfig cfg = AppConfig.Load(_configPath);

            foreach (DetectedGpu g in _gpus)
            {
                string familyKey = g.Family.StartsWith("Intel", StringComparison.Ordinal) ? "Intel" : g.Family;
                List<DriverCandidate> family = _candidates
                    .Where(c => c.Family == familyKey)
                    .OrderByDescending(c => c.Version, VersionComparer.Instance)
                    .ThenByDescending(c => c.LastWriteUtc)
                    .ThenByDescending(c => c.FileName, StringComparer.OrdinalIgnoreCase)
                    .ToList();

                _planChoices.Add(BuildPlanRow(g, family, cfg, familyKey));
            }

            // Dock=Top stacks in reverse z-order, so add from last to first
            for (int i = _planChoices.Count - 1; i >= 0; i--)
                _panelPlan.Controls.Add(_planChoices[i].Row);

            SetEmpty(_panelPlan, _lblEmptyPlan, _gpus.Count == 0,
                "暂无可安装的驱动方案。请先确保共享目录可访问并检测到显卡。");
            _buildingPlan = false;
            SyncSelection();
            ApplyCompactLayout();
        }

        private PlanChoice BuildPlanRow(DetectedGpu g, List<DriverCandidate> family, AppConfig cfg, string familyKey)
        {
            PlanChoice choice = new PlanChoice();
            choice.Gpu = g;

            Panel row = new Panel();
            row.Dock = DockStyle.Top;
            row.Height = 78;
            row.Margin = new Padding(0, 0, 0, 8);
            row.Padding = new Padding(8, 6, 10, 6);
            row.BackColor = CCard;
            row.Paint += delegate(object s, PaintEventArgs pe)
            {
                using (Pen pen = new Pen(CBorder))
                    pe.Graphics.DrawRectangle(pen, 0, 0, row.Width - 1, row.Height - 1);
            };
            Label accent = new Label();
            accent.Dock = DockStyle.Left;
            accent.Width = 3;
            accent.BackColor = CAccent;
            row.Controls.Add(accent);

            TableLayoutPanel grid = new TableLayoutPanel();
            grid.Dock = DockStyle.Fill;
            grid.ColumnCount = 4;
            grid.RowCount = 3;
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 68));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 210));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 150));
            grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 24));
            grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 26));
            grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 16));
            grid.Margin = new Padding(0);
            row.Controls.Add(grid);
            choice.Row = row;

            string range = g.MinVersion != null || g.MaxVersion != null
                ? VersionUtil.FormatVersion(g.MinVersion) + " ~ " + VersionUtil.FormatVersion(g.MaxVersion) : "不限";

            CheckBox chk = new CheckBox();
            chk.Text = "安装";
            chk.Checked = false;
            chk.AutoSize = true;
            chk.Anchor = AnchorStyles.Left;
            chk.Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Bold);
            chk.ForeColor = CText;
            chk.Margin = new Padding(4, 3, 0, 0);
            grid.Controls.Add(chk, 0, 0);
            choice.Check = chk;

            Label lblGpu = new Label();
            lblGpu.Text = g.Name;
            lblGpu.Font = new Font("Microsoft YaHei UI", 9.5F, FontStyle.Bold);
            lblGpu.ForeColor = CText;
            lblGpu.AutoEllipsis = true;
            lblGpu.Dock = DockStyle.Fill;
            lblGpu.TextAlign = ContentAlignment.MiddleLeft;
            _tip.SetToolTip(lblGpu, g.Name + "  |  VEN_" + g.VendorId + " / DEV_" + g.DeviceId + "  |  当前驱动 " + g.DriverVersion);
            grid.Controls.Add(lblGpu, 1, 0);
            grid.SetColumnSpan(lblGpu, 3);

            Label lblVerHint = new Label();
            lblVerHint.Text = "版本";
            lblVerHint.Font = new Font("Microsoft YaHei UI", 8.5F);
            lblVerHint.ForeColor = CMuted;
            lblVerHint.Dock = DockStyle.Fill;
            lblVerHint.TextAlign = ContentAlignment.MiddleLeft;
            grid.Controls.Add(lblVerHint, 0, 1);

            ComboBox cmb = new ComboBox();
            cmb.DropDownStyle = ComboBoxStyle.DropDownList;
            cmb.Dock = DockStyle.Fill;
            cmb.DropDownWidth = 720;
            cmb.Font = new Font("Microsoft YaHei UI", 9F);
            cmb.Margin = new Padding(0, 1, 8, 1);
            grid.Controls.Add(cmb, 1, 1);
            choice.Combo = cmb;

            Label lblRange = new Label();
            lblRange.Text = "兼容: " + range;
            lblRange.Font = new Font("Microsoft YaHei UI", 8.5F);
            lblRange.ForeColor = CMuted;
            lblRange.BackColor = CSubtle;
            lblRange.Padding = new Padding(4, 2, 4, 2);
            lblRange.Dock = DockStyle.Fill;
            lblRange.TextAlign = ContentAlignment.MiddleRight;
            _tip.SetToolTip(lblRange, "兼容驱动版本范围: " + range);
            grid.Controls.Add(lblRange, 3, 1);

            Label lblFile = new Label();
            lblFile.Text = "（无可用驱动包）";
            lblFile.Font = new Font("Microsoft YaHei UI", 8.5F);
            lblFile.ForeColor = CMuted;
            lblFile.AutoEllipsis = true;
            lblFile.Dock = DockStyle.Fill;
            lblFile.TextAlign = ContentAlignment.MiddleLeft;
            lblFile.Margin = new Padding(0, 0, 8, 0);
            grid.Controls.Add(lblFile, 2, 1);
            choice.FileLabel = lblFile;

            Label lblWarn = new Label();
            lblWarn.Text = "";
            lblWarn.Font = new Font("Microsoft YaHei UI", 8.5F);
            lblWarn.ForeColor = CMuted;
            lblWarn.AutoEllipsis = true;
            lblWarn.Dock = DockStyle.Fill;
            lblWarn.TextAlign = ContentAlignment.MiddleLeft;
            grid.Controls.Add(lblWarn, 1, 2);
            grid.SetColumnSpan(lblWarn, 3);
            choice.WarnLabel = lblWarn;

            VersionOption best = null;
            string savedVersion = null;
            string key = g.VendorId + ":" + g.DeviceId;
            if (_lastChoiceVersion.ContainsKey(key)) savedVersion = _lastChoiceVersion[key];

            foreach (DriverCandidate c in family)
            {
                bool compatible = VersionUtil.CompareVersion(c.Version, g.MinVersion) >= 0
                               && VersionUtil.CompareVersion(c.Version, g.MaxVersion) <= 0;
                VersionOption opt = new VersionOption();
                opt.Candidate = c;
                opt.Compatible = compatible;
                opt.IsBest = compatible && best == null;
                choice.Options.Add(opt);
                if (opt.IsBest) best = opt;
                cmb.Items.Add(opt);
                if (savedVersion != null && c.VersionText == savedVersion && compatible) cmb.SelectedItem = opt;
            }
            if (cmb.SelectedIndex < 0 && best != null) cmb.SelectedItem = best;
            chk.Checked = best != null;
            cmb.Enabled = choice.Options.Count > 0;

            chk.CheckedChanged += delegate { OnPlanChanged(choice); };
            cmb.SelectedIndexChanged += delegate { OnPlanChanged(choice); };
            OnPlanChanged(choice);
            return choice;
        }

        private void OnPlanChanged(PlanChoice choice)
        {
            VersionOption opt = choice.Combo.SelectedItem as VersionOption;
            if (opt == null)
            {
                choice.FileLabel.Text = "（无可用驱动包）";
                choice.FileLabel.ForeColor = CMuted;
                _tip.SetToolTip(choice.FileLabel, "");
                choice.WarnLabel.Text = "请检查共享目录驱动包或兼容范围设置";
                choice.WarnLabel.ForeColor = CDanger;
                choice.Check.Enabled = false;
            }
            else
            {
                string sizeText = FormatSizeMb(opt.Candidate.Size);
                choice.FileLabel.Text = opt.Candidate.FileName + "  (" + sizeText + ")";
                choice.FileLabel.ForeColor = CText;
                _tip.SetToolTip(choice.FileLabel, opt.Candidate.FullPath + "  |  大小 " + sizeText);
                if (!opt.Compatible)
                {
                    choice.WarnLabel.Text = "! 超出该显卡兼容范围，可能安装失败或不受支持（" + sizeText + "）";
                    choice.WarnLabel.ForeColor = CDanger;
                }
                else
                {
                    choice.WarnLabel.Text = "文件大小: " + sizeText + "  |  修改时间: " +
                        opt.Candidate.LastWriteUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
                    choice.WarnLabel.ForeColor = CMuted;
                }
                choice.Check.Enabled = true;
                if (choice.Check.Checked) _lastChoiceVersion[choice.Key] = opt.Candidate.VersionText;
            }
            if (!_buildingPlan) SyncSelection();
        }

        private void SyncSelection()
        {
            _selected.Clear();
            AppConfig cfg = AppConfig.Load(_configPath);
            foreach (PlanChoice choice in _planChoices)
            {
                if (!choice.Check.Checked) continue;
                DriverCandidate c = choice.SelectedDriver;
                if (c == null) continue;
                if (_selected.Any(x => x.FullPath.Equals(c.FullPath, StringComparison.OrdinalIgnoreCase))) continue;
                DriverCandidate copy = c.Clone();
                string familyKey = choice.Gpu.Family.StartsWith("Intel", StringComparison.Ordinal) ? "Intel" : choice.Gpu.Family;
                copy.Args = cfg.Args.ContainsKey(familyKey) ? cfg.Args[familyKey]
                          : cfg.Args.ContainsKey(choice.Gpu.Family) ? cfg.Args[choice.Gpu.Family] : "";
                _selected.Add(copy);
            }
            UpdateActionButtons();
            _lblPlanCount.Text = string.Format(CultureInfo.InvariantCulture, "已选 {0} / {1} 项", _selected.Count, _planChoices.Count);
            SetStatus("就绪",
                string.Format(CultureInfo.InvariantCulture, "显卡 {0} 块 | 共享驱动包 {1} 个 | 已勾选 {2} 个 | 本机已有 {3} 个",
                    _gpus.Count, _candidates.Count, _selected.Count, _localDrivers.Count), false);
        }

        private void UpdateActionButtons()
        {
            bool busy = _installWorker.IsBusy || _scanWorker.IsBusy;
            _btnInstall.Enabled = !busy && _shareAvailable && _selected.Count > 0;
            _btnCopyOnly.Enabled = !busy && _shareAvailable && _selected.Count > 0;
            _btnInstallOnly.Enabled = !busy && _localDrivers.Count > 0;
        }

        // ------------------------ Auto-start countdown -----------------------

        private void ArmAutoCountdown()
        {
            if (_selected.Count == 0 || _installWorker.IsBusy)
            {
                _autoBanner.Visible = false;
                return;
            }
            _autoArmed = true;
            _autoDeadline = DateTime.UtcNow.AddSeconds(3);
            _autoTimer.Start();
            _autoBanner.Visible = true;
            AutoTimer_Tick();
        }

        private void AutoTimer_Tick()
        {
            if (!_autoArmed) return;
            double left = (_autoDeadline - DateTime.UtcNow).TotalSeconds;
            if (left <= 0)
            {
                _autoArmed = false;
                _autoTimer.Stop();
                _autoBanner.Visible = false;
                AutoStartInstall();
                return;
            }
            _lblAuto.Text = string.Format(CultureInfo.InvariantCulture,
                "{0:0.0} 秒后无操作将自动开始安装已勾选的 {1} 个驱动（移动鼠标、按键或点击任意位置即取消）",
                left, _selected.Count);
        }

        private void CancelAutoStart(string reason)
        {
            if (!_autoArmed) return;
            _autoArmed = false;
            _autoTimer.Stop();
            _autoBanner.Visible = false;
            SetStatus("已取消自动开始", reason + "，请手动选择版本并点击「开始安装」", false);
        }

        private void AutoStartInstall()
        {
            if (_installWorker.IsBusy || _scanWorker.IsBusy) return;
            if (_selected.Count == 0)
            {
                SetStatus("就绪", "未勾选任何驱动，已跳过自动安装", false);
                return;
            }
            StartInstall(true);
        }

        private void CheckMouseMove(Point screen)
        {
            if (_lastMouse != Point.Empty && _autoArmed &&
                (Math.Abs(screen.X - _lastMouse.X) > 4 || Math.Abs(screen.Y - _lastMouse.Y) > 4))
                CancelAutoStart("检测到鼠标移动");
            _lastMouse = screen;
        }

        private void BindActivityCancel(Control.ControlCollection controls)
        {
            foreach (Control c in controls)
            {
                c.MouseMove += delegate { CheckMouseMove(Control.MousePosition); };
                c.MouseDown += delegate { CancelAutoStart("检测到鼠标操作"); };
                c.KeyDown += delegate { CancelAutoStart("检测到键盘操作"); };
                c.MouseWheel += delegate { CancelAutoStart("检测到滚轮操作"); };
                if (c.HasChildren) BindActivityCancel(c.Controls);
            }
        }

        protected override void WndProc(ref Message m)
        {
            if (_autoArmed)
            {
                int msg = m.Msg;
                if (msg == 0x0201 || msg == 0x0204 || msg == 0x0100 || msg == 0x020A || msg == 0x0207)
                    CancelAutoStart("检测到用户操作");
                else if (msg == 0x0200)
                {
                    long lp = m.LParam.ToInt64();
                    int x = unchecked((short)(lp & 0xFFFF));
                    int y = unchecked((short)((lp >> 16) & 0xFFFF));
                    CheckMouseMove(PointToScreen(new Point(x, y)));
                }
            }
            base.WndProc(ref m);
        }

        private void StartCopyOnly()
        {
            AppConfig cfg = AppConfig.Load(_configPath);
            string share = Environment.ExpandEnvironmentVariables(cfg.SharePath);
            if (!Directory.Exists(share))
            {
                MessageBox.Show(this, "无法访问共享目录:\n" + share + "\n\n请检查网络连接与共享权限。",
                    "共享目录不可用", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
            if (_selected.Count == 0)
            {
                MessageBox.Show(this, "请先勾选要复制的驱动。", "无可复制项",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            string list = string.Join("\n", _selected.Select(c => "  • " + c.FileName).ToArray());
            DialogResult r = MessageBox.Show(this,
                "即将从共享目录复制以下驱动到本机 Drivers 文件夹（不执行安装）:\n\n" + list + "\n\n是否继续？",
                "确认复制", MessageBoxButtons.YesNo, MessageBoxIcon.Information);
            if (r != DialogResult.Yes) return;

            _runMode = "CopyOnly";
            _cancelRequested = false;
            _btnInstall.Enabled = false;
            _btnCopyOnly.Enabled = false;
            _btnInstallOnly.Enabled = false;
            _btnStop.Enabled = true;
            SetStatus("准备复制...", "正在从共享目录复制驱动包", false);
            _installWorker.RunWorkerAsync(new RunJob { Mode = "CopyOnly", Items = _selected.ToList() });
        }

        private void StartInstallOnly()
        {
            AppConfig cfg = AppConfig.Load(_configPath);
            string localDir = Environment.ExpandEnvironmentVariables(cfg.LocalDir);
            List<DriverCandidate> items = new List<DriverCandidate>();

            if (_lvLocal.SelectedIndices.Count > 0)
            {
                foreach (int idx in _lvLocal.SelectedIndices)
                {
                    if (idx >= 0 && idx < _localDrivers.Count)
                        items.Add(_localDrivers[idx].Clone());
                }
            }
            else
            {
                List<string> missing = new List<string>();
                foreach (DriverCandidate c in _selected)
                {
                    string localPath = Path.Combine(localDir, c.FileName);
                    if (File.Exists(localPath))
                    {
                        DriverCandidate copy = c.Clone();
                        copy.FullPath = localPath;
                        copy.Args = ArgsForFamily(cfg, c.Family);
                        items.Add(copy);
                    }
                    else missing.Add(c.FileName);
                }
                if (missing.Count > 0)
                {
                    MessageBox.Show(this,
                        "本机 Drivers 文件夹缺少以下驱动包，请先点击「仅复制驱动」:\n\n" +
                        string.Join("\n", missing.ToArray()), "缺少本地驱动包",
                        MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
            }

            if (items.Count == 0)
            {
                MessageBox.Show(this,
                    "请在本机驱动列表中选中要安装的驱动包，或在“③ 勾选安装项与选择版本”中勾选驱动。",
                    "无可安装项", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            if (!InstallerCore.IsElevated())
            {
                MessageBox.Show(this, "安装驱动需要管理员权限。\n请右键以管理员身份运行本程序后，再点击「仅安装驱动」。",
                    "需要管理员权限", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }
            string list = string.Join("\n", items.Select(c => "  • " + c.FileName).ToArray());
            DialogResult r = MessageBox.Show(this,
                "即将安装本机 Drivers 文件夹中的以下驱动:\n\n" + list +
                "\n\n安装期间屏幕可能短暂闪烁或黑屏，请保存正在编辑的文件。\n是否继续？",
                "确认安装", MessageBoxButtons.YesNo, MessageBoxIcon.Information);
            if (r != DialogResult.Yes) return;

            _runMode = "InstallOnly";
            _cancelRequested = false;
            _btnInstall.Enabled = false;
            _btnCopyOnly.Enabled = false;
            _btnInstallOnly.Enabled = false;
            _btnStop.Enabled = true;
            SetStatus("准备安装...", "正在启动本机驱动安装程序", false);
            _installWorker.RunWorkerAsync(new RunJob { Mode = "InstallOnly", Items = items });
        }

        private void StartInstall(bool autoConfirmed)
        {
            AppConfig cfg = AppConfig.Load(_configPath);
            string share = Environment.ExpandEnvironmentVariables(cfg.SharePath);
            if (!Directory.Exists(share))
            {
                MessageBox.Show(this, "无法访问共享目录:\n" + share + "\n\n请检查网络连接与共享权限，或在“配置设置”中修正路径。",
                    "共享目录不可用", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
            if (_selected.Count == 0)
            {
                MessageBox.Show(this, "当前没有可安装的驱动方案，请先刷新检测。", "无可安装项",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            if (!InstallerCore.IsElevated())
            {
                if (!autoConfirmed)
                {
                    DialogResult r = MessageBox.Show(this,
                        "安装显卡驱动需要管理员权限。\n\n是否请求系统提权并在提权后自动继续安装？",
                        "需要管理员权限", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                    if (r != DialogResult.Yes) return;
                }
                try
                {
                    ProcessStartInfo psi = new ProcessStartInfo(Application.ExecutablePath, "/auto");
                    psi.Verb = "runas";
                    psi.UseShellExecute = true;
                    Process.Start(psi);
                    Close();
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this, "提权失败: " + ex.Message + "\n\n请右键以管理员身份运行本程序。",
                        "提权失败", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
                return;
            }

            if (!autoConfirmed)
            {
                string list = string.Join("\n", _selected.Select(c =>
                {
                    bool warn = _planChoices.Any(p => p.Check.Checked && p.SelectedDriver != null &&
                        p.SelectedDriver.FullPath.Equals(c.FullPath, StringComparison.OrdinalIgnoreCase) && !p.Compatible);
                    return "  • " + c.Family + "  v" + c.VersionText + "  " + c.FileName + (warn ? "  [超出兼容范围!]" : "");
                }).ToArray());
                DialogResult r = MessageBox.Show(this,
                    "即将安装以下已勾选驱动:\n\n" + list +
                    "\n\n安装期间屏幕可能短暂闪烁或黑屏，请保存正在编辑的文件。\n是否继续？",
                    "确认安装", MessageBoxButtons.YesNo, MessageBoxIcon.Information);
                if (r != DialogResult.Yes) return;
            }

            _runMode = "Full";
            _cancelRequested = false;
            _btnInstall.Enabled = false;
            _btnCopyOnly.Enabled = false;
            _btnInstallOnly.Enabled = false;
            _btnStop.Enabled = true;
            SetStatus("准备安装...", "正在复制驱动包", false);
            _installWorker.RunWorkerAsync(new RunJob { Mode = "Full", Items = _selected.ToList() });
        }

        private void InstallWorker_DoWork(object sender, DoWorkEventArgs e)
        {
            BackgroundWorker worker = (BackgroundWorker)sender;
            AppConfig cfg = AppConfig.Load(_configPath);
            string localDir = Environment.ExpandEnvironmentVariables(cfg.LocalDir);
            Directory.CreateDirectory(localDir);
            string logFile = InstallerCore.GetLocalLogPath(cfg);
            Action<string> log = msg => LogStep(logFile, msg, false, worker);
            Action<string> warn = msg => LogStep(logFile, msg, true, worker);
            RunJob job = e.Argument as RunJob ?? new RunJob { Mode = "Full", Items = new List<DriverCandidate>() };
            bool isLocalFile = job.Mode == "LocalFile";
            bool doCopy = !isLocalFile && (job.Mode == "Full" || job.Mode == "CopyOnly");
            bool doInstall = isLocalFile || job.Mode == "Full" || job.Mode == "InstallOnly";
            _lastLoggedPct = -1;

            log("================================================================");
            log("GPU 驱动自动安装程序 v" + Version + " [GUI 图形界面]");
            log("时间: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " | 管理员: " + InstallerCore.IsElevated());
            log("模式: " + (isLocalFile ? "单独安装本机驱动" : job.Mode == "CopyOnly" ? "仅复制驱动" : job.Mode == "InstallOnly" ? "仅安装驱动" : "复制并安装"));
            log("共享目录: " + cfg.SharePath);
            log("本地目录: " + localDir);

            List<DriverCandidate> candidates = InstallerCore.ScanShare(cfg);
            log("共享目录扫描完成，识别到 " + candidates.Count + " 个有效驱动包");
            List<DetectedGpu> gpus = InstallerCore.DetectGpus(cfg);
            log("检测到 " + gpus.Count + " 块 PCI 显卡");
            foreach (DetectedGpu g in gpus)
                log("  " + g.Name + " | VEN_" + g.VendorId + " DEV_" + g.DeviceId + " | 当前驱动 " + g.DriverVersion + " | " + g.TierLabel);

            List<DriverCandidate> selected = job.Items ?? new List<DriverCandidate>();
            if (selected.Count == 0)
            {
                warn("没有可处理的驱动包，已终止。");
                e.Result = 0;
                return;
            }
            foreach (DriverCandidate c in selected)
                log("用户选择: " + c.Label + " -> " + c.FileName + " (v" + c.VersionText + ")");

            int failures = 0;
            foreach (DriverCandidate c in selected)
            {
                if (_cancelRequested) { warn("用户已取消，停止后续操作。"); break; }
                string localPath = isLocalFile ? c.FullPath : Path.Combine(localDir, c.FileName);
                log(">>> 开始处理 " + c.Label + " : " + c.FileName);
                if (doCopy)
                {
                    try
                    {
                        worker.ReportProgress(0, "复制 " + c.FileName);
                        InstallerCore.CopyDriver(c.FullPath, localPath, cfg.CopyRetries,
                            pct => worker.ReportProgress(pct, "复制 " + c.FileName),
                            msg => log(msg));
                        log("驱动复制完成: " + localPath);
                    }
                    catch (Exception ex)
                    {
                        warn("复制失败: " + ex.Message);
                        failures++;
                        continue;
                    }
                }
                else
                {
                    if (!File.Exists(localPath))
                    {
                        warn("本机缺少驱动包: " + localPath + "，请先点击「仅复制驱动」");
                        failures++;
                        continue;
                    }
                    log("使用本机已有驱动包: " + localPath);
                }

                if (!doInstall)
                {
                    log("已复制到本机 Drivers，跳过安装（仅复制模式）。");
                    continue;
                }
                if (_cancelRequested) { warn("用户已取消，未启动安装程序。"); break; }
                worker.ReportProgress(-1, "安装 " + c.FileName);
                int code = InstallerCore.RunInstaller(localPath, c.Args, cfg.InstallTimeoutMinutes, msg => log(msg));
                if (code == 0) log("安装程序正常结束 (退出码 0): " + c.FileName);
                else if (code == 3018436 || code == 1648 || code == 3010)
                    warn("安装程序返回需要重启 (退出码 " + code + ")，请择机重启计算机。");
                else
                {
                    warn("安装程序异常结束 (退出码 " + code + "): " + c.FileName);
                    failures++;
                }
            }

            if (doInstall)
            {
                log("安装后显卡状态:");
                foreach (DetectedGpu g in InstallerCore.DetectGpus(cfg))
                    log("  " + g.Name + " | " + g.DriverVersion + " | " + g.Status);
            }
            InstallerCore.AppendRemoteLog(cfg, logFile, AppendLogText);
            log(failures == 0
                ? (doInstall ? "全部完成。若驱动提示需要重启，请手动重启以生效。" : "复制全部完成，驱动包已保存在本机 Drivers 文件夹。")
                : "完成，但有 " + failures + " 项失败，请查看上方日志。");
            e.Result = failures;
        }

        private void LogStep(string logFile, string message, bool warning, BackgroundWorker worker)
        {
            InstallerCore.AppendLog(logFile, message, warning, AppendLogText);
            if (warning) worker.ReportProgress(-2, message);
        }

        private void InstallWorker_Progress(object sender, ProgressChangedEventArgs e)
        {
            string text = e.UserState as string ?? "";
            if (e.ProgressPercentage >= 0)
            {
                int pct = Math.Min(100, Math.Max(0, e.ProgressPercentage));
                _progress.Style = ProgressBarStyle.Blocks;
                _progress.Value = pct;
                SetStatus("复制中 " + pct + "%", text, false);
                if (pct - _lastLoggedPct >= 10 || pct == 100)
                {
                    _lastLoggedPct = pct;
                    AppendLogText("[" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "] 复制进度 " + pct + "% - " + text);
                }
            }
            else if (e.ProgressPercentage == -1)
            {
                _lastLoggedPct = -1;
                _progress.Style = ProgressBarStyle.Marquee;
                SetStatus("安装中...", text + "（请等待，可能需要数分钟）", false);
            }
            else
            {
                _progress.Style = ProgressBarStyle.Marquee;
                SetStatus("注意", text, true);
            }
        }

        private void InstallWorker_Completed(object sender, RunWorkerCompletedEventArgs e)
        {
            _btnStop.Enabled = false;
            _progress.Style = ProgressBarStyle.Blocks;
            _progress.Value = 0;
            bool copyOnly = _runMode == "CopyOnly";
            string okTitle = copyOnly ? "复制完成" : "安装完成";
            if (e.Error != null)
            {
                SetStatus(copyOnly ? "复制失败" : "安装失败", e.Error.Message, true);
                AppendLogText("[" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "] ! 操作过程发生异常: " + e.Error.Message);
                MessageBox.Show(this, "操作过程发生异常: " + e.Error.Message, "错误", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            else
            {
                int failures = (int)(e.Result ?? 0);
                if (failures == 0)
                {
                    SetStatus(okTitle,
                        copyOnly ? "驱动包已复制到本机 Drivers 文件夹，尚未安装" : "所有选中的驱动均已成功安装，如提示请重启计算机",
                        false);
                    MessageBox.Show(this,
                        copyOnly
                            ? "驱动包已全部复制到本机 Drivers 文件夹。\n\n如需安装，可点击「仅安装驱动」或勾选后点击「开始安装」。"
                            : "驱动安装流程已全部完成。\n\n如安装程序提示需要重启，请保存工作后重启计算机以生效。",
                        okTitle, MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                else
                {
                    SetStatus("部分失败", failures + " 项失败，请查看实时日志了解详情", true);
                    MessageBox.Show(this, "操作完成，但有 " + failures + " 项失败。\n请查看实时日志或“运行日志”了解具体原因。",
                        "部分失败", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
            PopulateLocalDrivers();
            RefreshData();
        }
    }

    // Command-line entry points embedded in the GUI executable:
    //   GPUDriverAutoInstallGUI.exe copy     - copy matching latest drivers only
    //   GPUDriverAutoInstallGUI.exe install  - install already-copied drivers only
    internal static class CliCommands
    {
        private const string CliVersion = "1.0.0.20261226";
        private const int AttachParentProcess = -1;

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool AttachConsole(int dwProcessId);

        internal sealed class Options
        {
            public string Mode;
            public string SharePath;
            public string LocalDir;
            public bool DryRun;
            public bool NoUploadLog;
            public bool Elevate;
            public string OutFile;
            public string Error;
        }

        private sealed class ConsoleLog
        {
            private readonly string _logFile;
            private readonly string _outFile;

            public ConsoleLog(string logFile, string outFile)
            {
                _logFile = logFile;
                _outFile = outFile;
            }

            public void Write(string message, bool warning)
            {
                string line = "[" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "] " + (warning ? "! " : "  ") + message;
                Console.WriteLine(line);
                if (!string.IsNullOrEmpty(_logFile))
                {
                    try { File.AppendAllText(_logFile, line + Environment.NewLine, new UTF8Encoding(true)); }
                    catch { }
                }
                if (!string.IsNullOrEmpty(_outFile))
                {
                    try { File.AppendAllText(_outFile, line + "\r\n", new UTF8Encoding(false)); }
                    catch { }
                }
            }
        }

        private static string NormalizeCommand(string token)
        {
            if (token == null) return "";
            return token.Trim().TrimStart('-', '/').Trim().ToLowerInvariant();
        }

        public static bool TryParse(string[] args, out Options opt)
        {
            opt = null;
            if (args == null || args.Length == 0) return false;
            string cmd = NormalizeCommand(args[0]);
            string mode = null;
            if (cmd == "copy" || cmd == "copyonly" || cmd == "copy-only") mode = "copy";
            else if (cmd == "install" || cmd == "installonly" || cmd == "install-only") mode = "install";
            else if (cmd == "help" || cmd == "h" || cmd == "?") mode = "help";
            else return false;

            opt = new Options();
            opt.Mode = mode;

            for (int i = 1; i < args.Length; i++)
            {
                string a = args[i] ?? "";
                string key = a;
                string val = null;
                int eq = a.IndexOf('=');
                if (a.StartsWith("--", StringComparison.Ordinal) && eq > 2)
                {
                    key = a.Substring(0, eq);
                    val = a.Substring(eq + 1);
                }
                key = key.Trim().ToLowerInvariant();
                if (key == "--share" || key == "--local" || key == "--out-file")
                {
                    if (val == null)
                    {
                        if (i + 1 >= args.Length)
                        {
                            opt.Error = "参数 " + key + " 缺少路径值";
                            return true;
                        }
                        val = args[++i];
                    }
                    if (val.Length == 0)
                    {
                        opt.Error = "参数 " + key + " 的路径值不能为空";
                        return true;
                    }
                    if (key == "--share") opt.SharePath = val;
                    else if (key == "--local") opt.LocalDir = val;
                    else opt.OutFile = val;
                }
                else if (key == "--dry-run" || key == "-n" || key == "/dry-run")
                {
                    opt.DryRun = true;
                }
                else if (key == "--no-upload-log")
                {
                    opt.NoUploadLog = true;
                }
                else if (key == "--elevate")
                {
                    opt.Elevate = true;
                }
                else if (key == "--help" || key == "-h" || key == "/?" || key == "-?" || key == "?")
                {
                    opt.Mode = "help";
                }
                else
                {
                    opt.Error = "未知参数: " + a;
                    return true;
                }
            }
            return true;
        }

        public static int Run(Options opt)
        {
            try { AttachConsole(AttachParentProcess); }
            catch { }

            if (!string.IsNullOrEmpty(opt.Error))
            {
                Console.WriteLine("参数错误: " + opt.Error);
                Console.WriteLine();
                PrintUsage();
                return 2;
            }
            if (opt.Mode == "help")
            {
                PrintUsage();
                return 0;
            }
            try
            {
                return Execute(opt);
            }
            catch (Exception ex)
            {
                Console.WriteLine("运行异常: " + ex.Message);
                return 7;
            }
        }

        private static void PrintUsage()
        {
            Console.WriteLine("GPU 驱动自动安装程序 v" + CliVersion + " - 命令行用法");
            Console.WriteLine();
            Console.WriteLine("  GPUDriverAutoInstallGUI.exe                       启动图形界面");
            Console.WriteLine("  GPUDriverAutoInstallGUI.exe copy [选项]           仅复制：检测显卡，从共享目录复制匹配的最新兼容驱动到本机 Drivers 文件夹（不安装）");
            Console.WriteLine("  GPUDriverAutoInstallGUI.exe install [选项]        仅安装：安装本机 Drivers 文件夹中已复制好的匹配驱动（不重新复制）");
            Console.WriteLine("  GPUDriverAutoInstallGUI.exe help                  显示本帮助");
            Console.WriteLine();
            Console.WriteLine("选项:");
            Console.WriteLine("  --share <路径>      临时覆盖配置中的共享目录");
            Console.WriteLine("  --local <目录>      临时覆盖配置中的本机 Drivers 目录");
            Console.WriteLine("  --dry-run           仅显示检测与选型计划，不实际复制或安装");
            Console.WriteLine("  --elevate           install 时若当前不是管理员，自动弹出 UAC 提权并等待完成");
            Console.WriteLine("  --no-upload-log     不把运行日志同步到共享目录");
            Console.WriteLine();
            Console.WriteLine("退出码: 0 成功 | 1 部分或全部失败 | 2 参数错误 | 3 未检测到受支持的显卡 | 4 需要管理员权限或提权被取消");
            Console.WriteLine("        5 共享目录不可访问 | 6 无可用驱动方案或本机缺少驱动包 | 7 运行异常");
            Console.WriteLine();
            Console.WriteLine("示例:");
            Console.WriteLine("  GPUDriverAutoInstallGUI.exe copy");
            Console.WriteLine("  GPUDriverAutoInstallGUI.exe copy --dry-run");
            Console.WriteLine("  GPUDriverAutoInstallGUI.exe copy --share \"\\\\gjs\\技术共享文件夹\\_Drivers\\GPU\" --local \"D:\\Drivers\"");
            Console.WriteLine("  GPUDriverAutoInstallGUI.exe install --elevate");
        }

        private static int Execute(Options opt)
        {
            string configPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "GPUDriverAutoInstall.ini");
            AppConfig cfg = AppConfig.Load(configPath);
            if (!string.IsNullOrEmpty(opt.SharePath)) cfg.SharePath = opt.SharePath;
            if (!string.IsNullOrEmpty(opt.LocalDir)) cfg.LocalDir = opt.LocalDir;
            if (opt.NoUploadLog) cfg.UploadLog = false;

            string share = Environment.ExpandEnvironmentVariables(cfg.SharePath);
            string localDir = Environment.ExpandEnvironmentVariables(cfg.LocalDir);
            string logFile = opt.DryRun ? null : InstallerCore.GetLocalLogPath(cfg);
            ConsoleLog log = new ConsoleLog(logFile, opt.OutFile);
            bool isCopy = opt.Mode == "copy";

            log.Write("GPU 驱动自动安装程序 v" + CliVersion + " (命令行)", false);
            log.Write("命令: " + (isCopy ? "copy（仅复制驱动）" : "install（仅安装驱动）") + (opt.DryRun ? " [dry-run]" : ""), false);
            log.Write("时间: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + " | 管理员: " + (InstallerCore.IsElevated() ? "是" : "否"), false);
            log.Write("共享目录: " + share, false);
            log.Write("本机目录: " + localDir, false);

            if (!Directory.Exists(share))
            {
                log.Write("错误: 无法访问共享目录: " + share + "。请检查网络连接与共享权限。", true);
                return 5;
            }

            List<DriverCandidate> candidates = InstallerCore.ScanShare(cfg);
            List<DetectedGpu> gpus = InstallerCore.DetectGpus(cfg);
            log.Write("共享目录扫描完成，识别到 " + candidates.Count + " 个有效驱动包", false);
            log.Write("检测到 " + gpus.Count + " 块 PCI 显卡", false);
            foreach (DetectedGpu g in gpus)
                log.Write("  " + g.Name + " | VEN_" + g.VendorId + " DEV_" + g.DeviceId + " | 当前驱动 " + g.DriverVersion + " | " + g.TierLabel, false);

            if (gpus.Count == 0)
            {
                log.Write("错误: 未检测到受支持的 PCI 显卡。", true);
                return 3;
            }

            List<DriverCandidate> selected = InstallerCore.SelectDrivers(cfg, candidates, gpus, msg => log.Write(msg, false));
            if (selected.Count == 0)
            {
                log.Write("错误: 没有与当前显卡匹配的兼容驱动方案。", true);
                return 6;
            }

            int code = isCopy ? RunCopy(opt, cfg, log, selected, localDir) : RunInstall(opt, cfg, log, selected, localDir, logFile);
            return code;
        }

        private static void SyncRemoteLog(AppConfig cfg, string logFile, ConsoleLog log)
        {
            if (string.IsNullOrEmpty(logFile) || !cfg.UploadLog) return;
            try
            {
                InstallerCore.AppendRemoteLog(cfg, logFile, msg => log.Write(msg, false));
            }
            catch (Exception ex)
            {
                log.Write("! 日志同步至共享目录失败（不影响结果）: " + ex.Message, true);
            }
        }

        private static int RunCopy(Options opt, AppConfig cfg, ConsoleLog log, List<DriverCandidate> selected, string localDir)
        {
            log.Write("计划复制以下驱动到本机 Drivers 文件夹（不执行安装）:", false);
            foreach (DriverCandidate c in selected)
                log.Write("  " + c.Label + " v" + c.VersionText + " -> " + c.FileName + "  (来源: " + c.FullPath + ")", false);

            if (opt.DryRun)
            {
                log.Write("dry-run: 仅显示计划，未执行复制。", false);
                return 0;
            }

            Directory.CreateDirectory(localDir);
            int failures = 0;
            foreach (DriverCandidate c in selected)
            {
                string localPath = Path.Combine(localDir, c.FileName);
                log.Write(">>> 开始复制 " + c.FileName, false);
                try
                {
                    InstallerCore.CopyDriver(c.FullPath, localPath, cfg.CopyRetries, null, msg => log.Write(msg, false));
                    log.Write("驱动复制完成: " + localPath, false);
                }
                catch (Exception ex)
                {
                    log.Write("复制失败: " + ex.Message, true);
                    failures++;
                }
            }

            log.Write(failures == 0
                ? "全部复制完成，驱动包已保存在本机 Drivers 文件夹。"
                : "复制结束，但有 " + failures + " 项失败。", failures != 0);
            SyncRemoteLog(cfg, InstallerCore.GetLocalLogPath(cfg), log);
            return failures == 0 ? 0 : 1;
        }

        private static int RunInstall(Options opt, AppConfig cfg, ConsoleLog log, List<DriverCandidate> selected, string localDir, string logFile)
        {
            List<DriverCandidate> items = new List<DriverCandidate>();
            List<string> missing = new List<string>();
            log.Write("计划安装本机 Drivers 文件夹中的以下驱动:", false);
            foreach (DriverCandidate c in selected)
            {
                string localPath = Path.Combine(localDir, c.FileName);
                if (File.Exists(localPath))
                {
                    DriverCandidate copy = c.Clone();
                    copy.FullPath = localPath;
                    copy.Args = c.Args ?? "";
                    items.Add(copy);
                    log.Write("  " + c.Label + " v" + c.VersionText + " -> " + localPath, false);
                }
                else
                {
                    missing.Add(c.FileName);
                    log.Write("  本机缺少驱动包: " + localPath, true);
                }
            }

            if (missing.Count > 0)
            {
                log.Write("错误: 本机缺少 " + missing.Count + " 个驱动包，请先执行 copy 命令复制驱动。", true);
                return 6;
            }

            if (opt.DryRun)
            {
                if (!InstallerCore.IsElevated())
                    log.Write("提示: 当前不是管理员，实际执行 install 需要管理员权限（可用 --elevate 自动提权）。", true);
                log.Write("dry-run: 仅显示计划，未执行安装。", false);
                return 0;
            }

            if (!InstallerCore.IsElevated())
            {
                if (opt.Elevate)
                    return Elevate(opt, log);
                log.Write("错误: 安装驱动需要管理员权限。请以管理员身份运行命令行，或附加 --elevate 参数自动提权。", true);
                return 4;
            }

            int failures = 0;
            foreach (DriverCandidate c in items)
            {
                log.Write(">>> 开始安装 " + c.FileName, false);
                try
                {
                    int code = InstallerCore.RunInstaller(c.FullPath, c.Args, cfg.InstallTimeoutMinutes, msg => log.Write(msg, false));
                    if (code == 0)
                        log.Write("安装程序正常结束 (退出码 0): " + c.FileName, false);
                    else if (code == 3018436 || code == 1648 || code == 3010)
                        log.Write("安装程序返回需要重启 (退出码 " + code + ")，请择机重启计算机。", true);
                    else
                    {
                        log.Write("安装程序异常结束 (退出码 " + code + "): " + c.FileName, true);
                        failures++;
                    }
                }
                catch (Exception ex)
                {
                    log.Write("启动安装程序失败: " + ex.Message, true);
                    failures++;
                }
            }

            log.Write("安装后显卡状态:", false);
            try
            {
                foreach (DetectedGpu g in InstallerCore.DetectGpus(cfg))
                    log.Write("  " + g.Name + " | " + g.DriverVersion + " | " + g.Status, false);
            }
            catch (Exception ex)
            {
                log.Write("读取安装后显卡状态失败: " + ex.Message, true);
            }

            log.Write(failures == 0
                ? "安装流程已全部完成。若驱动提示需要重启，请重启计算机以生效。"
                : "安装结束，但有 " + failures + " 项失败。", failures != 0);
            SyncRemoteLog(cfg, logFile, log);
            return failures == 0 ? 0 : 1;
        }

        private static string QuoteArg(string value)
        {
            if (value == null) return "\"\"";
            if (value.Length > 0 && value.IndexOfAny(new char[] { ' ', '\t', '"' }) < 0) return value;
            return "\"" + value.Replace("\"", "\\\"") + "\"";
        }

        private static int Elevate(Options opt, ConsoleLog log)
        {
            string outFile = Path.Combine(Path.GetTempPath(), "GPUDriverAutoInstall_cli_" + Guid.NewGuid().ToString("N") + ".txt");
            StringBuilder sb = new StringBuilder();
            sb.Append("install");
            if (!string.IsNullOrEmpty(opt.SharePath)) sb.Append(" --share ").Append(QuoteArg(opt.SharePath));
            if (!string.IsNullOrEmpty(opt.LocalDir)) sb.Append(" --local ").Append(QuoteArg(opt.LocalDir));
            if (opt.NoUploadLog) sb.Append(" --no-upload-log");
            sb.Append(" --out-file ").Append(QuoteArg(outFile));

            log.Write("当前不是管理员，正在请求 UAC 提权并等待安装完成...", false);
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(Application.ExecutablePath, sb.ToString());
                psi.UseShellExecute = true;
                psi.Verb = "runas";
                psi.WindowStyle = ProcessWindowStyle.Hidden;
                psi.WorkingDirectory = Environment.CurrentDirectory;
                using (Process p = Process.Start(psi))
                {
                    if (p == null)
                    {
                        log.Write("错误: 无法启动提权进程。", true);
                        return 4;
                    }
                    p.WaitForExit();
                    if (File.Exists(outFile))
                    {
                        try
                        {
                            string text = File.ReadAllText(outFile, Encoding.UTF8);
                            if (text.Length > 0) Console.Write(text);
                            File.Delete(outFile);
                        }
                        catch { }
                    }
                    return p.ExitCode;
                }
            }
            catch (Win32Exception ex)
            {
                log.Write("错误: 未获得管理员权限（UAC 被取消或提权失败）: " + ex.Message, true);
                return 4;
            }
            catch (Exception ex)
            {
                log.Write("错误: 提权失败: " + ex.Message, true);
                return 4;
            }
        }
    }
}

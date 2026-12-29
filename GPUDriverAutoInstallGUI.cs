// ============================================================================
// GPUDriverAutoInstallGUI - WPF (.NET Framework 4.8) GUI for GPU driver auto install
// Pure C# visual tree (no XAML build tasks), reuses Core.cs and Cli.cs
// ============================================================================
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using WinForms = System.Windows.Forms;

namespace GPUDriverAutoInstall
{
    internal static class WpfProgram
    {
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool AttachConsole(uint dwProcessId);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool FreeConsole();
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr GetConsoleWindow();
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint GetConsoleProcessList(uint[] processList, uint processCount);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern IntPtr GetStdHandle(uint nStdHandle);
        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern uint GetFileType(IntPtr hFile);
        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        private const uint StdOutputHandle = 0xFFFFFFF5;
        private const uint AttachParentProcess = 0xFFFFFFFF;
        private const uint FileTypeDisk = 0x0001;
        private const uint FileTypePipe = 0x0003;
        private static readonly IntPtr InvalidHandleValue = new IntPtr(-1);

        // 无参数启动时判断是否来自命令行/脚本宿主，避免双击启动时误判
        internal static bool LooksLikeCommandLineLaunch()
        {
            try
            {
                if (AttachConsole(AttachParentProcess))
                {
                    try { return true; }
                    finally { FreeConsole(); }
                }
            }
            catch { }

            try
            {
                IntPtr hOut = GetStdHandle(StdOutputHandle);
                if (hOut != IntPtr.Zero && hOut != InvalidHandleValue)
                {
                    uint type = GetFileType(hOut);
                    if (type == FileTypePipe || type == FileTypeDisk) return true;
                }
            }
            catch { }
            return false;
        }

        private static void HideOwnedConsoleIfAny()
        {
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
        }

        [STAThread]
        private static int Main(string[] args)
        {
            CliCommands.Options cli;
            if (CliCommands.TryParse(args, out cli))
            {
                // help / 参数错误：纯终端输出，不打开界面
                if (!CliCommands.IsWindowMode(cli))
                {
                    int code = CliCommands.Run(cli);
                    try { Console.Out.Flush(); Console.Error.Flush(); } catch { }
                    return code;
                }

                // copy / install：复用正常主界面展示进度（与手动操作一致）
                CliCommands.AttachParentConsole();
                if (cli.Mode == "install" && cli.Elevate && !cli.DryRun && !InstallerCore.IsElevated())
                    return CliCommands.ElevateWindow(cli);

                HideOwnedConsoleIfAny();

                Application app = new Application();
                app.ShutdownMode = ShutdownMode.OnMainWindowClose;
                MainWpfWindow win = new MainWpfWindow(args);
                app.MainWindow = win;
                app.Run(win);
                try { Console.Out.Flush(); Console.Error.Flush(); } catch { }
                return win.CliExitCode;
            }

            HideOwnedConsoleIfAny();

            Application app2 = new Application();
            app2.ShutdownMode = ShutdownMode.OnMainWindowClose;
            MainWpfWindow win2 = new MainWpfWindow(args);
            app2.MainWindow = win2;
            app2.Run(win2);
            return 0;
        }
    }

    internal sealed class MainWpfWindow : Window
    {
        private const string Version = "1.0.2.20261229";
        private const int AutoStartSeconds = 5;
        private readonly string _configPath;
        private readonly bool _autoRun;
        private readonly bool _startMinimized;
        private readonly CliCommands.Options _cli;
        private bool _cliStarted, _cliFinished;
        private int _cliExitCode;

        internal int CliExitCode { get { return _cliExitCode; } }
        private bool IsCliMode { get { return _cli != null; } }

        private static readonly Brush CHeader = B(27, 54, 93);
        private static readonly Brush CHeaderLine = B(58, 95, 145);
        private static readonly Brush CAccent = B(37, 99, 235);
        private static readonly Brush CBg = B(241, 245, 249);
        private static readonly Brush CCard = Brushes.White;
        private static readonly Brush CSubtle = B(248, 250, 252);
        private static readonly Brush CText = B(15, 23, 42);
        private static readonly Brush CMuted = B(100, 116, 139);
        private static readonly Brush CBorder = B(226, 232, 240);
        private static readonly Brush CDangerBg = B(254, 242, 242);
        private static readonly Brush CDanger = B(220, 38, 38);
        private static readonly Brush CWarnBg = B(255, 244, 214);
        private static readonly Brush CWarnBorder = B(217, 119, 6);
        private static readonly Brush CWarnText = B(146, 64, 14);
        private static readonly Brush CWarnSub = B(120, 53, 15);
        private static readonly Brush CPill = B(38, 71, 114);
        private static readonly FontFamily FF = new FontFamily("Microsoft YaHei UI");
        private static readonly FontFamily FMono = new FontFamily("Consolas");

        private static Brush B(byte r, byte g, byte b)
        {
            return new SolidColorBrush(Color.FromRgb(r, g, b));
        }

        // Header
        private Border _lblAdmin, _lblShareState;
        // Navigation
        private readonly Button[] _navButtons = new Button[3];
        private readonly Border[] _navIndicators = new Border[3];
        private readonly Grid[] _navPages = new Grid[3];
        // Detection page
        private ListView _lvGpu, _lvShare, _lvLocal;
        private TextBlock _lblEmptyGpu, _lblEmptyShare, _lblEmptyLocal, _lblEmptyPlan;
        private StackPanel _panelPlan;
        private TextBlock _lblPlanCount, _lblSharePath, _lblLocalPath, _lblAuto, _lblAutoSub;
        private Border _autoBanner;
        private TextBox _rtbLive, _rtbLog;
        private readonly List<PlanChoice> _planChoices = new List<PlanChoice>();
        private readonly List<DriverCandidate> _localDrivers = new List<DriverCandidate>();
        private readonly Dictionary<string, string> _lastChoiceVersion = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        // Settings
        private TextBox _txtShare, _txtLocal, _txtRemoteLog, _txtLogName, _txtTimeout, _txtRetries;
        private TextBox _txtLegacyMax, _txtUhd750Max, _txtArcMin;
        private CheckBox _chkUploadLog;
        private readonly Dictionary<string, TextBox> _argBoxes = new Dictionary<string, TextBox>(StringComparer.OrdinalIgnoreCase);
        // Status bar
        private TextBlock _lblStatus, _lblDetail;
        private ProgressBar _progress;
        private Button _btnInstall, _btnCopyOnly, _btnInstallOnly, _btnStop;

        private readonly BackgroundWorker _scanWorker = new BackgroundWorker();
        private readonly BackgroundWorker _installWorker = new BackgroundWorker();
        private readonly DispatcherTimer _autoTimer = new DispatcherTimer();
        private volatile bool _cancelRequested;
        private List<DriverCandidate> _candidates = new List<DriverCandidate>();
        private List<DetectedGpu> _gpus = new List<DetectedGpu>();
        private List<DriverCandidate> _selected = new List<DriverCandidate>();
        private bool _shareAvailable, _buildingPlan, _autoArmed, _autoInitialized;
        private DateTime _autoDeadline;
        private string _runMode = "Full";
        private int _lastLoggedPct = -1;

        private sealed class GpuRow
        {
            public string Name { get; set; }
            public string Pnp { get; set; }
            public string Driver { get; set; }
            public string Tier { get; set; }
            public string Range { get; set; }
        }
        private sealed class ShareRow
        {
            public string Label { get; set; }
            public string Version { get; set; }
            public string Modified { get; set; }
            public string Size { get; set; }
            public string FileName { get; set; }
        }
        private sealed class LocalRow
        {
            public string FileName { get; set; }
            public string Size { get; set; }
            public string Modified { get; set; }
        }
        private sealed class VersionOption
        {
            public DriverCandidate Candidate;
            public bool Compatible;
            public bool IsBest;
            public override string ToString()
            {
                string tag = !Compatible ? "（超出兼容范围）" : IsBest ? "（最新兼容）" : "";
                return "v" + Candidate.VersionText + " (" + FormatSizeMb(Candidate.Size) + ") " + tag;
            }
        }
        private sealed class PlanChoice
        {
            public DetectedGpu Gpu;
            public string Key;
            public bool Compatible;
            public List<VersionOption> Options = new List<VersionOption>();
            public CheckBox Check;
            public ComboBox Combo;
            public TextBlock FileLabel;
            public TextBlock InfoLabel;
            public DriverCandidate SelectedDriver
            {
                get
                {
                    VersionOption opt = Combo.SelectedItem as VersionOption;
                    return opt == null ? null : opt.Candidate;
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

        public MainWpfWindow(string[] args)
        {
            _configPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "GPUDriverAutoInstall.ini");
            _autoRun = args != null && args.Any(a => a.Equals("/auto", StringComparison.OrdinalIgnoreCase));
            CliCommands.Options parsedCli;
            if (CliCommands.TryParse(args, out parsedCli) && CliCommands.IsWindowMode(parsedCli))
                _cli = parsedCli;

            // 与 MSDriverAutoInstall 一致：命令行调用（带参数或来自控制台/重定向宿主）时
            // 主窗口最小化且不激活，可从任务栏还原查看进度；双击启动保持正常显示
            _startMinimized = IsCliMode || (args != null && args.Length > 0) || WpfProgram.LooksLikeCommandLineLaunch();
            if (_startMinimized)
            {
                WindowState = WindowState.Minimized;
                ShowActivated = false;
            }

            Title = "显卡驱动安装助手";
            Width = Math.Min(1480, Math.Max(1120, SystemParameters.WorkArea.Width - 120));
            Height = Math.Min(940, Math.Max(760, SystemParameters.WorkArea.Height - 80));
            MinWidth = 1024;
            MinHeight = 700;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Background = CBg;
            FontFamily = FF;
            FontSize = 12;
            LoadAppIcon();

            BuildUi();
            WireWorkers();
            LoadConfigToForm();
            _autoTimer.Interval = TimeSpan.FromMilliseconds(100);
            _autoTimer.Tick += delegate { AutoTimer_Tick(); };
            PreviewKeyDown += delegate { CancelAutoStart("检测到键盘操作"); };
            Loaded += delegate { RefreshData(); };
            Closing += delegate
            {
                if (IsCliMode && !_cliFinished && _cliExitCode == 0) _cliExitCode = 1;
            };
            SetStatus("就绪", IsCliMode
                ? "命令行 " + _cli.Mode + "：正在检测显卡与共享目录..."
                : "正在检测显卡与共享目录...", false);
        }

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            if (!_startMinimized) return;
            try
            {
                IntPtr h = new WindowInteropHelper(this).Handle;
                // SW_SHOWMINNOACTIVE = 7：最小化且不激活，防止创建瞬间抢占焦点
                if (h != IntPtr.Zero) ShowWindow(h, 7);
            }
            catch { }
        }

        private void LoadAppIcon()
        {
            try
            {
                using (System.Drawing.Icon ic = System.Drawing.Icon.ExtractAssociatedIcon(Assembly.GetExecutingAssembly().Location))
                {
                    if (ic != null)
                        Icon = Imaging.CreateBitmapSourceFromHIcon(ic.Handle, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
                }
            }
            catch { }
        }

        // ------------------------------ UI helpers -----------------------------

        private static TextBlock Tb(string text, double size, Brush fg, bool bold)
        {
            return new TextBlock
            {
                Text = text,
                FontFamily = FF,
                FontSize = size,
                Foreground = fg,
                FontWeight = bold ? FontWeights.Bold : FontWeights.Normal,
                TextTrimming = TextTrimming.CharacterEllipsis
            };
        }

        private static TextBlock Tb(string text, double size, Brush fg)
        {
            return Tb(text, size, fg, false);
        }

        private static Button Btn(string text, bool primary)
        {
            Button b = new Button
            {
                Content = text,
                Padding = new Thickness(14, 7, 14, 7),
                FontFamily = FF,
                FontSize = 12,
                FontWeight = primary ? FontWeights.Bold : FontWeights.Normal,
                Foreground = primary ? Brushes.White : CText,
                Background = primary ? CAccent : CCard,
                BorderBrush = primary ? CAccent : CBorder,
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand,
                VerticalContentAlignment = VerticalAlignment.Center
            };
            b.SetValue(Button.MinHeightProperty, 30.0);
            return b;
        }

        private static Button MiniBtn(string text)
        {
            return new Button
            {
                Content = text,
                Width = 96,
                Height = 26,
                FontFamily = FF,
                FontSize = 11.5,
                Foreground = CAccent,
                Background = CCard,
                BorderBrush = CBorder,
                BorderThickness = new Thickness(1),
                Cursor = Cursors.Hand,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center
            };
        }

        private static TextBox Edit(string text)
        {
            return new TextBox
            {
                Text = text,
                FontFamily = FF,
                FontSize = 12,
                Padding = new Thickness(6, 4, 6, 4),
                VerticalContentAlignment = VerticalAlignment.Center,
                BorderBrush = CBorder,
                BorderThickness = new Thickness(1),
                Background = Brushes.White
            };
        }

        private static TextBox ReadLog()
        {
            return new TextBox
            {
                IsReadOnly = true,
                FontFamily = FMono,
                FontSize = 11.5,
                Background = CSubtle,
                BorderBrush = CBorder,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(8, 6, 8, 6),
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                TextWrapping = TextWrapping.NoWrap
            };
        }

        private static Border Card(string title, TextBlock subtitle, UIElement right, out Grid body)
        {
            Border outer = new Border
            {
                Background = CCard,
                BorderBrush = CBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(0),
                Margin = new Thickness(0, 0, 10, 10)
            };
            Grid root = new Grid();
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            Border header = new Border
            {
                Background = CSubtle,
                BorderBrush = CBorder,
                BorderThickness = new Thickness(0, 0, 0, 1),
                Padding = new Thickness(12, 7, 12, 7)
            };
            Grid hg = new Grid();
            hg.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            hg.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            hg.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            hg.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            TextBlock t = Tb(title, 12.5, CText, true);
            Grid.SetColumn(t, 0);
            hg.Children.Add(t);
            if (subtitle != null)
            {
                subtitle.Margin = new Thickness(10, 0, 0, 0);
                subtitle.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(subtitle, 1);
                hg.Children.Add(subtitle);
            }
            if (right != null)
            {
                Grid.SetColumn(right, 3);
                hg.Children.Add(right);
            }
            header.Child = hg;
            Grid.SetRow(header, 0);
            root.Children.Add(header);

            body = new Grid { Margin = new Thickness(10, 8, 10, 10) };
            Grid.SetRow(body, 1);
            root.Children.Add(body);
            outer.Child = root;
            return outer;
        }

        private static ListView MakeListView(params int[] widths)
        {
            ListView lv = new ListView
            {
                BorderThickness = new Thickness(0),
                Background = Brushes.White,
                FontFamily = FF,
                FontSize = 11.5,
                SelectionMode = SelectionMode.Extended,
                HorizontalContentAlignment = HorizontalAlignment.Stretch
            };
            GridView gv = new GridView { AllowsColumnReorder = false };
            for (int i = 0; i < widths.Length; i++)
                gv.Columns.Add(new GridViewColumn { Header = "", Width = widths[i] });
            lv.View = gv;
            return lv;
        }

        private static void SetColumns(ListView lv, string[] headers, string[] props)
        {
            GridView gv = lv.View as GridView;
            if (gv == null) return;
            for (int i = 0; i < headers.Length && i < gv.Columns.Count; i++)
            {
                gv.Columns[i].Header = headers[i];
                if (i < props.Length)
                    gv.Columns[i].DisplayMemberBinding = new Binding(props[i]);
            }
        }

        private static void SetEmpty(UIElement content, TextBlock empty, bool isEmpty)
        {
            content.Visibility = isEmpty ? Visibility.Collapsed : Visibility.Visible;
            empty.Visibility = isEmpty ? Visibility.Visible : Visibility.Collapsed;
        }

        // ------------------------------ UI build -------------------------------

        private void BuildUi()
        {
            Grid root = new Grid();
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(72) });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(44) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(42) });

            Border header = BuildHeader();
            Grid.SetRow(header, 0);
            root.Children.Add(header);

            Border nav = BuildNav();
            Grid.SetRow(nav, 1);
            root.Children.Add(nav);

            Grid pages = BuildPages();
            Grid.SetRow(pages, 3);
            root.Children.Add(pages);

            Border statusBar = BuildStatusBar();
            Grid.SetRow(statusBar, 4);
            root.Children.Add(statusBar);

            Content = root;
            UpdateHeaderFlags();
        }

        private Border BuildHeader()
        {
            Border header = new Border { Background = CHeader, Padding = new Thickness(20, 0, 20, 0) };
            Grid g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            StackPanel left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            Border badge = new Border
            {
                Width = 36, Height = 36, CornerRadius = new CornerRadius(7),
                Background = CAccent, Margin = new Thickness(0, 0, 12, 0)
            };
            badge.Child = new TextBlock
            {
                Text = "GPU", Foreground = Brushes.White, FontSize = 12, FontWeight = FontWeights.Bold,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            };
            left.Children.Add(badge);

            StackPanel titles = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            titles.Children.Add(Tb("显卡驱动安装助手", 20, Brushes.White, true));
            titles.Children.Add(Tb("自动识别显卡 · 选择共享目录最新兼容驱动 · 静默安装    v" + Version, 11.3, B(191, 210, 235)));
            left.Children.Add(titles);
            g.Children.Add(left);

            StackPanel flags = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            _lblAdmin = MakePill("权限: 普通用户（安装时需提权）");
            _lblShareState = MakePill("共享目录: 待检测");
            flags.Children.Add(_lblAdmin);
            flags.Children.Add(_lblShareState);
            Grid.SetColumn(flags, 1);
            g.Children.Add(flags);

            header.Child = g;
            return header;
        }

        private static Border MakePill(string text)
        {
            Border b = new Border
            {
                Background = CPill, CornerRadius = new CornerRadius(4),
                Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(8, 0, 0, 0)
            };
            b.Child = Tb(text, 11.3, B(203, 213, 225), true);
            return b;
        }

        private static void SetPill(Border pill, string text)
        {
            TextBlock t = pill.Child as TextBlock;
            if (t != null) t.Text = text;
        }

        private Border BuildNav()
        {
            Border host = new Border { Background = CCard, BorderBrush = CBorder, BorderThickness = new Thickness(0, 0, 0, 1) };
            StackPanel sp = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(14, 0, 0, 0) };
            string[] titles = { "检测与选型", "配置设置", "运行日志" };
            for (int i = 0; i < titles.Length; i++)
            {
                Grid slot = new Grid { Width = 136 };
                slot.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
                slot.RowDefinitions.Add(new RowDefinition { Height = new GridLength(3) });
                Button b = new Button
                {
                    Content = titles[i], Background = Brushes.Transparent, BorderThickness = new Thickness(0),
                    Foreground = CMuted, FontSize = 12.7, Cursor = Cursors.Hand,
                    HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center
                };
                int idx = i;
                b.Click += delegate { SelectNavPage(idx); };
                Grid.SetRow(b, 0);
                slot.Children.Add(b);
                Border bar = new Border { Background = CAccent, Visibility = Visibility.Hidden };
                Grid.SetRow(bar, 1);
                slot.Children.Add(bar);
                _navButtons[i] = b;
                _navIndicators[i] = bar;
                sp.Children.Add(slot);
            }
            host.Child = sp;
            return host;
        }

        private Grid BuildPages()
        {
            Grid host = new Grid { Margin = new Thickness(12, 10, 12, 10) };
            _navPages[0] = BuildDetectPage();
            _navPages[1] = BuildSettingsPage();
            _navPages[2] = BuildLogPage();
            for (int i = 0; i < 3; i++)
            {
                _navPages[i].Visibility = Visibility.Hidden;
                host.Children.Add(_navPages[i]);
            }
            SelectNavPage(0);
            return host;
        }

        private void SelectNavPage(int index)
        {
            for (int i = 0; i < 3; i++)
            {
                bool active = i == index;
                _navPages[i].Visibility = active ? Visibility.Visible : Visibility.Hidden;
                _navButtons[i].Foreground = active ? CAccent : CMuted;
                _navButtons[i].FontWeight = active ? FontWeights.Bold : FontWeights.Normal;
                _navIndicators[i].Visibility = active ? Visibility.Visible : Visibility.Hidden;
            }
        }

        private Grid BuildDetectPage()
        {
            Grid page = new Grid();
            page.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(60, GridUnitType.Star) });
            page.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(40, GridUnitType.Star) });

            // Left column: GPU / share / plan
            Grid left = new Grid();
            left.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            left.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            left.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            Grid gBody;
            Border gCard = Card("① 检测到本机显卡", null, null, out gBody);
            gCard.MinHeight = 126;
            _lvGpu = MakeListView(240, 140, 95, 130, 95);
            SetColumns(_lvGpu,
                new string[] { "显卡名称", "硬件 ID", "当前驱动", "适用分包", "兼容范围" },
                new string[] { "Name", "Pnp", "Driver", "Tier", "Range" });
            _lblEmptyGpu = Tb("未检测到受支持的 PCI 显卡。", 11.5, CMuted);
            _lblEmptyGpu.TextWrapping = TextWrapping.Wrap;
            gBody.Children.Add(_lvGpu);
            gBody.Children.Add(_lblEmptyGpu);
            Grid.SetRow(gCard, 0);
            left.Children.Add(gCard);

            Grid sBody;
            _lblSharePath = Tb("共享路径: ", 11, CMuted);
            Border sCard = Card("② 共享目录驱动包", _lblSharePath, null, out sBody);
            _lvShare = MakeListView(130, 80, 105, 55, 400);
            SetColumns(_lvShare,
                new string[] { "分类", "版本", "修改时间", "大小(MB)", "文件名" },
                new string[] { "Label", "Version", "Modified", "Size", "FileName" });
            _lblEmptyShare = Tb("共享目录中未找到可识别的驱动安装包。", 11.5, CMuted);
            _lblEmptyShare.TextWrapping = TextWrapping.Wrap;
            sBody.Children.Add(_lvShare);
            sBody.Children.Add(_lblEmptyShare);
            Grid.SetRow(sCard, 1);
            left.Children.Add(sCard);

            Grid pBody;
            _lblPlanCount = Tb("已选 0 / 0 项", 11, CMuted, true);
            Border pCard = Card("③ 勾选安装项与选择版本", _lblPlanCount, null, out pBody);
            pBody.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            pBody.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            ScrollViewer pScroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            _panelPlan = new StackPanel();
            pScroll.Content = _panelPlan;
            Grid.SetRow(pScroll, 0);
            pBody.Children.Add(pScroll);
            _lblEmptyPlan = Tb("暂无可安装的驱动方案。", 11.5, CMuted);
            Grid.SetRow(_lblEmptyPlan, 0);
            pBody.Children.Add(_lblEmptyPlan);

            StackPanel actions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
            _btnInstall = Btn("开始安装", true);
            _btnCopyOnly = Btn("仅复制驱动", false);
            _btnInstallOnly = Btn("仅安装驱动", false);
            _btnStop = Btn("停止", false);
            _btnStop.IsEnabled = false;
            _btnInstall.Margin = new Thickness(0, 0, 8, 0);
            _btnCopyOnly.Margin = new Thickness(0, 0, 8, 0);
            _btnInstallOnly.Margin = new Thickness(0, 0, 8, 0);
            _btnInstall.Click += delegate { StartInstall(false); };
            _btnCopyOnly.Click += delegate { StartCopyOnly(); };
            _btnInstallOnly.Click += delegate { StartInstallOnly(); };
            _btnStop.Click += delegate { _cancelRequested = true; };
            actions.Children.Add(_btnInstall);
            actions.Children.Add(_btnCopyOnly);
            actions.Children.Add(_btnInstallOnly);
            actions.Children.Add(_btnStop);
            Grid.SetRow(actions, 1);
            pBody.Children.Add(actions);

            Grid.SetRow(pCard, 2);
            left.Children.Add(pCard);
            Grid.SetColumn(left, 0);
            page.Children.Add(left);

            // Right column: local drivers / live log
            Grid right = new Grid();
            right.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            right.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            Grid lBody;
            _lblLocalPath = Tb("本机目录: ", 11, CMuted);
            Border lCard = Card("本机 Drivers 现有驱动", _lblLocalPath, Tb("右键/双击可单独安装", 10.5, CMuted), out lBody);
            lCard.MinHeight = 126;
            _lvLocal = MakeListView(320, 70, 110);
            SetColumns(_lvLocal,
                new string[] { "本机驱动文件名", "大小(MB)", "修改时间" },
                new string[] { "FileName", "Size", "Modified" });
            _lvLocal.ContextMenu = BuildLocalMenu();
            _lvLocal.MouseDoubleClick += delegate { InstallLocalSelected(); };
            _lblEmptyLocal = Tb("本机 Drivers 文件夹暂无驱动安装包。", 11.5, CMuted);
            _lblEmptyLocal.TextWrapping = TextWrapping.Wrap;
            lBody.Children.Add(_lvLocal);
            lBody.Children.Add(_lblEmptyLocal);
            Grid.SetRow(lCard, 0);
            right.Children.Add(lCard);

            Grid logBody;
            Border logCard = Card("实时运行日志", null, null, out logBody);
            _rtbLive = ReadLog();
            logBody.Children.Add(_rtbLive);
            Grid.SetRow(logCard, 1);
            right.Children.Add(logCard);

            Grid.SetColumn(right, 1);
            page.Children.Add(right);
            return page;
        }

        private ContextMenu BuildLocalMenu()
        {
            ContextMenu menu = new ContextMenu();
            MenuItem install = new MenuItem { Header = "单独安装选中驱动" };
            install.Click += delegate { InstallLocalSelected(); };
            MenuItem open = new MenuItem { Header = "打开本机 Drivers 文件夹" };
            open.Click += delegate
            {
                try
                {
                    string dir = Environment.ExpandEnvironmentVariables(LoadEffectiveConfig().LocalDir);
                    if (Directory.Exists(dir)) Process.Start(dir);
                }
                catch { }
            };
            menu.Items.Add(install);
            menu.Items.Add(open);
            return menu;
        }

        private Grid BuildSettingsPage()
        {
            Grid page = new Grid();
            ScrollViewer sv = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            StackPanel stack = new StackPanel();
            sv.Content = stack;
            page.Children.Add(sv);

            Grid body;
            Border pathCard = Card("路径与日志", null, null, out body);
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(220) });
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(102) });
            int row = 0;

            AddPathRow(body, row++, "共享驱动目录", out _txtShare, delegate { BrowseFolder(_txtShare); });
            AddPathRow(body, row++, "本机 Drivers 目录", out _txtLocal, delegate { BrowseFolder(_txtLocal); });
            AddPathRow(body, row++, "共享日志路径", out _txtRemoteLog, delegate { BrowseFolder(_txtRemoteLog); });
            AddTextRow(body, row++, "本地日志文件名", out _txtLogName);
            AddCheckRow(body, row++, "回传日志到共享目录", out _chkUploadLog);
            AddTextRow(body, row++, "安装超时(分钟)", out _txtTimeout);
            AddTextRow(body, row++, "复制重试次数", out _txtRetries);
            stack.Children.Add(pathCard);

            Border intelCard = Card("Intel 驱动版本分界", null, null, out body);
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(220) });
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(102) });
            row = 0;
            AddTextRow(body, row++, "老平台 UHD/HD 最高版本", out _txtLegacyMax);
            AddTextRow(body, row++, "11-14 代核显最高版本", out _txtUhd750Max);
            AddTextRow(body, row++, "Arc / Core Ultra 最低版本", out _txtArcMin);
            stack.Children.Add(intelCard);

            Border argCard = Card("静默安装参数", null, null, out body);
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(220) });
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(102) });
            row = 0;
            string[] keys = { "Nvidia", "AMD_B", "AMD_A", "AMD_Vega", "AMD_6500XT", "Intel" };
            string[] labels = { "NVIDIA 参数", "AMD RDNA3/4 (B包)", "AMD RDNA1/2 (A包)", "AMD Vega/Polaris", "AMD 6500XT", "Intel 参数" };
            for (int i = 0; i < keys.Length; i++)
            {
                TextBox tb;
                AddTextRow(body, row++, labels[i], out tb);
                _argBoxes[keys[i]] = tb;
            }
            stack.Children.Add(argCard);

            Button save = Btn("保存配置并立即生效", true);
            save.HorizontalAlignment = HorizontalAlignment.Left;
            save.Click += delegate { SaveConfigFromForm(); };
            stack.Children.Add(save);
            return page;
        }

        private static void AddPathRow(Grid g, int row, string label, out TextBox tb, Action browse)
        {
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            TextBlock lbl = Tb(label, 12, CText);
            lbl.VerticalAlignment = VerticalAlignment.Center;
            lbl.Margin = new Thickness(4, 0, 8, 0);
            Grid.SetColumn(lbl, 0); Grid.SetRow(lbl, row);
            g.Children.Add(lbl);
            tb = Edit("");
            tb.Margin = new Thickness(0, 3, 6, 3);
            Grid.SetColumn(tb, 1); Grid.SetRow(tb, row);
            g.Children.Add(tb);
            Button btn = MiniBtn("浏览");
            btn.Margin = new Thickness(0, 3, 0, 3);
            btn.Click += delegate { browse(); };
            Grid.SetColumn(btn, 2); Grid.SetRow(btn, row);
            g.Children.Add(btn);
        }

        private static void AddTextRow(Grid g, int row, string label, out TextBox tb)
        {
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            TextBlock lbl = Tb(label, 12, CText);
            lbl.VerticalAlignment = VerticalAlignment.Center;
            lbl.Margin = new Thickness(4, 0, 8, 0);
            Grid.SetColumn(lbl, 0); Grid.SetRow(lbl, row);
            g.Children.Add(lbl);
            tb = Edit("");
            tb.Margin = new Thickness(0, 3, 6, 3);
            Grid.SetColumnSpan(tb, 2);
            Grid.SetColumn(tb, 1); Grid.SetRow(tb, row);
            g.Children.Add(tb);
        }

        private static void AddCheckRow(Grid g, int row, string label, out CheckBox chk)
        {
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            chk = new CheckBox { Content = label, FontFamily = FF, FontSize = 12, Foreground = CText, VerticalAlignment = VerticalAlignment.Center };
            chk.Margin = new Thickness(4, 3, 0, 3);
            Grid.SetColumnSpan(chk, 3);
            Grid.SetColumn(chk, 0); Grid.SetRow(chk, row);
            g.Children.Add(chk);
        }

        private static void BrowseFolder(TextBox target)
        {
            using (WinForms.FolderBrowserDialog dlg = new WinForms.FolderBrowserDialog())
            {
                dlg.Description = "选择目录";
                string cur = Environment.ExpandEnvironmentVariables(target.Text ?? "");
                if (Directory.Exists(cur)) dlg.SelectedPath = cur;
                if (dlg.ShowDialog() == WinForms.DialogResult.OK)
                    target.Text = dlg.SelectedPath;
            }
        }

        private Grid BuildLogPage()
        {
            Grid page = new Grid();
            Grid body;
            Border card = Card("完整运行日志", null, null, out body);
            _rtbLog = ReadLog();
            body.Children.Add(_rtbLog);
            page.Children.Add(card);
            return page;
        }

        private Border BuildStatusBar()
        {
            Border bar = new Border { Background = CCard, BorderBrush = CBorder, BorderThickness = new Thickness(0, 1, 0, 0), Padding = new Thickness(14, 0, 14, 0) };
            Grid g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(240) });
            _lblStatus = Tb("就绪", 12, CText, true);
            _lblStatus.VerticalAlignment = VerticalAlignment.Center;
            _lblStatus.Margin = new Thickness(0, 0, 16, 0);
            g.Children.Add(_lblStatus);
            _lblDetail = Tb("", 11.3, CMuted);
            _lblDetail.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(_lblDetail, 1);
            g.Children.Add(_lblDetail);
            _progress = new ProgressBar
            {
                Height = 14, VerticalAlignment = VerticalAlignment.Center,
                Minimum = 0, Maximum = 100, Value = 0,
                Margin = new Thickness(16, 0, 2, 0),
                Foreground = CAccent, Background = CSubtle,
                BorderBrush = CBorder, BorderThickness = new Thickness(1)
            };
            Grid.SetColumn(_progress, 2);
            g.Children.Add(_progress);
            bar.Child = g;
            return bar;
        }

        private void SetStatus(string status, string detail, bool error)
        {
            Action a = delegate
            {
                _lblStatus.Text = status;
                _lblStatus.Foreground = error ? CDanger : CText;
                _lblDetail.Text = detail ?? "";
            };
            RunOnUi(a);
        }

        private void AppendLogText(string line)
        {
            if (IsCliMode)
            {
                try { Console.WriteLine(line); } catch { }
            }
            RunOnUi(delegate
            {
                _rtbLive.AppendText(line + Environment.NewLine);
                _rtbLive.ScrollToEnd();
                _rtbLog.AppendText(line + Environment.NewLine);
                _rtbLog.ScrollToEnd();
                if (_rtbLog.LineCount > 4000)
                    _rtbLog.Clear();
            });
        }

        private void RunOnUi(Action a)
        {
            if (Dispatcher.CheckAccess()) a();
            else Dispatcher.Invoke(a);
        }

        private void UpdateHeaderFlags()
        {
            SetPill(_lblAdmin, InstallerCore.IsElevated() ? "权限: 管理员" : "权限: 普通用户（安装时需提权）");
            SetPill(_lblShareState, "共享目录: " + (_shareAvailable ? "已连接" : "待检测/不可访问"));
        }

        // 命令行调用时临时应用 --share / --local / --no-upload-log 覆盖，界面与手动打开一致
        private AppConfig LoadEffectiveConfig()
        {
            AppConfig cfg = AppConfig.Load(_configPath);
            if (_cli != null)
            {
                if (!string.IsNullOrEmpty(_cli.SharePath)) cfg.SharePath = _cli.SharePath;
                if (!string.IsNullOrEmpty(_cli.LocalDir)) cfg.LocalDir = _cli.LocalDir;
                if (_cli.NoUploadLog) cfg.UploadLog = false;
            }
            return cfg;
        }

        private void LoadConfigToForm()
        {
            AppConfig cfg = LoadEffectiveConfig();
            _txtShare.Text = cfg.SharePath;
            _txtLocal.Text = cfg.LocalDir;
            _txtRemoteLog.Text = cfg.RemoteLog;
            _txtLogName.Text = cfg.LogName;
            _chkUploadLog.IsChecked = cfg.UploadLog;
            _txtTimeout.Text = cfg.InstallTimeoutMinutes.ToString(CultureInfo.InvariantCulture);
            _txtRetries.Text = cfg.CopyRetries.ToString(CultureInfo.InvariantCulture);
            _txtLegacyMax.Text = VersionUtil.FormatVersion(cfg.IntelLegacyMax);
            _txtUhd750Max.Text = VersionUtil.FormatVersion(cfg.IntelUhd750Max);
            _txtArcMin.Text = VersionUtil.FormatVersion(cfg.IntelArcMin);
            foreach (KeyValuePair<string, TextBox> kv in _argBoxes)
                kv.Value.Text = cfg.Args.ContainsKey(kv.Key) ? cfg.Args[kv.Key] : "";
        }

        private void SaveConfigFromForm()
        {
            AppConfig cfg = new AppConfig();
            cfg.SharePath = _txtShare.Text.Trim();
            cfg.LocalDir = _txtLocal.Text.Trim();
            cfg.RemoteLog = _txtRemoteLog.Text.Trim();
            cfg.LogName = _txtLogName.Text.Trim();
            cfg.UploadLog = _chkUploadLog.IsChecked == true;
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
                MessageBox.Show(this, "配置已保存并立即生效。", "保存成功", MessageBoxButton.OK, MessageBoxImage.Information);
                RefreshData();
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, "保存配置失败: " + ex.Message, "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private static bool ValidateRequired(TextBox tb, string message)
        {
            if (!string.IsNullOrWhiteSpace(tb.Text)) return true;
            Fail(tb, message);
            return false;
        }
        private static bool ValidatePath(TextBox tb)
        {
            string v = tb.Text.Trim();
            if (v.IndexOfAny(Path.GetInvalidPathChars()) >= 0) return Fail(tb, "路径包含非法字符。");
            if (!v.StartsWith(@"\\", StringComparison.Ordinal) && !Path.IsPathRooted(Environment.ExpandEnvironmentVariables(v)))
                return Fail(tb, "请填写完整的 UNC 路径（\\\\服务器\\共享\\目录）或本机绝对路径。");
            return true;
        }
        private static bool ValidateVersion(TextBox tb, string field)
        {
            if (Regex.IsMatch(tb.Text.Trim(), @"^\d+(?:\.\d+)+$")) return true;
            Fail(tb, field + "格式应为 数字.数字，例如 101.2140。");
            return false;
        }
        private static bool Fail(TextBox tb, string message)
        {
            tb.Background = CDangerBg;
            tb.Focus();
            MessageBox.Show(message, "输入校验失败", MessageBoxButton.OK, MessageBoxImage.Warning);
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
            AppConfig cfg = LoadEffectiveConfig();
            _lblSharePath.Text = "共享路径: " + Environment.ExpandEnvironmentVariables(cfg.SharePath);
            SetStatus("检测中...", "正在读取共享目录与本机显卡信息", false);
            UpdateActionButtons();
            AppendLogText("[" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "] 开始检测显卡与共享目录驱动包...");
            _scanWorker.RunWorkerAsync();
        }

        private void ScanWorker_DoWork(object sender, DoWorkEventArgs e)
        {
            AppConfig cfg = LoadEffectiveConfig();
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
                if (IsCliMode)
                {
                    FailCli(7, "检测失败: " + e.Error.Message);
                    return;
                }
                MessageBox.Show(this, "检测失败: " + e.Error.Message, "错误", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }
            object[] res = (object[])e.Result;
            _shareAvailable = (bool)res[0];
            _candidates = (List<DriverCandidate>)res[1];
            _gpus = (List<DetectedGpu>)res[2];
            _selected = (List<DriverCandidate>)res[3];
            PopulateViews();
            UpdateHeaderFlags();
            if (IsCliMode)
            {
                BeginCliRun();
                return;
            }
            if (!_autoInitialized)
            {
                _autoInitialized = true;
                if (_autoRun)
                {
                    if (!InstallerCore.IsElevated())
                        MessageBox.Show(this, "自动安装需要管理员权限，请右键以管理员身份运行本程序。", "权限不足", MessageBoxButton.OK, MessageBoxImage.Warning);
                    else StartInstall(true);
                }
                else ArmAutoCountdown();
            }
        }

        private void PopulateViews()
        {
            List<GpuRow> gpuRows = new List<GpuRow>();
            foreach (DetectedGpu g in _gpus)
            {
                string range = g.MinVersion != null || g.MaxVersion != null
                    ? VersionUtil.FormatVersion(g.MinVersion) + " ~ " + VersionUtil.FormatVersion(g.MaxVersion) : "不限";
                gpuRows.Add(new GpuRow
                {
                    Name = g.Name, Pnp = "VEN_" + g.VendorId + " / DEV_" + g.DeviceId,
                    Driver = g.DriverVersion, Tier = g.TierLabel, Range = range
                });
            }
            _lvGpu.ItemsSource = gpuRows;
            SetEmpty(_lvGpu, _lblEmptyGpu, _gpus.Count == 0);

            List<ShareRow> shareRows = new List<ShareRow>();
            foreach (DriverCandidate c in _candidates.OrderBy(x => x.Family)
                .ThenByDescending(x => x.Version, VersionComparer.Instance)
                .ThenByDescending(x => x.LastWriteUtc))
            {
                shareRows.Add(new ShareRow
                {
                    Label = c.Label, Version = "v" + c.VersionText,
                    Modified = c.LastWriteUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm"),
                    Size = (c.Size / (1024.0 * 1024.0)).ToString("0", CultureInfo.InvariantCulture),
                    FileName = c.FileName
                });
            }
            _lvShare.ItemsSource = shareRows;
            _lblEmptyShare.Text = !_shareAvailable
                ? "无法访问共享目录 " + Environment.ExpandEnvironmentVariables(LoadEffectiveConfig().SharePath) + "，请检查网络连接与共享权限。"
                : "共享目录中未找到可识别的驱动安装包（支持 NVIDIA / AMD / Intel 命名格式）。";
            SetEmpty(_lvShare, _lblEmptyShare, _candidates.Count == 0);

            PopulatePlan();
            PopulateLocalDrivers();
        }

        private static string ArgsForFamily(AppConfig cfg, string family)
        {
            if (string.IsNullOrEmpty(family)) return "";
            foreach (KeyValuePair<string, string> kv in cfg.Args)
                if (kv.Key.Equals(family, StringComparison.OrdinalIgnoreCase)) return kv.Value;
            return "";
        }

        private void PopulateLocalDrivers()
        {
            AppConfig cfg = LoadEffectiveConfig();
            string dir = Environment.ExpandEnvironmentVariables(cfg.LocalDir);
            _lblLocalPath.Text = "本机目录: " + dir;
            _localDrivers.Clear();
            List<LocalRow> rows = new List<LocalRow>();
            if (Directory.Exists(dir))
            {
                string[] files = Directory.GetFiles(dir, "*.exe");
                Array.Sort(files, StringComparer.OrdinalIgnoreCase);
                foreach (string path in files)
                {
                    FileInfo fi = new FileInfo(path);
                    // 仅保留能按厂商官方命名规则识别出的显卡驱动安装包，过滤目录中的其他程序/驱动文件
                    DriverCandidate local = InstallerCore.ParseCandidate(fi.Name, path, cfg);
                    if (local == null) continue;
                    local.FullPath = path;
                    local.Size = fi.Length;
                    local.LastWriteUtc = fi.LastWriteTimeUtc;
                    local.Args = ArgsForFamily(cfg, local.Family);
                    _localDrivers.Add(local);
                    rows.Add(new LocalRow
                    {
                        FileName = local.FileName,
                        Size = (fi.Length / (1024.0 * 1024.0)).ToString("0", CultureInfo.InvariantCulture),
                        Modified = fi.LastWriteTime.ToString("yyyy-MM-dd HH:mm")
                    });
                }
            }
            _lvLocal.ItemsSource = rows;
            SetEmpty(_lvLocal, _lblEmptyLocal, _localDrivers.Count == 0);
            UpdateActionButtons();
        }

        // --------------------------- CLI window mode ---------------------------

        private static string NowStamp()
        {
            return "[" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "] ";
        }

        private void FinishCliSoon(int code)
        {
            if (_cliFinished) return;
            _cliFinished = true;
            _cliExitCode = code;
            try
            {
                Console.WriteLine(NowStamp() + (code == 0 ? "命令完成，退出码 0" : "命令失败，退出码 " + code) + "；窗口将自动关闭。");
                Console.Out.Flush();
            }
            catch { }
            DispatcherTimer closeTimer = new DispatcherTimer();
            closeTimer.Interval = TimeSpan.FromMilliseconds(2500);
            closeTimer.Tick += delegate
            {
                closeTimer.Stop();
                Close();
            };
            closeTimer.Start();
        }

        private void FailCli(int code, string message)
        {
            AppendLogText(NowStamp() + "! " + message);
            SetStatus("失败", message, true);
            FinishCliSoon(code);
        }

        private void BeginCliRun()
        {
            if (_cli == null || _cliStarted) return;
            _cliStarted = true;
            try
            {
                AppConfig cfg = LoadEffectiveConfig();
                string share = Environment.ExpandEnvironmentVariables(cfg.SharePath);
                string localDir = Environment.ExpandEnvironmentVariables(cfg.LocalDir);
                bool isCopy = _cli.Mode == "copy";
                AppendLogText(NowStamp() + "命令行调用: " + (isCopy ? "copy（仅复制驱动）" : "install（仅安装驱动）") +
                    (_cli.DryRun ? " [dry-run]" : "") + "，复用主界面展示进度");
                AppendLogText(NowStamp() + "共享目录: " + share);
                AppendLogText(NowStamp() + "本机目录: " + localDir);

                if (!_shareAvailable)
                {
                    FailCli(5, "无法访问共享目录: " + share + "。请检查网络连接与共享权限。");
                    return;
                }
                if (_gpus.Count == 0)
                {
                    FailCli(3, "未检测到受支持的 PCI 显卡。");
                    return;
                }
                if (_selected.Count == 0)
                {
                    FailCli(6, "没有与当前显卡匹配的兼容驱动方案。");
                    return;
                }

                AppendLogText(NowStamp() + "计划" + (isCopy ? "复制" : "安装") + "以下驱动:");
                foreach (DriverCandidate c in _selected)
                    AppendLogText(NowStamp() + "  " + c.Label + " v" + c.VersionText + " -> " + c.FileName + "  (" + FormatSizeMb(c.Size) + ")");

                if (_cli.DryRun)
                {
                    _progress.IsIndeterminate = false;
                    _progress.Value = 100;
                    SetStatus("dry-run 完成", "仅显示检测与选型计划，未执行复制或安装", false);
                    FinishCliSoon(0);
                    return;
                }

                if (isCopy)
                {
                    _runMode = "CopyOnly";
                    _cancelRequested = false;
                    LockActions();
                    _btnStop.IsEnabled = false;
                    SetStatus("准备复制...", "正在从共享目录复制驱动包（命令行 copy）", false);
                    _installWorker.RunWorkerAsync(new RunJob { Mode = "CopyOnly", Items = _selected.ToList() });
                    return;
                }

                List<DriverCandidate> items = new List<DriverCandidate>();
                List<string> missing = new List<string>();
                foreach (DriverCandidate c in _selected)
                {
                    string localPath = Path.Combine(localDir, c.FileName);
                    if (File.Exists(localPath))
                    {
                        DriverCandidate copy = c.Clone();
                        copy.FullPath = localPath;
                        if (string.IsNullOrEmpty(copy.Args)) copy.Args = ArgsForFamily(cfg, copy.Family);
                        items.Add(copy);
                    }
                    else missing.Add(c.FileName);
                }
                if (missing.Count > 0)
                {
                    FailCli(6, "本机 Drivers 文件夹缺少以下驱动包: " + string.Join(", ", missing.ToArray()) + "。请先执行 copy 命令复制驱动。");
                    return;
                }
                if (!InstallerCore.IsElevated())
                {
                    FailCli(4, "安装驱动需要管理员权限。请以管理员身份运行命令行，或附加 --elevate 参数自动提权。");
                    return;
                }
                _runMode = "InstallOnly";
                _cancelRequested = false;
                LockActions();
                _btnStop.IsEnabled = false;
                SetStatus("准备安装...", "正在启动本机驱动安装程序（命令行 install）", false);
                _installWorker.RunWorkerAsync(new RunJob { Mode = "InstallOnly", Items = items });
            }
            catch (Exception ex)
            {
                FailCli(7, "运行异常: " + ex.Message);
            }
        }

        private void InstallLocalSelected()
        {
            if (IsCliMode) return;
            if (_installWorker.IsBusy || _scanWorker.IsBusy) return;
            AppConfig cfg = LoadEffectiveConfig();
            string dir = Environment.ExpandEnvironmentVariables(cfg.LocalDir);
            List<DriverCandidate> items = new List<DriverCandidate>();
            foreach (object o in _lvLocal.SelectedItems)
            {
                LocalRow row = o as LocalRow;
                if (row == null) continue;
                DriverCandidate match = _localDrivers.FirstOrDefault(x => x.FileName == row.FileName);
                if (match == null) continue;
                DriverCandidate c = match.Clone();
                c.FullPath = Path.Combine(dir, c.FileName);
                if (!File.Exists(c.FullPath)) continue;
                if (string.IsNullOrEmpty(c.Args)) c.Args = ArgsForFamily(cfg, c.Family);
                items.Add(c);
            }
            if (items.Count == 0)
            {
                MessageBox.Show(this, "请先选中要单独安装的本机驱动包。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            CancelAutoStart("开始单独安装");
            _cancelRequested = false;
            _btnStop.IsEnabled = true;
            SetStatus("准备安装...", "正在安装选中的本机驱动包（" + items.Count + " 项）", false);
            _installWorker.RunWorkerAsync(new RunJob { Mode = "LocalFile", Items = items });
        }

        private void PopulatePlan()
        {
            _buildingPlan = true;
            _planChoices.Clear();
            _panelPlan.Children.Clear();
            AppConfig cfg = LoadEffectiveConfig();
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
            SetEmpty(_panelPlan, _lblEmptyPlan, _gpus.Count == 0);
            _buildingPlan = false;
            SyncSelection();
        }

        private PlanChoice BuildPlanRow(DetectedGpu g, List<DriverCandidate> family, AppConfig cfg, string familyKey)
        {
            PlanChoice choice = new PlanChoice { Gpu = g, Key = g.VendorId + ":" + g.DeviceId };
            Border row = new Border
            {
                Background = CCard, BorderBrush = CBorder, BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4), Padding = new Thickness(10, 8, 10, 8),
                Margin = new Thickness(0, 0, 0, 8)
            };
            Grid grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(62) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(120) });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            string range = g.MinVersion != null || g.MaxVersion != null
                ? VersionUtil.FormatVersion(g.MinVersion) + " ~ " + VersionUtil.FormatVersion(g.MaxVersion) : "不限";
            CheckBox chk = new CheckBox { Content = "安装", FontSize = 12, FontWeight = FontWeights.Bold, Foreground = CText, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(chk, 0); Grid.SetRow(chk, 0);
            grid.Children.Add(chk);
            choice.Check = chk;

            TextBlock gpuName = Tb(g.Name, 12.7, CText, true);
            gpuName.ToolTip = g.Name + "  |  VEN_" + g.VendorId + " / DEV_" + g.DeviceId + "  |  当前驱动 " + g.DriverVersion;
            Grid.SetColumn(gpuName, 1); Grid.SetColumnSpan(gpuName, 2); Grid.SetRow(gpuName, 0);
            grid.Children.Add(gpuName);

            TextBlock verLbl = Tb("版本", 11.3, CMuted);
            verLbl.VerticalAlignment = VerticalAlignment.Center;
            Grid.SetColumn(verLbl, 0); Grid.SetRow(verLbl, 1);
            grid.Children.Add(verLbl);

            ComboBox cmb = new ComboBox { FontFamily = FF, FontSize = 12, Margin = new Thickness(0, 3, 8, 3), HorizontalAlignment = HorizontalAlignment.Stretch };
            Grid.SetColumn(cmb, 1); Grid.SetRow(cmb, 1);
            grid.Children.Add(cmb);
            choice.Combo = cmb;

            TextBlock rangeLbl = Tb("兼容: " + range, 11, CMuted, true);
            rangeLbl.Background = CSubtle;
            rangeLbl.Padding = new Thickness(6, 4, 6, 4);
            rangeLbl.HorizontalAlignment = HorizontalAlignment.Right;
            rangeLbl.VerticalAlignment = VerticalAlignment.Center;
            rangeLbl.Margin = new Thickness(0, 3, 8, 3);
            rangeLbl.ToolTip = "兼容驱动版本范围: " + range;
            Grid.SetColumn(rangeLbl, 2); Grid.SetRow(rangeLbl, 1);
            grid.Children.Add(rangeLbl);

            choice.FileLabel = Tb("（无可用驱动包）", 11.3, CMuted);
            Grid.SetColumn(choice.FileLabel, 1); Grid.SetColumnSpan(choice.FileLabel, 2); Grid.SetRow(choice.FileLabel, 2);
            grid.Children.Add(choice.FileLabel);

            choice.InfoLabel = Tb("", 11, CMuted);
            Grid.SetColumn(choice.InfoLabel, 1); Grid.SetColumnSpan(choice.InfoLabel, 2); Grid.SetRow(choice.InfoLabel, 3);
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.Children.Add(choice.InfoLabel);

            VersionOption best = null;
            string savedVersion = _lastChoiceVersion.ContainsKey(choice.Key) ? _lastChoiceVersion[choice.Key] : null;
            foreach (DriverCandidate c in family)
            {
                bool compatible = VersionUtil.CompareVersion(c.Version, g.MinVersion) >= 0
                               && VersionUtil.CompareVersion(c.Version, g.MaxVersion) <= 0;
                VersionOption opt = new VersionOption
                {
                    Candidate = c, Compatible = compatible, IsBest = compatible && best == null
                };
                choice.Options.Add(opt);
                if (opt.IsBest) best = opt;
                cmb.Items.Add(opt);
                if (savedVersion != null && c.VersionText == savedVersion && compatible) cmb.SelectedItem = opt;
            }
            if (cmb.SelectedIndex < 0 && best != null) cmb.SelectedItem = best;
            chk.IsChecked = best != null;
            cmb.IsEnabled = choice.Options.Count > 0;
            chk.Checked += delegate { OnPlanChanged(choice); };
            chk.Unchecked += delegate { OnPlanChanged(choice); };
            cmb.SelectionChanged += delegate { OnPlanChanged(choice); };
            OnPlanChanged(choice);
            row.Child = grid;
            _panelPlan.Children.Add(row);
            return choice;
        }

        private void OnPlanChanged(PlanChoice choice)
        {
            VersionOption opt = choice.Combo.SelectedItem as VersionOption;
            if (opt == null)
            {
                choice.FileLabel.Text = "（无可用驱动包）";
                choice.FileLabel.Foreground = CMuted;
                choice.InfoLabel.Text = "请检查共享目录驱动包或兼容范围设置";
                choice.InfoLabel.Foreground = CDanger;
                choice.Compatible = false;
                choice.Check.IsEnabled = false;
            }
            else
            {
                string sizeText = FormatSizeMb(opt.Candidate.Size);
                choice.FileLabel.Text = opt.Candidate.FileName + "  (" + sizeText + ")";
                choice.FileLabel.Foreground = CText;
                choice.FileLabel.ToolTip = opt.Candidate.FullPath + "  |  大小 " + sizeText;
                choice.Compatible = opt.Compatible;
                if (!opt.Compatible)
                {
                    choice.InfoLabel.Text = "! 超出该显卡兼容范围，可能安装失败或不受支持（" + sizeText + "）";
                    choice.InfoLabel.Foreground = CDanger;
                }
                else
                {
                    choice.InfoLabel.Text = "文件大小: " + sizeText + "  |  修改时间: " +
                        opt.Candidate.LastWriteUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
                    choice.InfoLabel.Foreground = CMuted;
                }
                choice.Check.IsEnabled = true;
                if (choice.Check.IsChecked == true) _lastChoiceVersion[choice.Key] = opt.Candidate.VersionText;
            }
            if (!_buildingPlan) SyncSelection();
        }

        private void SyncSelection()
        {
            _selected.Clear();
            AppConfig cfg = LoadEffectiveConfig();
            foreach (PlanChoice choice in _planChoices)
            {
                if (choice.Check.IsChecked != true) continue;
                DriverCandidate c = choice.SelectedDriver;
                if (c == null) continue;
                if (_selected.Any(x => x.FullPath.Equals(c.FullPath, StringComparison.OrdinalIgnoreCase))) continue;
                DriverCandidate copy = c.Clone();
                string key = choice.Gpu.Family.StartsWith("Intel", StringComparison.Ordinal) ? "Intel" : choice.Gpu.Family;
                copy.Args = cfg.Args.ContainsKey(key) ? cfg.Args[key]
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
            if (IsCliMode)
            {
                // 命令行调用期间界面只展示进度，不允许手动触发或打断流程
                _btnInstall.IsEnabled = false;
                _btnCopyOnly.IsEnabled = false;
                _btnInstallOnly.IsEnabled = false;
                _btnStop.IsEnabled = false;
                return;
            }
            bool busy = _installWorker.IsBusy || _scanWorker.IsBusy;
            _btnInstall.IsEnabled = !busy && _shareAvailable && _selected.Count > 0;
            _btnCopyOnly.IsEnabled = !busy && _shareAvailable && _selected.Count > 0;
            _btnInstallOnly.IsEnabled = !busy && _localDrivers.Count > 0;
        }

        // --------------------------- Auto countdown ---------------------------

        private void ArmAutoCountdown()
        {
            if (_selected.Count == 0 || _installWorker.IsBusy)
            {
                if (_autoBanner != null) _autoBanner.Visibility = Visibility.Collapsed;
                return;
            }
            if (_autoBanner == null)
            {
                _autoBanner = new Border
                {
                    Background = CWarnBg, BorderBrush = CWarnBorder, BorderThickness = new Thickness(2),
                    CornerRadius = new CornerRadius(7), Padding = new Thickness(14, 10, 14, 10),
                    Margin = new Thickness(12, 8, 12, 0), HorizontalAlignment = HorizontalAlignment.Stretch,
                    VerticalAlignment = VerticalAlignment.Top
                };
                Grid bannerGrid = new Grid();
                bannerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                bannerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                bannerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                Border icon = new Border
                {
                    Width = 36, Height = 36, CornerRadius = new CornerRadius(18),
                    Background = CWarnBorder, VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 12, 0)
                };
                icon.Child = new TextBlock
                {
                    Text = "!", Foreground = Brushes.White, FontSize = 20, FontWeight = FontWeights.Bold,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
                };
                Grid.SetColumn(icon, 0);
                bannerGrid.Children.Add(icon);

                StackPanel texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                _lblAuto = Tb("", 15.5, CWarnText, true);
                _lblAuto.TextWrapping = TextWrapping.Wrap;
                _lblAutoSub = Tb("", 12.5, CWarnSub, false);
                _lblAutoSub.TextWrapping = TextWrapping.Wrap;
                _lblAutoSub.Margin = new Thickness(0, 3, 0, 0);
                texts.Children.Add(_lblAuto);
                texts.Children.Add(_lblAutoSub);
                Grid.SetColumn(texts, 1);
                bannerGrid.Children.Add(texts);

                Button cancel = new Button
                {
                    Content = "取消",
                    MinWidth = 92, MinHeight = 36, Padding = new Thickness(20, 7, 20, 7),
                    FontFamily = FF, FontSize = 13.5, FontWeight = FontWeights.Bold,
                    Foreground = Brushes.White, Background = CDanger,
                    BorderBrush = B(153, 27, 27), BorderThickness = new Thickness(1),
                    Cursor = Cursors.Hand, VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(16, 0, 0, 0),
                    ToolTip = "取消本次自动运行，不执行安装"
                };
                cancel.Click += delegate { CancelAutoStart("用户点击取消"); };
                Grid.SetColumn(cancel, 2);
                bannerGrid.Children.Add(cancel);

                _autoBanner.Child = bannerGrid;
                Grid root = Content as Grid;
                Grid.SetRow(_autoBanner, 2);
                root.Children.Add(_autoBanner);
            }
            _autoArmed = true;
            _autoDeadline = DateTime.UtcNow.AddSeconds(AutoStartSeconds);
            _autoBanner.Visibility = Visibility.Visible;
            _autoTimer.Start();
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
                if (_autoBanner != null) _autoBanner.Visibility = Visibility.Collapsed;
                AutoStartInstall();
                return;
            }
            _lblAuto.Text = string.Format(CultureInfo.InvariantCulture,
                "{0:0.0} 秒后自动开始安装已勾选的 {1} 个驱动", left, _selected.Count);
            _lblAutoSub.Text = "倒计时结束后将自动执行复制并安装，无需操作；如不希望安装，请点击右侧「取消」按钮（按任意键也可取消）。";
        }

        private void CancelAutoStart(string reason)
        {
            if (!_autoArmed) return;
            _autoArmed = false;
            _autoTimer.Stop();
            if (_autoBanner != null) _autoBanner.Visibility = Visibility.Collapsed;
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

        // ------------------------------ Actions -------------------------------

        private void LockActions()
        {
            _btnInstall.IsEnabled = false;
            _btnCopyOnly.IsEnabled = false;
            _btnInstallOnly.IsEnabled = false;
            _btnStop.IsEnabled = true;
        }

        private void StartCopyOnly()
        {
            if (IsCliMode) return;
            AppConfig cfg = LoadEffectiveConfig();
            string share = Environment.ExpandEnvironmentVariables(cfg.SharePath);
            if (!Directory.Exists(share))
            {
                MessageBox.Show(this, "无法访问共享目录:\n" + share + "\n\n请检查网络连接与共享权限。", "共享目录不可用", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }
            if (_selected.Count == 0)
            {
                MessageBox.Show(this, "请先勾选要复制的驱动。", "无可复制项", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            string list = string.Join("\n", _selected.Select(c => "  • " + c.FileName).ToArray());
            if (MessageBox.Show(this, "即将从共享目录复制以下驱动到本机 Drivers 文件夹（不执行安装）:\n\n" + list + "\n\n是否继续？",
                "确认复制", MessageBoxButton.YesNo, MessageBoxImage.Information) != MessageBoxResult.Yes) return;

            CancelAutoStart("用户操作");
            _runMode = "CopyOnly";
            _cancelRequested = false;
            LockActions();
            SetStatus("准备复制...", "正在从共享目录复制驱动包", false);
            _installWorker.RunWorkerAsync(new RunJob { Mode = "CopyOnly", Items = _selected.ToList() });
        }

        private void StartInstallOnly()
        {
            if (IsCliMode) return;
            AppConfig cfg = LoadEffectiveConfig();
            string localDir = Environment.ExpandEnvironmentVariables(cfg.LocalDir);
            List<DriverCandidate> items = new List<DriverCandidate>();
            if (_lvLocal.SelectedItems.Count > 0)
            {
                foreach (object o in _lvLocal.SelectedItems)
                {
                    LocalRow row = o as LocalRow;
                    DriverCandidate c = row == null ? null : _localDrivers.FirstOrDefault(x => x.FileName == row.FileName);
                    if (c != null) items.Add(c.Clone());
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
                    MessageBox.Show(this, "本机 Drivers 文件夹缺少以下驱动包，请先点击「仅复制驱动」:\n\n" + string.Join("\n", missing.ToArray()),
                        "缺少本地驱动包", MessageBoxButton.OK, MessageBoxImage.Warning);
                    return;
                }
            }
            if (items.Count == 0)
            {
                MessageBox.Show(this, "请在本机驱动列表中选中要安装的驱动包，或在“③ 勾选安装项与选择版本”中勾选驱动。",
                    "无可安装项", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            if (!InstallerCore.IsElevated())
            {
                MessageBox.Show(this, "安装驱动需要管理员权限。\n请右键以管理员身份运行本程序后，再点击「仅安装驱动」。",
                    "需要管理员权限", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            string list = string.Join("\n", items.Select(c => "  • " + c.FileName).ToArray());
            if (MessageBox.Show(this, "即将安装本机 Drivers 文件夹中的以下驱动:\n\n" + list +
                "\n\n安装期间屏幕可能短暂闪烁或黑屏，请保存正在编辑的文件。\n是否继续？",
                "确认安装", MessageBoxButton.YesNo, MessageBoxImage.Information) != MessageBoxResult.Yes) return;

            CancelAutoStart("用户操作");
            _runMode = "InstallOnly";
            _cancelRequested = false;
            LockActions();
            SetStatus("准备安装...", "正在启动本机驱动安装程序", false);
            _installWorker.RunWorkerAsync(new RunJob { Mode = "InstallOnly", Items = items });
        }

        private void StartInstall(bool autoConfirmed)
        {
            if (IsCliMode) return;
            AppConfig cfg = LoadEffectiveConfig();
            string share = Environment.ExpandEnvironmentVariables(cfg.SharePath);
            if (!Directory.Exists(share))
            {
                MessageBox.Show(this, "无法访问共享目录:\n" + share + "\n\n请检查网络连接与共享权限，或在“配置设置”中修正路径。",
                    "共享目录不可用", MessageBoxButton.OK, MessageBoxImage.Error);
                return;
            }
            if (_selected.Count == 0)
            {
                MessageBox.Show(this, "请先勾选要安装的驱动。", "未勾选驱动", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            if (!InstallerCore.IsElevated())
            {
                if (!autoConfirmed && MessageBox.Show(this, "安装显卡驱动需要管理员权限。\n\n是否请求系统提权并在提权后自动继续安装？",
                    "需要管理员权限", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
                try
                {
                    ProcessStartInfo psi = new ProcessStartInfo(Assembly.GetExecutingAssembly().Location, "/auto");
                    psi.Verb = "runas";
                    psi.UseShellExecute = true;
                    Process.Start(psi);
                    Close();
                }
                catch (Exception ex)
                {
                    MessageBox.Show(this, "提权失败: " + ex.Message + "\n\n请右键以管理员身份运行本程序。", "提权失败", MessageBoxButton.OK, MessageBoxImage.Error);
                }
                return;
            }
            if (!autoConfirmed)
            {
                string list = string.Join("\n", _selected.Select(c =>
                {
                    bool warn = _planChoices.Any(p => p.Check.IsChecked == true && p.SelectedDriver != null &&
                        p.SelectedDriver.FullPath.Equals(c.FullPath, StringComparison.OrdinalIgnoreCase) && !p.Compatible);
                    return "  • " + c.Family + "  v" + c.VersionText + "  " + c.FileName + (warn ? "  [超出兼容范围!]" : "");
                }).ToArray());
                if (MessageBox.Show(this, "即将安装以下已勾选驱动:\n\n" + list +
                    "\n\n安装期间屏幕可能短暂闪烁或黑屏，请保存正在编辑的文件。\n是否继续？",
                    "确认安装", MessageBoxButton.YesNo, MessageBoxImage.Information) != MessageBoxResult.Yes) return;
            }
            CancelAutoStart("用户操作");
            _runMode = "Full";
            _cancelRequested = false;
            LockActions();
            SetStatus("准备安装...", "正在复制驱动包", false);
            _installWorker.RunWorkerAsync(new RunJob { Mode = "Full", Items = _selected.ToList() });
        }

        private void LogStep(string logFile, string message, bool warning, BackgroundWorker worker)
        {
            InstallerCore.AppendLog(logFile, message, warning, AppendLogText);
            if (warning) worker.ReportProgress(-2, message);
        }

        private void InstallWorker_DoWork(object sender, DoWorkEventArgs e)
        {
            BackgroundWorker worker = (BackgroundWorker)sender;
            AppConfig cfg = LoadEffectiveConfig();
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
            log("显卡驱动安装助手 v" + Version + (_cli != null ? " [WPF 图形界面 · 命令行 " + _cli.Mode + "]" : " [WPF 图形界面]"));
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
                    catch (Exception ex) { warn("复制失败: " + ex.Message); failures++; continue; }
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
                else { warn("安装程序异常结束 (退出码 " + code + "): " + c.FileName); failures++; }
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

        private void InstallWorker_Progress(object sender, ProgressChangedEventArgs e)
        {
            string text = e.UserState as string ?? "";
            if (e.ProgressPercentage >= 0)
            {
                int pct = Math.Min(100, Math.Max(0, e.ProgressPercentage));
                _progress.IsIndeterminate = false;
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
                _progress.IsIndeterminate = true;
                SetStatus("安装中...", text + "（请等待，可能需要数分钟）", false);
            }
            else
            {
                _progress.IsIndeterminate = true;
                SetStatus("注意", text, true);
            }
        }

        private void InstallWorker_Completed(object sender, RunWorkerCompletedEventArgs e)
        {
            _btnStop.IsEnabled = false;
            _progress.IsIndeterminate = false;
            _progress.Value = 0;
            bool copyOnly = _runMode == "CopyOnly";
            string okTitle = copyOnly ? "复制完成" : "安装完成";
            if (IsCliMode)
            {
                // 命令行模式：与正常界面相同的状态栏/日志展示，但不弹确认框，结束后自动关闭并返回退出码
                if (e.Error != null)
                {
                    PopulateLocalDrivers();
                    FailCli(7, "操作过程发生异常: " + e.Error.Message);
                }
                else
                {
                    int failures = (int)(e.Result ?? 0);
                    if (failures == 0)
                    {
                        _progress.Value = 100;
                        SetStatus(okTitle, copyOnly
                            ? "驱动包已复制到本机 Drivers 文件夹，尚未安装"
                            : "所有选中的驱动均已成功安装，如提示请重启计算机", false);
                        PopulateLocalDrivers();
                        FinishCliSoon(0);
                    }
                    else
                    {
                        SetStatus(copyOnly ? "复制部分失败" : "安装部分失败", failures + " 项失败，请查看实时日志了解详情", true);
                        PopulateLocalDrivers();
                        FinishCliSoon(1);
                    }
                }
                return;
            }
            if (e.Error != null)
            {
                SetStatus(copyOnly ? "复制失败" : "安装失败", e.Error.Message, true);
                AppendLogText("[" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "] ! 操作过程发生异常: " + e.Error.Message);
                MessageBox.Show(this, "操作过程发生异常: " + e.Error.Message, "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            }
            else
            {
                int failures = (int)(e.Result ?? 0);
                if (failures == 0)
                {
                    SetStatus(okTitle,
                        copyOnly ? "驱动包已复制到本机 Drivers 文件夹，尚未安装" : "所有选中的驱动均已成功安装，如提示请重启计算机", false);
                    MessageBox.Show(this,
                        copyOnly ? "驱动包已全部复制到本机 Drivers 文件夹。\n\n如需安装，可点击「仅安装驱动」或勾选后点击「开始安装」。"
                                 : "驱动安装流程已全部完成。\n\n如安装程序提示需要重启，请保存工作后重启计算机以生效。",
                        okTitle, MessageBoxButton.OK, MessageBoxImage.Information);
                }
                else
                {
                    SetStatus("部分失败", failures + " 项失败，请查看实时日志了解详情", true);
                    MessageBox.Show(this, "操作完成，但有 " + failures + " 项失败。\n请查看实时日志或“运行日志”了解具体原因。",
                        "部分失败", MessageBoxButton.OK, MessageBoxImage.Warning);
                }
            }
            PopulateLocalDrivers();
            RefreshData();
        }
    }
}

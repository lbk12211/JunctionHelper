using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using WinForms = System.Windows.Forms;

namespace JunctionHelper
{
    public class JunctionRowViewModel : INotifyPropertyChanged
    {
        private string _sizeText;
        public string StatusText { get; set; }
        public bool TargetExists { get; set; }
        public string LinkType { get; set; }
        public string SourcePath { get; set; }
        public string TargetPath { get; set; }
        public long TargetBytes { get; set; }

        public string SizeText
        {
            get { return _sizeText; }
            set { _sizeText = value; OnPropertyChanged("SizeText"); }
        }

        public event PropertyChangedEventHandler PropertyChanged;
        private void OnPropertyChanged(string name)
        {
            var h = PropertyChanged;
            if (h != null) h(this, new PropertyChangedEventArgs(name));
        }
    }

    public class MainWindow : Window
    {
        // Color palette (Clean Fluent Light)
        private static readonly Brush BgWindow = Freeze("#F4F6F9");
        private static readonly Brush BgCard = Freeze("#FFFFFF");
        private static readonly Brush BorderLight = Freeze("#E2E8F0");
        private static readonly Brush TextPrimary = Freeze("#0F172A");
        private static readonly Brush TextSecondary = Freeze("#475569");
        private static readonly Brush AccentBlue = Freeze("#2563EB");
        private static readonly Brush AccentBlueSoft = Freeze("#EFF6FF");
        private static readonly Brush GreenBg = Freeze("#ECFDF5");
        private static readonly Brush GreenFg = Freeze("#15803D");
        private static readonly Brush GreenBorder = Freeze("#86EFAC");
        private static readonly Brush AmberBg = Freeze("#FFFBEB");
        private static readonly Brush AmberFg = Freeze("#B45309");
        private static readonly Brush AmberBorder = Freeze("#FCD34D");
        private static readonly Brush RedBg = Freeze("#FEF2F2");
        private static readonly Brush RedFg = Freeze("#B91C1C");
        private static readonly Brush RedBorder = Freeze("#FCA5A5");

        private AppConfig _config;
        private readonly bool _isElevated;
        private SourceAnalysis _currentAnalysis;
        private CancellationTokenSource _analyzeCts;
        private CancellationTokenSource _opCts;
        private CancellationTokenSource _scanCts;
        private bool _isBusy;
        private bool _suppressAutoSuggest;
        private string _lastKeptBackup;

        // Header controls
        private TextBlock _txtDriveSummary;

        // Tab 1 controls
        private TabControl _tabs;
        private Border _dropZone;
        private TextBox _txtSource;
        private TextBox _txtTarget;
        private TextBlock _txtRuleHint;
        private RadioButton _rbMigrate;
        private RadioButton _rbLinkOnly;
        private CheckBox _chkAutoDeleteBackup;
        private CheckBox _chkConfirmHighRisk;
        private Border _analysisCard;
        private Border _riskBadge;
        private TextBlock _txtRiskBadge;
        private TextBlock _txtSizeSummary;
        private TextBlock _txtRiskDetail;
        private Button _btnJumpManage;
        private Border _backupBanner;
        private TextBlock _txtBackupBanner;
        private Button _btnExecute;
        private Button _btnPreview;
        private Button _btnCancel;
        private ProgressBar _progressBar;
        private TextBox _txtLog;

        // Tab 2 controls
        private TextBox _txtFilter;
        private TextBlock _txtScanSummary;
        private DataGrid _gridJunctions;
        private ObservableCollection<JunctionRowViewModel> _junctionRows;
        private ICollectionView _junctionView;
        private Button _btnRefreshScan;

        // Tab 3 controls
        private TextBlock _txtSendToStatus;
        private Button _btnToggleSendTo;
        private DataGrid _gridRules;
        private ObservableCollection<MappingRule> _ruleRows;
        private TextBox _txtHistory;

        public MainWindow(string initialSource, string initialTarget, bool initialLinkOnly)
        {
            _config = AppConfig.Load();
            _isElevated = ShellHelper.IsElevated();
            _junctionRows = new ObservableCollection<JunctionRowViewModel>();
            _ruleRows = new ObservableCollection<MappingRule>(_config.MappingRules);

            Title = _isElevated ? "目录联接助手 (管理员模式)" : "目录联接助手";
            Width = 980;
            Height = 760;
            MinWidth = 860;
            MinHeight = 660;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            Background = BgWindow;
            FontFamily = new FontFamily("Microsoft YaHei UI, Segoe UI");
            FontSize = 13;
            Foreground = TextPrimary;
            AllowDrop = true;
            DragOver += OnWindowDragOver;
            Drop += OnWindowDrop;

            var appIcon = LoadEmbeddedIcon();
            if (appIcon != null) Icon = appIcon;

            BuildUi();
            RefreshDriveBar();
            RefreshSendToUi();
            RefreshHistoryUi();

            Loaded += (s, e) =>
            {
                if (!string.IsNullOrWhiteSpace(initialSource))
                {
                    if (initialLinkOnly) _rbLinkOnly.IsChecked = true;
                    _suppressAutoSuggest = !string.IsNullOrWhiteSpace(initialTarget);
                    _txtSource.Text = PathUtils.NormalizePath(initialSource);
                    if (!string.IsNullOrWhiteSpace(initialTarget))
                        _txtTarget.Text = PathUtils.NormalizePath(initialTarget);
                    _suppressAutoSuggest = false;
                    TriggerSourceAnalysis();
                }
                StartJunctionScan();
            };
        }

        private static Brush Freeze(string hex)
        {
            var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
            b.Freeze();
            return b;
        }

        private void BuildUi()
        {
            var root = new DockPanel { Margin = new Thickness(14) };

            // Top Header Card
            var header = BuildHeader();
            DockPanel.SetDock(header, Dock.Top);
            root.Children.Add(header);

            // Tabs
            _tabs = new TabControl
            {
                Margin = new Thickness(0, 10, 0, 0),
                Background = Brushes.Transparent,
                BorderBrush = BorderLight
            };

            _tabs.Items.Add(new TabItem { Header = "  快捷迁移与联接  ", Content = BuildMigrateTab(), Padding = new Thickness(8, 6, 8, 6) });
            _tabs.Items.Add(new TabItem { Header = "  已建联接管理与还原  ", Content = BuildManageTab(), Padding = new Thickness(8, 6, 8, 6) });
            _tabs.Items.Add(new TabItem { Header = "  习惯规则与系统集成  ", Content = BuildSettingsTab(), Padding = new Thickness(8, 6, 8, 6) });

            root.Children.Add(_tabs);
            Content = root;
        }

        private static ImageSource LoadEmbeddedIcon()
        {
            try
            {
                var asm = typeof(MainWindow).Assembly;
                using (var stream = asm.GetManifestResourceStream("JunctionHelper.app.ico"))
                {
                    if (stream == null) return null;
                    var decoder = new IconBitmapDecoder(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                    // Pick the largest crisp frame (256px or best available) for high-DPI rendering
                    var best = decoder.Frames.OrderByDescending(f => f.PixelWidth).FirstOrDefault();
                    if (best != null && best.CanFreeze) best.Freeze();
                    return best;
                }
            }
            catch
            {
                return null;
            }
        }

        private Border BuildHeader()
        {
            var card = MakeCard(new Thickness(14, 10, 14, 10));
            var stack = new StackPanel();

            var topRow = new DockPanel();
            var titleStack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            if (Icon != null)
            {
                var logo = new Image
                {
                    Source = Icon,
                    Width = 28,
                    Height = 28,
                    Margin = new Thickness(0, 0, 8, 0),
                    VerticalAlignment = VerticalAlignment.Center
                };
                RenderOptions.SetBitmapScalingMode(logo, BitmapScalingMode.HighQuality);
                titleStack.Children.Add(logo);
            }
            titleStack.Children.Add(new TextBlock
            {
                Text = "目录联接助手",
                FontSize = 18,
                FontWeight = FontWeights.Bold,
                Foreground = TextPrimary,
                VerticalAlignment = VerticalAlignment.Center
            });
            titleStack.Children.Add(new TextBlock
            {
                Text = "  NTFS 安全迁移 · 自动按习惯分盘 · 红线防护",
                FontSize = 12,
                Foreground = TextSecondary,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(6, 2, 0, 0)
            });
            topRow.Children.Add(titleStack);

            var rightPanel = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var privBadge = new Border
            {
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(10, 4, 10, 4),
                Background = _isElevated ? GreenBg : AmberBg,
                BorderBrush = _isElevated ? GreenBorder : AmberBorder,
                BorderThickness = new Thickness(1),
                VerticalAlignment = VerticalAlignment.Center
            };
            privBadge.Child = new TextBlock
            {
                Text = _isElevated ? "管理员权限" : "标准用户权限",
                FontSize = 12,
                FontWeight = FontWeights.SemiBold,
                Foreground = _isElevated ? GreenFg : AmberFg
            };
            rightPanel.Children.Add(privBadge);

            if (!_isElevated)
            {
                var btnAdmin = MakeButton("以管理员重启", false);
                btnAdmin.Margin = new Thickness(8, 0, 0, 0);
                btnAdmin.ToolTip = "迁移 Program Files / ProgramData 目录时需要管理员权限";
                btnAdmin.Click += (s, e) => RestartElevatedWithCurrentState();
                rightPanel.Children.Add(btnAdmin);
            }

            DockPanel.SetDock(rightPanel, Dock.Right);
            topRow.Children.Insert(0, rightPanel);
            stack.Children.Add(topRow);

            var driveRow = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
            _txtDriveSummary = new TextBlock
            {
                FontSize = 12,
                Foreground = TextSecondary,
                VerticalAlignment = VerticalAlignment.Center
            };
            var btnRefreshDrives = MakeMiniButton("刷新容量");
            btnRefreshDrives.Click += (s, e) => RefreshDriveBar();
            DockPanel.SetDock(btnRefreshDrives, Dock.Right);
            driveRow.Children.Add(btnRefreshDrives);
            driveRow.Children.Add(_txtDriveSummary);
            stack.Children.Add(driveRow);

            card.Child = stack;
            return card;
        }

        private UIElement BuildMigrateTab()
        {
            var grid = new Grid { Margin = new Thickness(4, 10, 4, 4) };
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Drop + Source
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Analysis card
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Target + options
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Backup banner (optional)
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Action buttons + progress
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // Log

            // Row 0: Drop Zone & Source selector
            var srcCard = MakeCard(new Thickness(12));
            var srcStack = new StackPanel();

            _dropZone = new Border
            {
                Background = AccentBlueSoft,
                BorderBrush = AccentBlue,
                BorderThickness = new Thickness(1.5),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(12, 10, 12, 10),
                Margin = new Thickness(0, 0, 0, 10),
                Cursor = Cursors.Hand
            };
            var dropText = new TextBlock
            {
                Text = "将任意文件夹拖放到此处（或点击选择）  —  自动统计实体大小、体检红线并按您的习惯生成目标路径",
                Foreground = AccentBlue,
                FontWeight = FontWeights.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Center,
                TextWrapping = TextWrapping.Wrap
            };
            _dropZone.Child = dropText;
            _dropZone.MouseLeftButtonUp += (s, e) => BrowseSourceFolder();
            srcStack.Children.Add(_dropZone);

            var srcRow = new DockPanel();
            srcRow.Children.Add(new TextBlock
            {
                Text = "源文件夹：",
                Width = 76,
                VerticalAlignment = VerticalAlignment.Center,
                FontWeight = FontWeights.SemiBold
            });
            var btnSrcPaste = MakeButton("粘贴", false);
            btnSrcPaste.Margin = new Thickness(6, 0, 0, 0);
            btnSrcPaste.Click += (s, e) =>
            {
                if (Clipboard.ContainsText())
                {
                    _txtSource.Text = PathUtils.NormalizePath(Clipboard.GetText());
                    ApplyAutoTargetAndAnalyze();
                }
            };
            var btnSrcBrowse = MakeButton("浏览...", false);
            btnSrcBrowse.Margin = new Thickness(6, 0, 0, 0);
            btnSrcBrowse.Click += (s, e) => BrowseSourceFolder();

            DockPanel.SetDock(btnSrcPaste, Dock.Right);
            DockPanel.SetDock(btnSrcBrowse, Dock.Right);
            srcRow.Children.Add(btnSrcPaste);
            srcRow.Children.Add(btnSrcBrowse);

            _txtSource = new TextBox
            {
                Height = 30,
                VerticalContentAlignment = VerticalAlignment.Center,
                Padding = new Thickness(8, 0, 8, 0),
                BorderBrush = BorderLight
            };
            _txtSource.LostFocus += (s, e) => ApplyAutoTargetAndAnalyze();
            _txtSource.KeyDown += (s, e) =>
            {
                if (e.Key == Key.Enter) ApplyAutoTargetAndAnalyze();
            };
            srcRow.Children.Add(_txtSource);
            srcStack.Children.Add(srcRow);
            srcCard.Child = srcStack;
            Grid.SetRow(srcCard, 0);
            grid.Children.Add(srcCard);

            // Row 1: Analysis & Safety Card
            _analysisCard = MakeCard(new Thickness(12, 10, 12, 10));
            _analysisCard.Margin = new Thickness(0, 8, 0, 0);
            var anaStack = new StackPanel();
            var anaTop = new DockPanel();

            _riskBadge = new Border
            {
                CornerRadius = new CornerRadius(10),
                Padding = new Thickness(10, 3, 10, 3),
                Background = BgWindow,
                BorderBrush = BorderLight,
                BorderThickness = new Thickness(1),
                VerticalAlignment = VerticalAlignment.Center
            };
            _txtRiskBadge = new TextBlock { Text = "等待选择", FontSize = 12, FontWeight = FontWeights.Bold, Foreground = TextSecondary };
            _riskBadge.Child = _txtRiskBadge;

            _txtSizeSummary = new TextBlock
            {
                Text = "拖入或选择文件夹后，将自动扫描真实占用与安全状态",
                Margin = new Thickness(10, 0, 0, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = TextSecondary
            };

            _btnJumpManage = MakeMiniButton("去联接管理还原");
            _btnJumpManage.Visibility = Visibility.Collapsed;
            _btnJumpManage.Click += (s, e) =>
            {
                _tabs.SelectedIndex = 1;
                if (_currentAnalysis != null) _txtFilter.Text = _currentAnalysis.NormalizedSource;
            };
            DockPanel.SetDock(_btnJumpManage, Dock.Right);
            anaTop.Children.Add(_btnJumpManage);
            anaTop.Children.Add(_riskBadge);
            anaTop.Children.Add(_txtSizeSummary);
            anaStack.Children.Add(anaTop);

            _txtRiskDetail = new TextBlock
            {
                Margin = new Thickness(0, 6, 0, 0),
                TextWrapping = TextWrapping.Wrap,
                Foreground = TextSecondary,
                FontSize = 12.5,
                Visibility = Visibility.Collapsed
            };
            anaStack.Children.Add(_txtRiskDetail);

            _chkConfirmHighRisk = new CheckBox
            {
                Content = "我已阅读上述高风险警告，了解可能带来的软件异常，仍确认继续执行",
                Margin = new Thickness(0, 8, 0, 0),
                Foreground = RedFg,
                FontWeight = FontWeights.SemiBold,
                Visibility = Visibility.Collapsed
            };
            _chkConfirmHighRisk.Checked += (s, e) => UpdateExecuteButtonState();
            _chkConfirmHighRisk.Unchecked += (s, e) => UpdateExecuteButtonState();
            anaStack.Children.Add(_chkConfirmHighRisk);

            _analysisCard.Child = anaStack;
            Grid.SetRow(_analysisCard, 1);
            grid.Children.Add(_analysisCard);

            // Row 2: Target Path & Mode Card
            var dstCard = MakeCard(new Thickness(12));
            dstCard.Margin = new Thickness(0, 8, 0, 0);
            var dstStack = new StackPanel();

            var dstRow = new DockPanel();
            dstRow.Children.Add(new TextBlock
            {
                Text = "目标路径：",
                Width = 76,
                VerticalAlignment = VerticalAlignment.Center,
                FontWeight = FontWeights.SemiBold
            });

            var driveBtns = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(6, 0, 0, 0) };
            foreach (var drv in ShellHelper.GetFixedDriveLetters())
            {
                if (drv == "C") continue;
                string letter = drv;
                var b = MakeMiniButton(letter + "盘");
                b.Margin = new Thickness(0, 0, 4, 0);
                b.ToolTip = "一键切换目标路径到 " + letter + " 盘";
                b.Click += (s, e) =>
                {
                    _txtTarget.Text = _config.SwitchTargetDrive(_txtSource.Text, _txtTarget.Text, letter);
                    _txtRuleHint.Text = "已快速切换目标至 " + letter + " 盘";
                };
                driveBtns.Children.Add(b);
            }
            var btnDstBrowse = MakeButton("浏览...", false);
            btnDstBrowse.Margin = new Thickness(2, 0, 0, 0);
            btnDstBrowse.Click += (s, e) => BrowseTargetFolder();
            driveBtns.Children.Add(btnDstBrowse);

            DockPanel.SetDock(driveBtns, Dock.Right);
            dstRow.Children.Add(driveBtns);

            _txtTarget = new TextBox
            {
                Height = 30,
                VerticalContentAlignment = VerticalAlignment.Center,
                Padding = new Thickness(8, 0, 8, 0),
                BorderBrush = BorderLight
            };
            dstRow.Children.Add(_txtTarget);
            dstStack.Children.Add(dstRow);

            _txtRuleHint = new TextBlock
            {
                Text = "映射规律：Program Files / ProgramData → D盘；AppData\\Local / 点目录 → E:\\Local",
                FontSize = 11.5,
                Foreground = TextSecondary,
                Margin = new Thickness(76, 4, 0, 8)
            };
            dstStack.Children.Add(_txtRuleHint);

            var optRow = new WrapPanel { Margin = new Thickness(76, 0, 0, 0) };
            _rbMigrate = new RadioButton
            {
                Content = "迁移文件并创建联接（推荐，含校验与回滚）",
                IsChecked = true,
                Margin = new Thickness(0, 0, 18, 4),
                VerticalContentAlignment = VerticalAlignment.Center
            };
            _rbLinkOnly = new RadioButton
            {
                Content = "仅创建联接（目标已有数据，源为空或不存在）",
                Margin = new Thickness(0, 0, 18, 4),
                VerticalContentAlignment = VerticalAlignment.Center
            };
            _rbMigrate.Checked += (s, e) => { if (_chkAutoDeleteBackup != null) _chkAutoDeleteBackup.IsEnabled = true; TriggerSourceAnalysis(); };
            _rbLinkOnly.Checked += (s, e) => { if (_chkAutoDeleteBackup != null) _chkAutoDeleteBackup.IsEnabled = false; TriggerSourceAnalysis(); };

            _chkAutoDeleteBackup = new CheckBox
            {
                Content = "校验通过后自动清理源目录临时备份",
                IsChecked = _config.AutoDeleteBackupAfterVerify,
                Margin = new Thickness(0, 0, 0, 4),
                VerticalContentAlignment = VerticalAlignment.Center
            };
            optRow.Children.Add(_rbMigrate);
            optRow.Children.Add(_rbLinkOnly);
            optRow.Children.Add(_chkAutoDeleteBackup);
            dstStack.Children.Add(optRow);

            dstCard.Child = dstStack;
            Grid.SetRow(dstCard, 2);
            grid.Children.Add(dstCard);

            // Row 3: Optional Kept Backup Banner
            _backupBanner = new Border
            {
                Background = AmberBg,
                BorderBrush = AmberBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(10, 6, 10, 6),
                Margin = new Thickness(0, 8, 0, 0),
                Visibility = Visibility.Collapsed
            };
            var bakRow = new DockPanel();
            var btnDelBak = MakeMiniButton("立即安全删除备份");
            btnDelBak.Margin = new Thickness(6, 0, 0, 0);
            btnDelBak.Click += (s, e) => DeleteKeptBackup();
            var btnOpenBak = MakeMiniButton("打开位置");
            btnOpenBak.Click += (s, e) => ShellHelper.OpenInExplorer(_lastKeptBackup);
            DockPanel.SetDock(btnDelBak, Dock.Right);
            DockPanel.SetDock(btnOpenBak, Dock.Right);
            bakRow.Children.Add(btnDelBak);
            bakRow.Children.Add(btnOpenBak);
            _txtBackupBanner = new TextBlock { Foreground = AmberFg, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            bakRow.Children.Add(_txtBackupBanner);
            _backupBanner.Child = bakRow;
            Grid.SetRow(_backupBanner, 3);
            grid.Children.Add(_backupBanner);

            // Row 4: Action Bar + Progress
            var actPanel = new DockPanel { Margin = new Thickness(0, 10, 0, 8) };
            _btnExecute = MakeButton("开始迁移并创建联接", true);
            _btnExecute.Height = 36;
            _btnExecute.Padding = new Thickness(18, 0, 18, 0);
            _btnExecute.IsEnabled = false;
            _btnExecute.Click += (s, e) => OnExecuteClicked();

            _btnPreview = MakeButton("预览命令 / 脚本", false);
            _btnPreview.Height = 36;
            _btnPreview.Margin = new Thickness(8, 0, 0, 0);
            _btnPreview.Click += (s, e) => ShowCommandPreview();

            _btnCancel = MakeButton("取消执行", false);
            _btnCancel.Height = 36;
            _btnCancel.Margin = new Thickness(8, 0, 0, 0);
            _btnCancel.IsEnabled = false;
            _btnCancel.Click += (s, e) => { if (_opCts != null) _opCts.Cancel(); };

            var btnClearLog = MakeMiniButton("清空日志");
            btnClearLog.Click += (s, e) => _txtLog.Clear();

            DockPanel.SetDock(btnClearLog, Dock.Right);
            actPanel.Children.Add(btnClearLog);
            actPanel.Children.Add(_btnExecute);
            actPanel.Children.Add(_btnPreview);
            actPanel.Children.Add(_btnCancel);

            _progressBar = new ProgressBar
            {
                Height = 10,
                Margin = new Thickness(14, 0, 14, 0),
                Minimum = 0,
                Maximum = 100,
                VerticalAlignment = VerticalAlignment.Center
            };
            actPanel.Children.Add(_progressBar);
            Grid.SetRow(actPanel, 4);
            grid.Children.Add(actPanel);

            // Row 5: Real-time Log Console
            var logCard = MakeCard(new Thickness(8));
            _txtLog = new TextBox
            {
                IsReadOnly = true,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                TextWrapping = TextWrapping.NoWrap,
                FontFamily = new FontFamily("Consolas, Microsoft YaHei Mono, Courier New"),
                FontSize = 12,
                BorderThickness = new Thickness(0),
                Background = Brushes.Transparent,
                Text = "就绪。直接将需要释放空间的文件夹拖放到上方蓝色区域即可开始。" + Environment.NewLine
            };
            logCard.Child = _txtLog;
            Grid.SetRow(logCard, 5);
            grid.Children.Add(logCard);

            return grid;
        }

        private UIElement BuildManageTab()
        {
            var grid = new Grid { Margin = new Thickness(4, 10, 4, 4) };
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            // Top toolbar
            var topCard = MakeCard(new Thickness(10));
            var bar = new DockPanel();
            _btnRefreshScan = MakeButton("刷新扫描", true);
            _btnRefreshScan.Click += (s, e) => StartJunctionScan();
            bar.Children.Add(_btnRefreshScan);

            _txtFilter = new TextBox
            {
                Width = 220,
                Height = 28,
                Margin = new Thickness(10, 0, 10, 0),
                VerticalContentAlignment = VerticalAlignment.Center,
                Padding = new Thickness(6, 0, 6, 0),
                BorderBrush = BorderLight,
                ToolTip = "输入关键词过滤源路径或目标路径"
            };
            _txtFilter.TextChanged += (s, e) => ApplyJunctionFilter();
            bar.Children.Add(new TextBlock { Text = "  筛选：", VerticalAlignment = VerticalAlignment.Center, Foreground = TextSecondary });
            bar.Children.Add(_txtFilter);

            _txtScanSummary = new TextBlock
            {
                Text = "正在扫描现有跨盘目录联接...",
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = TextSecondary,
                HorizontalAlignment = HorizontalAlignment.Right
            };
            DockPanel.SetDock(_txtScanSummary, Dock.Right);
            bar.Children.Insert(0, _txtScanSummary);
            topCard.Child = bar;
            Grid.SetRow(topCard, 0);
            grid.Children.Add(topCard);

            // DataGrid
            var gridCard = MakeCard(new Thickness(6));
            gridCard.Margin = new Thickness(0, 8, 0, 8);
            _gridJunctions = new DataGrid
            {
                AutoGenerateColumns = false,
                IsReadOnly = true,
                SelectionMode = DataGridSelectionMode.Single,
                HeadersVisibility = DataGridHeadersVisibility.Column,
                GridLinesVisibility = DataGridGridLinesVisibility.Horizontal,
                HorizontalGridLinesBrush = BorderLight,
                BorderThickness = new Thickness(0),
                Background = Brushes.White,
                RowHeight = 28,
                CanUserResizeRows = false
            };

            _gridJunctions.Columns.Add(new DataGridTextColumn { Header = "状态", Binding = new Binding("StatusText"), Width = 72 });
            _gridJunctions.Columns.Add(new DataGridTextColumn { Header = "类型", Binding = new Binding("LinkType"), Width = 78 });
            _gridJunctions.Columns.Add(new DataGridTextColumn { Header = "目标大小", Binding = new Binding("SizeText"), Width = 92 });
            _gridJunctions.Columns.Add(new DataGridTextColumn { Header = "原路径（联接点）", Binding = new Binding("SourcePath"), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
            _gridJunctions.Columns.Add(new DataGridTextColumn { Header = "实际存储路径（目标）", Binding = new Binding("TargetPath"), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });

            _junctionView = CollectionViewSource.GetDefaultView(_junctionRows);
            _gridJunctions.ItemsSource = _junctionView;
            gridCard.Child = _gridJunctions;
            Grid.SetRow(gridCard, 1);
            grid.Children.Add(gridCard);

            // Bottom action buttons
            var botCard = MakeCard(new Thickness(10));
            var botPanel = new WrapPanel();

            var btnOpenSrc = MakeButton("打开源目录", false);
            btnOpenSrc.Margin = new Thickness(0, 0, 8, 0);
            btnOpenSrc.Click += (s, e) =>
            {
                var item = GetSelectedJunction();
                if (item != null) ShellHelper.OpenInExplorer(item.SourcePath);
            };

            var btnOpenDst = MakeButton("打开目标目录", false);
            btnOpenDst.Margin = new Thickness(0, 0, 8, 0);
            btnOpenDst.Click += (s, e) =>
            {
                var item = GetSelectedJunction();
                if (item != null) ShellHelper.OpenInExplorer(item.TargetPath);
            };

            var btnCopyPair = MakeButton("复制映射路径", false);
            btnCopyPair.Margin = new Thickness(0, 0, 16, 0);
            btnCopyPair.Click += (s, e) =>
            {
                var item = GetSelectedJunction();
                if (item != null)
                {
                    Clipboard.SetText(item.SourcePath + "  -->  " + item.TargetPath);
                    MessageBox.Show("已复制到剪贴板。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                }
            };

            var btnRestore = MakeButton("一键还原回原位", true);
            btnRestore.Margin = new Thickness(0, 0, 8, 0);
            btnRestore.Click += (s, e) => OnRestoreSelectedJunction();

            var btnUnlink = MakeButton("仅删除联接（保留目标文件）", false);
            btnUnlink.Foreground = RedFg;
            btnUnlink.Click += (s, e) => OnUnlinkSelectedJunction();

            botPanel.Children.Add(btnOpenSrc);
            botPanel.Children.Add(btnOpenDst);
            botPanel.Children.Add(btnCopyPair);
            botPanel.Children.Add(btnRestore);
            botPanel.Children.Add(btnUnlink);
            botCard.Child = botPanel;
            Grid.SetRow(botCard, 2);
            grid.Children.Add(botCard);

            return grid;
        }

        private UIElement BuildSettingsTab()
        {
            var grid = new Grid { Margin = new Thickness(4, 10, 4, 4) };
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // SendTo card
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1.2, GridUnitType.Star) }); // Rules table
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // History log

            // Card 1: Windows Integration
            var intCard = MakeCard(new Thickness(12));
            var intStack = new StackPanel();
            intStack.Children.Add(new TextBlock
            {
                Text = "快捷集成（免改注册表，随时可移除）",
                FontWeight = FontWeights.Bold,
                Margin = new Thickness(0, 0, 0, 6)
            });

            var intRow = new DockPanel();
            _btnToggleSendTo = MakeButton("添加到右键「发送到」", true);
            _btnToggleSendTo.Click += (s, e) => ToggleSendTo();
            var btnDesktopSc = MakeButton("创建桌面快捷方式", false);
            btnDesktopSc.Margin = new Thickness(8, 0, 0, 0);
            btnDesktopSc.Click += (s, e) => CreateDesktopShortcut();
            DockPanel.SetDock(btnDesktopSc, Dock.Right);
            DockPanel.SetDock(_btnToggleSendTo, Dock.Right);
            intRow.Children.Add(btnDesktopSc);
            intRow.Children.Add(_btnToggleSendTo);

            _txtSendToStatus = new TextBlock
            {
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = TextSecondary,
                TextWrapping = TextWrapping.Wrap
            };
            intRow.Children.Add(_txtSendToStatus);
            intStack.Children.Add(intRow);
            intCard.Child = intStack;
            Grid.SetRow(intCard, 0);
            grid.Children.Add(intCard);

            // Card 2: Mapping Rules Editor
            var ruleCard = MakeCard(new Thickness(12));
            ruleCard.Margin = new Thickness(0, 8, 0, 8);
            var ruleDock = new DockPanel();

            var ruleTop = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
            ruleTop.Children.Add(new TextBlock
            {
                Text = "您的路径映射习惯规则（按最长前缀优先匹配，支持 %USERPROFILE% 等环境变量）",
                FontWeight = FontWeights.Bold,
                VerticalAlignment = VerticalAlignment.Center
            });
            var ruleBtns = new StackPanel { Orientation = Orientation.Horizontal };
            var btnAddRule = MakeMiniButton("+ 新增");
            btnAddRule.Margin = new Thickness(0, 0, 4, 0);
            btnAddRule.Click += (s, e) => _ruleRows.Add(new MappingRule { Name = "自定义规则", SourcePrefix = @"C:\", TargetPrefix = @"D:\", Enabled = true });
            var btnDelRule = MakeMiniButton("删除选中");
            btnDelRule.Margin = new Thickness(0, 0, 4, 0);
            btnDelRule.Click += (s, e) =>
            {
                var r = _gridRules.SelectedItem as MappingRule;
                if (r != null) _ruleRows.Remove(r);
            };
            var btnResetRule = MakeMiniButton("恢复默认");
            btnResetRule.Margin = new Thickness(0, 0, 4, 0);
            btnResetRule.Click += (s, e) =>
            {
                _ruleRows.Clear();
                foreach (var r in AppConfig.CreateDefault().MappingRules) _ruleRows.Add(r);
            };
            var btnSaveRule = MakeButton("保存规则", true);
            btnSaveRule.Height = 26;
            btnSaveRule.Padding = new Thickness(10, 0, 10, 0);
            btnSaveRule.Click += (s, e) => SaveRulesFromGrid();
            ruleBtns.Children.Add(btnAddRule);
            ruleBtns.Children.Add(btnDelRule);
            ruleBtns.Children.Add(btnResetRule);
            ruleBtns.Children.Add(btnSaveRule);
            DockPanel.SetDock(ruleBtns, Dock.Right);
            ruleTop.Children.Insert(0, ruleBtns);
            DockPanel.SetDock(ruleTop, Dock.Top);
            ruleDock.Children.Add(ruleTop);

            _gridRules = new DataGrid
            {
                AutoGenerateColumns = false,
                CanUserAddRows = false,
                HeadersVisibility = DataGridHeadersVisibility.Column,
                GridLinesVisibility = DataGridGridLinesVisibility.Horizontal,
                HorizontalGridLinesBrush = BorderLight,
                BorderBrush = BorderLight,
                BorderThickness = new Thickness(1),
                RowHeight = 26,
                ItemsSource = _ruleRows
            };
            _gridRules.Columns.Add(new DataGridCheckBoxColumn { Header = "启用", Binding = new Binding("Enabled"), Width = 50 });
            _gridRules.Columns.Add(new DataGridTextColumn { Header = "规则名称", Binding = new Binding("Name"), Width = 180 });
            _gridRules.Columns.Add(new DataGridTextColumn { Header = "源路径前缀", Binding = new Binding("SourcePrefix"), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
            _gridRules.Columns.Add(new DataGridTextColumn { Header = "目标路径前缀", Binding = new Binding("TargetPrefix"), Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
            ruleDock.Children.Add(_gridRules);
            ruleCard.Child = ruleDock;
            Grid.SetRow(ruleCard, 1);
            grid.Children.Add(ruleCard);

            // Card 3: History Log
            var histCard = MakeCard(new Thickness(12));
            var histDock = new DockPanel();
            var histTop = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            histTop.Children.Add(new TextBlock { Text = "操作历史记录 (history.log)", FontWeight = FontWeights.Bold, VerticalAlignment = VerticalAlignment.Center });
            var btnOpenHist = MakeMiniButton("打开文件");
            btnOpenHist.Margin = new Thickness(6, 0, 0, 0);
            btnOpenHist.Click += (s, e) => ShellHelper.OpenInExplorer(AppConfig.GetHistoryPath());
            var btnRefHist = MakeMiniButton("刷新");
            btnRefHist.Click += (s, e) => RefreshHistoryUi();
            DockPanel.SetDock(btnOpenHist, Dock.Right);
            DockPanel.SetDock(btnRefHist, Dock.Right);
            histTop.Children.Insert(0, btnOpenHist);
            histTop.Children.Insert(1, btnRefHist);
            DockPanel.SetDock(histTop, Dock.Top);
            histDock.Children.Add(histTop);

            _txtHistory = new TextBox
            {
                IsReadOnly = true,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                FontFamily = new FontFamily("Consolas, Microsoft YaHei Mono"),
                FontSize = 11.5,
                BorderBrush = BorderLight,
                Background = BgWindow
            };
            histDock.Children.Add(_txtHistory);
            histCard.Child = histDock;
            Grid.SetRow(histCard, 2);
            grid.Children.Add(histCard);

            return grid;
        }

        private Border MakeCard(Thickness padding)
        {
            return new Border
            {
                Background = BgCard,
                BorderBrush = BorderLight,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = padding
            };
        }

        private Button MakeButton(string text, bool primary)
        {
            return new Button
            {
                Content = text,
                Height = 30,
                Padding = new Thickness(12, 0, 12, 0),
                Cursor = Cursors.Hand,
                Background = primary ? AccentBlue : Brushes.White,
                Foreground = primary ? Brushes.White : TextPrimary,
                BorderBrush = primary ? AccentBlue : BorderLight,
                BorderThickness = new Thickness(1),
                FontWeight = primary ? FontWeights.SemiBold : FontWeights.Normal
            };
        }

        private Button MakeMiniButton(string text)
        {
            return new Button
            {
                Content = text,
                Height = 24,
                Padding = new Thickness(8, 0, 8, 0),
                FontSize = 11.5,
                Cursor = Cursors.Hand,
                Background = Brushes.White,
                Foreground = TextPrimary,
                BorderBrush = BorderLight,
                BorderThickness = new Thickness(1)
            };
        }

        // ==================== Drag & Drop ====================

        private void OnWindowDragOver(object sender, DragEventArgs e)
        {
            if (e.Data.GetDataPresent(DataFormats.FileDrop))
            {
                e.Effects = DragDropEffects.Link;
                if (_dropZone != null) _dropZone.Background = GreenBg;
            }
            else
            {
                e.Effects = DragDropEffects.None;
            }
            e.Handled = true;
        }

        private void OnWindowDrop(object sender, DragEventArgs e)
        {
            if (_dropZone != null) _dropZone.Background = AccentBlueSoft;
            if (!e.Data.GetDataPresent(DataFormats.FileDrop)) return;
            var paths = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (paths == null || paths.Length == 0) return;

            _tabs.SelectedIndex = 0;
            _txtSource.Text = PathUtils.NormalizePath(paths[0]);
            ApplyAutoTargetAndAnalyze();
        }

        // ==================== Folder Browsers ====================

        private void BrowseSourceFolder()
        {
            using (var dlg = new WinForms.FolderBrowserDialog())
            {
                dlg.Description = "请选择要迁移并创建目录联接的源文件夹";
                dlg.ShowNewFolderButton = false;
                if (!string.IsNullOrWhiteSpace(_txtSource.Text) && Directory.Exists(_txtSource.Text))
                    dlg.SelectedPath = _txtSource.Text;
                if (dlg.ShowDialog() == WinForms.DialogResult.OK)
                {
                    _txtSource.Text = PathUtils.NormalizePath(dlg.SelectedPath);
                    ApplyAutoTargetAndAnalyze();
                }
            }
        }

        private void BrowseTargetFolder()
        {
            using (var dlg = new WinForms.FolderBrowserDialog())
            {
                dlg.Description = "请选择迁移目标位置（可新建目标文件夹）";
                dlg.ShowNewFolderButton = true;
                if (!string.IsNullOrWhiteSpace(_txtTarget.Text))
                {
                    string parent = Directory.Exists(_txtTarget.Text) ? _txtTarget.Text : Path.GetDirectoryName(_txtTarget.Text);
                    if (!string.IsNullOrEmpty(parent) && Directory.Exists(parent))
                        dlg.SelectedPath = parent;
                }
                if (dlg.ShowDialog() == WinForms.DialogResult.OK)
                {
                    string picked = PathUtils.NormalizePath(dlg.SelectedPath);
                    string srcName = Path.GetFileName(PathUtils.NormalizePath(_txtSource.Text));
                    if (!string.IsNullOrEmpty(srcName) &&
                        !string.Equals(Path.GetFileName(picked), srcName, StringComparison.OrdinalIgnoreCase) &&
                        Directory.GetFileSystemEntries(picked).Length > 0 &&
                        _rbMigrate.IsChecked == true)
                    {
                        picked = Path.Combine(picked, srcName);
                    }
                    _txtTarget.Text = picked;
                    _txtRuleHint.Text = "已手动选择目标路径";
                }
            }
        }

        // ==================== Analysis & Auto Mapping ====================

        private void ApplyAutoTargetAndAnalyze()
        {
            string src = PathUtils.NormalizePath(_txtSource.Text);
            if (!string.IsNullOrEmpty(src) && !_suppressAutoSuggest)
            {
                var sug = _config.SuggestTarget(src);
                _txtTarget.Text = sug.TargetPath;
                _txtRuleHint.Text = "自动匹配：" + sug.MatchedRuleName;
            }
            TriggerSourceAnalysis();
        }

        private void TriggerSourceAnalysis()
        {
            if (_analyzeCts != null) _analyzeCts.Cancel();
            _analyzeCts = new CancellationTokenSource();
            var token = _analyzeCts.Token;
            string src = PathUtils.NormalizePath(_txtSource.Text);
            bool linkOnly = _rbLinkOnly.IsChecked == true;

            _currentAnalysis = null;
            _chkConfirmHighRisk.IsChecked = false;
            _chkConfirmHighRisk.Visibility = Visibility.Collapsed;
            _btnJumpManage.Visibility = Visibility.Collapsed;
            _btnExecute.IsEnabled = false;

            if (string.IsNullOrEmpty(src))
            {
                SetBadge("等待选择", BgWindow, TextSecondary, BorderLight);
                _txtSizeSummary.Text = "拖入或选择文件夹后，将自动扫描真实占用与安全状态";
                _txtRiskDetail.Visibility = Visibility.Collapsed;
                return;
            }

            SetBadge("体检中...", AccentBlueSoft, AccentBlue, AccentBlue);
            _txtSizeSummary.Text = "正在统计真实物理大小、检查嵌套联接、运行进程与系统服务...";
            _txtRiskDetail.Visibility = Visibility.Collapsed;

            Task.Run(() => SafetyAnalyzer.Analyze(src, linkOnly, token), token).ContinueWith(t =>
            {
                if (token.IsCancellationRequested || t.IsFaulted) return;
                Dispatcher.Invoke(() => ApplyAnalysisToUi(t.Result));
            });
        }

        private void ApplyAnalysisToUi(SourceAnalysis ana)
        {
            _currentAnalysis = ana;
            if (ana.IsReparsePoint)
            {
                SetBadge("已是联接", AmberBg, AmberFg, AmberBorder);
                _txtSizeSummary.Text = string.Format("类型：{0}  →  {1}", ana.ReparseType, ana.ReparseTarget);
                _btnJumpManage.Visibility = Visibility.Visible;
            }
            else if (!string.IsNullOrEmpty(ana.AncestorReparsePath))
            {
                SetBadge("位于联接内", AmberBg, AmberFg, AmberBorder);
                _txtSizeSummary.Text = "上级目录已联接至：" + ana.AncestorReparseTarget;
            }
            else if (ana.Exists)
            {
                string extra = ana.Stats.AccessDeniedCount > 0 ? string.Format("（{0} 项受限未计入）", ana.Stats.AccessDeniedCount) : "";
                _txtSizeSummary.Text = string.Format("实占空间：{0}  |  {1} 个文件，{2} 个子目录{3}",
                    PathUtils.FormatBytes(ana.Stats.TotalBytes), ana.Stats.FileCount, ana.Stats.FolderCount, extra);

                switch (ana.Risk)
                {
                    case RiskLevel.Safe:
                        SetBadge("安全可迁", GreenBg, GreenFg, GreenBorder);
                        break;
                    case RiskLevel.Caution:
                        SetBadge("注意事项", AmberBg, AmberFg, AmberBorder);
                        break;
                    case RiskLevel.HighRisk:
                        SetBadge("高风险警示", RedBg, RedFg, RedBorder);
                        _chkConfirmHighRisk.Visibility = Visibility.Visible;
                        break;
                    case RiskLevel.Blocked:
                        SetBadge("红线禁止", RedBg, RedFg, RedBorder);
                        break;
                }
            }
            else
            {
                if (ana.Risk == RiskLevel.Blocked)
                    SetBadge("不可执行", RedBg, RedFg, RedBorder);
                else
                    SetBadge("仅建联接", AccentBlueSoft, AccentBlue, AccentBlue);
                _txtSizeSummary.Text = "源路径当前不存在（仅创建联接模式）";
            }

            if (ana.RiskReasons.Count > 0)
            {
                _txtRiskDetail.Text = string.Join(Environment.NewLine, ana.RiskReasons.Select(r => "• " + r));
                _txtRiskDetail.Foreground = ana.Risk >= RiskLevel.HighRisk ? RedFg : (ana.Risk == RiskLevel.Caution ? AmberFg : GreenFg);
                _txtRiskDetail.Visibility = Visibility.Visible;
            }
            else
            {
                _txtRiskDetail.Visibility = Visibility.Collapsed;
            }

            UpdateExecuteButtonState();
        }

        private void SetBadge(string text, Brush bg, Brush fg, Brush border)
        {
            _txtRiskBadge.Text = text;
            _txtRiskBadge.Foreground = fg;
            _riskBadge.Background = bg;
            _riskBadge.BorderBrush = border;
        }

        private void UpdateExecuteButtonState()
        {
            if (_isBusy || _currentAnalysis == null)
            {
                _btnExecute.IsEnabled = false;
                return;
            }

            bool linkOnly = _rbLinkOnly.IsChecked == true;
            bool needElevationNow = _currentAnalysis.NeedsElevation && !_isElevated;

            if (_currentAnalysis.Risk == RiskLevel.Blocked)
            {
                _btnExecute.Content = "已禁止操作（命中红线或条件不符）";
                _btnExecute.IsEnabled = false;
                return;
            }

            if (_currentAnalysis.Risk == RiskLevel.HighRisk && _chkConfirmHighRisk.IsChecked != true)
            {
                _btnExecute.Content = "请先勾选上方高风险确认框";
                _btnExecute.IsEnabled = false;
                return;
            }

            if (needElevationNow)
            {
                _btnExecute.Content = "以管理员身份重启并继续";
                _btnExecute.IsEnabled = true;
            }
            else
            {
                _btnExecute.Content = linkOnly ? "创建目录联接" : "开始迁移并创建联接";
                _btnExecute.IsEnabled = true;
            }
        }

        // ==================== Execute Migration / Link ====================

        private void ShowCommandPreview()
        {
            string src = PathUtils.NormalizePath(_txtSource.Text);
            string dst = PathUtils.NormalizePath(_txtTarget.Text);
            if (string.IsNullOrEmpty(src) || string.IsNullOrEmpty(dst))
            {
                MessageBox.Show("请先填写源路径与目标路径。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }
            string script = JunctionEngine.BuildPreviewScript(src, dst, _rbLinkOnly.IsChecked == true, _isElevated || SafetyAnalyzer.RequiresAdminPath(src), _chkAutoDeleteBackup.IsChecked == true);
            AppendLog("---------------- 操作预览 ----------------");
            AppendLog(script.TrimEnd());
            AppendLog("------------------------------------------");

            var dlg = new Window
            {
                Title = "命令预览（可复制手动执行）",
                Width = 720,
                Height = 360,
                Owner = this,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Background = BgWindow
            };
            var dock = new DockPanel { Margin = new Thickness(12) };
            var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
            var btnCopy = MakeButton("复制到剪贴板", true);
            btnCopy.Click += (s, e) => { Clipboard.SetText(script); MessageBox.Show("脚本已复制到剪贴板。", "完成"); };
            var btnClose = MakeButton("关闭", false);
            btnClose.Margin = new Thickness(8, 0, 0, 0);
            btnClose.Click += (s, e) => dlg.Close();
            btns.Children.Add(btnCopy);
            btns.Children.Add(btnClose);
            DockPanel.SetDock(btns, Dock.Bottom);
            dock.Children.Add(btns);
            dock.Children.Add(new TextBox
            {
                Text = script,
                IsReadOnly = true,
                FontFamily = new FontFamily("Consolas, Microsoft YaHei Mono"),
                FontSize = 12,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto
            });
            dlg.Content = dock;
            dlg.ShowDialog();
        }

        private void OnExecuteClicked()
        {
            if (_currentAnalysis == null || _currentAnalysis.Risk == RiskLevel.Blocked) return;

            if (_currentAnalysis.NeedsElevation && !_isElevated)
            {
                RestartElevatedWithCurrentState();
                return;
            }

            string src = PathUtils.NormalizePath(_txtSource.Text);
            string dst = PathUtils.NormalizePath(_txtTarget.Text);
            bool linkOnly = _rbLinkOnly.IsChecked == true;
            bool autoDel = _chkAutoDeleteBackup.IsChecked == true;

            string valErr = JunctionEngine.ValidateTargetPath(src, dst, linkOnly, _currentAnalysis.Stats.TotalBytes);
            if (valErr != null)
            {
                MessageBox.Show(valErr, "路径校验未通过", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            string confirmMsg = linkOnly
                ? string.Format("确认创建目录联接？\n\n源路径：{0}\n目标路径：{1}", src, dst)
                : string.Format("确认执行安全迁移并创建目录联接？\n\n源路径：{0}\n目标路径：{1}\n数据大小：{2}（{3} 个文件）\n校验后清理原备份：{4}",
                    src, dst, PathUtils.FormatBytes(_currentAnalysis.Stats.TotalBytes), _currentAnalysis.Stats.FileCount, autoDel ? "是" : "否（保留备份）");

            if (MessageBox.Show(confirmMsg, "执行前确认", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                return;

            _config.AutoDeleteBackupAfterVerify = autoDel;
            try { _config.Save(); } catch { }

            SetBusy(true);
            _backupBanner.Visibility = Visibility.Collapsed;
            _progressBar.Value = 0;
            _opCts = new CancellationTokenSource();
            var token = _opCts.Token;

            AppendLog("==========================================");
            AppendLog("开始执行：" + src + "  -->  " + dst);

            Task.Run(() =>
            {
                if (linkOnly)
                    return JunctionEngine.CreateLinkOnly(src, dst, msg => Dispatcher.BeginInvoke(new Action(() => AppendLog(msg))));
                return JunctionEngine.MigrateAndJunction(
                    src, dst, autoDel, _isElevated,
                    msg => Dispatcher.BeginInvoke(new Action(() => AppendLog(msg))),
                    pct => Dispatcher.BeginInvoke(new Action(() => _progressBar.Value = pct)),
                    token);
            }).ContinueWith(t =>
            {
                Dispatcher.Invoke(() =>
                {
                    SetBusy(false);
                    var res = t.IsFaulted
                        ? new OperationResult { Success = false, Summary = "异常：" + t.Exception.GetBaseException().Message }
                        : t.Result;

                    AppendLog("结果：" + res.Summary);
                    if (res.Success)
                    {
                        _progressBar.Value = 100;
                        if (!string.IsNullOrEmpty(res.BackupPathKept))
                        {
                            _lastKeptBackup = res.BackupPathKept;
                            _txtBackupBanner.Text = "已保留临时备份：" + _lastKeptBackup;
                            _backupBanner.Visibility = Visibility.Visible;
                        }
                        RefreshDriveBar();
                        RefreshHistoryUi();
                        StartJunctionScan();
                        TriggerSourceAnalysis();
                        MessageBox.Show(res.Summary, "操作完成", MessageBoxButton.OK, MessageBoxImage.Information);
                    }
                    else
                    {
                        MessageBox.Show(res.Summary, "操作未完成", MessageBoxButton.OK, MessageBoxImage.Warning);
                    }
                });
            });
        }

        private void DeleteKeptBackup()
        {
            if (string.IsNullOrEmpty(_lastKeptBackup) || !Directory.Exists(_lastKeptBackup))
            {
                _backupBanner.Visibility = Visibility.Collapsed;
                return;
            }
            if (MessageBox.Show("确认永久删除临时备份目录？\n\n" + _lastKeptBackup, "删除备份确认", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                return;

            try
            {
                ReparseHelper.SafeDeletePhysicalDirectory(_lastKeptBackup);
                AppendLog("已手动清理临时备份：" + _lastKeptBackup);
                _lastKeptBackup = null;
                _backupBanner.Visibility = Visibility.Collapsed;
                RefreshDriveBar();
                MessageBox.Show("备份目录已删除，空间已释放！", "完成", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show("删除备份失败：" + ex.Message, "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void RestartElevatedWithCurrentState()
        {
            if (ShellHelper.RestartAsAdmin(_txtSource.Text, _txtTarget.Text, _rbLinkOnly.IsChecked == true))
            {
                Application.Current.Shutdown();
            }
        }

        private void SetBusy(bool busy)
        {
            _isBusy = busy;
            _btnCancel.IsEnabled = busy;
            _btnPreview.IsEnabled = !busy;
            _txtSource.IsEnabled = !busy;
            _txtTarget.IsEnabled = !busy;
            UpdateExecuteButtonState();
        }

        private void AppendLog(string line)
        {
            _txtLog.AppendText("[" + DateTime.Now.ToString("HH:mm:ss") + "] " + line + Environment.NewLine);
            _txtLog.ScrollToEnd();
        }

        // ==================== Tab 2: Manage & Restore ====================

        private void StartJunctionScan()
        {
            if (_scanCts != null) _scanCts.Cancel();
            _scanCts = new CancellationTokenSource();
            var token = _scanCts.Token;

            _btnRefreshScan.IsEnabled = false;
            _txtScanSummary.Text = "正在扫描现有跨盘联接...";
            _junctionRows.Clear();

            Task.Run(() => ReparseHelper.ScanOffDriveJunctions(_config.ScanRoots, _config.ScanMaxDepth, token), token).ContinueWith(t =>
            {
                if (token.IsCancellationRequested || t.IsFaulted) return;
                var list = t.Result;
                Dispatcher.Invoke(() =>
                {
                    foreach (var it in list)
                    {
                        _junctionRows.Add(new JunctionRowViewModel
                        {
                            StatusText = it.StatusText,
                            TargetExists = it.TargetExists,
                            LinkType = it.LinkType,
                            SourcePath = it.SourcePath,
                            TargetPath = it.TargetPath,
                            SizeText = it.SizeText,
                            TargetBytes = it.TargetBytes
                        });
                    }
                    int ok = list.Count(x => x.TargetExists);
                    int broken = list.Count - ok;
                    _txtScanSummary.Text = string.Format("共发现 {0} 个跨盘联接（正常 {1}，失效 {2}）", list.Count, ok, broken);
                    _btnRefreshScan.IsEnabled = true;

                    // Compute target sizes in background without freezing UI
                    var snapshot = _junctionRows.ToList();
                    Task.Run(() =>
                    {
                        foreach (var row in snapshot)
                        {
                            if (token.IsCancellationRequested) break;
                            if (!row.TargetExists) continue;
                            var st = ReparseHelper.MeasurePhysicalFolder(row.TargetPath, token);
                            if (token.IsCancellationRequested) break;
                            string text = PathUtils.FormatBytes(st.TotalBytes);
                            Dispatcher.BeginInvoke(new Action(() =>
                            {
                                row.TargetBytes = st.TotalBytes;
                                row.SizeText = text;
                            }));
                        }
                    }, token);
                });
            });
        }

        private void ApplyJunctionFilter()
        {
            if (_junctionView == null) return;
            string q = (_txtFilter.Text ?? "").Trim();
            if (string.IsNullOrEmpty(q))
            {
                _junctionView.Filter = null;
            }
            else
            {
                _junctionView.Filter = obj =>
                {
                    var r = obj as JunctionRowViewModel;
                    if (r == null) return false;
                    return (r.SourcePath != null && r.SourcePath.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0) ||
                           (r.TargetPath != null && r.TargetPath.IndexOf(q, StringComparison.OrdinalIgnoreCase) >= 0);
                };
            }
        }

        private JunctionRowViewModel GetSelectedJunction()
        {
            var item = _gridJunctions.SelectedItem as JunctionRowViewModel;
            if (item == null)
                MessageBox.Show("请先在列表中选中一条目录联接记录。", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return item;
        }

        private void OnRestoreSelectedJunction()
        {
            var item = GetSelectedJunction();
            if (item == null) return;

            if (SafetyAnalyzer.RequiresAdminPath(item.SourcePath) && !_isElevated)
            {
                if (MessageBox.Show("还原系统目录下的联接需要管理员权限，是否以管理员身份重启本工具？", "需要管理员权限", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
                    RestartElevatedWithCurrentState();
                return;
            }

            var ans = MessageBox.Show(
                string.Format("确定将目标目录的数据完整复制并还原回原位置？\n\n联接位置：{0}\n数据来源：{1}\n\n（点「是」将保留目标盘旧目录作为双保险；点「否」则取消操作）",
                    item.SourcePath, item.TargetPath),
                "一键还原确认", MessageBoxButton.YesNo, MessageBoxImage.Question);
            if (ans != MessageBoxResult.Yes) return;

            bool delTarget = MessageBox.Show(
                "还原校验通过后，是否自动删除目标盘旧目录以释放目标盘空间？\n\n选择「否」将保留目标盘旧目录（更保守），选择「是」将自动清理。",
                "是否删除目标盘旧目录", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;

            _tabs.SelectedIndex = 0;
            SetBusy(true);
            _progressBar.Value = 0;
            _opCts = new CancellationTokenSource();
            var token = _opCts.Token;

            AppendLog("==========================================");
            AppendLog("开始还原联接：" + item.SourcePath + "  <--  " + item.TargetPath);

            Task.Run(() => JunctionEngine.RestoreJunction(
                item.SourcePath, delTarget, _isElevated,
                msg => Dispatcher.BeginInvoke(new Action(() => AppendLog(msg))),
                pct => Dispatcher.BeginInvoke(new Action(() => _progressBar.Value = pct)),
                token)).ContinueWith(t =>
            {
                Dispatcher.Invoke(() =>
                {
                    SetBusy(false);
                    var res = t.IsFaulted
                        ? new OperationResult { Success = false, Summary = "还原异常：" + t.Exception.GetBaseException().Message }
                        : t.Result;
                    AppendLog("还原结果：" + res.Summary);
                    RefreshDriveBar();
                    RefreshHistoryUi();
                    StartJunctionScan();
                    MessageBox.Show(res.Summary, res.Success ? "还原成功" : "还原未完成", MessageBoxButton.OK, res.Success ? MessageBoxImage.Information : MessageBoxImage.Warning);
                });
            });
        }

        private void OnUnlinkSelectedJunction()
        {
            var item = GetSelectedJunction();
            if (item == null) return;

            if (SafetyAnalyzer.RequiresAdminPath(item.SourcePath) && !_isElevated)
            {
                if (MessageBox.Show("删除系统目录下的联接需要管理员权限，是否以管理员身份重启本工具？", "需要管理员权限", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
                    RestartElevatedWithCurrentState();
                return;
            }

            if (MessageBox.Show(
                string.Format("仅移除联接点，不会删除目标目录中的任何文件。\n\n将移除联接：{0}\n保留目标数据：{1}\n\n确认继续？", item.SourcePath, item.TargetPath),
                "移除联接确认", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                return;

            try
            {
                ReparseHelper.RemoveJunctionOnly(item.SourcePath);
                JunctionEngine.AppendHistory("UNLINK", item.SourcePath, item.TargetPath, 0, "OK");
                AppendLog("已安全移除联接点（目标数据完好保留）：" + item.SourcePath);
                StartJunctionScan();
                RefreshHistoryUi();
                MessageBox.Show("联接点已移除，目标盘数据完全保留。", "完成", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show("移除联接失败：" + ex.Message, "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        // ==================== Tab 3: Rules, SendTo & History ====================

        private void RefreshDriveBar()
        {
            _txtDriveSummary.Text = ShellHelper.GetDriveSpaceSummary();
        }

        private void RefreshSendToUi()
        {
            bool installed = ShellHelper.IsSendToInstalled();
            string path = ShellHelper.GetSendToShortcutPath();
            _txtSendToStatus.Text = installed
                ? "已集成右键菜单（在资源管理器右键任意文件夹 → 发送到 → 目录联接助手）\n快捷方式位置：" + path
                : "未集成。开启后无需改注册表，即可在资源管理器右键文件夹 →「发送到」→「目录联接助手」一键打开。";
            _btnToggleSendTo.Content = installed ? "移除右键「发送到」" : "添加到右键「发送到」";
        }

        private void ToggleSendTo()
        {
            try
            {
                if (ShellHelper.IsSendToInstalled())
                {
                    ShellHelper.RemoveSendTo();
                    MessageBox.Show("已从右键「发送到」菜单移除。", "完成", MessageBoxButton.OK, MessageBoxImage.Information);
                }
                else
                {
                    ShellHelper.InstallSendTo();
                    MessageBox.Show("已添加！现在可以在资源管理器右键任意文件夹 → 发送到 → 目录联接助手。", "集成成功", MessageBoxButton.OK, MessageBoxImage.Information);
                }
                RefreshSendToUi();
            }
            catch (Exception ex)
            {
                MessageBox.Show("操作失败：" + ex.Message, "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void CreateDesktopShortcut()
        {
            try
            {
                string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                string lnk = Path.Combine(desktop, "目录联接助手.lnk");
                ShellHelper.CreateShortcut(lnk, System.Reflection.Assembly.GetEntryAssembly().Location, "快速迁移文件夹并创建目录联接");
                MessageBox.Show("已在桌面创建快捷方式：" + lnk + "\n您也可以直接将文件夹拖到桌面图标上打开！", "完成", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show("创建桌面快捷方式失败：" + ex.Message, "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void SaveRulesFromGrid()
        {
            try
            {
                _gridRules.CommitEdit(DataGridEditingUnit.Row, true);
                _config.MappingRules = _ruleRows.ToList();
                _config.Save();
                if (!string.IsNullOrWhiteSpace(_txtSource.Text))
                    ApplyAutoTargetAndAnalyze();
                MessageBox.Show("映射规则已保存至 rules.json 并立即生效。", "保存成功", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            catch (Exception ex)
            {
                MessageBox.Show("保存规则失败：" + ex.Message, "错误", MessageBoxButton.OK, MessageBoxImage.Error);
            }
        }

        private void RefreshHistoryUi()
        {
            string hp = AppConfig.GetHistoryPath();
            if (!File.Exists(hp))
            {
                _txtHistory.Text = "暂无历史操作记录。";
                return;
            }
            try
            {
                var lines = File.ReadAllLines(hp, Encoding.UTF8);
                Array.Reverse(lines);
                _txtHistory.Text = string.Join(Environment.NewLine, lines.Take(100));
            }
            catch
            {
                _txtHistory.Text = "读取历史记录失败。";
            }
        }
    }
}

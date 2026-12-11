using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Microsoft.Win32;
using VietDang.VTool.Wpf;
using WF = System.Windows.Forms;

[assembly: AssemblyTitle("V-TOOL")]
[assembly: AssemblyProduct("V-TOOL")]
[assembly: AssemblyCompany("VietDang")]

namespace VietDang.VTool
{
    internal static class Program
    {
        internal const string AppName = "V-TOOL";
        internal const string SettingsKey = @"Software\VietDang\V-TOOL";
        internal static readonly int ShowMessage = RegisterWindowMessage("VietDang_VTOOL_Show_2026");
        internal static readonly int PasteShowMessage = RegisterWindowMessage("AutoPasteValue_ShowMe_Msg_2026");
        internal static readonly int ClickShowMessage = RegisterWindowMessage("VietDang_AutoClick_Show_2026");

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int RegisterWindowMessage(string name);
        [DllImport("user32.dll")]
        private static extern bool PostMessage(IntPtr window, int message, IntPtr w, IntPtr l);

        [DllImport("user32.dll")]
        private static extern bool AllowSetForegroundWindow(int processId);

        [STAThread]
        private static void Main(string[] args)
        {
            string updatedSignal = null, failedVersion = null;
            foreach (string arg in args)
            {
                if (arg.StartsWith("/updated:", StringComparison.OrdinalIgnoreCase)) updatedSignal = arg.Substring(9);
                else if (arg.StartsWith("/update-failed:", StringComparison.OrdinalIgnoreCase)) failedVersion = arg.Substring(15);
            }

            bool created;
            using (Mutex suite = new Mutex(true, "VietDang_VTOOL_2026", out created))
            {
                if (!created)
                {
                    // Windows lets only the app the user just started take the foreground; pass that right on to the running
                    // copy, or its Activate() is refused and the window stays behind (worse the longer it sat in the tray).
                    AllowSetForegroundWindow(-1); // ASFW_ANY
                    PostMessage(new IntPtr(0xFFFF), ShowMessage, IntPtr.Zero, IntPtr.Zero);
                    return;
                }
                bool pasteAvailable, clickAvailable;
                using (Mutex paste = new Mutex(true, "AutoPasteValue_SingleInstance_Mutex_2026", out pasteAvailable))
                using (Mutex click = new Mutex(true, "VietDang_AutoClick_2026", out clickAvailable))
                {
                    if (!pasteAvailable || !clickAvailable)
                    {
                        MessageBox.Show("Hãy thoát hẳn Auto, AutoPasteValue hoặc AutoClick cũ ở khay hệ thống, rồi mở " + AppName + ".", AppName);
                        return;
                    }
                    WF.Application.EnableVisualStyles();
                    bool minimized = Array.Exists(args, arg =>
                        arg.Equals("/minimized", StringComparison.OrdinalIgnoreCase) ||
                        arg.Equals("/startup", StringComparison.OrdinalIgnoreCase) ||
                        arg.Equals("-minimized", StringComparison.OrdinalIgnoreCase));

                    Legacy.Migrate();
                    try { Startup.Refresh(); }
                    catch (Exception ex) { MessageBox.Show("Chưa cập nhật được đường dẫn khởi động cùng Windows:\n" + ex.Message, AppName); }

                    var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                    app.DispatcherUnhandledException += (s, exArgs) =>
                    {
                        MessageBox.Show("Đã xảy ra lỗi không mong muốn:\n" + exArgs.Exception.Message, AppName, MessageBoxButton.OK, MessageBoxImage.Error);
                        exArgs.Handled = true;
                    };
                    app.Resources.MergedDictionaries.Add(Ui.Resources);
                    Ui.HookTitleBars();
                    Ui.ApplyTheme(ThemeSetting.Dark); // before any window exists, so nothing flashes light first
                    var window = new MainWindow(updatedSignal, failedVersion, minimized);
                    app.MainWindow = window;
                    if (!minimized) window.Show();
                    app.Run();
                }
            }
            if (Updates.PendingInstall != null) Updates.Install(Updates.PendingInstall, Updates.ReopenWindow);
        }
    }

    // Small settings kept in the app's registry key, so they survive closing the app and restarting Windows.
    internal static class AppSetting
    {
        internal static int Get(string name, int fallback)
        {
            try { using (RegistryKey key = Registry.CurrentUser.OpenSubKey(Program.SettingsKey)) return key == null ? fallback : Convert.ToInt32(key.GetValue(name, fallback)); }
            catch (Exception) { return fallback; }
        }
        internal static string Get(string name, string fallback)
        {
            try { using (RegistryKey key = Registry.CurrentUser.OpenSubKey(Program.SettingsKey)) return key == null ? fallback : key.GetValue(name, fallback) as string ?? fallback; }
            catch (Exception) { return fallback; }
        }
        internal static void Set(string name, int value)
        {
            try { using (RegistryKey key = Registry.CurrentUser.CreateSubKey(Program.SettingsKey)) key.SetValue(name, value, RegistryValueKind.DWord); }
            catch (Exception) { }
        }
        internal static void Set(string name, string value)
        {
            try { using (RegistryKey key = Registry.CurrentUser.CreateSubKey(Program.SettingsKey)) key.SetValue(name, value ?? "", RegistryValueKind.String); }
            catch (Exception) { }
        }
    }

    internal static class ThemeSetting
    {
        internal static bool Dark { get { return AppSetting.Get("DarkTheme", 0) == 1; } set { AppSetting.Set("DarkTheme", value ? 1 : 0); } }
    }

    internal static class Startup
    {
        private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string ApprovedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";
        private const string ValueName = "V-TOOL";
        private static readonly string[] LegacyNames = { "Auto", "AutoPasteValue" };
        private static string Command
        {
            get { return "\"" + WF.Application.ExecutablePath + "\" /minimized"; }
        }
        private static bool HasLegacy(RegistryKey run)
        {
            foreach (string name in LegacyNames) if (run.GetValue(name) != null) return true;
            return false;
        }
        private static void DeleteLegacy(RegistryKey run) { foreach (string name in LegacyNames) run.DeleteValue(name, false); }
        private static bool HasEntry()
        {
            try
            {
                using (RegistryKey run = Registry.CurrentUser.OpenSubKey(RunKey))
                    return run != null && (run.GetValue(ValueName) != null || HasLegacy(run));
            }
            catch { return false; }
        }
        internal static bool DisabledInTaskManager()
        {
            try
            {
                using (RegistryKey approved = Registry.CurrentUser.OpenSubKey(ApprovedKey))
                {
                    byte[] flag = approved == null ? null : approved.GetValue(ValueName) as byte[];
                    return HasEntry() && flag != null && flag.Length > 0 && (flag[0] & 1) == 1;
                }
            }
            catch { return false; }
        }
        internal static bool IsEnabled() { return HasEntry() && !DisabledInTaskManager(); }
        internal static void Set(bool enabled)
        {
            using (RegistryKey run = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                if (enabled) run.SetValue(ValueName, Command, RegistryValueKind.String);
                else run.DeleteValue(ValueName, false);
                DeleteLegacy(run);
            }
            using (RegistryKey approved = Registry.CurrentUser.OpenSubKey(ApprovedKey, true))
                if (approved != null) approved.DeleteValue(ValueName, false);
        }
        internal static void Refresh()
        {
            using (RegistryKey run = Registry.CurrentUser.OpenSubKey(RunKey, true))
            {
                if (run == null) return;
                bool legacy = HasLegacy(run);
                if (!legacy && run.GetValue(ValueName) == null) return;
                run.SetValue(ValueName, Command, RegistryValueKind.String);
                if (legacy) DeleteLegacy(run);
            }
        }
    }

    internal static class Legacy
    {
        private const string OldKey = @"Software\VietDang\Auto";
        internal static void Migrate()
        {
            try
            {
                bool moved = false;
                using (RegistryKey old = Registry.CurrentUser.OpenSubKey(OldKey))
                {
                    if (old != null)
                    {
                        using (RegistryKey key = Registry.CurrentUser.CreateSubKey(Program.SettingsKey))
                            foreach (string name in old.GetValueNames())
                                if (key.GetValue(name) == null) key.SetValue(name, old.GetValue(name), old.GetValueKind(name));
                        moved = true;
                    }
                }
                if (moved) Registry.CurrentUser.DeleteSubKeyTree(OldKey, false);
            }
            catch { }
            string scripts = Path.GetDirectoryName(VietDang.AutoClick.SettingsStore.DefaultPath);
            MoveFolder(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "VietDang", "Auto"), scripts);
        }
        private static void MoveFolder(string from, string to)
        {
            try
            {
                if (!Directory.Exists(from)) return;
                Directory.CreateDirectory(to);
                foreach (string file in Directory.GetFiles(from))
                {
                    string target = Path.Combine(to, Path.GetFileName(file));
                    if (!File.Exists(target)) File.Copy(file, target);
                }
                Directory.Delete(from, true);
            }
            catch { }
        }
    }

    internal static class UpdateSettings
    {
        internal static bool DailyCheck
        {
            get
            {
                try
                {
                    using (RegistryKey key = Registry.CurrentUser.OpenSubKey(Program.SettingsKey))
                        return key == null || Convert.ToInt32(key.GetValue("DailyUpdateCheck", 1)) == 1;
                }
                catch { return true; }
            }
            set
            {
                try
                {
                    using (RegistryKey key = Registry.CurrentUser.CreateSubKey(Program.SettingsKey))
                        key.SetValue("DailyUpdateCheck", value ? 1 : 0, RegistryValueKind.DWord);
                }
                catch { }
            }
        }
    }

    internal static class Donation
    {
        internal const string Bank = "Techcombank", Holder = "DANG DINH VIET", Account = "858168", AccountShown = "8581 68";
        internal const string Resource = "VTool.DonateQr.png";
    }

    internal sealed class MainWindow : Window
    {
        internal const int ClickPage = 0, PastePage = 1, AddinPageIndex = 2, DrivePageIndex = 3, CapturePageIndex = 4, PrintPageIndex = 5, PdfPageIndex = 6, UtilityPageIndex = 7, SettingsPageIndex = 8;

        private readonly AutoClickPage _click;
        private readonly AutoPastePage _paste;
        private readonly CapturePage _capture;
        private readonly AddinPage _addins;
        private readonly DrivePage _drive;
        private readonly PrintPage _print;
        private readonly PdfPage _pdf;
        private readonly UtilityPage _utility;
        private readonly SettingsPage _settings;
        private readonly UIElement[] _pages;

        private readonly Border _pillIndicator;
        private readonly TranslateTransform _pillTransform = new TranslateTransform(0, 0);
        private readonly TextBlock[] _navIcons = new TextBlock[9];
        private readonly TextBlock[] _navLabels = new TextBlock[9];
        private readonly RadioButton[] _navRows = new RadioButton[9];
        private readonly ContentControl _pageHost = new ContentControl { Focusable = false };
        private readonly TranslateTransform _pageTransform = new TranslateTransform(0, 0);

        private readonly WF.NotifyIcon _tray;
        private readonly WF.ContextMenuStrip _trayMenu = new WF.ContextMenuStrip();
        private readonly WF.ToolStripMenuItem _pasteToggleItem = new WF.ToolStripMenuItem("AutoPasteValue");
        private readonly WF.ToolStripMenuItem _startupItem = new WF.ToolStripMenuItem("Khởi động cùng Windows");
        private readonly Icon _iconOn, _iconOff;

        private readonly DispatcherTimer _updateTimer = new DispatcherTimer();
        private int _selected = -1;
        private int _lastTrayToggle;
        private bool _exit, _disposed, _clickRunning, _offerAfterRun, _startReported, _placed;
        private string _updatedSignal, _failedVersion;
        private WindowState _shownState = WindowState.Normal;
        private HwndSource _hwndSource;

        internal MainWindow(string updatedSignal, string failedVersion, bool startMinimized)
        {
            _updatedSignal = updatedSignal;
            _failedVersion = failedVersion;

            Title = Program.AppName;
            FontFamily = Ui.Sans;
            FontSize = 12.5;
            Background = Ui.WindowBg;
            Foreground = Ui.Text;
            Width = 1100;
            Height = 680;
            MinWidth = 780;
            MinHeight = 560; // the nine menu rows and the footer
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            UseLayoutRounding = true;
            TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);

            _iconOn = Ui.CreateAppTrayIcon(true, Ui.SmallIconSize);
            _iconOff = Ui.CreateAppTrayIcon(false, Ui.SmallIconSize);
            Ui.ApplyWindowIcon(this, true);

            _click = new AutoClickPage(this);
            _paste = new AutoPastePage(this);
            _addins = new AddinPage(OfficeEnvironment.Current);
            _drive = new DrivePage(this);
            _capture = new CapturePage(this);
            _print = new PrintPage(this);
            _pdf = new PdfPage(this);
            _settings = new SettingsPage(this, SetStartupFromSettings, () => _clickRunning || _drive.Busy || _print.Busy || _pdf.Busy);


            // Root layout: Floating sidebar on left + GPU-animated page host on right.
            var root = new Grid { Background = Ui.WindowBg };
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(240) });
            root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var sidebar = BuildSidebar(out _pillIndicator);
            Grid.SetColumn(sidebar, 0);
            root.Children.Add(sidebar);

            _pageHost.RenderTransform = _pageTransform;
            Grid.SetColumn(_pageHost, 1);
            root.Children.Add(_pageHost);
            Content = BuildTitleBar(root);

            // System tray setup (identical interaction to original V-TOOL).
            _trayMenu.Items.Add("Mở " + Program.AppName, null, delegate { Dispatcher.BeginInvoke(new Action(() => ShowPage(_selected < 0 ? 0 : _selected))); });
            _trayMenu.Items.Add(_pasteToggleItem);
            _pasteToggleItem.Click += delegate { Dispatcher.BeginInvoke(new Action(_paste.ToggleState)); };
            _trayMenu.Items.Add(_startupItem);
            _startupItem.Click += delegate { Dispatcher.BeginInvoke(new Action(() => SetStartupFromSettings(!_startupItem.Checked))); };
            _trayMenu.Items.Add(new WF.ToolStripSeparator());
            _trayMenu.Items.Add("Thoát " + Program.AppName, null, delegate { Dispatcher.BeginInvoke(new Action(ExitApp)); });

            _tray = new WF.NotifyIcon { Icon = _iconOn, Text = Program.AppName, ContextMenuStrip = _trayMenu, Visible = true };
            _tray.MouseClick += (s, e) =>
            {
                if (e.Button != WF.MouseButtons.Left) return;
                _lastTrayToggle = Environment.TickCount;
                Dispatcher.BeginInvoke(new Action(_paste.ToggleState));
            };
            _tray.MouseDoubleClick += (s, e) =>
            {
                if (e.Button != WF.MouseButtons.Left) return;
                if (unchecked(Environment.TickCount - _lastTrayToggle) <= WF.SystemInformation.DoubleClickTime * 2)
                    Dispatcher.BeginInvoke(new Action(_paste.ToggleState));
                Dispatcher.BeginInvoke(new Action(() => ShowPage(_selected < 0 ? 0 : _selected)));
            };

            _utility = new UtilityPage();
            _pages = new UIElement[] { _click, _paste, _addins, _drive, _capture, _print, _pdf, _utility, _settings };

            // Wire module events.
            _paste.ShowRequested += () => ShowPage(PastePage);
            _paste.StateChanged += UpdateTray;
            _click.ShowRequested += () => ShowPage(ClickPage);
            _click.HideRequested += () => Hide();
            _click.RunningChanged += running =>
            {
                _clickRunning = running;
                UpdateTray();
                if (!running && _offerAfterRun) { _offerAfterRun = false; _settings.ApplyPendingUpdate(false); }
            };
            Action offerDeferredUpdate = () =>
            {
                if (_offerAfterRun) { _offerAfterRun = false; _settings.ApplyPendingUpdate(false); }
            };
            _drive.Finished += offerDeferredUpdate;
            _print.Finished += offerDeferredUpdate;
            _pdf.Finished += offerDeferredUpdate;
            _settings.DeferUpdateOffer += () => _offerAfterRun = true;
            _settings.RequestExitForUpdate += ExitApp;

            bool startup = Startup.IsEnabled();
            _startupItem.Checked = startup;
            _settings.SyncStartupCheckbox(startup);
            _settings.AfterStart(updatedSignal, failedVersion);

            _updateTimer.Interval = TimeSpan.FromSeconds(20);
            _updateTimer.Tick += (s, e) =>
            {
                _updateTimer.Interval = TimeSpan.FromHours(1);
                if (_settings.DailyCheckEnabled && Updates.CheckDue) _settings.StartCheck(false);
            };
            _updateTimer.Start();

            RestorePlacement();
            SelectPage(Math.Max(0, Math.Min(_pages.Length - 1, AppSetting.Get("LastPage", 0))), false); // reopen on the tab used last
            UpdateTray();

            // Start background services immediately (works even if started minimized in tray).
            _paste.StartBackgroundService();
            _click.InitializeServices();
            _utility.Start();
            Updates.CleanUp();
            if (startMinimized) Dispatcher.BeginInvoke(new Action(ReportStarted));

            SourceInitialized += OnSourceInitialized;
            Loaded += (s, e) => Dispatcher.BeginInvoke(new Action(ReportStarted));
            Activated += (s, e) => { if (_selected == AddinPageIndex && !_disposed) _addins.RefreshState(); };
            StateChanged += (s, e) => { if (WindowState != WindowState.Minimized) _shownState = WindowState; };
            IsVisibleChanged += (s, e) => { if (!IsVisible) RememberPlacement(); };
            Closing += OnWindowClosing;
        }

        // The page reaches up into the title bar (WindowChrome over a glass strip), so a pin button can sit next to
        // Minimize. Windows still draws Minimize / Maximize / Close itself (snap layouts kept); the strip shows through
        // a transparent top row, so the icon and title are drawn here.
        private const double TitleHeight = 32, CaptionButtons = 138; // shortcut: 3 × 46 px, Windows 10/11 caption buttons; read DWMWA_CAPTION_BUTTON_BOUNDS if a build differs
        private Grid BuildTitleBar(Grid page)
        {
            Background = System.Windows.Media.Brushes.Transparent;
            System.Windows.Shell.WindowChrome.SetWindowChrome(this, new System.Windows.Shell.WindowChrome
            {
                CaptionHeight = TitleHeight,
                GlassFrameThickness = new Thickness(0, TitleHeight, 0, 0),
                ResizeBorderThickness = SystemParameters.WindowResizeBorderThickness,
                UseAeroCaptionButtons = true
            });
            var outer = new Grid();
            page.Margin = new Thickness(0, TitleHeight, 0, 0);
            outer.Children.Add(page);

            var title = new StackPanel { Orientation = Orientation.Horizontal, Height = TitleHeight, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(12, 0, 0, 0), IsHitTestVisible = false };
            var icon = new System.Windows.Controls.Image { Source = Ui.AppIcon, Width = 16, Height = 16, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
            RenderOptions.SetBitmapScalingMode(icon, BitmapScalingMode.HighQuality);
            var text = new TextBlock { FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Foreground = Ui.Text };
            text.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding("Title") { Source = this });
            title.Children.Add(icon);
            title.Children.Add(text);
            outer.Children.Add(title);

            var pin = new Button { Style = (Style)Ui.Resources["GhostIconButton"], Width = 46, Height = TitleHeight, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 0, CaptionButtons, 0) };
            System.Windows.Shell.WindowChrome.SetIsHitTestVisibleInChrome(pin, true);
            Action showPin = () =>
            {
                pin.Content = Ui.Icon("", 13, Topmost ? Ui.Blue : Ui.Text); // the same pin glyph, blue on a tinted square while pinned
                pin.Background = Topmost ? Ui.BlueSoft : System.Windows.Media.Brushes.Transparent;
                pin.ToolTip = Topmost ? "Đang ghim trên cùng · bấm để bỏ ghim" : "Ghim cửa sổ luôn ở trên cùng";
                System.Windows.Automation.AutomationProperties.SetName(pin, (string)pin.ToolTip);
            };
            Topmost = AppSetting.Get("Topmost", 0) == 1;
            showPin();
            pin.Click += (s, e) => { Topmost = !Topmost; AppSetting.Set("Topmost", Topmost ? 1 : 0); showPin(); };
            outer.Children.Add(pin);

            Activated += (s, e) => text.Foreground = Ui.Text;
            Deactivated += (s, e) => text.Foreground = Ui.Muted;
            // Maximized, the window hangs past the screen edges by its resize border; keep the page inside.
            EventHandler fit = (s, e) =>
            {
                Thickness edge = SystemParameters.WindowResizeBorderThickness;
                outer.Margin = WindowState == WindowState.Maximized ? new Thickness(edge.Left, 0, edge.Right, edge.Bottom) : new Thickness(0);
            };
            StateChanged += fit;
            SourceInitialized += fit; // the saved placement may open it maximized
            return outer;
        }

        private Grid BuildSidebar(out Border pill)
        {
            var container = new Grid { Margin = new Thickness(12, 12, 4, 12) };
            container.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            container.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            container.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            // Floating rounded menu card (Lucian #417 style, GPU-accelerated in WPF).
            var card = new Border
            {
                Background = Ui.Surface,
                BorderBrush = Ui.Border,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(18),
                Padding = new Thickness(10, 12, 10, 12),
                Effect = Ui.FloatShadow
            };

            var menuLayer = new Grid();

            // GPU-animated sliding highlight pill behind the 5 items.
            pill = new Border
            {
                Height = 40,
                VerticalAlignment = VerticalAlignment.Top,
                CornerRadius = new CornerRadius(11),
                Background = Ui.BlueSoft,
                BorderBrush = Ui.BlueLine,
                BorderThickness = new Thickness(1),
                RenderTransform = _pillTransform
            };
            menuLayer.Children.Add(pill);

            var stack = new StackPanel();
            string[] titles = { "AutoClick", "AutoPasteValue", "Add-in Office", "Tải Drive", "Chụp màn hình", "In hàng loạt", "Chuyển PDF", "Tiện ích", "Cài đặt" };
            string[] glyphs = { Glyph.Mouse, Glyph.Paste, Glyph.Puzzle, Glyph.Download, "", Glyph.Print, "", Glyph.Gauge, Glyph.Settings };

            for (int i = 0; i < titles.Length; i++)
            {
                int idx = i;
                var row = new Border
                {
                    Height = 40,
                    CornerRadius = new CornerRadius(11),
                    Background = System.Windows.Media.Brushes.Transparent,
                    Cursor = Cursors.Hand,
                    Padding = new Thickness(12, 0, 10, 0)
                };
                var rowStack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

                if (i == DrivePageIndex)
                {
                    var logo = Ui.MakeDriveLogo(18);
                    logo.Margin = new Thickness(0, 0, 12, 0);
                    rowStack.Children.Add(logo);
                }
                else if (i == PdfPageIndex)
                {
                    var logo = Ui.MakePdfLogo(20);
                    logo.Margin = new Thickness(0, 0, 12, 0);
                    rowStack.Children.Add(logo);
                }
                else if (i == AddinPageIndex)
                {
                    var logo = Ui.MakeOfficeLogo(18);
                    logo.Margin = new Thickness(0, 0, 12, 0);
                    rowStack.Children.Add(logo);
                }
                else
                {
                    var ic = Ui.Icon(glyphs[i], 15, Ui.Muted);
                    ic.Width = 18;
                    ic.Margin = new Thickness(0, 0, 12, 0);
                    _navIcons[i] = ic;
                    rowStack.Children.Add(ic);
                }

                var lbl = new TextBlock
                {
                    Text = titles[i],
                    FontFamily = Ui.Sans,
                    FontWeight = FontWeights.SemiBold,
                    FontSize = 13.5,
                    Foreground = Ui.Body,
                    VerticalAlignment = VerticalAlignment.Center
                };
                _navLabels[i] = lbl;
                rowStack.Children.Add(lbl);
                row.Child = rowStack;

                row.MouseEnter += (s, e) => { if (_selected != idx) row.Background = Ui.Subtle; };
                row.MouseLeave += (s, e) => { row.Background = System.Windows.Media.Brushes.Transparent; };

                // A radio button, so the menu works from the keyboard (Tab, arrows, Space) and screen readers tell the open page.
                var nav = new RadioButton { Template = DayNightSwitch.PlainTemplate(), ClickMode = ClickMode.Press, FocusVisualStyle = (Style)Ui.Resources["FocusRing"], Content = row };
                System.Windows.Automation.AutomationProperties.SetName(nav, titles[i]);
                nav.Checked += (s, e) => SelectPage(idx, true);
                _navRows[i] = nav;
                stack.Children.Add(nav);
            }

            menuLayer.Children.Add(stack);
            card.Child = menuLayer;
            Grid.SetRow(card, 0);
            container.Children.Add(card);

            // Bottom section: Exit button only (author signature removed from corner).
            var footer = new StackPanel { Margin = new Thickness(4, 0, 4, 2) };
            var theme = new DayNightSwitch(Ui.Dark);
            theme.Toggled += night => { Ui.ApplyTheme(night); ThemeSetting.Dark = night; };
            theme.Margin = new Thickness(0, 0, 0, 10);
            footer.Children.Add(theme);
            var exitBtn = Ui.MakeButton("Thoát V-TOOL", Glyph.Power, "DangerButton", 36);
            exitBtn.Click += (s, e) => ExitApp();
            footer.Children.Add(exitBtn);

            Grid.SetRow(footer, 2);
            container.Children.Add(footer);
            return container;
        }

        internal void SelectPage(int index, bool animate)
        {
            if (index < 0 || index >= _pages.Length) return;
            if (_selected == index) return;

            int previous = _selected;
            _selected = index;
            _navRows[index].IsChecked = true;
            AppSetting.Set("LastPage", index);
            animate = animate && Ui.Motion;

            if (index == AddinPageIndex) _addins.RefreshState();
            if (index == SettingsPageIndex) _settings.RefreshStartupNote();

            // Update nav text/icon colors immediately.
            for (int i = 0; i < _navLabels.Length; i++)
            {
                bool active = i == index;
                _navLabels[i].Foreground = active ? Ui.Blue : Ui.Body;
                if (_navIcons[i] != null) _navIcons[i].Foreground = active ? Ui.Blue : Ui.Muted;
            }

            // GPU-accelerated smooth spring/cubic slide of the sidebar highlight pill (60-144fps VSync).
            double targetY = index * 40.0;
            if (animate && IsVisible)
            {
                var slide = new DoubleAnimation(targetY, TimeSpan.FromMilliseconds(260))
                {
                    EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.25 }
                };
                _pillTransform.BeginAnimation(TranslateTransform.YProperty, slide);
            }
            else
            {
                _pillTransform.BeginAnimation(TranslateTransform.YProperty, null);
                _pillTransform.Y = targetY;
            }

            // Swap page content with subtle, silky-smooth GPU entrance animation.
            _pageHost.Content = _pages[index];
            if (animate && IsVisible)
            {
                double startY = previous < index ? 10 : -10;
                var move = new DoubleAnimation(startY, 0, TimeSpan.FromMilliseconds(200))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                };
                var fade = new DoubleAnimation(0.55, 1.0, TimeSpan.FromMilliseconds(180))
                {
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                };
                _pageTransform.BeginAnimation(TranslateTransform.YProperty, move);
                _pageHost.BeginAnimation(OpacityProperty, fade);
            }
            else
            {
                _pageTransform.BeginAnimation(TranslateTransform.YProperty, null);
                _pageHost.BeginAnimation(OpacityProperty, null);
                _pageTransform.Y = 0;
                _pageHost.Opacity = 1;
            }
        }

        private void OnSourceInitialized(object sender, EventArgs e)
        {
            _hwndSource = (HwndSource)PresentationSource.FromVisual(this);
            if (_hwndSource != null) _hwndSource.AddHook(WndProc);
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == Program.ShowMessage) { ShowPage(_selected < 0 ? 0 : _selected); handled = true; }
            else if (msg == Program.PasteShowMessage) { ShowPage(PastePage); handled = true; }
            else if (msg == Program.ClickShowMessage) { ShowPage(ClickPage); handled = true; }
            return IntPtr.Zero;
        }

        private void SetStartupFromSettings(bool enabled)
        {
            try { Startup.Set(enabled); }
            catch (Exception ex)
            {
                Ui.Alert(this, "Chưa đổi được thiết lập khởi động cùng Windows:\n" + ex.Message, Program.AppName, "warning");
            }
            bool actual = Startup.IsEnabled();
            _startupItem.Checked = actual;
            _settings.SyncStartupCheckbox(actual);
            _settings.RefreshStartupNote();
        }

        private void UpdateTray()
        {
            if (_disposed) return;
            bool pasting = _paste.PasteEnabled;
            _pasteToggleItem.Checked = pasting;
            _tray.Icon = pasting ? _iconOn : _iconOff;
            Ui.ApplyWindowIcon(this, pasting);
            _tray.Text = _clickRunning
                ? Program.AppName + ": AutoClick đang chạy"
                : pasting ? "AutoPasteValue ĐANG BẬT · nhấp để tắt" : "AutoPasteValue ĐANG TẮT · nhấp để bật";
        }

        internal void ShowPage(int index)
        {
            if (_disposed) return;
            SelectPage(Math.Max(0, Math.Min(index, _pages.Length - 1)), IsVisible);
            Show();
            if (WindowState == WindowState.Minimized) WindowState = _shownState;
            Activate();
        }

        private void RestorePlacement()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(Program.SettingsKey))
                {
                    if (key != null)
                    {
                        int w = Convert.ToInt32(key.GetValue("WindowWidth", 0));
                        int h = Convert.ToInt32(key.GetValue("WindowHeight", 0));
                        if (w >= 780 && h >= 480) { Width = Math.Min(w, SystemParameters.WorkArea.Width); Height = Math.Min(h, SystemParameters.WorkArea.Height); }
                        if (Convert.ToInt32(key.GetValue("WindowMaximized", 0)) == 1) WindowState = WindowState.Maximized;
                    }
                }
            }
            catch { }
            _placed = true;
        }

        private void RememberPlacement()
        {
            if (!_placed) return;
            try
            {
                Rect bounds = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
                using (RegistryKey key = Registry.CurrentUser.CreateSubKey(Program.SettingsKey))
                {
                    key.SetValue("WindowWidth", (int)Math.Round(bounds.Width), RegistryValueKind.DWord);
                    key.SetValue("WindowHeight", (int)Math.Round(bounds.Height), RegistryValueKind.DWord);
                    key.SetValue("WindowMaximized", _shownState == WindowState.Maximized ? 1 : 0, RegistryValueKind.DWord);
                }
            }
            catch { }
        }

        private void ReportStarted()
        {
            if (_startReported) return;
            _startReported = true;
            Updates.ReportStarted(_updatedSignal);
            if (!string.IsNullOrEmpty(_failedVersion))
            {
                string reason = Updates.FailedReason;
                if (string.IsNullOrEmpty(reason))
                    reason = "Phiên bản " + _failedVersion + " không khởi động được nên " + Program.AppName + " đã tự quay lại bản " + Updates.Current + ".";
                Ui.ShowManualUpdateDialog(this, _failedVersion, reason);
            }
        }

        internal void ExitApp()
        {
            _exit = true;
            if (_hwndSource != null) { Close(); return; }
            // Window was never shown (started /minimized in tray): Closing will not fire, so shut down directly.
            if (!_click.SaveForClose(true))
            {
                _exit = false;
                Updates.PendingInstall = null;
                ShowPage(ClickPage);
                return;
            }
            DisposeResources();
            Application.Current.Shutdown();
        }

        private void OnWindowClosing(object sender, System.ComponentModel.CancelEventArgs e)
        {
            if (!_exit)
            {
                if (!_click.SaveForClose(false)) { e.Cancel = true; ShowPage(ClickPage); return; }
                e.Cancel = true;
                Hide();
                return;
            }

            if (!_click.SaveForClose(true))
            {
                _exit = false;
                Updates.PendingInstall = null;
                e.Cancel = true;
                ShowPage(ClickPage);
                return;
            }

            RememberPlacement();
            DisposeResources();
            Application.Current.Shutdown();
        }

        private void DisposeResources()
        {
            if (_disposed) return;
            _disposed = true;
            _updateTimer.Stop();
            if (_hwndSource != null) { _hwndSource.RemoveHook(WndProc); _hwndSource = null; }
            _click.Dispose();
            _paste.Dispose();
            _drive.Dispose();
            _print.Dispose();
            _pdf.Dispose();
            _utility.Dispose();
            _capture.Dispose();
            _tray.Visible = false;
            _tray.Dispose();
            _trayMenu.Dispose();
            _iconOn.Dispose();
            _iconOff.Dispose();
        }
    }
}

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Microsoft.Win32;

namespace VietDang.VTool.Wpf
{
    // Tiện ích: small extras, one row and one switch each. The plan usage of each AI agent in the tray, keeping
    // the PC awake, and reading a QR code off the screen.
    internal sealed class UtilityPage : UserControl, IDisposable
    {
        private const int RefreshMinutes = 5;

        private readonly Agent[] _agents = { new Agent(AgentKind.Claude, "Claude"), new Agent(AgentKind.Antigravity, "Antigravity"), new Agent(AgentKind.Codex, "Codex") };
        private readonly Dictionary<Agent, TextBlock> _notes = new Dictionary<Agent, TextBlock>();
        private readonly Dictionary<Agent, ContentControl> _actions = new Dictionary<Agent, ContentControl>();
        private readonly UsageTray _tray;
        private Process _signIn;
        private readonly DispatcherTimer _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        private readonly Button _refresh;
        private readonly TextBlock _refreshText = new TextBlock { VerticalAlignment = VerticalAlignment.Center };
        private readonly RotateTransform _turn = new RotateTransform();
        private bool _turning;

        private readonly FluentToggle _awake = new FluentToggle { VerticalAlignment = VerticalAlignment.Center, ToolTip = "Bật / tắt giữ máy không ngủ" };
        private readonly FluentSpinner _awakeFor = new FluentSpinner(82, 28) { Minimum = 0, Maximum = 86400, Value = AppSetting.Get("AwakeFor", 60), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 6, 0) };
        private readonly ComboBox _awakeUnit = new ComboBox { Style = (Style)Ui.Resources["FluentComboBox"], Width = 76, Height = 28, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
        private readonly TextBlock _awakeNote = MakeNote();
        private readonly DispatcherTimer _awakeClock = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        private DateTime? _awakeUntil; // null while on: until switched off
        private Button _scan;

        internal UtilityPage()
        {
            _tray = new UsageTray(_agents);
            _refresh = Ui.MakeButton("", null, "SecondaryButton", 32, 112);
            TextBlock arrows = Ui.Icon(Glyph.Sync, 13);
            arrows.ClearValue(TextBlock.ForegroundProperty); // the button's own colour
            arrows.RenderTransform = _turn;
            arrows.RenderTransformOrigin = new Point(0.5, 0.5);
            arrows.Margin = new Thickness(0, 0, 7, 0);
            var content = new StackPanel { Orientation = Orientation.Horizontal };
            content.Children.Add(arrows);
            content.Children.Add(_refreshText);
            _refresh.Content = content;
            _refresh.Click += (s, e) => { foreach (Agent agent in _agents) agent.Refresh(Dispatcher); };

            var stack = new StackPanel { Margin = new Thickness(12, 12, 14, 14) };
            stack.Children.Add(Ui.MakePageHeader(Glyph.Gauge, "Tiện ích", "Các tiện ích nhỏ, bật cái nào dùng cái đó", _refresh));
            foreach (Agent agent in _agents) stack.Children.Add(BuildRow(agent));
            stack.Children.Add(BuildAwakeRow());
            stack.Children.Add(BuildScanRow());
            Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = stack };

            foreach (Agent each in _agents)
            {
                Agent agent = each;
                agent.Changed += () => { ShowRow(agent); ShowRefreshing(); _tray.Update(); };
                ShowRow(agent);
            }
            ShowRefreshing();
            _timer.Tick += (s, e) => { foreach (Agent agent in _agents) if (agent.Due(RefreshMinutes)) agent.Refresh(Dispatcher); };
        }

        // Once the app is up, so reading limits never slows its start.
        internal void Start()
        {
            _tray.Update();
            foreach (Agent agent in _agents) agent.Refresh(Dispatcher);
            _timer.Start();
            SystemEvents.UserPreferenceChanged += OnPreference;
        }

        // The taskbar may have turned light or dark.
        private void OnPreference(object sender, UserPreferenceChangedEventArgs e)
        {
            if (e.Category == UserPreferenceCategory.General) Dispatcher.BeginInvoke(new Action(_tray.Update));
        }

        public void Dispose()
        {
            SystemEvents.UserPreferenceChanged -= OnPreference;
            _awakeClock.Stop(); // Windows drops the request itself when the app ends
            _timer.Stop();
            _tray.Dispose();
            StopSignIn();
        }

        private Border BuildRow(Agent agent)
        {
            var toggle = new FluentToggle { IsChecked = agent.Enabled, VerticalAlignment = VerticalAlignment.Center, ToolTip = "Bật / tắt hạn mức " + agent.Name };
            System.Windows.Automation.AutomationProperties.SetName(toggle, (string)toggle.ToolTip);
            toggle.Click += (s, e) => agent.Enable(toggle.IsChecked == true, Dispatcher);

            var logo = new Image { Source = agent.Logo(22, Ui.Text), Width = 22, Height = 22, Margin = new Thickness(2, 0, 13, 0), VerticalAlignment = VerticalAlignment.Center };
            TextBlock note = MakeNote();
            var action = new ContentControl { Focusable = false, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 12, 0) };
            _notes[agent] = note;
            _actions[agent] = action;
            return MakeRow(logo, "Hạn mức " + agent.Name, note, action, toggle);
        }

        private static TextBlock MakeNote() { return new TextBlock { FontSize = 11.5, Foreground = Ui.Muted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) }; }

        private static TextBlock MakeRowIcon(string glyph)
        {
            TextBlock icon = Ui.Icon(glyph, 20, Ui.Text);
            icon.Width = 22;
            icon.TextAlignment = TextAlignment.Center;
            icon.VerticalAlignment = VerticalAlignment.Center;
            icon.Margin = new Thickness(2, 0, 13, 0);
            return icon;
        }

        // Icon, name over a note, then the controls from left to right.
        private static Border MakeRow(UIElement icon, string name, TextBlock note, params UIElement[] controls)
        {
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text.Children.Add(new TextBlock { Text = name, FontWeight = FontWeights.SemiBold, FontSize = 13, Foreground = Ui.Text });
            text.Children.Add(note);

            var row = new DockPanel();
            for (int i = controls.Length - 1; i >= 0; i--) { DockPanel.SetDock(controls[i], Dock.Right); row.Children.Add(controls[i]); }
            row.Children.Add(icon);
            row.Children.Add(text);
            return Ui.MakeCard(row, new Thickness(14, 11, 16, 11), new Thickness(0, 0, 0, 8));
        }

        // ---------- Keeping the PC awake ----------

        private Border BuildAwakeRow()
        {
            System.Windows.Automation.AutomationProperties.SetName(_awake, (string)_awake.ToolTip);
            System.Windows.Automation.AutomationProperties.SetName(_awakeUnit, "Đơn vị thời gian giữ máy không ngủ");
            _awakeFor.ToolTip = "Giữ trong bao lâu. Để 0: giữ đến khi bạn tắt";
            foreach (string unit in new[] { "Giây", "Phút", "Giờ" }) _awakeUnit.Items.Add(unit);
            _awakeUnit.SelectedIndex = Math.Max(0, Math.Min(2, AppSetting.Get("AwakeUnit", 1)));
            _awakeFor.ValueChanged += () => { AppSetting.Set("AwakeFor", _awakeFor.Value); StartAwake(); };
            _awakeUnit.SelectionChanged += (s, e) => { AppSetting.Set("AwakeUnit", _awakeUnit.SelectedIndex); StartAwake(); };
            _awake.Click += (s, e) => StartAwake();
            _awakeClock.Tick += (s, e) =>
            {
                if (_awakeUntil != null && DateTime.UtcNow >= _awakeUntil) { _awake.IsChecked = false; StartAwake(); }
                else ShowAwake();
            };
            ShowAwake();
            return MakeRow(MakeRowIcon("\uE706"), "Giữ máy không ngủ", _awakeNote, _awakeFor, _awakeUnit, _awake);
        }

        internal static TimeSpan AwakeSpan(int value, int unit) { return TimeSpan.FromSeconds((double)value * (unit == 0 ? 1 : unit == 1 ? 60 : 3600)); }

        // Switched on or off, or another time chosen, which counts from now.
        private void StartAwake()
        {
            bool on = _awake.IsChecked == true;
            // ES_CONTINUOUS, with ES_SYSTEM_REQUIRED and ES_DISPLAY_REQUIRED while on. It belongs to this (the UI) thread.
            if (SetThreadExecutionState(on ? 0x80000003u : 0x80000000u) == 0 && on)
            {
                _awake.IsChecked = on = false;
                Ui.Alert(Window.GetWindow(this), "Windows không cho giữ máy không ngủ.", "Tiện ích", "warning");
            }
            _awakeUntil = on && _awakeFor.Value > 0 ? DateTime.UtcNow + AwakeSpan(_awakeFor.Value, _awakeUnit.SelectedIndex) : (DateTime?)null;
            _awakeClock.IsEnabled = _awakeUntil != null;
            ShowAwake();
        }

        private void ShowAwake()
        {
            if (_awake.IsChecked != true) { _awakeNote.Text = "Không tắt màn hình, không ngủ trong thời gian đã chọn. Để 0: giữ đến khi bạn tắt"; return; }
            if (_awakeUntil == null) { _awakeNote.Text = "Đang giữ, đến khi bạn tắt"; return; }
            TimeSpan left = TimeSpan.FromSeconds(Math.Max(0, Math.Ceiling((_awakeUntil.Value - DateTime.UtcNow).TotalSeconds)));
            _awakeNote.Text = "Đang giữ, còn " + ((int)left.TotalHours > 0 ? (int)left.TotalHours + " giờ " : "") + (left.TotalMinutes >= 1 ? left.Minutes + " phút " : "") + left.Seconds + " giây";
        }

        // ---------- Reading a QR code off the screen ----------

        private Border BuildScanRow()
        {
            TextBlock note = MakeNote();
            note.Text = "Đọc mã QR đang hiện trên màn hình: link, chữ, Wi-Fi, mã chuyển khoản. Đọc ngay trên máy, không gửi đi đâu";
            _scan = Ui.MakeButton("Quét", "\uED14", "PrimaryButton", 32);
            _scan.VerticalAlignment = VerticalAlignment.Center;
            _scan.Margin = new Thickness(12, 0, 0, 0);
            System.Windows.Automation.AutomationProperties.SetName(_scan, "Quét mã QR");
            _scan.Click += (s, e) => Scan();
            return MakeRow(MakeRowIcon("\uED14"), "Quét mã QR", note, _scan);
        }

        private void Scan()
        {
            Window owner = Window.GetWindow(this);
            _scan.IsEnabled = false;
            owner.Hide();
            // Time for the window's hide animation, so that it is not in the frozen picture.
            var wait = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            wait.Tick += (s, e) =>
            {
                wait.Stop();
                string text = null;
                Exception problem = null;
                try { using (var scanner = new QrScanner()) { scanner.ShowDialog(); text = scanner.Result; } }
                catch (Exception ex) { problem = ex; }
                owner.Show();
                owner.Activate();
                _scan.IsEnabled = true;
                if (problem != null) Ui.Alert(owner, "Không quét được màn hình:\n" + problem.Message, "Quét mã QR", "error");
                else if (text != null) BuildScanResult(owner, text).ShowDialog();
            };
            wait.Start();
        }

        // What the code says, and what can be done with it. Nothing is opened or copied without a click.
        internal static Window BuildScanResult(Window owner, string text)
        {
            BankTransfer pay = BankTransfer.Parse(text);
            Uri link;
            if (!Uri.TryCreate(text.Trim(), UriKind.Absolute, out link) || (link.Scheme != Uri.UriSchemeHttp && link.Scheme != Uri.UriSchemeHttps)) link = null;
            Window dialog = Ui.CreateDialogWindow(owner, pay != null ? "Mã chuyển khoản" : link != null ? "Mã QR chứa đường link" : "Nội dung mã QR", 460);
            var stack = new StackPanel { Margin = new Thickness(18) };
            string copied = text;
            if (pay != null)
            {
                copied = pay.Account;
                var rows = new List<KeyValuePair<string, string>> { new KeyValuePair<string, string>("Ngân hàng", pay.Bank), new KeyValuePair<string, string>("Số tài khoản", pay.Account) };
                if (pay.Amount != null) rows.Add(new KeyValuePair<string, string>("Số tiền", pay.Amount.Value.ToString("#,##0.##", System.Globalization.CultureInfo.GetCultureInfo("vi-VN")) + " đ"));
                if (!string.IsNullOrEmpty(pay.Message)) rows.Add(new KeyValuePair<string, string>("Nội dung", pay.Message));
                foreach (KeyValuePair<string, string> each in rows)
                {
                    var row = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
                    row.Children.Add(new TextBlock { Text = each.Key, Width = 110, Foreground = Ui.Muted, VerticalAlignment = VerticalAlignment.Center });
                    row.Children.Add(new TextBlock { Text = each.Value, FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = Ui.Text, TextWrapping = TextWrapping.Wrap });
                    stack.Children.Add(row);
                }
                stack.Children.Add(new TextBlock { Text = "V-TOOL chỉ đọc mã, không chuyển tiền. Hãy đối chiếu tên người nhận trong app ngân hàng.", Foreground = Ui.Muted, TextWrapping = TextWrapping.Wrap, FontSize = 11.5 });
            }
            else
            {
                if (link != null) stack.Children.Add(new TextBlock { Text = "Trang: " + link.Host, FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = Ui.Text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) });
                var box = new TextBox { Text = text, IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MaxHeight = 240, Padding = new Thickness(8), VerticalScrollBarVisibility = ScrollBarVisibility.Auto, FontSize = 13.5 };
                System.Windows.Automation.AutomationProperties.SetName(box, "Nội dung mã QR");
                stack.Children.Add(box);
            }

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
            if (link != null)
            {
                Button open = Ui.MakeButton("Mở link", Glyph.OpenNew, "PrimaryButton", 34);
                open.Margin = new Thickness(0, 0, 8, 0);
                open.Click += (s, e) =>
                {
                    try { Process.Start(link.AbsoluteUri); dialog.Close(); }
                    catch (Exception ex) { Ui.Alert(dialog, "Không mở được trình duyệt:\n" + ex.Message, "Quét mã QR", "warning"); }
                };
                buttons.Children.Add(open);
            }
            Button copy = Ui.MakeButton(pay != null ? "Copy số tài khoản" : "Copy", Glyph.Copy, link != null ? "SecondaryButton" : "PrimaryButton", 34);
            copy.Margin = new Thickness(0, 0, 8, 0);
            copy.Click += (s, e) =>
            {
                try { Clipboard.SetText(copied); dialog.Close(); }
                catch (Exception) { Ui.Alert(dialog, "Clipboard đang bận, hãy thử lại.", "Quét mã QR", "warning"); }
            };
            buttons.Children.Add(copy);
            Button close = Ui.MakeButton("Đóng", null, "SecondaryButton", 34, 86);
            close.IsCancel = true;
            buttons.Children.Add(close);
            stack.Children.Add(buttons);
            dialog.Content = stack;
            return dialog;
        }
        // One line about the utility, or what stops it from working with the button that fixes that.
        private void ShowRow(Agent agent)
        {
            UsageException problem = agent.Enabled ? agent.Problem : null;
            _notes[agent].Text = problem != null ? problem.Message : "Hiện mức đã dùng ở khay hệ thống, rê chuột vào để xem chi tiết";
            _notes[agent].Foreground = problem != null ? Ui.Red : Ui.Muted;
            UsageProblem? kind = problem == null ? (UsageProblem?)null : problem.Problem;
            Button button = null;
            if (kind == UsageProblem.SignedOut && agent.Kind == AgentKind.Claude) button = MakeAction("Đăng nhập", () => SignInClaude(agent));
            else if (kind == UsageProblem.TooOld) button = MakeAction("Cập nhật agy", () => UpdateAgy(agent));
            else if (kind == UsageProblem.NotInstalled)
                button = MakeAction("Hướng dẫn cài", () => Open(agent.Kind == AgentKind.Claude ? "https://code.claude.com/docs/en/setup"
                    : agent.Kind == AgentKind.Codex ? "https://developers.openai.com/codex" : "https://antigravity.google/docs/install/"));
            else if (agent.Enabled && agent.Kind == AgentKind.Claude && agent.Report != null)
            {
                // The Claude desktop app keeps its own sign-in: switching accounts there does not switch it here.
                button = new Button { Style = (Style)Ui.Resources["GhostIconButton"], Content = Ui.Icon("\uE77B", 14, Ui.Muted), ToolTip = "Đang xem: " + agent.Report.Account + "\nBấm để đổi tài khoản Claude" };
                System.Windows.Automation.AutomationProperties.SetName(button, "Đổi tài khoản Claude");
                button.Click += (s, e) => SignInClaude(agent);
            }
            _actions[agent].Content = button;
        }

        private static Button MakeAction(string text, Action run)
        {
            Button button = Ui.MakeButton(text, null, "PrimaryButton", 30);
            button.Click += (s, e) => run();
            return button;
        }

        // The arrows turn for as long as any agent is being read.
        private void ShowRefreshing()
        {
            bool reading = Array.Exists(_agents, agent => agent.Reading);
            _refreshText.Text = reading ? "Đang làm mới…" : "Làm mới";
            _refresh.IsEnabled = !reading && Array.Exists(_agents, agent => agent.Enabled);
            if (reading == _turning) return;
            _turning = reading;
            _turn.BeginAnimation(RotateTransform.AngleProperty, reading ? new DoubleAnimation(0, 360, TimeSpan.FromSeconds(0.8)) { RepeatBehavior = RepeatBehavior.Forever } : null);
        }

        private void Open(string address)
        {
            try { Process.Start(address); }
            catch (Exception ex) { Ui.Alert(Window.GetWindow(this), "Không mở được trình duyệt:\n" + ex.Message, "Tiện ích", "warning"); }
        }

        // In its own console window, as it may have something to say; the limits are read again when it ends.
        private void UpdateAgy(Agent agent)
        {
            try
            {
                Process process = Process.Start(new ProcessStartInfo(AgentUsage.FindTool(agent.Kind), "update") { UseShellExecute = true });
                process.EnableRaisingEvents = true;
                process.Exited += (s, e) => Dispatcher.BeginInvoke(new Action(() => agent.Refresh(Dispatcher)));
            }
            catch (Exception ex) { Ui.Alert(Window.GetWindow(this), "Không chạy được:\n" + ex.Message, "Tiện ích", "warning"); }
        }

        // ---------- Signing in to Claude ----------

        // Claude Code signs in through its own page, where "Allow" is all it takes. It opens that page from the background,
        // where Windows would leave the browser behind other windows, so the browser is let come to the front.
        private void SignInClaude(Agent agent)
        {
            StopSignIn(); // a second click starts over
            try
            {
                AllowSetForegroundWindow(-1); // ASFW_ANY, until the next click or key press
                Process process = AgentUsage.StartTool(AgentUsage.FindTool(agent.Kind), "auth login");
                process.StandardOutput.ReadToEndAsync(); // drained, or a full pipe would block it
                process.StandardError.ReadToEndAsync();
                process.EnableRaisingEvents = true;
                process.Exited += (s, e) => Dispatcher.BeginInvoke(new Action(() => agent.Refresh(Dispatcher)));
                _signIn = process;
            }
            catch (UsageException ex) { Ui.Alert(Window.GetWindow(this), ex.Message, "Tiện ích", "warning"); }
        }

        // One left waiting for a sign-in that never came.
        private void StopSignIn()
        {
            if (_signIn != null) AgentUsage.StopTool(_signIn);
            _signIn = null;
        }

        [DllImport("user32.dll")] private static extern bool AllowSetForegroundWindow(int processId);
        [DllImport("kernel32.dll")] private static extern uint SetThreadExecutionState(uint flags);
    }
}
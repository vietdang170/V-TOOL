using System;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace VietDang.VTool.Wpf
{
    internal sealed class SettingsPage : UserControl
    {
        private const string StartupHint = Program.AppName + " tự mở, thu nhỏ ở khay hệ thống mỗi khi bạn đăng nhập. Phím tắt và AutoPasteValue hoạt động ngay.";
        private const string AuthorText = "Thiết kế bởi VietDang\nZalo: 0974 318 666";

        private readonly Window _owner;
        private readonly Action<bool> _onStartupChanged;
        private readonly Func<bool> _isBusy;

        private readonly CheckBox _startupToggle;
        private readonly TextBlock _startupNote;
        private readonly CheckBox _dailyUpdateToggle;
        private readonly Button _checkBtn;
        private readonly TextBlock _updateStatus;

        private bool _syncingStartup, _checkingStartup, _checkingUpdate;
        private ReleaseInfo _ready;

        internal event Action DeferUpdateOffer;
        internal event Action RequestExitForUpdate;
        internal bool DailyCheckEnabled { get { return _dailyUpdateToggle.IsChecked == true; } }

        internal SettingsPage(Window owner, Action<bool> onStartupChanged, Func<bool> isBusy)
        {
            _owner = owner;
            _onStartupChanged = onStartupChanged;
            _isBusy = isBusy;

            _startupToggle = new FluentToggle();
            _startupNote = new TextBlock { Text = StartupHint, FontSize = 11.5, Foreground = Ui.Muted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3, 0, 0) };

            _dailyUpdateToggle = new FluentToggle { IsChecked = UpdateSettings.DailyCheck };
            _checkBtn = Ui.MakeButton("Kiểm tra ngay", Glyph.Sync, "SecondaryButton", 32);
            _updateStatus = new TextBlock { Text = "Bấm Kiểm tra ngay để tìm phiên bản mới trên GitHub.", FontSize = 11.5, Foreground = Ui.Muted, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 3, 0, 0) };

            var stack = new StackPanel { Margin = new Thickness(12, 12, 14, 14) };

            // 1. Header
            stack.Children.Add(Ui.MakePageHeader(Glyph.Settings, "Cài đặt", "Thiết lập hệ thống, cập nhật và thông tin tác giả"));

            // 2. Startup card
            var startupRow = MakeSettingRow("Mở " + Program.AppName + " khi đăng nhập Windows", _startupNote, _startupToggle);
            stack.Children.Add(Ui.MakeTitledCard(Glyph.Power, "Khởi động cùng hệ thống", startupRow, null, null, null, new Thickness(16, 14, 16, 14), new Thickness(0, 0, 0, 10)));

            // 3. Update card
            var updateStack = new StackPanel();
            updateStack.Children.Add(MakeSettingRow("Phiên bản hiện tại: " + Updates.Current, _updateStatus, _checkBtn));
            updateStack.Children.Add(new Border { Height = 1, Background = Ui.Divider, Margin = new Thickness(0, 12, 0, 12) });
            updateStack.Children.Add(MakeSettingRow("Tự động kiểm tra và cài cập nhật hằng ngày", null, _dailyUpdateToggle));
            stack.Children.Add(Ui.MakeTitledCard(Glyph.Sync, "Cập nhật phần mềm", updateStack, null, null, null, new Thickness(16, 14, 16, 14), new Thickness(0, 0, 0, 10)));

            // 4. Support & Donation card
            stack.Children.Add(BuildSupportCard());

            Content = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = stack
            };

            _startupToggle.Checked += (s, e) => { if (!_syncingStartup) _onStartupChanged(true); };
            _startupToggle.Unchecked += (s, e) => { if (!_syncingStartup) _onStartupChanged(false); };
            _dailyUpdateToggle.Checked += (s, e) => UpdateSettings.DailyCheck = true;
            _dailyUpdateToggle.Unchecked += (s, e) => UpdateSettings.DailyCheck = false;
            _checkBtn.Click += (s, e) => { if (_ready != null) ApplyPendingUpdate(true); else StartCheck(true); };
        }

        private static DockPanel MakeSettingRow(string title, TextBlock description, UIElement rightControl)
        {
            var dock = new DockPanel { VerticalAlignment = VerticalAlignment.Center };
            if (rightControl != null)
            {
                FrameworkElement fe = rightControl as FrameworkElement;
                if (fe != null) { fe.Margin = new Thickness(16, 0, 0, 0); fe.VerticalAlignment = VerticalAlignment.Center; }
                DockPanel.SetDock(rightControl, Dock.Right);
                dock.Children.Add(rightControl);
            }
            var left = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            left.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, FontSize = 13, Foreground = Ui.Text });
            if (description != null) left.Children.Add(description);
            dock.Children.Add(left);
            return dock;
        }

        private Border BuildSupportCard()
        {
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(228) });

            var left = new StackPanel { VerticalAlignment = VerticalAlignment.Top };
            left.Children.Add(MakeCopyableText(AuthorText, 12, Ui.Muted));
            left.Children.Add(new TextBlock { Text = "Ủng hộ tác giả", FontWeight = FontWeights.SemiBold, FontSize = 13.5, Foreground = Ui.Text, Margin = new Thickness(0, 14, 0, 4) });
            left.Children.Add(new TextBlock
            {
                Text = "Nếu " + Program.AppName + " giúp ích cho công việc của bạn, hãy ủng hộ tác giả qua mã QR bên cạnh. Cảm ơn bạn!",
                FontSize = 12,
                Foreground = Ui.Muted,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 10)
            });
            left.Children.Add(MakeCopyableText(
                "Ngân hàng: " + Donation.Bank + "\nChủ tài khoản: " + Donation.Holder + "\nSố tài khoản: " + Donation.AccountShown,
                12.5, Ui.Body));
            Grid.SetColumn(left, 0);
            grid.Children.Add(left);

            // Right QR tile card (Lucian UX/UI Prompt #478 in pure GPU-accelerated WPF)
            BitmapImage qrBmp = Ui.LoadResourceBitmap(Donation.Resource);
            var qrCard = new QrShareCard478(qrBmp, () => ShowQrDialog(qrBmp));
            Grid.SetColumn(qrCard, 2);
            grid.Children.Add(qrCard);

            return Ui.MakeTitledCard(Glyph.Heart, "Thông tin & ủng hộ tác giả", grid, null, null, null, new Thickness(16, 14, 16, 14));
        }

        private static TextBox MakeCopyableText(string text, double size, SolidColorBrush color)
        {
            return new TextBox
            {
                Text = text,
                IsReadOnly = true,
                BorderThickness = new Thickness(0),
                Background = Brushes.Transparent,
                FontFamily = Ui.Sans,
                FontSize = size,
                Foreground = color,
                TextWrapping = TextWrapping.Wrap,
                Padding = new Thickness(0)
            };
        }

        private void ShowQrDialog(BitmapImage qrBmp)
        {
            if (qrBmp == null) return;
            var dlg = Ui.CreateDialogWindow(_owner, "Ủng hộ tác giả", 370);
            dlg.Background = Ui.Surface;
            var stack = new StackPanel { Margin = new Thickness(20), HorizontalAlignment = HorizontalAlignment.Center };
            var img = new Image { Source = qrBmp, Width = 280, Height = 280, Stretch = Stretch.Uniform };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.NearestNeighbor);
            var frame = new Border { Background = Brushes.White, BorderBrush = Ui.Border, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(10), Child = img };
            stack.Children.Add(frame);

            var details = MakeCopyableText(Donation.Bank + "\n" + Donation.Holder + "\n" + Donation.AccountShown, 13, Ui.Text);
            details.FontWeight = FontWeights.SemiBold;
            details.TextAlignment = TextAlignment.Center;
            details.Margin = new Thickness(0, 14, 0, 14);
            stack.Children.Add(details);

            var close = Ui.MakeButton("Đóng", null, "SecondaryButton", 32, 96);
            close.IsCancel = true;
            close.HorizontalAlignment = HorizontalAlignment.Center;
            stack.Children.Add(close);
            dlg.Content = stack;
            dlg.ShowDialog();
        }

        internal void SyncStartupCheckbox(bool enabled)
        {
            _syncingStartup = true;
            _startupToggle.IsChecked = enabled;
            _syncingStartup = false;
        }

        internal void RefreshStartupNote()
        {
            if (_checkingStartup) return;
            _checkingStartup = true;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                bool disabled = Startup.DisabledInTaskManager();
                bool enabled = Startup.IsEnabled();
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    _checkingStartup = false;
                    _startupNote.Text = disabled
                        ? "Đang bị tắt trong Task Manager › Ứng dụng khởi động nên không tự mở. Bật công tắc bên cạnh để mở lại."
                        : StartupHint;
                    _startupNote.Foreground = disabled ? Ui.Amber : Ui.Muted;
                    SyncStartupCheckbox(enabled);
                }));
            });
        }

        internal void AfterStart(string signal, string failed)
        {
            if (!string.IsNullOrEmpty(signal)) SetUpdateStatus("Đã cập nhật lên phiên bản " + Updates.Current + ".", Ui.GreenBright);
            if (!string.IsNullOrEmpty(failed))
            {
                string reason = Updates.FailedReason;
                SetUpdateStatus(string.IsNullOrEmpty(reason)
                    ? "Bản " + failed + " không khởi động được nên " + Program.AppName + " đã quay lại bản " + Updates.Current + "."
                    : "Không cập nhật được bản " + failed + ": " + reason, Ui.Red);
            }
        }

        private void SetUpdateStatus(string text, SolidColorBrush color)
        {
            _updateStatus.Text = text;
            _updateStatus.Foreground = color;
        }

        internal void StartCheck(bool manual)
        {
            if (_checkingUpdate) return;
            _checkingUpdate = true;
            _checkBtn.IsEnabled = false;
            SetUpdateStatus("Đang kiểm tra phiên bản mới trên GitHub…", Ui.Muted);
            var worker = new Thread(() =>
            {
                ReleaseInfo release = null;
                string error = null;
                bool newer = false, network = false;
                try
                {
                    release = Updates.FetchLatest();
                    Updates.LastCheck = DateTime.UtcNow;
                    newer = release != null && release.Version > Updates.Current
                        && (manual || release.Version.ToString() != Updates.FailedVersion);
                    if (newer)
                    {
                        error = release.Problem ?? Updates.FolderProblem();
                        if (error == null) Updates.Download(release);
                    }
                }
                // A dropped connection is not the release's fault: do not block this version, try again next time.
                catch (System.Net.WebException ex) { error = ex.Message; network = true; }
                catch (System.IO.IOException ex) { error = ex.Message; network = true; }
                catch (Exception ex) { error = ex.Message; }
                Dispatcher.BeginInvoke(new Action(() => FinishCheck(release, newer, error, manual, network)));
            }) { IsBackground = true, Name = "V-TOOL update check" };
            worker.Start();
        }

        private void FinishCheck(ReleaseInfo release, bool newer, string error, bool manual, bool network)
        {
            _checkingUpdate = false;
            _checkBtn.IsEnabled = true;
            if (error != null)
            {
                SetUpdateStatus("Không cập nhật được: " + error, Ui.Red);
                if (newer && release != null && !network)
                {
                    Updates.FailedVersion = release.Version.ToString();
                    Updates.FailedReason = error;
                    Ui.ShowManualUpdateDialog(_owner, release.Version.ToString(), error);
                }
                return;
            }
            if (release == null) { SetUpdateStatus("Chưa có bản phát hành nào trên GitHub.", Ui.Muted); return; }
            if (!newer) { SetUpdateStatus("Bạn đang dùng bản mới nhất (" + Updates.Current + ") · kiểm tra lúc " + DateTime.Now.ToString("HH:mm dd/MM"), Ui.GreenBright); return; }
            _ready = release;
            Ui.SetButtonContent(_checkBtn, "Cập nhật ngay", Glyph.Sync);
            SetUpdateStatus("Phiên bản " + release.Version + " đã tải xong, đang tự động cập nhật…", Ui.Blue);
            ApplyPendingUpdate(manual);
        }

        internal void ApplyPendingUpdate(bool manual)
        {
            if (_ready == null || Updates.PendingInstall != null) return;
            if (_isBusy())
            {
                SetUpdateStatus("Phiên bản " + _ready.Version + " đã tải xong, sẽ tự cập nhật khi chạy xong.", Ui.Blue);
                if (DeferUpdateOffer != null) DeferUpdateOffer();
                return;
            }
            string problem = Updates.FolderProblem();
            if (problem != null)
            {
                SetUpdateStatus(problem, Ui.Red);
                Updates.FailedVersion = _ready.Version.ToString();
                Updates.FailedReason = problem;
                Ui.ShowManualUpdateDialog(_owner, _ready.Version.ToString(), problem);
                return;
            }
            Updates.PendingInstall = _ready;
            Updates.ReopenWindow = _owner.IsVisible || manual;
            if (RequestExitForUpdate != null) RequestExitForUpdate();
        }
    }

    // Lucian UX/UI Prompt #478: QR card with spring corner brackets, GPU scan beam, and animated morphing Copy button.
    internal sealed class QrShareCard478 : Border
    {
        private static readonly Color InkColor = Color.FromRgb(22, 21, 27);
        private static readonly Color MintColor = Color.FromRgb(17, 156, 114);
        private static readonly Color AccentColor = Color.FromRgb(37, 99, 235);
        private static readonly SolidColorBrush AccentBrush = Freeze(AccentColor);

        private readonly Grid _brackets;
        private readonly ScaleTransform _bracketScale = new ScaleTransform(1.14, 1.14);
        private readonly Grid _beam;
        private readonly TranslateTransform _beamY = new TranslateTransform(0, 0);
        private readonly DoubleAnimationUsingKeyFrames _beamMove, _beamOp;

        private readonly Button _copyBtn;
        private readonly SolidColorBrush _copyBg = new SolidColorBrush(Ink);
        private readonly ScaleTransform _copyScale = new ScaleTransform(1, 1);
        private readonly StackPanel _idleLabel, _okLabel;
        private readonly TranslateTransform _idleY = new TranslateTransform(0, 0);
        private readonly TranslateTransform _okY = new TranslateTransform(0, 12);
        private readonly System.Windows.Shapes.Path _checkPath;
        private readonly DispatcherTimer _resetTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(2200) };

        private static SolidColorBrush Freeze(Color c) { var b = new SolidColorBrush(c); b.Freeze(); return b; }
        // The ink button would vanish on a dark card, so it lifts to a lighter slate there (white text either way).
        private static Color Ink { get { return Ui.Dark ? Color.FromRgb(52, 53, 66) : InkColor; } }
        private bool _copied;

        internal QrShareCard478(BitmapImage qrBmp, Action onZoom)
        {
            Width = 228;
            Background = Ui.Surface;
            BorderBrush = Ui.Border;
            BorderThickness = new Thickness(1);
            CornerRadius = new CornerRadius(22);
            Padding = new Thickness(16);
            Effect = new DropShadowEffect
            {
                Color = Color.FromRgb(40, 30, 80),
                Opacity = 0.12,
                BlurRadius = 24,
                ShadowDepth = 8,
                Direction = 270
            };

            // QR box (148x148) with corner brackets + clipped GPU scan beam.
            var qrHost = new Grid { Width = 148, Height = 148, Margin = new Thickness(0, 6, 0, 0), HorizontalAlignment = HorizontalAlignment.Center };

            // 4 corner brackets inset -7px outside the QR box.
            _brackets = new Grid
            {
                Margin = new Thickness(-7),
                IsHitTestVisible = false,
                Opacity = 0,
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = _bracketScale
            };
            _brackets.Children.Add(MakeBracket(HorizontalAlignment.Left, VerticalAlignment.Top, new Thickness(2.5, 2.5, 0, 0), new CornerRadius(9, 0, 0, 0)));
            _brackets.Children.Add(MakeBracket(HorizontalAlignment.Right, VerticalAlignment.Top, new Thickness(0, 2.5, 2.5, 0), new CornerRadius(0, 9, 0, 0)));
            _brackets.Children.Add(MakeBracket(HorizontalAlignment.Left, VerticalAlignment.Bottom, new Thickness(2.5, 0, 0, 2.5), new CornerRadius(0, 0, 0, 9)));
            _brackets.Children.Add(MakeBracket(HorizontalAlignment.Right, VerticalAlignment.Bottom, new Thickness(0, 0, 2.5, 2.5), new CornerRadius(0, 0, 9, 0)));
            qrHost.Children.Add(_brackets);

            var qrFrame = new Border
            {
                Background = Brushes.White,
                BorderBrush = Ui.Divider,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(14),
                Padding = new Thickness(7),
                Cursor = Cursors.Hand,
                ToolTip = "Nhấp để phóng to mã QR",
                Effect = new DropShadowEffect { Color = Color.FromRgb(22, 21, 27), Opacity = 0.1, BlurRadius = 12, ShadowDepth = 4, Direction = 270 }
            };
            var qrImg = new Image { Source = qrBmp, Stretch = Stretch.Uniform };
            RenderOptions.SetBitmapScalingMode(qrImg, BitmapScalingMode.NearestNeighbor);
            qrFrame.Child = qrImg;
            var qrButton = new Button { Template = DayNightSwitch.PlainTemplate(), FocusVisualStyle = (Style)Ui.Resources["FocusRing"], Content = qrFrame };
            System.Windows.Automation.AutomationProperties.SetName(qrButton, (string)qrFrame.ToolTip);
            qrButton.Click += (s, e) => { if (onZoom != null) onZoom(); };
            qrHost.Children.Add(qrButton);

            // Clipped scan beam overlay (0% CPU: pure GPU composition).
            var scanClip = new Grid
            {
                IsHitTestVisible = false,
                Clip = new RectangleGeometry(new Rect(0, 0, 148, 148), 14, 14)
            };
            _beam = new Grid
            {
                Height = 46,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, -46, 0, 0),
                Opacity = 0,
                RenderTransform = _beamY
            };
            var grad = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(0, 1) };
            grad.GradientStops.Add(new GradientStop(Color.FromArgb(0, AccentColor.R, AccentColor.G, AccentColor.B), 0.0));
            grad.GradientStops.Add(new GradientStop(Color.FromArgb(65, AccentColor.R, AccentColor.G, AccentColor.B), 0.68));
            grad.GradientStops.Add(new GradientStop(Color.FromArgb(170, AccentColor.R, AccentColor.G, AccentColor.B), 0.96));
            grad.GradientStops.Add(new GradientStop(Color.FromArgb(0, AccentColor.R, AccentColor.G, AccentColor.B), 1.0));
            grad.Freeze();
            _beam.Children.Add(new Border { Background = grad });
            _beam.Children.Add(new Border
            {
                Height = 2.5,
                CornerRadius = new CornerRadius(1.25),
                Background = AccentBrush,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(8, 0, 8, 1),
                Effect = new DropShadowEffect { Color = AccentColor, Opacity = 0.85, BlurRadius = 10, ShadowDepth = 0 }
            });
            scanClip.Children.Add(_beam);
            qrHost.Children.Add(scanClip);

            // Build repeating GPU scan beam animations (3.4s cycle, pauses when tab is hidden).
            _beamMove = new DoubleAnimationUsingKeyFrames
            {
                Duration = TimeSpan.FromMilliseconds(3400),
                BeginTime = TimeSpan.FromMilliseconds(200),
                RepeatBehavior = RepeatBehavior.Forever
            };
            _beamMove.KeyFrames.Add(new DiscreteDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(0))));
            _beamMove.KeyFrames.Add(new SplineDoubleKeyFrame(194, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(1550)), new KeySpline(0.42, 0.05, 0.35, 1.0)));
            _beamMove.KeyFrames.Add(new DiscreteDoubleKeyFrame(194, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(3400))));

            _beamOp = new DoubleAnimationUsingKeyFrames
            {
                Duration = TimeSpan.FromMilliseconds(3400),
                BeginTime = TimeSpan.FromMilliseconds(200),
                RepeatBehavior = RepeatBehavior.Forever
            };
            _beamOp.KeyFrames.Add(new DiscreteDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(0))));
            _beamOp.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(200))));
            _beamOp.KeyFrames.Add(new LinearDoubleKeyFrame(1, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(1400))));
            _beamOp.KeyFrames.Add(new LinearDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(1700))));
            _beamOp.KeyFrames.Add(new DiscreteDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(3400))));

            // Account subtitle
            var caption = new TextBlock
            {
                Text = Donation.Bank + " · " + Donation.AccountShown,
                FontWeight = FontWeights.SemiBold,
                FontSize = 12,
                Foreground = Ui.Body,
                HorizontalAlignment = HorizontalAlignment.Center,
                Margin = new Thickness(0, 14, 0, 10)
            };

            // Animated Copy button (dark ink -> mint green with SVG checkmark draw)
            _idleLabel = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, RenderTransform = _idleY };
            var copyIc = Ui.Icon(Glyph.Copy, 13, Brushes.White);
            copyIc.Margin = new Thickness(0, 0, 7, 0);
            _idleLabel.Children.Add(copyIc);
            _idleLabel.Children.Add(new TextBlock { Text = "Sao chép số tài khoản", Foreground = Brushes.White, FontWeight = FontWeights.Bold, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center });

            _checkPath = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse("M5,12.5 L9.5,17 L19,7.5"),
                Stroke = Brushes.White,
                StrokeThickness = 2.4,
                StrokeStartLineCap = PenLineCap.Round,
                StrokeEndLineCap = PenLineCap.Round,
                StrokeLineJoin = PenLineJoin.Round,
                StrokeDashArray = new DoubleCollection { 24, 24 },
                StrokeDashOffset = 24
            };
            var checkBox = new Viewbox { Width = 15, Height = 15, Margin = new Thickness(0, 0, 7, 0), Child = new Canvas { Width = 24, Height = 24, Children = { _checkPath } } };
            _okLabel = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Opacity = 0, RenderTransform = _okY };
            _okLabel.Children.Add(checkBox);
            _okLabel.Children.Add(new TextBlock { Text = "Đã sao chép", Foreground = Brushes.White, FontWeight = FontWeights.Bold, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center });

            var btnContent = new Grid { ClipToBounds = true };
            btnContent.Children.Add(_idleLabel);
            btnContent.Children.Add(_okLabel);

            _copyBtn = new Button
            {
                Height = 40,
                Cursor = Cursors.Hand,
                Background = _copyBg,
                Content = btnContent,
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = _copyScale,
                FocusVisualStyle = (Style)Ui.Resources["FocusRing"]
            };
            var tpl = new ControlTemplate(typeof(Button));
            var bd = new FrameworkElementFactory(typeof(Border));
            bd.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Button.BackgroundProperty));
            bd.SetValue(Border.CornerRadiusProperty, new CornerRadius(12));
            var cp = new FrameworkElementFactory(typeof(ContentPresenter));
            bd.AppendChild(cp);
            tpl.VisualTree = bd;
            _copyBtn.Template = tpl;
            _copyBtn.PreviewMouseLeftButtonDown += (s, e) =>
            {
                var shrink = new DoubleAnimation(0.96, TimeSpan.FromMilliseconds(90));
                _copyScale.BeginAnimation(ScaleTransform.ScaleXProperty, shrink);
                _copyScale.BeginAnimation(ScaleTransform.ScaleYProperty, shrink);
            };
            _copyBtn.PreviewMouseLeftButtonUp += (s, e) =>
            {
                var up = new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(220)) { EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.4 } };
                _copyScale.BeginAnimation(ScaleTransform.ScaleXProperty, up);
                _copyScale.BeginAnimation(ScaleTransform.ScaleYProperty, up);
            };
            _copyBtn.Click += (s, e) => CopyAccount();

            _resetTimer.Tick += (s, e) => { _resetTimer.Stop(); SetCopiedVisual(false); };

            var stack = new StackPanel();
            stack.Children.Add(qrHost);
            stack.Children.Add(caption);
            stack.Children.Add(_copyBtn);
            Child = stack;

            IsVisibleChanged += (s, e) =>
            {
                if (IsVisible) StartEntrance();
                else
                {
                    _beamY.BeginAnimation(TranslateTransform.YProperty, null);
                    _beam.BeginAnimation(OpacityProperty, null);
                    _beam.Opacity = 0;
                }
            };
            Loaded += (s, e) => { if (IsVisible) StartEntrance(); };
            Ui.ThemeChanged += () => { if (!_copied) { _copyBg.BeginAnimation(SolidColorBrush.ColorProperty, null); _copyBg.Color = Ink; } };
        }

        private static Border MakeBracket(HorizontalAlignment h, VerticalAlignment v, Thickness border, CornerRadius radius)
        {
            return new Border
            {
                Width = 18,
                Height = 18,
                HorizontalAlignment = h,
                VerticalAlignment = v,
                BorderBrush = AccentBrush,
                BorderThickness = border,
                CornerRadius = radius
            };
        }

        private void StartEntrance()
        {
            if (!Ui.Motion) { _brackets.Opacity = 1; _bracketScale.ScaleX = _bracketScale.ScaleY = 1; return; }
            var spring = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.45 };
            var dur = TimeSpan.FromMilliseconds(560);
            _bracketScale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(1.14, 1.0, dur) { EasingFunction = spring });
            _bracketScale.BeginAnimation(ScaleTransform.ScaleYProperty, new DoubleAnimation(1.14, 1.0, dur) { EasingFunction = spring });
            _brackets.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(280)));
            _beamY.BeginAnimation(TranslateTransform.YProperty, _beamMove);
            _beam.BeginAnimation(OpacityProperty, _beamOp);
        }

        private void CopyAccount()
        {
            try { Clipboard.SetText(Donation.Account); }
            catch (ExternalException) { return; }
            SetCopiedVisual(true);
            _resetTimer.Stop();
            _resetTimer.Start();
        }

        private void SetCopiedVisual(bool ok)
        {
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            var spring = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.45 };
            var moveDur = TimeSpan.FromMilliseconds(360);

            _copied = ok;
            _copyBg.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(ok ? MintColor : Ink, TimeSpan.FromMilliseconds(300)));

            if (ok)
            {
                var pop = new DoubleAnimationUsingKeyFrames();
                pop.KeyFrames.Add(new SplineDoubleKeyFrame(1.05, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(160))));
                pop.KeyFrames.Add(new SplineDoubleKeyFrame(1.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(420))));
                _copyScale.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
                _copyScale.BeginAnimation(ScaleTransform.ScaleYProperty, pop);
            }

            _idleLabel.BeginAnimation(OpacityProperty, new DoubleAnimation(ok ? 0 : 1, TimeSpan.FromMilliseconds(180)));
            _idleY.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(ok ? -12 : 0, moveDur) { EasingFunction = spring });

            _okLabel.BeginAnimation(OpacityProperty, new DoubleAnimation(ok ? 1 : 0, TimeSpan.FromMilliseconds(200)));
            _okY.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(ok ? 0 : 12, moveDur) { EasingFunction = spring });

            if (ok)
            {
                var draw = new DoubleAnimation(24, 0, TimeSpan.FromMilliseconds(320))
                {
                    BeginTime = TimeSpan.FromMilliseconds(150),
                    EasingFunction = ease
                };
                _checkPath.BeginAnimation(Shape.StrokeDashOffsetProperty, draw);
            }
            else
            {
                _checkPath.BeginAnimation(Shape.StrokeDashOffsetProperty, null);
                _checkPath.StrokeDashOffset = 24;
            }
        }
    }
}

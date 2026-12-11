using System;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using System.Windows.Threading;
using VietDang.AutoClick;
using WF = System.Windows.Forms;

namespace VietDang.VTool.Wpf
{
    internal sealed class AutoClickPage : UserControl, IDisposable
    {
        private const int StartId = 18001, StopId = 18002;
        private readonly Window _owner;
        private readonly AppSettings _settings;
        private readonly ClickRunner _runner = new ClickRunner(new WindowsMouse());
        private readonly HotkeyMessageWindow _hotkeyWindow;
        private readonly DispatcherTimer _progressTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };

        private readonly Grid _editorGrid = new Grid();
        private readonly ComboBox _scenarios = new ComboBox { Style = (Style)Ui.Resources["FluentComboBox"], Width = 166 };
        private readonly ListBox _stepList = new ListBox();
        private readonly TextBlock _emptyStepsText = new TextBlock();
        private readonly Border _countPill, _readyPill, _keysPill;

        private readonly RadioButton _byCount = new RadioButton { GroupName = "RepeatModeGroup" };
        private readonly RadioButton _byTime = new RadioButton { GroupName = "RepeatModeGroup" };
        private readonly RadioButton _untilStopped = new RadioButton { GroupName = "RepeatModeGroup" };
        private readonly RepeatCard[] _repeatCards = new RepeatCard[3];
        private readonly TranslateTransform _ringY = new TranslateTransform(0, 0);
        private readonly FluentSpinner _countBox = new FluentSpinner(94, 28) { Minimum = 1, Maximum = 1000000, Value = 1 };
        private readonly FluentSpinner _durationBox = new FluentSpinner(82, 28) { Minimum = 1, Maximum = 86400, Value = 60 };
        private readonly ComboBox _durationUnit = new ComboBox { Style = (Style)Ui.Resources["FluentComboBox"], Width = 76, Height = 28 };

        private readonly TextBox _startKeyBox, _stopKeyBox;
        private readonly TextBlock _keyStatus = new TextBlock { FontSize = 11.5, Foreground = Ui.Muted, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        private readonly TextBlock _summary = new TextBlock { FontWeight = FontWeights.SemiBold, FontSize = 13.5, Foreground = Ui.Text, TextTrimming = TextTrimming.CharacterEllipsis };
        private readonly TextBlock _status = new TextBlock { FontSize = 11.5, Foreground = Ui.Muted, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 2, 0, 0) };
        private readonly Button _startBtn, _trialBtn;

        private WF.Keys _startCandidate, _stopCandidate, _registeredStart, _registeredStop;
        private bool _loading, _keysReady, _modal, _runActive, _restoreAfterRun, _disposed, _dirty;
        private string _loadError, _loadWarning;
        private long _loops;
        private int _stepIndex;
        private Scenario _runningScenario;
        private CoordinatePickerWindow _picker;

        internal event Action ShowRequested;
        internal event Action HideRequested;
        internal event Action<bool> RunningChanged;

        internal AutoClickPage(Window owner)
        {
            _owner = owner;
            try { _settings = SettingsStore.Load(out _loadWarning); _settings.Validate(); }
            catch (Exception ex) { _settings = new AppSettings(); _loadError = ex.Message; }

            _hotkeyWindow = new HotkeyMessageWindow(OnHotkeyPressed);

            _countPill = Ui.MakePill("0 điểm đã ghi", Ui.Divider, Ui.Border, Ui.Body, false, true);
            _readyPill = Ui.MakePill("Chưa chọn kịch bản", null, null, Ui.Muted, true);
            _keysPill = Ui.MakePill("Bắt buộc cài cả hai phím", Ui.RedSoft, Ui.RedLine, Ui.Red);

            _startKeyBox = MakeKeyBox(true);
            _stopKeyBox = MakeKeyBox(false);
            _startBtn = Ui.MakeButton("BẮT ĐẦU CHẠY", Glyph.Play, "SuccessButton", 38, 178);
            _trialBtn = Ui.MakeButton("Chạy thử 1 lần", Glyph.Repeat, "SecondaryButton", 38);

            var root = new Grid { Margin = new Thickness(12, 12, 14, 12) };
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            _editorGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            _editorGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            _editorGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            _editorGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            _editorGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            // 1. Header with scenario controls
            var headerActions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            _scenarios.Margin = new Thickness(0, 0, 6, 0);
            var addBtn = Ui.MakeButton("Thêm", Glyph.Add, "SecondaryButton", 32); addBtn.Margin = new Thickness(0, 0, 6, 0);
            var dupBtn = Ui.MakeButton("Nhân bản", Glyph.Copy, "SecondaryButton", 32); dupBtn.Margin = new Thickness(0, 0, 6, 0);
            var renBtn = Ui.MakeButton("Đổi tên", Glyph.Rename, "SecondaryButton", 32); renBtn.Margin = new Thickness(0, 0, 6, 0);
            var delBtn = Ui.MakeButton("Xóa", Glyph.Delete, "DangerButton", 32);
            headerActions.Children.Add(_scenarios);
            headerActions.Children.Add(addBtn);
            headerActions.Children.Add(dupBtn);
            headerActions.Children.Add(renBtn);
            headerActions.Children.Add(delBtn);

            var header = Ui.MakePageHeader(Glyph.Mouse, "Tự động nhấp chuột", "AutoClick · Theo tọa độ và kịch bản", headerActions);
            Grid.SetRow(header, 0);
            Grid.SetColumnSpan(header, 2);
            _editorGrid.Children.Add(header);

            addBtn.Click += (s, e) => CreateScenario();
            dupBtn.Click += (s, e) => DuplicateScenario();
            renBtn.Click += (s, e) => RenameScenario();
            delBtn.Click += (s, e) => DeleteScenario();
            _scenarios.SelectionChanged += (s, e) => SelectScenario();

            // 2. Coordinate table card
            var listBody = new Grid();
            listBody.RowDefinitions.Add(new RowDefinition { Height = new GridLength(32) });
            listBody.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            listBody.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var colHeader = BuildTableHeader();
            Grid.SetRow(colHeader, 0);
            listBody.Children.Add(colHeader);

            _stepList.BorderThickness = new Thickness(0);
            _stepList.Background = Ui.Surface;
            _stepList.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            _stepList.Padding = new Thickness(0);
            ScrollViewer.SetHorizontalScrollBarVisibility(_stepList, ScrollBarVisibility.Disabled);
            _stepList.ItemContainerStyle = MakeStepItemStyle();
            _stepList.MouseDoubleClick += (s, e) =>
            {
                if (_stepList.SelectedIndex >= 0 && Selected != null && _stepList.SelectedIndex < Selected.Steps.Count)
                    EditStep(_stepList.SelectedIndex);
            };
            Grid.SetRow(_stepList, 1);
            listBody.Children.Add(_stepList);

            _emptyStepsText.Foreground = Ui.Muted;
            _emptyStepsText.FontSize = 12.5;
            _emptyStepsText.HorizontalAlignment = HorizontalAlignment.Center;
            _emptyStepsText.VerticalAlignment = VerticalAlignment.Center;
            _emptyStepsText.IsHitTestVisible = false;
            Grid.SetRow(_emptyStepsText, 1);
            listBody.Children.Add(_emptyStepsText);

            var listFooter = new Border
            {
                BorderBrush = Ui.Divider,
                BorderThickness = new Thickness(0, 1, 0, 0),
                Padding = new Thickness(12, 9, 12, 9)
            };
            var footDock = new DockPanel();
            var hint = Ui.MakeInfoNote("Con trỏ chữ thập → nhấp trái để lưu tọa độ; bấm Esc để hủy.");
            DockPanel.SetDock(hint, Dock.Right);
            footDock.Children.Add(hint);

            var footBtns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var addPointBtn = Ui.MakeButton("Thêm tọa độ", Glyph.Target, "PrimaryButton", 32); addPointBtn.Margin = new Thickness(0, 0, 6, 0);
            var clearBtn = Ui.MakeButton("Xóa toàn bộ", Glyph.Clear, "SecondaryButton", 32); clearBtn.Margin = new Thickness(0, 0, 6, 0);
            var upBtn = Ui.MakeButton("", Glyph.Up, "SecondaryButton", 32); upBtn.Margin = new Thickness(0, 0, 4, 0); upBtn.ToolTip = "Đưa tọa độ đang chọn lên trên";
            var downBtn = Ui.MakeButton("", Glyph.Down, "SecondaryButton", 32); downBtn.ToolTip = "Đưa tọa độ đang chọn xuống dưới";
            footBtns.Children.Add(addPointBtn);
            footBtns.Children.Add(clearBtn);
            footBtns.Children.Add(upBtn);
            footBtns.Children.Add(downBtn);
            footDock.Children.Add(footBtns);
            listFooter.Child = footDock;
            Grid.SetRow(listFooter, 2);
            listBody.Children.Add(listFooter);

            addPointBtn.Click += (s, e) => PickPoint();
            clearBtn.Click += (s, e) => ClearSteps();
            upBtn.Click += (s, e) => MoveStep(-1);
            downBtn.Click += (s, e) => MoveStep(1);

            var listCard = Ui.MakeTitledCard(Glyph.List, "Danh sách tọa độ theo thứ tự thực thi", listBody, _countPill, _readyPill, null, new Thickness(0), new Thickness(0, 0, 0, 10));
            Grid.SetRow(listCard, 1);
            Grid.SetColumnSpan(listCard, 2);
            _editorGrid.Children.Add(listCard);

            // 3. Repeat options card
            _durationUnit.Items.Add("Giây");
            _durationUnit.Items.Add("Phút");
            _durationUnit.Items.Add("Giờ");
            _durationUnit.SelectedIndex = 0;

            var countRight = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            countRight.Children.Add(_countBox);
            countRight.Children.Add(new TextBlock { Text = "lần", Foreground = Ui.Muted, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) });

            var timeRight = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            _durationBox.Margin = new Thickness(0, 0, 6, 0);
            timeRight.Children.Add(_durationBox);
            timeRight.Children.Add(_durationUnit);

            _repeatCards[0] = new RepeatCard("Theo số lượt", _byCount, countRight);
            _repeatCards[1] = new RepeatCard("Theo thời gian", _byTime, timeRight);
            _repeatCards[2] = new RepeatCard("Lặp liên tục cho đến khi bấm dừng", _untilStopped,
                new TextBlock { Text = "∞", FontSize = 15, FontWeight = FontWeights.SemiBold, Foreground = Ui.Muted, VerticalAlignment = VerticalAlignment.Center });

            // Lucian #443: stacked option cards with a GPU-animated spring sliding selection ring.
            var repeatHost = new Grid { Margin = new Thickness(2, 2, 2, 2) };
            var repeatStack = new StackPanel();
            for (int i = 0; i < _repeatCards.Length; i++)
            {
                if (i < _repeatCards.Length - 1) _repeatCards[i].Root.Margin = new Thickness(0, 0, 0, 7);
                repeatStack.Children.Add(_repeatCards[i].Root);
            }
            repeatHost.Children.Add(repeatStack);


            var outerHalo = new Border
            {
                Height = 48,
                VerticalAlignment = VerticalAlignment.Top,
                CornerRadius = new CornerRadius(12.5),
                BorderBrush = new SolidColorBrush(Color.FromArgb(44, 37, 99, 235)),
                BorderThickness = new Thickness(3),
                Margin = new Thickness(-3, -3, -3, 0),
                IsHitTestVisible = false,
                RenderTransform = _ringY,
                Child = new Border
                {
                    CornerRadius = new CornerRadius(10),
                    BorderBrush = Ui.Blue,
                    BorderThickness = new Thickness(1.75)
                }
            };
            Panel.SetZIndex(outerHalo, 2);
            repeatHost.Children.Add(outerHalo);

            var repeatCard = Ui.MakeTitledCard(Glyph.Timer, "Điều kiện dừng kịch bản", repeatHost, null,
                new TextBlock { Text = "Tùy chọn vòng lặp", FontSize = 11.5, Foreground = Ui.Muted, VerticalAlignment = VerticalAlignment.Center },
                null, new Thickness(12, 10, 12, 10), new Thickness(0, 0, 5, 10));
            Grid.SetRow(repeatCard, 2);
            Grid.SetColumn(repeatCard, 0);
            _editorGrid.Children.Add(repeatCard);

            _byCount.Checked += (s, e) => { SyncRepeatCards(0, !_loading && IsLoaded); UpdateRepeat(); };
            _byTime.Checked += (s, e) => { SyncRepeatCards(1, !_loading && IsLoaded); UpdateRepeat(); };
            _untilStopped.Checked += (s, e) => { SyncRepeatCards(2, !_loading && IsLoaded); UpdateRepeat(); };
            _countBox.ValueChanged += UpdateRepeat;
            _durationBox.ValueChanged += UpdateRepeat;
            _durationUnit.SelectionChanged += (s, e) => UpdateRepeat();

            // 4. Hotkeys card
            var keyGrid = new Grid();
            keyGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            keyGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
            keyGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            keyGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            keyGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            keyGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            var lblStart = new TextBlock { Text = "Phím Bắt đầu", FontSize = 11.5, Foreground = Ui.Muted, Margin = new Thickness(0, 0, 0, 4) };
            var lblStop = new TextBlock { Text = "Phím Dừng ngay", FontSize = 11.5, Foreground = Ui.Muted, Margin = new Thickness(0, 0, 0, 4) };
            Grid.SetRow(lblStart, 0); Grid.SetColumn(lblStart, 0);
            Grid.SetRow(lblStop, 0); Grid.SetColumn(lblStop, 2);
            keyGrid.Children.Add(lblStart);
            keyGrid.Children.Add(lblStop);

            var startField = WrapKeyField(_startKeyBox, Glyph.Play, Ui.GreenBright);
            var stopField = WrapKeyField(_stopKeyBox, Glyph.Stop, Ui.Red);
            Grid.SetRow(startField, 1); Grid.SetColumn(startField, 0);
            Grid.SetRow(stopField, 1); Grid.SetColumn(stopField, 2);
            keyGrid.Children.Add(startField);
            keyGrid.Children.Add(stopField);

            var keyFooter = new DockPanel { Margin = new Thickness(0, 12, 0, 0), VerticalAlignment = VerticalAlignment.Bottom };
            var saveKeysBtn = Ui.MakeButton("Lưu phím tắt", Glyph.Save, "SecondaryButton", 32);
            saveKeysBtn.Margin = new Thickness(10, 0, 0, 0);
            saveKeysBtn.Click += (s, e) => ApplyHotkeys(true);
            DockPanel.SetDock(saveKeysBtn, Dock.Right);
            keyFooter.Children.Add(saveKeysBtn);
            keyFooter.Children.Add(_keyStatus);
            Grid.SetRow(keyFooter, 2); Grid.SetColumnSpan(keyFooter, 3);
            keyGrid.Children.Add(keyFooter);

            var keysCard = Ui.MakeTitledCard(Glyph.Keyboard, "Phím tắt", keyGrid, null, _keysPill, null, new Thickness(14, 10, 14, 12), new Thickness(5, 0, 0, 10));
            Grid.SetRow(keysCard, 2);
            Grid.SetColumn(keysCard, 1);
            _editorGrid.Children.Add(keysCard);

            Grid.SetRow(_editorGrid, 0);
            root.Children.Add(_editorGrid);

            // 5. Run bar card
            var barDock = new DockPanel { VerticalAlignment = VerticalAlignment.Center };
            var runBtns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            _trialBtn.Margin = new Thickness(0, 0, 8, 0);
            runBtns.Children.Add(_trialBtn);
            runBtns.Children.Add(_startBtn);
            DockPanel.SetDock(runBtns, Dock.Right);
            barDock.Children.Add(runBtns);

            var barLeft = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var barTile = new Border
            {
                Width = 38,
                Height = 38,
                CornerRadius = new CornerRadius(8),
                Background = Ui.GreenSoft,
                Margin = new Thickness(0, 0, 12, 0),
                Child = Ui.Icon(Glyph.Checklist, 16, Ui.GreenBright)
            };
            var barText = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            barText.Children.Add(_summary);
            barText.Children.Add(_status);
            barLeft.Children.Add(barTile);
            barLeft.Children.Add(barText);
            barDock.Children.Add(barLeft);

            var runBar = Ui.MakeCard(barDock, new Thickness(12, 10, 12, 10));
            Grid.SetRow(runBar, 1);
            root.Children.Add(runBar);

            Content = root;

            _startBtn.Click += (s, e) => StartRun(false);
            _trialBtn.Click += (s, e) => StartRun(true);

            _startCandidate = (WF.Keys)_settings.StartKey;
            _stopCandidate = (WF.Keys)_settings.StopKey;
            UpdateKeyText();
            UpdateKeysUi();
            RefreshScenarios(_settings.SelectedIndex);

            _runner.Progress += (loops, step) => Dispatcher.BeginInvoke(new Action(() => { _loops = loops; _stepIndex = step; }));
            _runner.Finished += result => Dispatcher.BeginInvoke(new Action(() => FinishRun(result)));
            _progressTimer.Tick += (s, e) => UpdateProgress();
        }

        internal void InitializeServices()
        {
            if (_loadError != null)
            {
                _status.Text = "Không đọc được kịch bản đã lưu: " + _loadError;
            }
            else if (_loadWarning != null)
            {
                _status.Text = _loadWarning;
            }
            if (_startCandidate != WF.Keys.None && _stopCandidate != WF.Keys.None) ApplyHotkeys(false);
        }

        private Scenario Selected { get { return _scenarios.SelectedItem as Scenario; } }

        private static Style MakeStepItemStyle()
        {
            var style = new Style(typeof(ListBoxItem));
            style.Setters.Add(new Setter(PaddingProperty, new Thickness(0)));
            style.Setters.Add(new Setter(MarginProperty, new Thickness(0)));
            style.Setters.Add(new Setter(HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
            var tpl = new ControlTemplate(typeof(ListBoxItem));
            var border = new FrameworkElementFactory(typeof(Border));
            border.Name = "Bd";
            border.SetResourceReference(Border.BackgroundProperty, "Ui.Surface");
            border.SetResourceReference(Border.BorderBrushProperty, "Ui.Divider");
            border.SetValue(Border.BorderThicknessProperty, new Thickness(4, 0, 0, 1));
            var cp = new FrameworkElementFactory(typeof(ContentPresenter));
            border.AppendChild(cp);
            tpl.VisualTree = border;

            var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            hover.Setters.Add(new Setter(Border.BackgroundProperty, Ui.Dyn("Subtle"), "Bd"));
            var sel = new Trigger { Property = ListBoxItem.IsSelectedProperty, Value = true };
            sel.Setters.Add(new Setter(Border.BackgroundProperty, Ui.Dyn("BlueTint"), "Bd"));
            sel.Setters.Add(new Setter(Border.BorderBrushProperty, Ui.Dyn("Blue"), "Bd"));
            tpl.Triggers.Add(hover);
            tpl.Triggers.Add(sel);

            style.Setters.Add(new Setter(TemplateProperty, tpl));
            return style;
        }

        private static Grid MakeStepColumns()
        {
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(56) });  // STT
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(90) });  // X
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(90) });  // Y
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(100) }); // Button
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); // Action
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) }); // Delay
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(90) });  // Hold
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(82) });  // Actions
            return g;
        }

        private static Border BuildTableHeader()
        {
            var g = MakeStepColumns();
            string[] cols = { "STT", "TỌA ĐỘ X", "TỌA ĐỘ Y", "NÚT CHUỘT", "THAO TÁC", "CHỜ SAU (MS)", "GIỮ LÌ (MS)", "HÀNH ĐỘNG" };
            HorizontalAlignment[] aligns = {
                HorizontalAlignment.Center, HorizontalAlignment.Right, HorizontalAlignment.Right,
                HorizontalAlignment.Left, HorizontalAlignment.Left, HorizontalAlignment.Right,
                HorizontalAlignment.Right, HorizontalAlignment.Center
            };
            for (int i = 0; i < cols.Length; i++)
            {
                var tb = new TextBlock
                {
                    Text = cols[i],
                    FontSize = 10.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = Ui.Muted,
                    VerticalAlignment = VerticalAlignment.Center,
                    HorizontalAlignment = aligns[i],
                    Margin = new Thickness(8, 0, 8, 0)
                };
                Grid.SetColumn(tb, i);
                g.Children.Add(tb);
            }
            return new Border { Background = Ui.Subtle, BorderBrush = Ui.Divider, BorderThickness = new Thickness(0, 0, 0, 1), Child = g };
        }

        private Grid BuildStepRow(int index, ClickStep step)
        {
            var g = MakeStepColumns();
            g.Height = 40;

            var stt = new TextBlock
            {
                Text = (index + 1).ToString(CultureInfo.InvariantCulture),
                Foreground = Ui.Body,
                FontFamily = Ui.Mono,
                FontSize = 12,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(stt, 0);
            g.Children.Add(stt);

            var tx = new TextBlock { Text = step.X.ToString(CultureInfo.InvariantCulture), FontFamily = Ui.Mono, Foreground = Ui.Navy, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(8, 0, 8, 0) };
            var ty = new TextBlock { Text = step.Y.ToString(CultureInfo.InvariantCulture), FontFamily = Ui.Mono, Foreground = Ui.Navy, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(8, 0, 8, 0) };
            Grid.SetColumn(tx, 1); Grid.SetColumn(ty, 2);
            g.Children.Add(tx); g.Children.Add(ty);

            var btnStack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
            var mIcon = Ui.MakeMouseButtonIcon(step.Button == ClickButton.Right, 15);
            mIcon.Margin = new Thickness(0, 0, 6, 0);
            btnStack.Children.Add(mIcon);
            btnStack.Children.Add(new TextBlock { Text = step.Button == ClickButton.Left ? "Trái" : "Phải", Foreground = Ui.Body, VerticalAlignment = VerticalAlignment.Center });
            Grid.SetColumn(btnStack, 3);
            g.Children.Add(btnStack);

            string actText = step.Action == ClickAction.Single ? "Nhấp đơn" : step.Action == ClickAction.Double ? "Nhấp đúp" : "Giữ chuột";
            var actPill = Ui.MakePill(actText, Ui.BlueTint, null, Ui.Navy);
            actPill.HorizontalAlignment = HorizontalAlignment.Left;
            actPill.Margin = new Thickness(8, 0, 0, 0);
            Grid.SetColumn(actPill, 4);
            g.Children.Add(actPill);

            var delay = new TextBlock { Text = step.DelayMs.ToString(CultureInfo.InvariantCulture), FontFamily = Ui.Mono, FontWeight = FontWeights.Bold, Foreground = Ui.Text, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(8, 0, 8, 0) };
            var hold = new TextBlock { Text = step.Action == ClickAction.Hold ? step.HoldMs.ToString(CultureInfo.InvariantCulture) : "—", FontFamily = Ui.Mono, Foreground = Ui.Muted, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(8, 0, 8, 0) };
            Grid.SetColumn(delay, 5); Grid.SetColumn(hold, 6);
            g.Children.Add(delay); g.Children.Add(hold);

            var ops = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var editBtn = new Button { Style = (Style)Ui.Resources["GhostIconButton"], Content = Ui.Icon(Glyph.Edit, 12.5, Ui.Blue), ToolTip = "Sửa tọa độ" };
            var delBtn = new Button { Style = (Style)Ui.Resources["GhostIconButton"], Content = Ui.Icon(Glyph.Delete, 12.5, Ui.Red), ToolTip = "Xóa tọa độ", Margin = new Thickness(2, 0, 0, 0) };
            editBtn.Click += (s, e) => EditStep(index);
            delBtn.Click += (s, e) => DeleteStep(index);
            ops.Children.Add(editBtn);
            ops.Children.Add(delBtn);
            Grid.SetColumn(ops, 7);
            g.Children.Add(ops);

            return g;
        }

        private void SyncRepeatCards(int selectedIndex, bool animate)
        {
            animate = animate && Ui.Motion;
            for (int i = 0; i < _repeatCards.Length; i++)
                _repeatCards[i].SetSelected(i == selectedIndex, animate);

            double targetY = selectedIndex * 49.0; // 42px card height + 7px gap
            if (animate)
            {
                var slide = new DoubleAnimation(targetY, TimeSpan.FromMilliseconds(380))
                {
                    EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.28 }
                };
                _ringY.BeginAnimation(TranslateTransform.YProperty, slide);
            }
            else
            {
                _ringY.BeginAnimation(TranslateTransform.YProperty, null);
                _ringY.Y = targetY;
            }
        }

        private sealed class RepeatCard
        {
            internal readonly Border Root;
            private readonly Border _circle;
            private readonly Ellipse _dot;
            private readonly ScaleTransform _dotScale = new ScaleTransform(0, 0);
            private readonly ScaleTransform _pressScale = new ScaleTransform(1, 1);
            private readonly TextBlock _label;

            internal RepeatCard(string text, RadioButton radio, UIElement right)
            {
                _dot = new Ellipse
                {
                    Width = 8,
                    Height = 8,
                    Fill = Brushes.White,
                    RenderTransformOrigin = new Point(0.5, 0.5),
                    RenderTransform = _dotScale
                };
                _circle = new Border
                {
                    Width = 20,
                    Height = 20,
                    CornerRadius = new CornerRadius(10),
                    Background = new SolidColorBrush(Ui.Surface.Color),
                    BorderBrush = new SolidColorBrush(Ui.Strong.Color),
                    BorderThickness = new Thickness(1.75),
                    Margin = new Thickness(0, 0, 10, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = _dot
                };
                _label = new TextBlock
                {
                    Text = text,
                    FontSize = 12.5,
                    Foreground = Ui.Body,
                    VerticalAlignment = VerticalAlignment.Center
                };

                var left = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                left.Children.Add(_circle);
                left.Children.Add(_label);

                var dock = new DockPanel { VerticalAlignment = VerticalAlignment.Center };
                DockPanel.SetDock(right, Dock.Right);
                dock.Children.Add(right);
                // The circle and label are the radio button itself, so Tab and Space reach it.
                radio.Template = DayNightSwitch.PlainTemplate();
                radio.FocusVisualStyle = (Style)Ui.Resources["FocusRing"];
                radio.VerticalAlignment = VerticalAlignment.Center;
                radio.Content = left;
                System.Windows.Automation.AutomationProperties.SetName(radio, text);
                dock.Children.Add(radio);

                Root = new Border
                {
                    Height = 42,
                    Background = Ui.Surface,
                    BorderBrush = Ui.Border,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(10),
                    Padding = new Thickness(11, 0, 10, 0),
                    Cursor = Cursors.Hand,
                    RenderTransformOrigin = new Point(0.5, 0.5),
                    RenderTransform = _pressScale,
                    Child = dock
                };

                Func<object, bool> isInteractiveChild = src =>
                {
                    for (DependencyObject d = src as DependencyObject; d != null && d != Root; d = VisualTreeHelper.GetParent(d))
                        if (d is TextBox || d is ComboBox || d is FluentSpinner) return true;
                    return false;
                };

                Root.PreviewMouseLeftButtonDown += (s, e) =>
                {
                    if (!Ui.Motion || isInteractiveChild(e.OriginalSource)) return;
                    var shrink = new DoubleAnimation(0.982, TimeSpan.FromMilliseconds(90));
                    _pressScale.BeginAnimation(ScaleTransform.ScaleXProperty, shrink);
                    _pressScale.BeginAnimation(ScaleTransform.ScaleYProperty, shrink);
                };
                Action release = () =>
                {
                    var spring = new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(260))
                    {
                        EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.4 }
                    };
                    _pressScale.BeginAnimation(ScaleTransform.ScaleXProperty, spring);
                    _pressScale.BeginAnimation(ScaleTransform.ScaleYProperty, spring);
                };
                Root.PreviewMouseLeftButtonUp += (s, e) =>
                {
                    release();
                    if (!isInteractiveChild(e.OriginalSource)) radio.IsChecked = true;
                };
                Root.MouseLeave += (s, e) => release();
                Ui.ThemeChanged += () => SetSelected(_selected, false);
            }

            private bool _selected;

            internal void SetSelected(bool selected, bool animate)
            {
                _selected = selected;
                _label.Foreground = selected ? Ui.Blue : Ui.Body;
                _label.FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal;
                Root.Background = selected ? Ui.BlueSoft : Ui.Surface;

                Color targetFill = selected ? Ui.Blue.Color : Ui.Surface.Color;
                Color targetStroke = selected ? Ui.Blue.Color : Ui.Strong.Color;
                var bg = _circle.Background as SolidColorBrush;
                var bd = _circle.BorderBrush as SolidColorBrush;
                double targetDot = selected ? 1.0 : 0.0;

                if (animate && bg != null && bd != null)
                {
                    var colorDur = TimeSpan.FromMilliseconds(180);
                    bg.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(targetFill, colorDur));
                    bd.BeginAnimation(SolidColorBrush.ColorProperty, new ColorAnimation(targetStroke, colorDur));

                    var dotAnim = new DoubleAnimation(targetDot, TimeSpan.FromMilliseconds(selected ? 340 : 160))
                    {
                        BeginTime = selected ? TimeSpan.FromMilliseconds(55) : TimeSpan.Zero,
                        EasingFunction = selected
                            ? (IEasingFunction)new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.7 }
                            : new CubicEase { EasingMode = EasingMode.EaseOut }
                    };
                    _dotScale.BeginAnimation(ScaleTransform.ScaleXProperty, dotAnim);
                    _dotScale.BeginAnimation(ScaleTransform.ScaleYProperty, dotAnim);
                }
                else
                {
                    if (bg != null) { bg.BeginAnimation(SolidColorBrush.ColorProperty, null); bg.Color = targetFill; }
                    if (bd != null) { bd.BeginAnimation(SolidColorBrush.ColorProperty, null); bd.Color = targetStroke; }
                    _dotScale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
                    _dotScale.BeginAnimation(ScaleTransform.ScaleYProperty, null);
                    _dotScale.ScaleX = _dotScale.ScaleY = targetDot;
                }
            }
        }

        private TextBox MakeKeyBox(bool isStart)
        {
            var tb = new TextBox
            {
                IsReadOnly = true,
                BorderThickness = new Thickness(0),
                Background = Brushes.Transparent,
                FontFamily = Ui.Mono,
                FontWeight = FontWeights.Bold,
                FontSize = 12.5,
                Foreground = Ui.Text,
                VerticalContentAlignment = VerticalAlignment.Center,
                Cursor = Cursors.Hand
            };
            tb.PreviewKeyDown += (s, e) => CaptureKey(e, isStart);
            return tb;
        }

        internal static Border WrapKeyField(TextBox inner, string glyph, SolidColorBrush iconColor)
        {
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(30) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var ic = Ui.Icon(glyph, 11, iconColor);
            Grid.SetColumn(ic, 0);
            Grid.SetColumn(inner, 1);
            grid.Children.Add(ic);
            grid.Children.Add(inner);

            var box = new Border
            {
                Background = Ui.Surface,
                BorderBrush = Ui.Strong,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(7),
                Height = 36,
                Padding = new Thickness(2, 0, 8, 0),
                Cursor = Cursors.Hand,
                Child = grid
            };
            box.MouseLeftButtonDown += (s, e) => inner.Focus();
            inner.GotKeyboardFocus += (s, e) => { box.BorderBrush = Ui.Blue; box.BorderThickness = new Thickness(1.5); };
            inner.LostKeyboardFocus += (s, e) => { box.BorderBrush = Ui.Strong; box.BorderThickness = new Thickness(1); };
            return box;
        }

        private void OnHotkeyPressed(int id)
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (!_runActive && (_startKeyBox.IsKeyboardFocusWithin || _stopKeyBox.IsKeyboardFocusWithin))
                {
                    AssignKey(id == StartId ? _registeredStart : _registeredStop, _startKeyBox.IsKeyboardFocusWithin);
                }
                else
                {
                    if (id == StopId) StopRun();
                    if (id == StartId && !_modal && _picker == null) StartRun(false);
                }
            }));
        }

        private void CaptureKey(KeyEventArgs e, bool start)
        {
            Key key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (key == Key.Tab && Keyboard.Modifiers == ModifierKeys.None) return; // keep Tab for keyboard navigation
            e.Handled = true;
            if (key == Key.LeftCtrl || key == Key.RightCtrl || key == Key.LeftShift || key == Key.RightShift || key == Key.LeftAlt || key == Key.RightAlt) return;
            if (key == Key.Back || key == Key.Delete) { AssignKey(WF.Keys.None, start); return; }

            WF.Keys wfKey = (WF.Keys)KeyInterop.VirtualKeyFromKey(key);
            if ((Keyboard.Modifiers & ModifierKeys.Control) != 0) wfKey |= WF.Keys.Control;
            if ((Keyboard.Modifiers & ModifierKeys.Alt) != 0) wfKey |= WF.Keys.Alt;
            if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0) wfKey |= WF.Keys.Shift;
            AssignKey(wfKey, start);
        }

        private void AssignKey(WF.Keys keys, bool start)
        {
            if (start) _startCandidate = keys; else _stopCandidate = keys;
            UpdateKeyText();
            _keyStatus.Foreground = Ui.Muted;
            _keyStatus.Text = "Bấm Lưu phím tắt để áp dụng. Có thể dùng F6/F7 hoặc Ctrl + Alt + một chữ.";
        }

        private void UpdateKeyText()
        {
            _startKeyBox.Text = Hotkeys.Describe(_startCandidate);
            _stopKeyBox.Text = Hotkeys.Describe(_stopCandidate);
        }

        private void UpdateKeysUi()
        {
            if (_keysReady)
                Ui.UpdatePill(_keysPill, "Đã cài phím tắt", Ui.GreenSoft, Ui.GreenLine, Ui.Green);
            else
            {
                Ui.UpdatePill(_keysPill, "Bắt buộc cài cả hai phím", Ui.RedSoft, Ui.RedLine, Ui.Red);
                if (string.IsNullOrEmpty(_keyStatus.Text))
                    _keyStatus.Text = "Bấm vào từng ô và nhấn phím muốn dùng (ví dụ F6, F7), rồi bấm Lưu phím tắt.";
            }
        }

        private void ApplyHotkeys(bool save)
        {
            if (!Hotkeys.IsValid(_startCandidate) || !Hotkeys.IsValid(_stopCandidate) || _startCandidate == _stopCandidate)
            {
                _keyStatus.Foreground = Ui.Red;
                _keyStatus.Text = "Cần hai phím khác nhau: F1–F24, hoặc Ctrl/Alt kết hợp chữ/số. Ví dụ F6 và F7.";
                UpdateKeysUi();
                return;
            }
            IntPtr h = _hotkeyWindow.Handle;
            Hotkeys.UnregisterHotKey(h, StartId); Hotkeys.UnregisterHotKey(h, StopId);
            bool start = Hotkeys.Register(h, StartId, _startCandidate);
            bool stop = start && Hotkeys.Register(h, StopId, _stopCandidate);
            if (!stop)
            {
                Hotkeys.UnregisterHotKey(h, StartId); Hotkeys.UnregisterHotKey(h, StopId);
                _keysReady = _registeredStart != WF.Keys.None && Hotkeys.Register(h, StartId, _registeredStart) && Hotkeys.Register(h, StopId, _registeredStop);
                if (!_keysReady) { Hotkeys.UnregisterHotKey(h, StartId); Hotkeys.UnregisterHotKey(h, StopId); }
                _keyStatus.Foreground = Ui.Red;
                _keyStatus.Text = "Phím tắt đã được app khác sử dụng. Hãy chọn tổ hợp khác.";
                UpdateKeysUi();
                return;
            }
            _registeredStart = _startCandidate; _registeredStop = _stopCandidate; _keysReady = true;
            _keyStatus.Foreground = Ui.GreenBright;
            _keyStatus.Text = "● Đang hiệu lực: Bắt đầu [" + Hotkeys.Describe(_registeredStart) + "] • Dừng [" + Hotkeys.Describe(_registeredStop) + "]";
            UpdateKeysUi();
            if (save) { _settings.StartKey = (int)_registeredStart; _settings.StopKey = (int)_registeredStop; Save(); }
        }

        private bool Save()
        {
            if (_disposed) return true;
            _dirty = true;
            try { SettingsStore.Save(_settings); _loadError = null; _dirty = false; return true; }
            catch (Exception ex) { Ui.Alert(_owner, "Chưa lưu được thay đổi:\n" + ex.Message, "AutoClick", "error"); return false; }
        }

        internal bool SaveForClose(bool stop)
        {
            if (stop) StopRun();
            return (_loadError != null && !_dirty) || Save();
        }

        private void RefreshScenarios(int index)
        {
            _loading = true;
            _scenarios.Items.Clear();
            foreach (Scenario sc in _settings.Scenarios) _scenarios.Items.Add(sc);
            _scenarios.SelectedIndex = index >= 0 && index < _scenarios.Items.Count ? index : -1;
            _loading = false;
            SelectScenario();
        }

        private void SelectScenario()
        {
            if (_loading || _disposed) return;
            _loading = true;
            Scenario sc = Selected;
            _byCount.IsChecked = sc == null || sc.Mode == RepeatMode.Count;
            _byTime.IsChecked = sc != null && sc.Mode == RepeatMode.Duration;
            _untilStopped.IsChecked = sc != null && sc.Mode == RepeatMode.UntilStopped;
            _countBox.Value = sc == null ? 1 : sc.RepeatCount;
            DurationUnit unit = sc == null ? DurationUnit.Seconds : sc.TimeUnit;
            _durationUnit.SelectedIndex = unit == DurationUnit.Hours ? 2 : unit == DurationUnit.Minutes ? 1 : 0;
            _durationBox.Maximum = 86400 / (int)unit;
            _durationBox.Value = sc == null ? 60 : sc.DurationSeconds / (int)unit;
            _countBox.IsEnabled = sc != null && _byCount.IsChecked == true;
            _durationBox.IsEnabled = sc != null && _byTime.IsChecked == true;
            _durationUnit.IsEnabled = _durationBox.IsEnabled;
            _loading = false;
            RefreshSteps();
            if (_settings.SelectedIndex != _scenarios.SelectedIndex) { _settings.SelectedIndex = _scenarios.SelectedIndex; Save(); }
        }

        private void UpdateRepeat()
        {
            if (_loading || _disposed) return;
            _loading = true;
            DurationUnit unit = _durationUnit.SelectedIndex == 2 ? DurationUnit.Hours : _durationUnit.SelectedIndex == 1 ? DurationUnit.Minutes : DurationUnit.Seconds;
            _durationBox.Maximum = 86400 / (int)unit;
            _countBox.IsEnabled = Selected != null && _byCount.IsChecked == true;
            _durationBox.IsEnabled = Selected != null && _byTime.IsChecked == true;
            _durationUnit.IsEnabled = _durationBox.IsEnabled;
            _loading = false;
            if (Selected == null) return;
            Selected.Mode = _byCount.IsChecked == true ? RepeatMode.Count : _byTime.IsChecked == true ? RepeatMode.Duration : RepeatMode.UntilStopped;
            Selected.TimeUnit = unit;
            Selected.RepeatCount = _countBox.Value;
            Selected.DurationSeconds = _durationBox.Value * (int)unit;
            Save();
        }

        private void RefreshSteps()
        {
            int prev = _stepList.SelectedIndex;
            _stepList.Items.Clear();
            Scenario sc = Selected;
            Ui.UpdatePill(_countPill, (sc == null ? 0 : sc.Steps.Count) + " điểm đã ghi", Ui.Divider, Ui.Border, Ui.Body);

            if (sc == null)
            {
                Ui.UpdatePill(_readyPill, "Chưa chọn kịch bản", null, null, Ui.Muted);
                _summary.Text = "Chưa chọn kịch bản";
                if (!_runActive) _status.Text = "Chọn hoặc thêm kịch bản. Hiện có " + _settings.Scenarios.Count + " kịch bản đã lưu.";
                _emptyStepsText.Text = "Chưa có kịch bản. Bấm “Thêm” ở trên để tạo kịch bản đầu tiên.";
                _emptyStepsText.Visibility = Visibility.Visible;
                return;
            }

            Ui.UpdatePill(_readyPill, "Sẵn sàng ghi nhận tọa độ", null, null, Ui.GreenBright);
            _summary.Text = "Kịch bản: " + sc.Name;
            long cycle = 0;
            foreach (ClickStep step in sc.Steps) cycle += step.DelayMs + (step.Action == ClickAction.Hold ? step.HoldMs : 0);
            if (!_runActive)
                _status.Text = sc.Steps.Count + " tọa độ thực thi  •  Thời lượng dự kiến: ~" + (cycle / 1000.0).ToString("0.##", CultureInfo.InvariantCulture) + "s / chu kỳ";

            if (sc.Steps.Count == 0)
            {
                _emptyStepsText.Text = "Chưa có tọa độ nào. Bấm “Thêm tọa độ” bên dưới để ghi nhận điểm nhấp chuột.";
                _emptyStepsText.Visibility = Visibility.Visible;
            }
            else
            {
                _emptyStepsText.Visibility = Visibility.Collapsed;
                for (int i = 0; i < sc.Steps.Count; i++) _stepList.Items.Add(BuildStepRow(i, sc.Steps[i]));
                if (prev >= 0 && prev < _stepList.Items.Count) _stepList.SelectedIndex = prev;
            }
        }

        private string AskName(string title, string initial)
        {
            var dlg = Ui.CreateDialogWindow(_owner, title, 390);
            var stack = new StackPanel { Margin = new Thickness(16) };
            var tb = new TextBox { Style = (Style)Ui.Resources["FluentTextBox"], Text = initial, MaxLength = 80, Height = 34 };
            tb.SelectAll();
            stack.Children.Add(tb);
            var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
            var cancel = Ui.MakeButton("Hủy", null, "SecondaryButton", 34, 82); cancel.IsCancel = true; cancel.Margin = new Thickness(0, 0, 8, 0);
            var ok = Ui.MakeButton("Lưu", null, "PrimaryButton", 34, 82); ok.IsDefault = true;
            ok.Click += (s, e) => { dlg.DialogResult = true; };
            btns.Children.Add(cancel); btns.Children.Add(ok);
            stack.Children.Add(btns);
            dlg.Content = stack;
            dlg.Loaded += (s, e) => tb.Focus();

            _modal = true;
            try { return dlg.ShowDialog() == true ? tb.Text.Trim() : null; }
            finally { _modal = false; }
        }

        private bool ValidName(string name, Scenario current)
        {
            if (string.IsNullOrWhiteSpace(name)) { Ui.Alert(_owner, "Hãy nhập tên kịch bản.", "AutoClick", "warning"); return false; }
            foreach (Scenario item in _settings.Scenarios)
                if (item != current && item.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) { Ui.Alert(_owner, "Tên kịch bản này đã có.", "AutoClick", "warning"); return false; }
            return true;
        }

        private void CreateScenario()
        {
            string name = AskName("Thêm kịch bản", "");
            if (name == null || !ValidName(name, null)) return;
            _settings.Scenarios.Add(new Scenario { Name = name });
            _settings.SelectedIndex = _settings.Scenarios.Count - 1;
            Save(); RefreshScenarios(_settings.SelectedIndex);
        }

        private void RenameScenario()
        {
            if (Selected == null) { Ui.Alert(_owner, "Hãy chọn kịch bản trước.", "AutoClick", "warning"); return; }
            string name = AskName("Đổi tên kịch bản", Selected.Name);
            if (name == null || !ValidName(name, Selected)) return;
            Selected.Name = name; Save(); RefreshScenarios(_scenarios.SelectedIndex);
        }

        private void DuplicateScenario()
        {
            Scenario current = Selected;
            if (current == null) { Ui.Alert(_owner, "Hãy chọn kịch bản trước.", "AutoClick", "warning"); return; }
            if (_settings.Scenarios.Count >= 1000) { Ui.Alert(_owner, "Đã đạt giới hạn 1000 kịch bản.", "AutoClick", "warning"); return; }
            Scenario copy = current.Copy();
            for (int n = 2; ; n++)
            {
                string suffix = " (" + n + ")";
                string name = (current.Name.Length + suffix.Length > 80 ? current.Name.Substring(0, 80 - suffix.Length) : current.Name) + suffix;
                if (!_settings.Scenarios.Exists(x => x.Name.Equals(name, StringComparison.OrdinalIgnoreCase))) { copy.Name = name; break; }
            }
            int idx = _scenarios.SelectedIndex + 1;
            _settings.Scenarios.Insert(idx, copy);
            _settings.SelectedIndex = idx;
            Save(); RefreshScenarios(idx);
        }

        private void DeleteScenario()
        {
            if (Selected == null) return;
            _modal = true;
            try
            {
                if (!Ui.ConfirmDelete(_owner, "Xóa kịch bản này?", "Kịch bản “" + Selected.Name + "” và toàn bộ tọa độ sẽ bị xóa. Thao tác này không thể hoàn tác.")) return;
                int idx = _scenarios.SelectedIndex;
                _settings.Scenarios.RemoveAt(idx);
                _settings.SelectedIndex = _settings.Scenarios.Count == 0 ? -1 : Math.Min(idx, _settings.Scenarios.Count - 1);
                Save(); RefreshScenarios(_settings.SelectedIndex);
            }
            finally { _modal = false; }
        }

        private void ClearSteps()
        {
            if (Selected == null || Selected.Steps.Count == 0) return;
            _modal = true;
            try
            {
                if (!Ui.ConfirmDelete(_owner, "Xóa toàn bộ tọa độ?", "Toàn bộ " + Selected.Steps.Count + " tọa độ của kịch bản “" + Selected.Name + "” sẽ bị xóa. Thao tác này không thể hoàn tác.")) return;
                Selected.Steps.Clear(); Save(); RefreshSteps();
            }
            finally { _modal = false; }
        }

        private void MoveStep(int offset)
        {
            if (Selected == null || _stepList.SelectedIndex < 0) return;
            int from = _stepList.SelectedIndex, to = from + offset;
            if (to < 0 || to >= Selected.Steps.Count) return;
            ClickStep step = Selected.Steps[from];
            Selected.Steps.RemoveAt(from); Selected.Steps.Insert(to, step);
            Save(); RefreshSteps(); _stepList.SelectedIndex = to;
        }

        private void DeleteStep(int index)
        {
            if (Selected == null || index < 0 || index >= Selected.Steps.Count) return;
            _modal = true;
            try
            {
                if (!Ui.ConfirmDelete(_owner, "Xóa tọa độ số " + (index + 1) + "?", "Tọa độ này sẽ bị xóa khỏi danh sách thực thi. Thao tác này không thể hoàn tác.")) return;
                Selected.Steps.RemoveAt(index);
                Save(); RefreshSteps();
                if (Selected.Steps.Count > 0) _stepList.SelectedIndex = Math.Min(index, Selected.Steps.Count - 1);
            }
            finally { _modal = false; }
        }

        private void PickPoint()
        {
            if (Selected == null) { Ui.Alert(_owner, "Hãy chọn hoặc thêm kịch bản trước.", "AutoClick", "warning"); return; }
            if (HideRequested != null) HideRequested();
            System.Drawing.Point? picked = null;
            try
            {
                _picker = new CoordinatePickerWindow();
                if (_picker.ShowDialog() == true) picked = _picker.SelectedPoint;
            }
            finally
            {
                _picker = null;
                if (!_disposed && ShowRequested != null) ShowRequested();
            }
            if (!picked.HasValue) return;
            ClickStep edited = ShowStepDialog(new ClickStep { X = picked.Value.X, Y = picked.Value.Y });
            if (edited != null) { Selected.Steps.Add(edited); Save(); RefreshSteps(); _stepList.SelectedIndex = Selected.Steps.Count - 1; }
        }

        private void EditStep(int index)
        {
            if (Selected == null || index < 0 || index >= Selected.Steps.Count) return;
            ClickStep edited = ShowStepDialog(Selected.Steps[index]);
            if (edited != null) { Selected.Steps[index] = edited; Save(); RefreshSteps(); _stepList.SelectedIndex = index; }
        }

        private ClickStep ShowStepDialog(ClickStep source)
        {
            var dlg = Ui.CreateDialogWindow(_owner, "Thông số tọa độ nhấp chuột", 390);

            var grid = new Grid { Margin = new Thickness(18, 16, 18, 16) };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(132) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            for (int i = 0; i < 6; i++) grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(40) });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var xBox = new TextBox { Style = (Style)Ui.Resources["FluentTextBox"], Height = 32, Text = source.X.ToString(CultureInfo.InvariantCulture), FontFamily = Ui.Mono };
            var yBox = new TextBox { Style = (Style)Ui.Resources["FluentTextBox"], Height = 32, Text = source.Y.ToString(CultureInfo.InvariantCulture), FontFamily = Ui.Mono };
            var btnCombo = new ComboBox { Style = (Style)Ui.Resources["FluentComboBox"], Height = 32 };
            btnCombo.Items.Add("Chuột trái"); btnCombo.Items.Add("Chuột phải");
            btnCombo.SelectedIndex = source.Button == ClickButton.Right ? 1 : 0;

            var actCombo = new ComboBox { Style = (Style)Ui.Resources["FluentComboBox"], Height = 32 };
            actCombo.Items.Add("Nhấp đơn"); actCombo.Items.Add("Nhấp đúp"); actCombo.Items.Add("Giữ chuột");
            actCombo.SelectedIndex = (int)source.Action;

            var delayBox = new TextBox { Style = (Style)Ui.Resources["FluentTextBox"], Height = 32, Text = source.DelayMs.ToString(CultureInfo.InvariantCulture), FontFamily = Ui.Mono };
            var holdBox = new TextBox { Style = (Style)Ui.Resources["FluentTextBox"], Height = 32, Text = source.HoldMs.ToString(CultureInfo.InvariantCulture), FontFamily = Ui.Mono, IsEnabled = source.Action == ClickAction.Hold };
            actCombo.SelectionChanged += (s, e) => holdBox.IsEnabled = actCombo.SelectedIndex == 2;

            Action<int, string, UIElement> addRow = (r, label, ctrl) =>
            {
                var lbl = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Foreground = Ui.Body, FontSize = 12.5 };
                Grid.SetRow(lbl, r); Grid.SetColumn(lbl, 0);
                Grid.SetRow(ctrl, r); Grid.SetColumn(ctrl, 1);
                grid.Children.Add(lbl); grid.Children.Add(ctrl);
            };
            addRow(0, "Tọa độ X:", xBox);
            addRow(1, "Tọa độ Y:", yBox);
            addRow(2, "Nút chuột:", btnCombo);
            addRow(3, "Thao tác:", actCombo);
            addRow(4, "Chờ sau (ms):", delayBox);
            addRow(5, "Thời gian giữ (ms):", holdBox);

            var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
            var cancel = Ui.MakeButton("Hủy", null, "SecondaryButton", 34, 86); cancel.IsCancel = true; cancel.Margin = new Thickness(0, 0, 8, 0);
            var ok = Ui.MakeButton("Lưu", null, "PrimaryButton", 34, 86); ok.IsDefault = true;
            ClickStep result = null;
            ok.Click += (s, e) =>
            {
                int x, y, delay, hold;
                if (!int.TryParse(xBox.Text.Trim(), out x) || !int.TryParse(yBox.Text.Trim(), out y) ||
                    !int.TryParse(delayBox.Text.Trim(), out delay) || !int.TryParse(holdBox.Text.Trim(), out hold))
                {
                    Ui.Alert(dlg, "Vui lòng nhập số nguyên hợp lệ.", "AutoClick", "warning");
                    return;
                }
                var candidate = new ClickStep
                {
                    X = x, Y = y,
                    Button = btnCombo.SelectedIndex == 1 ? ClickButton.Right : ClickButton.Left,
                    Action = (ClickAction)actCombo.SelectedIndex,
                    DelayMs = Math.Max(0, Math.Min(3600000, delay)),
                    HoldMs = Math.Max(10, Math.Min(3600000, hold))
                };
                try { candidate.Validate(); result = candidate; dlg.DialogResult = true; }
                catch (Exception ex) { Ui.Alert(dlg, ex.Message, "AutoClick", "warning"); }
            };
            btns.Children.Add(cancel); btns.Children.Add(ok);
            Grid.SetRow(btns, 6); Grid.SetColumnSpan(btns, 2);
            grid.Children.Add(btns);
            dlg.Content = grid;

            _modal = true;
            try { return dlg.ShowDialog() == true ? result : null; }
            finally { _modal = false; }
        }

        private void StartRun(bool once)
        {
            if (_runActive || _modal || _picker != null) return;
            if (!_keysReady) { if (ShowRequested != null) ShowRequested(); Ui.Alert(_owner, "Hãy cài và lưu đủ phím Bắt đầu và Dừng ngay trước khi chạy.", "AutoClick", "warning"); return; }
            Scenario sc = Selected;
            if (sc == null) { if (ShowRequested != null) ShowRequested(); Ui.Alert(_owner, "Hãy chọn một kịch bản trước khi chạy.", "AutoClick", "warning"); return; }
            foreach (ClickStep step in sc.Steps)
                if (!WindowsMouse.IsOnScreen(new System.Drawing.Point(step.X, step.Y)))
                {
                    if (ShowRequested != null) ShowRequested();
                    Ui.Alert(_owner, "Có tọa độ nằm ngoài màn hình hiện tại. Hãy sửa tọa độ trước khi chạy.", "AutoClick", "warning");
                    return;
                }
            try
            {
                Scenario run = sc.Copy();
                if (once) { run.Mode = RepeatMode.Count; run.RepeatCount = 1; }
                _runningScenario = run; _loops = 0; _stepIndex = 0;
                _restoreAfterRun = _owner.IsVisible;
                _runner.Start(run);
                _runActive = true; _editorGrid.IsEnabled = false; _startBtn.IsEnabled = false; _trialBtn.IsEnabled = false;
                _progressTimer.Start();
                if (RunningChanged != null) RunningChanged(true);
                if (HideRequested != null) HideRequested();
            }
            catch (Exception ex)
            {
                if (ShowRequested != null) ShowRequested();
                Ui.Alert(_owner, ex.Message, "Không thể chạy", "warning");
            }
        }

        internal void StopRun()
        {
            if (_picker != null) _picker.Cancel();
            try { _runner.Stop(); }
            catch (Exception ex) { if (ShowRequested != null) ShowRequested(); Ui.Alert(_owner, "Chưa nhả được chuột: " + ex.Message, "AutoClick", "error"); }
            if (_runActive) _status.Text = "Đang dừng và nhả nút chuột…";
        }

        private void UpdateProgress()
        {
            if (!_runActive || _runningScenario == null) return;
            if (_runner.WaitingForRelease) { _status.Text = "Thả Ctrl/Alt/Shift và các nút chuột để kịch bản bắt đầu. Phím Dừng ngay vẫn hoạt động."; return; }
            string limit = _runningScenario.Mode == RepeatMode.Count ? "lượt " + (_loops + 1) + "/" + _runningScenario.RepeatCount
                : _runningScenario.Mode == RepeatMode.Duration ? "còn " + Math.Max(0, _runningScenario.DurationSeconds - (int)_runner.Elapsed.TotalSeconds) + " giây"
                : "đã xong " + _loops + " lượt · chạy đến khi dừng";
            _status.Text = _runningScenario.Name + " · điểm " + (_stepIndex + 1) + "/" + _runningScenario.Steps.Count + " · " + limit;
        }

        private void FinishRun(RunResult result)
        {
            _progressTimer.Stop(); _runActive = false;
            _editorGrid.IsEnabled = true; _startBtn.IsEnabled = true; _trialBtn.IsEnabled = true;
            if (RunningChanged != null) RunningChanged(false);
            _status.Text = result.Error != null ? "Đã dừng do lỗi: " + result.Error
                : (result.Stopped ? "Đã dừng ngay" : result.TimeLimit ? "Đã hết thời gian" : "Đã chạy xong") + " · " + result.Loops + " lượt hoàn tất.";
            if (_restoreAfterRun || result.Error != null) if (ShowRequested != null) ShowRequested();
            if (result.Error != null) Ui.Alert(_owner, result.Error, "AutoClick", "warning");
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _progressTimer.Stop();
            Hotkeys.UnregisterHotKey(_hotkeyWindow.Handle, StartId);
            Hotkeys.UnregisterHotKey(_hotkeyWindow.Handle, StopId);
            _hotkeyWindow.DestroyHandle();
            _runner.Dispose();
        }

        private sealed class HotkeyMessageWindow : WF.NativeWindow
        {
            private readonly Action<int> _onHotkey;
            internal HotkeyMessageWindow(Action<int> onHotkey)
            {
                _onHotkey = onHotkey;
                CreateHandle(new WF.CreateParams());
            }
            protected override void WndProc(ref WF.Message m)
            {
                if (m.Msg == 0x0312) _onHotkey(m.WParam.ToInt32());
                base.WndProc(ref m);
            }
        }

        private sealed class CoordinatePickerWindow : Window
        {
            [StructLayout(LayoutKind.Sequential)]
            private struct NativePoint { public int X, Y; }
            [DllImport("user32.dll")]
            private static extern bool GetCursorPos(out NativePoint pt);

            internal System.Drawing.Point SelectedPoint { get; private set; }

            internal CoordinatePickerWindow()
            {
                WindowStyle = WindowStyle.None;
                AllowsTransparency = true;
                Background = new SolidColorBrush(Color.FromArgb(56, 15, 23, 42));
                Topmost = true;
                ShowInTaskbar = false;
                Cursor = Cursors.Cross;
                Left = SystemParameters.VirtualScreenLeft;
                Top = SystemParameters.VirtualScreenTop;
                Width = SystemParameters.VirtualScreenWidth;
                Height = SystemParameters.VirtualScreenHeight;

                var banner = new Border
                {
                    Background = new SolidColorBrush(Color.FromArgb(225, 15, 23, 42)),
                    CornerRadius = new CornerRadius(10),
                    Padding = new Thickness(18, 10, 18, 10),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Top,
                    Margin = new Thickness(0, 28, 0, 0),
                    Child = new TextBlock
                    {
                        Text = "Nhấp chuột trái vào vị trí cần chọn  •  Bấm Esc để hủy",
                        Foreground = Brushes.White,
                        FontFamily = Ui.Sans,
                        FontWeight = FontWeights.SemiBold,
                        FontSize = 13
                    }
                };
                Content = banner;

                MouseLeftButtonUp += (s, e) =>
                {
                    NativePoint pt;
                    GetCursorPos(out pt);
                    SelectedPoint = new System.Drawing.Point(pt.X, pt.Y);
                    DialogResult = true;
                };
                KeyDown += (s, e) => { if (e.Key == Key.Escape) DialogResult = false; };
            }

            internal void Cancel()
            {
                try { DialogResult = false; } catch { Close(); }
            }
        }
    }
}

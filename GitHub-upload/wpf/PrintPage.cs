using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using ComTypes = System.Runtime.InteropServices.ComTypes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace VietDang.VTool.Wpf
{
    internal sealed class PrintPage : UserControl, IDisposable
    {
        private const int NotCounted = -1, CountFailed = -2;
        private const int SortName = 1, SortSheets = 2, SortPages = 3, SortStatus = 4; // = header column

        private sealed class Row
        {
            internal readonly string Path, Relative;
            internal readonly CheckBox Check = new CheckBox { IsChecked = true, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, Cursor = Cursors.Hand };
            internal readonly TextBlock SheetsText = NumberCell(), PagesText = NumberCell();
            internal readonly TextBlock NameText = new TextBlock { FontWeight = FontWeights.SemiBold, FontSize = 12, Foreground = Ui.Text, TextTrimming = TextTrimming.CharacterEllipsis };
            internal readonly TextBlock FolderText = new TextBlock { FontSize = 10.5, Foreground = Ui.Muted, TextTrimming = TextTrimming.CharacterEllipsis };
            internal readonly TextBlock Status = new TextBlock { Text = "Chờ in", FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = Ui.Muted, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 4, 10, 4) };
            internal Grid View;
            internal int Pages = NotCounted, Sheets = NotCounted;
            internal int Rank = 3; // status order: 0 error, 1 skipped, 2 busy, 3 waiting, 4 printed
            internal bool Unreadable; // the error is from reading the page count, not from printing
            internal Row(string path, string relative) { Path = path; Relative = relative; }
            internal bool Selected { get { return Check.IsChecked == true; } }
        }

        private static TextBlock NumberCell()
        {
            return new TextBlock { Text = "…", FontFamily = Ui.Mono, FontSize = 11.5, Foreground = Ui.Body, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(4, 0, 12, 0) };
        }

        // Shown with a picture in the drop-down, like Excel's print screen.
        private sealed class CollateOption
        {
            public string Title { get; set; }
            public string Sample { get; set; }
            public Geometry Icon { get; set; }
        }

        private const string CollateTemplate = @"
<DataTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'>
  <StackPanel Orientation='Horizontal'>
    <Path Data='{Binding Icon}' Width='22' Height='18' StrokeThickness='1.1' Margin='0,0,10,0' VerticalAlignment='Center'
          Stroke='{Binding Path=(TextElement.Foreground), RelativeSource={RelativeSource Self}}'/>
    <StackPanel VerticalAlignment='Center'>
      <TextBlock Text='{Binding Title}' FontWeight='SemiBold'/>
      <TextBlock Text='{Binding Sample}' FontSize='11' Opacity='0.7'/>
    </StackPanel>
  </StackPanel>
</DataTemplate>";

        private readonly Window _owner;
        // Read-only box rather than a label so the path can be selected and copied.
        private readonly TextBox _folderText = new TextBox { FontSize = 12, VerticalAlignment = VerticalAlignment.Center, IsReadOnly = true, BorderThickness = new Thickness(0), Background = Brushes.Transparent, Padding = new Thickness(0) };
        private readonly Button _chooseFilesBtn, _chooseBtn, _reloadBtn, _clearFolderBtn, _printersBtn, _printBtn, _stopBtn, _retryBtn, _rereadBtn, _resumeBtn;
        private readonly FrameworkElement _folderSpinner = MakeSpinner(), _printerSpinner = MakeSpinner();
        private readonly FrameworkElement _drop; // the highlight over the whole page while files are dragged over it
        private readonly TextBox _searchBox;
        private bool _dragging;
        private int _dragTick; // counts drag events, so a leave can tell whether the drag came back
        private IDataObject _dragData; // the drag _dragPaths was read from: checking paths on every mouse move is slow on network drives
        private List<string> _dragPaths;
        private readonly FluentToggle _sheetPerPaper = new FluentToggle { Content = "Sheet mới luôn bắt đầu tờ mới", VerticalAlignment = VerticalAlignment.Center, ToolTip = "Chỉ dùng khi in 2 mặt: Excel in từng sheet riêng, nên sheet sau không bị in vào mặt sau của sheet trước." };
        private readonly TextBox _sheetsBox = new TextBox { BorderThickness = new Thickness(0), Background = Brushes.Transparent, FontSize = 12.5, VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(4, 0, 0, 0) };
        private readonly Border _sheetsFrame, _pagesFrame;
        private HashSet<int> _onlySheets; // parsed _sheetsBox; null = every sheet
        private string _sheetsApplied = ""; // the text _onlySheets came from
        private readonly TextBox _pagesBox = new TextBox { BorderThickness = new Thickness(0), Background = Brushes.Transparent, FontSize = 12.5, VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(4, 0, 0, 0) };
        private HashSet<int> _onlyPages; // parsed _pagesBox; null = every page
        private string _pagesApplied = "";
        private readonly ComboBox _printerBox =new ComboBox { Style = (Style)Ui.Resources["FluentComboBox"], Width = 260 };
        private readonly ComboBox _sidesBox = new ComboBox { Style = (Style)Ui.Resources["FluentComboBox"], Width = 210 };
        private readonly ComboBox _paperBox = new ComboBox { Style = (Style)Ui.Resources["FluentComboBox"], Width = 170, ToolTip = "Excel và Word được dàn lại theo khổ này (chỉ khi in, file không bị sửa). PDF được thu phóng vừa khổ." };
        private readonly ComboBox _trayBox = new ComboBox { Style = (Style)Ui.Resources["FluentComboBox"], Width = 190, ToolTip = "Khay lấy giấy, theo danh sách driver của máy in đang chọn" };
        private const string TrayDefault = "Theo cài đặt máy in";
        private readonly ComboBox _collateBox = new ComboBox { Style = (Style)Ui.Resources["FluentComboBox"], Width = 196, Height = 44 };
        private readonly TextBlock _printerNote = new TextBlock { FontSize = 11, Foreground = Ui.Muted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
        private readonly FluentSpinner _copies = new FluentSpinner(66, 32) { Minimum = 1, Maximum = 99 };
        private readonly CheckBox _selectAll = new CheckBox { IsChecked = true, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, Cursor = Cursors.Hand, ToolTip = "Chọn / bỏ chọn tất cả" };
        private readonly ListBox _list = new ListBox { BorderThickness = new Thickness(0), Background = Ui.Surface, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        private readonly ColumnDefinition _nameColumn = new ColumnDefinition { Width = new GridLength(Math.Max(160, AppSetting.Get("PrintNameWidth", 360))) };
        private readonly TextBlock[] _headerTitles = new TextBlock[5];
        private readonly System.Windows.Shapes.Path[] _sortUp = new System.Windows.Shapes.Path[5], _sortDown = new System.Windows.Shapes.Path[5];
        private readonly string[] _headerNames = { null, "TÊN FILE", "SỐ SHEET", "SỐ TRANG", "TÌNH TRẠNG" };
        private const double SheetsWidth = 90, PagesWidth = 100;
        private readonly TextBlock _summary = new TextBlock { FontSize = 11.5, Foreground = Ui.Muted, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        private readonly TextBlock _progressText = new TextBlock { Text = "Tiến trình", FontWeight = FontWeights.SemiBold, FontSize = 13, Foreground = Ui.Text };
        private readonly TextBlock _currentText = new TextBlock { FontSize = 11.5, Foreground = Ui.Muted, TextTrimming = TextTrimming.CharacterEllipsis };
        private readonly ProgressBar _progress = new ProgressBar { Height = 7, Minimum = 0, Maximum = 1, Foreground = Ui.Blue, Background = Ui.Divider, BorderThickness = new Thickness(0), Margin = new Thickness(0, 6, 0, 5) };

        private readonly List<Row> _rows = new List<Row>();
        private static readonly Dictionary<string, ImageSource> Icons = new Dictionary<string, ImageSource>();
        // Chosen or dropped folders (every file inside) and single files; only while V-TOOL runs, a fresh start has none.
        private List<string> _sources = new List<string>();
        private Thread _worker;
        private readonly Button _cancelAllBtn;
        private readonly System.Windows.Threading.DispatcherTimer _queueTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
        private bool _queueChecking, _cancelling;
        private CancellationTokenSource _cancel;
        private bool _printing, _counting, _syncing, _folderLoaded, _sortDescending;
        private int _sortColumn; // 0 = folder order
        private int _folderLoad; // newest folder read; older results are dropped
        private List<Row> _lastRun; // the files of the last full print, for "Tiếp tục in"
        private bool _resumable;    // that print was stopped or cancelled part way
        private const string NotPrinted = "Không in (đã bỏ chọn)";
        private const string NoChosenPage = "Bỏ qua: file không có trang đã chọn";

        internal event Action Finished;
        internal bool Busy { get { return _printing; } }

        internal PrintPage(Window owner)
        {
            _owner = owner;
            // Undo a 1-sided/2-sided change left behind if V-TOOL was closed mid-print.
            ThreadPool.QueueUserWorkItem(_ => DuplexOverride.RestoreLeftover());

            _chooseFilesBtn = Ui.MakeButton("Chọn file", Glyph.OpenFile, "SecondaryButton", 32); _chooseFilesBtn.ToolTip = "Chọn một hoặc nhiều file (giữ Ctrl hoặc Shift để chọn nhiều)";
            _chooseBtn = Ui.MakeButton("Chọn thư mục", Glyph.Folder, "SecondaryButton", 32); _chooseBtn.ToolTip = "Chọn một hoặc nhiều thư mục: in mọi file trong đó và các thư mục con";
            _reloadBtn = Ui.MakeButton("", Glyph.Sync, "SecondaryButton", 32); _reloadBtn.ToolTip = "Đọc lại danh sách file";
            _printersBtn = Ui.MakeButton("", Glyph.Sync, "SecondaryButton", 32); _printersBtn.ToolTip = "Tải lại danh sách máy in";
            _clearFolderBtn = new Button { Style = (Style)Ui.Resources["GhostIconButton"], Content = Ui.Icon(Glyph.Close, 10, Ui.Muted), Width = 24, Height = 24, ToolTip = "Bỏ chọn tất cả" };
            _printBtn = Ui.MakeButton("In", Glyph.Print, "SuccessButton", 36, 110);
            _stopBtn = Ui.MakeButton("Dừng", Glyph.Stop, "DangerButton", 36, 90);
            _retryBtn = Ui.MakeButton("In lại file lỗi", Glyph.Sync, "DangerButton", 36);
            _rereadBtn = Ui.MakeButton("Đọc lại file lỗi", Glyph.Sync, "DangerButton", 36);
            _rereadBtn.ToolTip = "Đọc lại số trang của các file chưa đọc được";
            _resumeBtn = Ui.MakeButton("Tiếp tục in", Glyph.Play, "PrimaryButton", 36);
            _stopBtn.IsEnabled = false;
            _retryBtn.Visibility = _rereadBtn.Visibility = _resumeBtn.Visibility = Visibility.Collapsed;

            // Transparent, not null: empty spots must still take a dropped folder.
            var root = new Grid { Margin = new Thickness(12, 12, 14, 12), Background = Brushes.Transparent };
            for (int i = 0; i < 5; i++) root.RowDefinitions.Add(new RowDefinition { Height = i == 3 ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });

            var queueBtn = Ui.MakeButton("Hàng đợi in", Glyph.List, "SecondaryButton", 32);
            queueBtn.ToolTip = "Mở hàng đợi in của Windows cho máy in đang chọn";
            _cancelAllBtn = Ui.MakeButton("Hủy tất cả lệnh in", Glyph.Close, "DangerButton", 32);
            _cancelAllBtn.ToolTip = "Xóa mọi lệnh đang chờ trong hàng đợi của máy in đang chọn";
            _cancelAllBtn.Margin = new Thickness(0, 0, 6, 0);
            _cancelAllBtn.IsEnabled = false; // lit by _queueTimer once the queue has a job
            var queueActions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var printerSettingsBtn = Ui.MakeButton("Cài đặt máy in", Glyph.Settings, "SecondaryButton", 32);
            printerSettingsBtn.ToolTip = "Mở cài đặt in (khay giấy, khổ giấy, 2 mặt…) của máy in đang chọn";
            printerSettingsBtn.Margin = new Thickness(0, 0, 6, 0);
            queueActions.Children.Add(_cancelAllBtn);
            queueActions.Children.Add(printerSettingsBtn);
            queueActions.Children.Add(queueBtn);
            queueBtn.Click += (s, e) => OpenQueue("/o");
            printerSettingsBtn.Click += (s, e) =>
            {
                // The 1-/2-sided override is put back after printing and would undo a change made now.
                if (_printing) Ui.Alert(_owner, "Đang in, hãy đợi in xong rồi mới đổi cài đặt máy in.", "Cài đặt máy in", "warning");
                else OpenQueue("/e");
            };
            _cancelAllBtn.Click += (s, e) => CancelQueue();
            _queueTimer.Tick += (s, e) => CheckQueue();
            _queueTimer.Start();
            var header = Ui.MakePageHeader(Glyph.Print, "In hàng loạt", "In nhiều file Excel (tất cả hoặc chỉ vài sheet), Word và PDF cùng lúc", queueActions);
            Grid.SetRow(header, 0);
            root.Children.Add(header);

            // Folder row
            var folderRow = new Grid();
            folderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            folderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            folderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            folderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            folderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var folderLabel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 10, 0) };
            var folderIcon = Ui.Icon(Glyph.Folder, 13, Ui.Blue); folderIcon.Margin = new Thickness(0, 0, 6, 0);
            folderLabel.Children.Add(folderIcon);
            folderLabel.Children.Add(new TextBlock { Text = "File cần in", FontSize = 12, Foreground = Ui.Body, VerticalAlignment = VerticalAlignment.Center });
            var folderField = new DockPanel();
            DockPanel.SetDock(_clearFolderBtn, Dock.Right);
            DockPanel.SetDock(_folderSpinner, Dock.Right);
            _folderSpinner.Margin = new Thickness(6, 0, 6, 0);
            folderField.Children.Add(_clearFolderBtn);
            folderField.Children.Add(_folderSpinner);
            folderField.Children.Add(_folderText);
            var folderBox = new Border { Background = Ui.Subtle, BorderBrush = Ui.Divider, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(7), Height = 32, Padding = new Thickness(10, 0, 4, 0), Child = folderField };
            _chooseFilesBtn.Margin = new Thickness(8, 0, 0, 0);
            _chooseBtn.Margin = _reloadBtn.Margin = new Thickness(6, 0, 0, 0);
            Grid.SetColumn(folderLabel, 0); Grid.SetColumn(folderBox, 1); Grid.SetColumn(_chooseFilesBtn, 2); Grid.SetColumn(_chooseBtn, 3); Grid.SetColumn(_reloadBtn, 4);
            folderRow.Children.Add(folderLabel); folderRow.Children.Add(folderBox); folderRow.Children.Add(_chooseFilesBtn); folderRow.Children.Add(_chooseBtn); folderRow.Children.Add(_reloadBtn);
            var folderCard = Ui.MakeCard(folderRow, new Thickness(12, 10, 12, 10), new Thickness(0, 0, 0, 10));
            Grid.SetRow(folderCard, 1);
            root.Children.Add(folderCard);

            // Print settings
            foreach (string side in new[] { "Theo cài đặt của máy in", "In 1 mặt", "In 2 mặt · lật cạnh dài", "In 2 mặt · lật cạnh ngắn" })
                _sidesBox.Items.Add(new ComboBoxItem { Content = side });
            ((ComboBoxItem)_sidesBox.Items[2]).ToolTip = "Lật như sách, hợp với trang dọc";
            ((ComboBoxItem)_sidesBox.Items[3]).ToolTip = "Lật như lịch, hợp với trang ngang";
            foreach (PaperChoice paper in PaperChoice.All) _paperBox.Items.Add(new ComboBoxItem { Content = paper.Name });
            _collateBox.ItemTemplate = (DataTemplate)XamlReader.Parse(CollateTemplate);
            _collateBox.Items.Add(new CollateOption { Title = "Xếp bộ", Sample = "1,2,3    1,2,3    1,2,3", Icon = Geometry.Parse("M1.5,13.5 V1.5 H7.5 M3.5,3.5 H9.5 V16.5 H3.5 Z M12.5,13.5 V1.5 H18.5 M14.5,3.5 H20.5 V16.5 H14.5 Z") });
            _collateBox.Items.Add(new CollateOption { Title = "Không xếp bộ", Sample = "1,1,1    2,2,2    3,3,3", Icon = Geometry.Parse("M1.5,10.5 V1.5 H11.5 M4.5,13.5 V4.5 H14.5 M7.5,7.5 H17.5 V16.5 H7.5 Z") });
            var settings = new WrapPanel();
            _printersBtn.Margin = new Thickness(6, 0, 0, 0);
            var printerRow = new StackPanel { Orientation = Orientation.Horizontal };
            var printerField = new Grid();
            _printerSpinner.HorizontalAlignment = HorizontalAlignment.Right;
            _printerSpinner.Margin = new Thickness(0, 0, 30, 0); // left of the drop-down arrow
            printerField.Children.Add(_printerBox);
            printerField.Children.Add(_printerSpinner);
            printerRow.Children.Add(printerField);
            printerRow.Children.Add(_printersBtn);
            settings.Children.Add(Labeled("Máy in", printerRow, _printerNote));
            settings.Children.Add(Labeled("Kiểu in", _sidesBox));
            settings.Children.Add(Labeled("Khổ giấy", _paperBox));
            settings.Children.Add(Labeled("Khay giấy", _trayBox));
            settings.Children.Add(Labeled("Số bản", _copies));
            settings.Children.Add(Labeled(null, _collateBox));
            _sheetsFrame = MakeListBox(_sheetsBox, "sheet", "Chỉ in các sheet này trong mọi file Excel, đếm theo thứ tự tab (sheet ẩn không tính).\nVD: 3 hoặc 1,3-5. Để trống: in tất cả sheet.", MaxSheets, ApplySheets);
            _pagesFrame = MakeListBox(_pagesBox, "trang", "Chỉ in các trang này trong mọi file (Excel: đếm trên các sheet được in).\nVD: 3 hoặc 1,3-5. Để trống: in tất cả trang.\nExcel in mỗi đoạn trang thành một lệnh riêng, nên khi in 2 mặt đoạn sau bắt đầu tờ mới.", MaxPages, ApplyPages);
            settings.Children.Add(Labeled("Chỉ in sheet", _sheetsFrame));
            settings.Children.Add(Labeled("Chỉ in trang", _pagesFrame));
            settings.Children.Add(Labeled(null, _sheetPerPaper));
            var settingsCard = Ui.MakeCard(settings, new Thickness(12, 10, 12, 4), new Thickness(0, 0, 0, 10));
            Grid.SetRow(settingsCard, 2);
            root.Children.Add(settingsCard);

            // File list
            var listGrid = new Grid();
            listGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            listGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(32) });
            listGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            listGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(28) });
            var search = Ui.MakeSearchBox("Tìm tên file…", out _searchBox);
            search.Margin = new Thickness(8);
            listGrid.Children.Add(new Border { Background = Ui.Subtle, CornerRadius = new CornerRadius(9, 9, 0, 0), BorderBrush = Ui.Divider, BorderThickness = new Thickness(0, 0, 0, 1), Child = search });
            var headerBorder = new Border { Background = Ui.Subtle, BorderBrush = Ui.Divider, BorderThickness = new Thickness(0, 0, 0, 1), Child = BuildTableHeader() };
            Grid.SetRow(headerBorder, 1);
            listGrid.Children.Add(headerBorder);
            ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);
            _list.ItemContainerStyle = DrivePage.MakeFileRowStyle();
            Ui.SmoothScroll(_list);
            Grid.SetRow(_list, 2);
            listGrid.Children.Add(_list);
            var listFooter = new Border { Background = Ui.Subtle, BorderBrush = Ui.Divider, BorderThickness = new Thickness(0, 1, 0, 0), CornerRadius = new CornerRadius(0, 0, 9, 9), Padding = new Thickness(10, 0, 10, 0), Child = _summary };
            Grid.SetRow(listFooter, 3);
            listGrid.Children.Add(listFooter);
            var listCard = Ui.MakeCard(listGrid, new Thickness(0), new Thickness(0, 0, 0, 10));
            Grid.SetRow(listCard, 3);
            root.Children.Add(listCard);

            // Progress + actions
            var bottom = new Grid();
            bottom.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            bottom.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
            bottom.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var meter = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            meter.Children.Add(_progressText);
            _progress.Template = RoundedBar(_progress.Height / 2);
            meter.Children.Add(_progress);
            meter.Children.Add(_currentText);
            bottom.Children.Add(meter);
            var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            _rereadBtn.Margin = _retryBtn.Margin = _resumeBtn.Margin = _printBtn.Margin = new Thickness(0, 0, 6, 0);
            actions.Children.Add(_rereadBtn);
            actions.Children.Add(_retryBtn);
            actions.Children.Add(_resumeBtn);
            actions.Children.Add(_printBtn);
            actions.Children.Add(_stopBtn);
            Grid.SetColumn(actions, 2);
            bottom.Children.Add(actions);
            var bottomCard = Ui.MakeCard(bottom, new Thickness(14, 10, 14, 10));
            Grid.SetRow(bottomCard, 4);
            root.Children.Add(bottomCard);
            Content = WithDropOverlay(root, "File: in đúng các file thả vào · Thư mục: in mọi file Excel, Word, PDF trong đó và các thư mục con", out _drop);

            // Saved choices
            _syncing = true;
            _sidesBox.SelectedIndex = Math.Max(0, Math.Min(3, AppSetting.Get("PrintSides", 0)));
            string savedPaper = AppSetting.Get("PrintPaperName", "A4");
            int paperIndex = Array.FindIndex(PaperChoice.All, p => p.Name == savedPaper);
            _paperBox.SelectedIndex = paperIndex >= 0 ? paperIndex : Array.FindIndex(PaperChoice.All, p => p.Name == "A4");
            _copies.Value = AppSetting.Get("PrintCopies", 1);
            _collateBox.SelectedIndex = AppSetting.Get("PrintCollate", 1) == 1 ? 0 : 1;
            _sheetPerPaper.IsChecked = AppSetting.Get("PrintSheetPerPaper", 0) == 1;
            _syncing = false;
            ShowFolder();
            ShowSortArrows();
            UpdateOptions();
            UpdateSummary();

            // Events
            _chooseFilesBtn.Click += (s, e) => Choose(false);
            _chooseBtn.Click += (s, e) => Choose(true);
            _reloadBtn.Click += (s, e) => LoadFolder();
            _clearFolderBtn.Click += (s, e) => { _sources = new List<string>(); ForgetLists(); LoadFolder(); };
            _searchBox.TextChanged += (s, e) => SortRows();
            _printersBtn.Click += (s, e) => LoadPrinters();
            _printerBox.SelectionChanged += (s, e) =>
            {
                if (_syncing) return;
                PrinterInfo printer = SelectedPrinter;
                if (printer != null) AppSetting.Set("PrintPrinter", printer.Name);
                ShowDuplexSupport();
                ResetCounts(); // Excel lays out pages for the chosen printer
            };
            _sidesBox.SelectionChanged += (s, e) =>
            {
                if (!_syncing) AppSetting.Set("PrintSides", _sidesBox.SelectedIndex);
                UpdateOptions();
                UpdateSummary();
            };
            _paperBox.SelectionChanged += (s, e) =>
            {
                if (_syncing) return;
                AppSetting.Set("PrintPaperName", SelectedPaper.Name);
                ResetCounts(); // the same sheet holds more or fewer pages on another paper size
            };
            _trayBox.SelectionChanged += (s, e) =>
            {
                PrinterInfo printer = SelectedPrinter;
                var item = _trayBox.SelectedItem as ComboBoxItem;
                if (_syncing || printer == null || item == null) return;
                AppSetting.Set("PrintTray|" + printer.Name, _trayBox.SelectedIndex == 0 ? "" : (string)item.Content); // by name: driver updates may renumber trays
            };
            _copies.ValueChanged += () => { AppSetting.Set("PrintCopies", _copies.Value); UpdateOptions(); UpdateSummary(); };
            _collateBox.SelectionChanged += (s, e) => { if (!_syncing) AppSetting.Set("PrintCollate", _collateBox.SelectedIndex == 0 ? 1 : 0); };
            _sheetPerPaper.Click += (s, e) => AppSetting.Set("PrintSheetPerPaper", _sheetPerPaper.IsChecked == true ? 1 : 0);
            // A click anywhere else ends typing in the sheet box, even on parts of the page that take no focus.
            PreviewMouseDown += (s, e) =>
            {
                if ((_sheetsBox.IsKeyboardFocused && !_sheetsFrame.IsMouseOver) || (_pagesBox.IsKeyboardFocused && !_pagesFrame.IsMouseOver)) Keyboard.ClearFocus();
            };
            _selectAll.Click += (s, e) =>
            {
                bool all = _selectAll.IsChecked == true;
                foreach (Row row in _rows)
                {
                    if (!Shown(row)) continue; // while searching, only the files found
                    row.Check.IsChecked = all;
                    ShowSelection(row);
                }
                UpdateSummary();
            };
            _printBtn.Click += (s, e) => StartPrint(null, _resumeBtn.Visibility == Visibility.Visible ? "In lại từ đầu" : "In");
            _retryBtn.Click += (s, e) =>
            {
                var failed = new List<Row>();
                foreach (Row row in _rows) if (row.Rank == 0 && !row.Unreadable && row.Selected) failed.Add(row);
                StartPrint(failed, "In lại");
            };
            _rereadBtn.Click += (s, e) =>
            {
                foreach (Row row in _rows)
                {
                    if (!row.Unreadable) continue;
                    ShowPages(row, NotCounted);
                    ShowSheets(row, NotCounted);
                    Waiting(row);
                }
                StartCount(); // reads only the rows not counted
            };
            _resumeBtn.Click += (s, e) => StartPrint(ResumeRows(), "Tiếp tục in");
            AllowDrop = true;
            PreviewDragEnter += (s, e) => OnDrag(e, false);
            PreviewDragOver += (s, e) => OnDrag(e, false);
            // Also raised when moving between child elements (a DragOver follows at once), and in place of a drop
            // the page refused, with the pointer still on it: so end the drag unless another drag event comes first.
            PreviewDragLeave += (s, e) =>
            {
                int tick = _dragTick;
                Dispatcher.BeginInvoke(new Action(() => { if (tick == _dragTick) EndDrag(e); }));
            };
            PreviewDrop += (s, e) => OnDrag(e, true);
            _stopBtn.Click += (s, e) =>
            {
                if (_cancel != null) _cancel.Cancel();
                _stopBtn.IsEnabled = false;
                _currentText.Text = "Đang dừng: chờ file đang in xong…";
            };
            Loaded += (s, e) => LoadPrinters(); // every visit, so a printer added meanwhile shows up
        }

        // ---------- Drag and drop ----------

        // The dropped folders and the dropped Excel, Word and PDF files (other files are left out); null when no files are dragged.
        private List<string> DroppedPaths(DragEventArgs e)
        {
            if (e.Data == _dragData) return _dragPaths;
            _dragData = e.Data;
            var paths = e.Data.GetData(DataFormats.FileDrop) as string[];
            _dragPaths = paths == null ? null : new List<string>();
            if (paths != null)
                foreach (string path in paths)
                    if (Directory.Exists(path) || (File.Exists(path) && Printable(path))) _dragPaths.Add(path);
            return _dragPaths;
        }

        private static bool Printable(string file)
        {
            return FilePrinter.IsSupported(file) && !Path.GetFileName(file).StartsWith("~$"); // ~$ = Office's lock file of an open document
        }

        // The whole page takes a drop and lights up while files hover over it.
        private void OnDrag(DragEventArgs e, bool drop)
        {
            e.Handled = true;
            _dragTick++;
            List<string> paths = DroppedPaths(e);
            bool ok = paths != null && paths.Count > 0 && !_printing;
            e.Effects = ok ? DragDropEffects.Copy : DragDropEffects.None;
            ShowDrop(_drop, ok && !drop);

            string caption = paths == null ? null
                : _printing ? "Đang in, chưa đổi được file khác"
                : paths.Count == 0 ? "Không có file Excel, Word hay PDF"
                : "In " + Describe(paths);
            if (drop)
            {
                _dragging = false;
                _dragData = null;
                ShellDrag.Drop(this, e);
                if (!ok) return;
                _sources = paths;
                ForgetLists();
                LoadFolder();
                return;
            }
            ShellDrag.Show(this, e, !_dragging, caption, ok);
            _dragging = true;
        }

        // "2 thư mục và 3 file", or the name when there is just one.
        // Track and fill both pill-shaped; ProgressBar sizes the PART_Indicator itself.
        internal static ControlTemplate RoundedBar(double radius)
        {
            var track = new FrameworkElementFactory(typeof(Border), "PART_Track");
            track.SetValue(Border.CornerRadiusProperty, new CornerRadius(radius));
            track.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
            var fill = new FrameworkElementFactory(typeof(Border), "PART_Indicator");
            fill.SetValue(Border.CornerRadiusProperty, new CornerRadius(radius));
            fill.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.ForegroundProperty));
            fill.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Left);
            var grid = new FrameworkElementFactory(typeof(Grid));
            grid.AppendChild(track);
            grid.AppendChild(fill);
            return new ControlTemplate(typeof(ProgressBar)) { VisualTree = grid };
        }

        internal static string Describe(List<string> paths)
        {
            if (paths.Count == 1)
            {
                string name = Path.GetFileName(paths[0].TrimEnd('\\'));
                return name.Length > 0 ? name : paths[0]; // a whole drive has no name
            }
            int folders = 0;
            foreach (string path in paths) if (Directory.Exists(path)) folders++;
            int files = paths.Count - folders;
            return (folders > 0 ? folders + " thư mục" : "") + (folders > 0 && files > 0 ? " và " : "") + (files > 0 ? files + " file" : "");
        }

        private void EndDrag(DragEventArgs e)
        {
            ShowDrop(_drop, false);
            if (_dragging) ShellDrag.Leave(e);
            _dragging = false;
            _dragData = null;
        }

        // The page with a highlight laid over it: tinted, dashed blue outline, and a line saying what a drop does.
        internal static FrameworkElement WithDropOverlay(FrameworkElement page, string hint, out FrameworkElement highlight)
        {
            var outline = new System.Windows.Shapes.Rectangle { RadiusX = 10, RadiusY = 10, StrokeThickness = 2, Stroke = Ui.Blue, Fill = Ui.BlueSoft, StrokeDashArray = new DoubleCollection { 5, 3 } };
            var icon = Ui.Icon(Glyph.Folder, 34, Ui.Blue);
            var title = new TextBlock { Text = "Thả file hoặc thư mục vào đây", FontSize = 16, FontWeight = FontWeights.SemiBold, Foreground = Ui.Blue, VerticalAlignment = VerticalAlignment.Center };
            var message = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            icon.Margin = new Thickness(0, 0, 0, 10);
            message.Children.Add(icon);
            message.Children.Add(title);
            message.Children.Add(new TextBlock { Text = hint, FontSize = 12, Foreground = Ui.Muted, Margin = new Thickness(0, 4, 0, 0), HorizontalAlignment = HorizontalAlignment.Center });
            title.HorizontalAlignment = HorizontalAlignment.Center;
            var grow = new ScaleTransform(1, 1);
            message.RenderTransform = grow;
            message.RenderTransformOrigin = new Point(0.5, 0.5);

            var layer = new Grid { Margin = page.Margin, IsHitTestVisible = false, Visibility = Visibility.Collapsed, Opacity = 0, Tag = false };
            layer.Children.Add(outline);
            layer.Children.Add(message);
            layer.IsVisibleChanged += (s, e) =>
            {
                if (!layer.IsVisible || !Ui.Motion) return;
                var pop = new DoubleAnimation(0.94, 1, TimeSpan.FromMilliseconds(180)) { EasingFunction = new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.4 } };
                grow.BeginAnimation(ScaleTransform.ScaleXProperty, pop);
                grow.BeginAnimation(ScaleTransform.ScaleYProperty, pop);
            };
            highlight = layer;

            var zone = new Grid();
            zone.Children.Add(page);
            zone.Children.Add(layer);
            return zone;
        }

        internal static void ShowDrop(FrameworkElement highlight, bool show)
        {
            if (show == (bool)highlight.Tag) return;
            highlight.Tag = show;
            if (show) highlight.Visibility = Visibility.Visible;
            var fade = new DoubleAnimation(show ? 1 : 0, TimeSpan.FromMilliseconds(show ? 140 : 110)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
            if (!show) fade.Completed += (s, e) => { if (!(bool)highlight.Tag) highlight.Visibility = Visibility.Collapsed; };
            highlight.BeginAnimation(OpacityProperty, fade);
        }

        // Windows' own drag picture (the dragged folder's icon) and a caption under the pointer, as Explorer shows them.
        // Purely cosmetic: if any of it fails, the plain drag cursor stays.
        internal static class ShellDrag
        {
            private const int CaptionCopy = 1, CaptionNone = 0, CaptionReset = -1; // DROPIMAGE_COPY, _NONE, _INVALID
            private static IDropTargetHelper _helper;
            private static bool _unavailable;

            internal static void Show(Visual target, DragEventArgs e, bool entering, string caption, bool allowed)
            {
                try
                {
                    var data = e.Data as ComTypes.IDataObject;
                    IDropTargetHelper helper = Helper;
                    if (data == null || helper == null) return;
                    SetCaption(data, caption == null ? CaptionReset : allowed ? CaptionCopy : CaptionNone, caption);
                    ScreenPoint point = PointOf(target, e);
                    if (entering)
                    {
                        var source = PresentationSource.FromVisual(target) as HwndSource;
                        helper.DragEnter(source == null ? IntPtr.Zero : source.Handle, data, ref point, (int)e.Effects);
                    }
                    else helper.DragOver(ref point, (int)e.Effects);
                }
                catch (Exception) { }
            }

            internal static void Leave(DragEventArgs e)
            {
                try
                {
                    var data = e.Data as ComTypes.IDataObject;
                    if (data != null) SetCaption(data, CaptionReset, null);
                    if (Helper != null) Helper.DragLeave();
                }
                catch (Exception) { }
            }

            internal static void Drop(Visual target, DragEventArgs e)
            {
                try
                {
                    var data = e.Data as ComTypes.IDataObject;
                    if (data == null || Helper == null) return;
                    SetCaption(data, CaptionReset, null);
                    ScreenPoint point = PointOf(target, e);
                    Helper.Drop(data, ref point, (int)e.Effects);
                }
                catch (Exception) { }
            }

            private static IDropTargetHelper Helper
            {
                get
                {
                    if (_helper == null && !_unavailable)
                    {
                        try { _helper = (IDropTargetHelper)new DragDropHelper(); }
                        catch (Exception) { _unavailable = true; }
                    }
                    return _helper;
                }
            }

            private static ScreenPoint PointOf(Visual target, DragEventArgs e)
            {
                Point p = target.PointToScreen(e.GetPosition((IInputElement)target));
                return new ScreenPoint { X = (int)p.X, Y = (int)p.Y };
            }

            // The caption goes into the dragged data, where Explorer (the drag source) reads it.
            private static void SetCaption(ComTypes.IDataObject data, int type, string text)
            {
                var format = new ComTypes.FORMATETC { cfFormat = unchecked((short)RegisterClipboardFormat("DropDescription")), dwAspect = ComTypes.DVASPECT.DVASPECT_CONTENT, lindex = -1, tymed = ComTypes.TYMED.TYMED_HGLOBAL };
                var caption = new DropDescription { Type = type, Message = text ?? "", Insert = "" };
                IntPtr memory = Marshal.AllocHGlobal(Marshal.SizeOf(typeof(DropDescription)));
                Marshal.StructureToPtr(caption, memory, false);
                var medium = new ComTypes.STGMEDIUM { tymed = ComTypes.TYMED.TYMED_HGLOBAL, unionmember = memory };
                try { data.SetData(ref format, ref medium, true); } // the data object now owns the memory
                catch (Exception) { Marshal.FreeHGlobal(memory); throw; }
            }

            [StructLayout(LayoutKind.Sequential)]
            private struct ScreenPoint { public int X, Y; }

            [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
            private struct DropDescription
            {
                public int Type;
                [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Message;
                [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Insert;
            }

            [ComImport, Guid("4657278A-411B-11D2-839A-00C04FD918D0")]
            private class DragDropHelper { }

            [ComImport, Guid("4657278B-411B-11D2-839A-00C04FD918D0"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
            private interface IDropTargetHelper
            {
                void DragEnter(IntPtr target, ComTypes.IDataObject data, ref ScreenPoint point, int effect);
                void DragLeave();
                void DragOver(ref ScreenPoint point, int effect);
                void Drop(ComTypes.IDataObject data, ref ScreenPoint point, int effect);
                void Show(bool show);
            }

            [DllImport("user32.dll", CharSet = CharSet.Unicode)]
            private static extern uint RegisterClipboardFormat(string name);
        }

        // A turning arrow shown inside a box while it reloads.
        internal static FrameworkElement MakeSpinner()
        {
            TextBlock icon = Ui.Icon(Glyph.Sync, 12, Ui.Blue);
            var turn = new RotateTransform();
            icon.RenderTransform = turn;
            icon.RenderTransformOrigin = new Point(0.5, 0.5);
            icon.IsHitTestVisible = false;
            icon.Visibility = Visibility.Collapsed;
            icon.IsVisibleChanged += (s, e) => turn.BeginAnimation(RotateTransform.AngleProperty,
                icon.IsVisible ? new DoubleAnimation(0, 360, TimeSpan.FromSeconds(0.8)) { RepeatBehavior = RepeatBehavior.Forever } : null);
            return icon;
        }

        // Long enough to see that a quick reload did happen.
        private const int MinimumLoadMs = 400;

        private static StackPanel Labeled(string label, UIElement control, UIElement after = null)
        {
            var stack = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 22, 6), VerticalAlignment = VerticalAlignment.Center, MinHeight = 32 };
            if (label != null) stack.Children.Add(new TextBlock { Text = label, FontSize = 12, Foreground = Ui.Body, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 8, 0) });
            stack.Children.Add(control);
            if (after != null) stack.Children.Add(after);
            return stack;
        }

        // The name column of every row follows the header's, so dragging the header grip resizes them all.
        private Grid MakeColumns(bool header)
        {
            var g = new Grid();
            for (int column = 0; column < 4; column++) // the lines between columns
            {
                var line = new Border { BorderBrush = header ? Ui.Border : Ui.Divider, BorderThickness = new Thickness(0, 0, 1, 0) };
                Grid.SetColumn(line, column);
                g.Children.Add(line);
            }
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(38) });
            if (header) g.ColumnDefinitions.Add(_nameColumn);
            else
            {
                var name = new ColumnDefinition();
                name.SetBinding(ColumnDefinition.WidthProperty, new Binding("Width") { Source = _nameColumn });
                g.ColumnDefinitions.Add(name);
            }
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(SheetsWidth) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(PagesWidth) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            return g;
        }

        private Grid BuildTableHeader()
        {
            var g = MakeColumns(true);
            Grid.SetColumn(_selectAll, 0);
            g.Children.Add(_selectAll);
            for (int column = SortName; column <= SortStatus; column++)
            {
                int sortBy = column;
                var title = new TextBlock { Text = _headerNames[column], FontSize = 10.5, FontWeight = FontWeights.SemiBold, Foreground = Ui.Muted, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, HorizontalAlignment = column == SortPages || column == SortSheets ? HorizontalAlignment.Right : HorizontalAlignment.Left };
                _headerTitles[column] = title;
                // Up and down triangles, always shown; the active direction is drawn dark.
                _sortUp[column] = new System.Windows.Shapes.Path { Data = Geometry.Parse("M0,4 L3.5,0 L7,4 Z"), Margin = new Thickness(0, 0, 0, 2) };
                _sortDown[column] = new System.Windows.Shapes.Path { Data = Geometry.Parse("M0,0 L3.5,4 L7,0 Z") };
                var arrows = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) };
                arrows.Children.Add(_sortUp[column]);
                arrows.Children.Add(_sortDown[column]);
                var content = new DockPanel { Margin = new Thickness(8, 0, 9, 0) };
                DockPanel.SetDock(arrows, Dock.Right);
                content.Children.Add(arrows);
                content.Children.Add(title);
                var cell = new Button { Template = DayNightSwitch.PlainTemplate(), FocusVisualStyle = (Style)Ui.Resources["FocusRing"], Cursor = Cursors.Hand, ToolTip = "Bấm để sắp xếp tăng, giảm, rồi bỏ sắp xếp", Content = new Border { Background = Brushes.Transparent, Child = content } };
                System.Windows.Automation.AutomationProperties.SetName(cell, title.Text);
                cell.Click += (s, e) =>
                {
                    if (_sortColumn != sortBy) { _sortColumn = sortBy; _sortDescending = false; }
                    else if (!_sortDescending) _sortDescending = true;
                    else { _sortColumn = 0; _sortDescending = false; } // third click: back to folder order
                    SortRows();
                };
                Grid.SetColumn(cell, column);
                g.Children.Add(cell);
            }

            var hitArea = new FrameworkElementFactory(typeof(Border));
            hitArea.SetValue(Border.BackgroundProperty, Brushes.Transparent);
            var grip = new Thumb { Template = new ControlTemplate(typeof(Thumb)) { VisualTree = hitArea }, Width = 9, Margin = new Thickness(0, 0, -5, 0), HorizontalAlignment = HorizontalAlignment.Right, Cursor = Cursors.SizeWE, ToolTip = "Kéo để đổi độ rộng cột" };
            grip.DragDelta += (s, e) =>
            {
                double widest = Math.Max(200, _list.ActualWidth - 38 - SheetsWidth - PagesWidth - 140); // leave room for the status column
                _nameColumn.Width = new GridLength(Math.Max(160, Math.Min(widest, _nameColumn.Width.Value + e.HorizontalChange)));
            };
            grip.DragCompleted += (s, e) => AppSetting.Set("PrintNameWidth", (int)_nameColumn.Width.Value);
            Grid.SetColumn(grip, SortName);
            g.Children.Add(grip);
            return g;
        }

        private PrinterInfo SelectedPrinter
        {
            get { var item = _printerBox.SelectedItem as ComboBoxItem; return item == null ? null : item.Tag as PrinterInfo; }
        }

        private PaperChoice SelectedPaper { get { return PaperChoice.All[Math.Max(0, _paperBox.SelectedIndex)]; } }

        private bool TwoSided { get { return _sidesBox.SelectedIndex >= (int)DuplexChoice.LongEdge; } }

        private void Post(Action action) { Dispatcher.BeginInvoke(action); }

        // ---------- Printers ----------

        // /o = the queue window, /e = the printer's printing preferences.
        private void OpenQueue(string window)
        {
            PrinterInfo printer = SelectedPrinter;
            if (printer == null) { Ui.Alert(_owner, "Máy chưa cài máy in nào.", "Máy in", "warning"); return; }
            try { Printers.OpenWindow(printer.Name, window); }
            catch (Exception ex) { Ui.Alert(_owner, "Không mở được cửa sổ máy in:\n" + ex.Message, "Máy in", "warning"); }
        }

        // Polled while the page shows; off the UI thread since network printers answer slowly.
        private void CheckQueue()
        {
            PrinterInfo printer = SelectedPrinter;
            if (_queueChecking || _cancelling || !IsVisible) return;
            if (printer == null) { _cancelAllBtn.IsEnabled = false; return; }
            _queueChecking = true;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                bool any = false;
                try { any = Printers.HasJobs(printer.Name); } catch (Exception) { }
                Post(() =>
                {
                    _queueChecking = false;
                    if (!_cancelling && SelectedPrinter == printer) _cancelAllBtn.IsEnabled = any;
                });
            });
        }

        private void CancelQueue()
        {
            PrinterInfo printer = SelectedPrinter;
            if (printer == null) return;
            if (!Ui.Confirm(_owner, "Hủy tất cả lệnh đang chờ trên máy in " + printer.Name + "?\nCác trang đã ra khỏi máy in thì không lấy lại được.", "Hủy tất cả lệnh in", true, "Hủy tất cả", "Không")) return;
            _cancelling = true;
            _cancelAllBtn.IsEnabled = false;
            var thread = new Thread(() => // slow on offline network printers
            {
                string message, kind = "info";
                try
                {
                    int refused, removed = Printers.CancelAll(printer.Name, out refused);
                    message = removed + refused == 0 ? "Hàng đợi đang trống." : "Đã hủy " + removed + " lệnh in.";
                    if (refused > 0) { message += "\nKhông hủy được " + refused + " lệnh của người khác (cần quyền quản trị máy in)."; kind = "warning"; }
                }
                catch (Exception ex) { message = "Không hủy được:\n" + ex.Message; kind = "warning"; }
                Post(() => { _cancelling = false; CheckQueue(); Ui.Alert(_owner, message, "Hủy tất cả lệnh in", kind); });
            }) { IsBackground = true };
            thread.Start();
        }

        private void LoadPrinters()
        {
            if (_printing || _printerSpinner.Visibility == Visibility.Visible) return;
            _printerNote.Text = "Đang tìm máy in…";
            _printerNote.Foreground = Ui.Muted;
            _printerSpinner.Visibility = Visibility.Visible;
            int started = Environment.TickCount;
            var thread = new Thread(() =>
            {
                List<PrinterInfo> printers;
                try { printers = Printers.Installed(); }
                catch (Exception) { printers = new List<PrinterInfo>(); }
                int left = MinimumLoadMs - (Environment.TickCount - started);
                if (left > 0) Thread.Sleep(left);
                Post(() => { _printerSpinner.Visibility = Visibility.Collapsed; FillPrinters(printers); });
            }) { IsBackground = true, Name = "List printers" };
            thread.Start();
        }

        private void FillPrinters(List<PrinterInfo> printers)
        {
            if (_printing) return;
            PrinterInfo before = SelectedPrinter;
            string wanted = before != null ? before.Name : AppSetting.Get("PrintPrinter", "");
            _syncing = true;
            _printerBox.Items.Clear();
            ComboBoxItem pick = null, fallback = null;
            foreach (PrinterInfo printer in printers)
            {
                var item = new ComboBoxItem { Content = printer.Name + (printer.IsDefault ? "  (mặc định)" : ""), Tag = printer };
                _printerBox.Items.Add(item);
                if (printer.Name == wanted) pick = item;
                if (printer.IsDefault || fallback == null) fallback = item;
            }
            _printerBox.SelectedItem = pick ?? fallback;
            _syncing = false;
            ShowDuplexSupport();

            PrinterInfo now = SelectedPrinter;
            if (!_folderLoaded) LoadFolder();
            else if (now != null && (before == null || before.Name != now.Name)) ResetCounts();
        }

        private void ShowDuplexSupport()
        {
            PrinterInfo printer = SelectedPrinter;
            bool duplex = printer != null && printer.CanDuplex;
            for (int i = (int)DuplexChoice.LongEdge; i <= (int)DuplexChoice.ShortEdge; i++)
            {
                var item = (ComboBoxItem)_sidesBox.Items[i];
                item.IsEnabled = duplex;
                item.Opacity = duplex ? 1 : 0.4;
            }
            if (!duplex && TwoSided)
            {
                _syncing = true; // keep the saved choice for when the 2-sided printer is back
                _sidesBox.SelectedIndex = (int)DuplexChoice.PrinterDefault;
                _syncing = false;
            }
            ShowTrays(printer);
            if (printer == null) { _printerNote.Text = "Máy chưa cài máy in nào"; _printerNote.Foreground = Ui.Red; }
            else if (duplex) { _printerNote.Text = "✓ Có hỗ trợ in 2 mặt"; _printerNote.Foreground = Ui.Green; }
            else { _printerNote.Text = "Máy in không hỗ trợ in 2 mặt"; _printerNote.Foreground = Ui.Muted; }
            UpdateOptions();
        }

        // The printer's trays, with the one last used on it chosen; a tray no longer there falls back to the printer's choice.
        private void ShowTrays(PrinterInfo printer)
        {
            _syncing = true;
            _trayBox.Items.Clear();
            _trayBox.Items.Add(new ComboBoxItem { Content = TrayDefault });
            _trayBox.SelectedIndex = 0;
            string saved = printer == null ? "" : AppSetting.Get("PrintTray|" + printer.Name, "");
            if (printer != null)
                foreach (System.Drawing.Printing.PaperSource tray in printer.Trays)
                {
                    var item = new ComboBoxItem { Content = tray.SourceName, Tag = tray };
                    _trayBox.Items.Add(item);
                    if (saved.Length > 0 && tray.SourceName == saved) _trayBox.SelectedItem = item;
                }
            _syncing = false;
        }

        // ---------- "Chỉ in sheet" box ----------

        // Text box with a hint, a clear button and up/down arrows, in the look of FluentSpinner, for a list such as 1,3-5.
        // Typing a single number past max() turns it into max; apply runs when the box is left, cleared or stepped.
        private static Border MakeListBox(TextBox box, string unit, string tip, Func<int> max, Action apply)
        {
            var hint = new TextBlock { Text = "Tất cả", Foreground = Ui.Muted, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0), IsHitTestVisible = false };
            var clear = new Button { Style = (Style)Ui.Resources["GhostIconButton"], Content = Ui.Icon(Glyph.Close, 9, Ui.Muted), Width = 20, Height = 20, ToolTip = "Xóa: in tất cả " + unit, Visibility = Visibility.Collapsed, Cursor = Cursors.Hand };
            RepeatButton up = FluentSpinner.MakeSpinButton("", new CornerRadius(0, 5, 0, 0)), down = FluentSpinner.MakeSpinButton("", new CornerRadius(0, 0, 5, 0));
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(20) });
            var spin = new Grid();
            spin.RowDefinitions.Add(new RowDefinition());
            spin.RowDefinitions.Add(new RowDefinition());
            Grid.SetRow(down, 1);
            spin.Children.Add(up); spin.Children.Add(down);
            var spinBorder = new Border { BorderBrush = Ui.Divider, BorderThickness = new Thickness(1, 0, 0, 0), Child = spin };
            Grid.SetColumn(clear, 1); Grid.SetColumn(spinBorder, 2);
            grid.Children.Add(hint); grid.Children.Add(box); grid.Children.Add(clear); grid.Children.Add(spinBorder);
            var frame = new Border
            {
                Width = 112, Height = 32, Background = Ui.Surface, BorderBrush = Ui.Strong, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), SnapsToDevicePixels = true, Child = grid,
                ToolTip = tip
            };

            box.PreviewTextInput += (s, e) => { foreach (char c in e.Text) if (!char.IsDigit(c) && ",;- ".IndexOf(c) < 0) e.Handled = true; };
            box.TextChanged += (s, e) =>
            {
                hint.Visibility = box.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
                clear.Visibility = box.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
                int typed, most = max();
                if (most > 0 && int.TryParse(box.Text.Trim(), out typed) && typed > most) // never more than the files have
                {
                    box.Text = most.ToString();
                    box.CaretIndex = box.Text.Length;
                }
            };
            box.GotKeyboardFocus += (s, e) => frame.BorderBrush = Ui.Blue;
            box.LostKeyboardFocus += (s, e) => { frame.BorderBrush = Ui.Strong; box.Select(0, 0); apply(); };
            box.KeyDown += (s, e) => { if (e.Key == Key.Enter) Keyboard.ClearFocus(); }; // leaving the box applies it
            clear.Click += (s, e) => { box.Text = ""; apply(); };
            // Arrows step a single number; below 1 means all again.
            Action<int> step = by =>
            {
                HashSet<int> list;
                int now = FilePrinter.TryParseNumbers(box.Text, out list) && list != null && list.Count > 0 ? list.Min() : 0;
                int next = now + by, most = max();
                if (most > 0) next = Math.Min(next, most);
                box.Text = next < 1 ? "" : next.ToString();
                apply();
            };
            up.Click += (s, e) => step(1);
            down.Click += (s, e) => step(-1);
            return frame;
        }

        // The most sheets any listed Excel file has; 0 while none is read yet.
        private int MaxSheets()
        {
            int max = 0;
            foreach (Row row in _rows) max = Math.Max(max, row.Sheets);
            return max;
        }

        // The most pages any listed file has (after "Chỉ in sheet"); 0 while none is read yet.
        private int MaxPages()
        {
            int max = 0;
            foreach (Row row in _rows) max = Math.Max(max, row.Pages);
            return max;
        }

        // New files: back to every sheet and page, without a recount (the new list is read anyway).
        private void ForgetLists()
        {
            _sheetsBox.Text = _sheetsApplied = "";
            _onlySheets = null;
            _pagesBox.Text = _pagesApplied = "";
            _onlyPages = null;
        }

        // The typed list, or false (with the box back to the list in use) when it is no list or goes past what the files have.
        private bool TakeList(TextBox box, string applied, int max, string unit, out HashSet<int> list)
        {
            bool ok = FilePrinter.TryParseNumbers(box.Text.Trim(), out list);
            if (ok && (list == null || max == 0 || list.Max() <= max)) return true;
            box.Text = applied; // first, so the alert taking focus does not raise this again
            Ui.Alert(_owner, ok ? "Các file chỉ có nhiều nhất " + max + " " + unit + "." : "Ghi số " + unit + " dạng 3 hoặc 1,3-5 (để trống để in tất cả).", "In hàng loạt", "warning");
            return false;
        }

        // Takes the typed sheet list; a new one changes every Excel file's page count.
        private void ApplySheets()
        {
            HashSet<int> sheets;
            string text = _sheetsBox.Text.Trim();
            if (!TakeList(_sheetsBox, _sheetsApplied, MaxSheets(), "sheet", out sheets) || text == _sheetsApplied) return;
            _sheetsApplied = text;
            _onlySheets = sheets;
            ResetCounts();
        }

        private void ApplyPages()
        {
            HashSet<int> pages;
            string text = _pagesBox.Text.Trim();
            if (!TakeList(_pagesBox, _pagesApplied, MaxPages(), "trang", out pages) || text == _pagesApplied) return;
            _pagesApplied = text;
            _onlyPages = pages;
            UpdateSummary();
        }

        private void UpdateOptions()
        {
            bool idle = !_printing;
            _sheetPerPaper.IsEnabled = idle && TwoSided;
            _collateBox.IsEnabled = idle && _copies.Value > 1; // collating means nothing for a single copy
            _collateBox.Opacity = _collateBox.IsEnabled ? 1 : 0.45;
            _printerBox.IsEnabled = _printersBtn.IsEnabled = _sidesBox.IsEnabled = _paperBox.IsEnabled = _copies.IsEnabled = idle;
            _trayBox.IsEnabled = idle && _trayBox.Items.Count > 1; // a PDF printer has no trays
            _chooseFilesBtn.IsEnabled = _chooseBtn.IsEnabled = _reloadBtn.IsEnabled = _clearFolderBtn.IsEnabled = _selectAll.IsEnabled = idle;
            foreach (Row row in _rows) row.Check.IsEnabled = idle;
            _printBtn.IsEnabled = _resumeBtn.IsEnabled = idle && SelectedPrinter != null && _rows.Count > 0;
        }

        // ---------- Folder ----------

        // Several files, or several folders: Windows' picker cannot mix the two in one go.
        private void Choose(bool folders)
        {
            string start = _sources.Count == 0 ? "" : Directory.Exists(_sources[0]) ? _sources[0] : Path.GetDirectoryName(_sources[0]);
            var types = new List<string>(FilePrinter.ExcelTypes);
            types.AddRange(FilePrinter.WordTypes);
            types.Add(".pdf");
            string[] chosen;
            try
            {
                chosen = FolderPicker.PickMany(new WindowInteropHelper(_owner).Handle, start,
                    folders ? "Chọn thư mục chứa file cần in" : "Chọn file cần in", folders, "Excel, Word, PDF", "*" + string.Join(";*", types));
            }
            catch (Exception ex) { Ui.Alert(_owner, "Không mở được hộp chọn:\n" + ex.Message, "In hàng loạt", "warning"); return; }
            if (chosen.Length == 0) return;
            _sources = new List<string>(chosen);
            ForgetLists();
            LoadFolder();
        }

        private void ShowFolder()
        {
            _folderText.ToolTip = _sources.Count > 1 ? string.Join("\n", _sources) : null;
            _clearFolderBtn.Visibility = _sources.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            if (_sources.Count == 0)
            {
                _folderText.Text = "Chưa chọn · bấm Chọn file, Chọn thư mục hoặc kéo thả file, thư mục vào đây";
                _folderText.Foreground = Ui.Muted;
                return;
            }
            string only = _sources[0];
            bool missing = _sources.Count == 1 && !Directory.Exists(only) && !File.Exists(only);
            _folderText.Text = _sources.Count > 1 ? "Đã chọn " + Describe(_sources) : missing ? "Không còn: " + only : only;
            _folderText.Foreground = missing ? Ui.Muted : Ui.Text;
        }

        private void LoadFolder()
        {
            if (_printing) return;
            _folderLoaded = true;
            StopWorker();
            ShowFolder();
            _rows.Clear();
            _lastRun = null;
            _resumable = false;
            SortRows();
            _progress.Value = 0;
            _progressText.Text = "Tiến trình";
            _currentText.Text = "";
            _currentText.Foreground = Ui.Muted;
            UpdateOptions();
            int load = ++_folderLoad;
            List<string> sources = _sources;
            if (sources.Count == 0) { ResetCounts(); return; }

            // Listed off the UI thread: a network folder with many subfolders can take a while.
            _folderSpinner.Visibility = Visibility.Visible;
            UpdateSummary();
            int started = Environment.TickCount;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                // file -> the name shown: inside its folder, led by the folder's own name when several things were chosen
                var files = new List<KeyValuePair<string, string>>();
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                bool oneFolder = sources.Count == 1;
                foreach (string source in sources)
                {
                    if (Directory.Exists(source))
                    {
                        string top = source.TrimEnd('\\');
                        string shownFrom = oneFolder ? top : Path.GetDirectoryName(top) ?? top; // a whole drive has no parent
                        var inside = new List<string>();
                        Collect(source, inside, Printable);
                        foreach (string file in inside)
                            if (seen.Add(file)) files.Add(new KeyValuePair<string, string>(file, file.Substring(shownFrom.TrimEnd('\\').Length + 1)));
                    }
                    else if (File.Exists(source) && Printable(source) && seen.Add(source))
                        files.Add(new KeyValuePair<string, string>(source, Path.GetFileName(source)));
                }
                int left = MinimumLoadMs - (Environment.TickCount - started);
                if (left > 0) Thread.Sleep(left);
                Post(() =>
                {
                    if (load != _folderLoad) return; // another choice was made meanwhile
                    _folderSpinner.Visibility = Visibility.Collapsed;
                    if (_printing) return;
                    foreach (KeyValuePair<string, string> file in files)
                    {
                        var row = new Row(file.Key, file.Value);
                        row.View = BuildRow(row);
                        _rows.Add(row);
                    }
                    SortRows();
                    UpdateOptions();
                    ResetCounts();
                });
            });
        }

        // Subfolders included.
        internal static void Collect(string folder, List<string> files, Func<string, bool> accept)
        {
            try
            {
                foreach (string file in Directory.GetFiles(folder))
                {
                    if (!accept(file)) continue;
                    if ((File.GetAttributes(file) & FileAttributes.Hidden) != 0) continue;
                    files.Add(file);
                }
                foreach (string dir in Directory.GetDirectories(folder)) Collect(dir, files, accept);
            }
            catch (UnauthorizedAccessException) { } // a folder we may not read is skipped, the rest still lists
            catch (IOException) { }
        }

        private void SortRows()
        {
            Comparison<Row> byName = (a, b) => Printers.StrCmpLogicalW(a.Relative, b.Relative);
            Comparison<Row> compare = byName;
            Func<Row, int> number = _sortColumn == SortSheets ? (Func<Row, int>)(r => r.Sheets) : r => r.Pages;
            if (_sortColumn == SortPages || _sortColumn == SortSheets) compare = (a, b) => { int c = number(a).CompareTo(number(b)); return c != 0 ? c : byName(a, b); };
            else if (_sortColumn == SortStatus) compare = (a, b) => { int c = a.Rank.CompareTo(b.Rank); return c != 0 ? c : byName(a, b); };
            _rows.Sort((a, b) =>
            {
                // No count (or no sheets, for Word and PDF): last either way.
                if ((_sortColumn == SortPages || _sortColumn == SortSheets) && (number(a) <= 0) != (number(b) <= 0)) return number(a) <= 0 ? 1 : -1;
                return _sortDescending ? compare(b, a) : compare(a, b);
            });
            // Searching hides the other files and marks the found text, as in the Drive tree.
            string query = _searchBox.Text.Trim();
            _list.Items.Clear();
            foreach (Row row in _rows)
            {
                Ui.ShowMatch(row.NameText, Path.GetFileName(row.Path), query);
                Ui.ShowMatch(row.FolderText, Path.GetDirectoryName(row.Relative), query);
                if (Shown(row)) _list.Items.Add(row.View);
            }
            ShowSortArrows();
            UpdateSummary();
        }

        // Kept in view by the search box (all files when it is empty).
        private bool Shown(Row row)
        {
            string query = _searchBox.Text.Trim();
            return query.Length == 0 || Ui.FindFolded(row.Relative, query) >= 0;
        }

        private void ShowSortArrows()
        {
            for (int column = SortName; column <= SortStatus; column++)
            {
                bool active = column == _sortColumn;
                _sortUp[column].Fill = active && !_sortDescending ? Ui.Text : Ui.Faint;
                _sortDown[column].Fill = active && _sortDescending ? Ui.Text : Ui.Faint;
                _headerTitles[column].Foreground = active ? Ui.Text : Ui.Muted;
            }
        }

        private Grid BuildRow(Row row)
        {
            var g = MakeColumns(false);
            g.MinHeight = 42;
            g.Background = Brushes.Transparent; // whole row reacts to double-click
            row.Check.Click += (s, e) =>
            {
                ShowSelection(row);
                UpdateSummary();
            };
            System.Windows.Automation.AutomationProperties.SetName(row.Check, System.IO.Path.GetFileName(row.Path));
            Grid.SetColumn(row.Check, 0);
            g.Children.Add(row.Check);

            var name = new DockPanel { Margin = new Thickness(4, 4, 6, 4), VerticalAlignment = VerticalAlignment.Center, ToolTip = row.Path + "\nNhấp đúp để mở file" };
            ImageSource icon = FileIcon(row.Path);
            FrameworkElement iconView = icon != null
                ? (FrameworkElement)new Image { Source = icon, Width = 16, Height = 16 }
                : Ui.Icon(FilePrinter.IsExcel(row.Path) ? Glyph.Excel : FilePrinter.IsPdf(row.Path) ? Glyph.OpenFile : Glyph.Word, 14, Ui.Blue);
            RenderOptions.SetBitmapScalingMode(iconView, BitmapScalingMode.HighQuality);
            iconView.Margin = new Thickness(0, 0, 9, 0);
            iconView.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(iconView, Dock.Left);
            name.Children.Add(iconView);
            var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            row.NameText.Text = Path.GetFileName(row.Path);
            row.FolderText.Text = Path.GetDirectoryName(row.Relative);
            if (row.FolderText.Text.Length == 0) row.FolderText.Visibility = Visibility.Collapsed;
            texts.Children.Add(row.NameText);
            texts.Children.Add(row.FolderText);
            name.Children.Add(texts);
            Grid.SetColumn(name, 1);
            g.Children.Add(name);

            Grid.SetColumn(row.SheetsText, 2);
            g.Children.Add(row.SheetsText);
            Grid.SetColumn(row.PagesText, 3);
            g.Children.Add(row.PagesText);
            Grid.SetColumn(row.Status, 4);
            g.Children.Add(row.Status);

            g.MouseLeftButtonDown += (s, e) =>
            {
                if (e.ClickCount != 2) return;
                try { Process.Start(row.Path); }
                catch (Exception ex) { Ui.Alert(_owner, "Không mở được file:\n" + ex.Message, "In hàng loạt", "warning"); }
            };
            return g;
        }

        internal static ImageSource FileIcon(string path)
        {
            string kind = FilePrinter.IsExcel(path) ? "excel" : FilePrinter.IsPdf(path) ? "pdf" : PdfJoin.IsImage(path) ? Path.GetExtension(path).ToLowerInvariant() : "word";
            ImageSource icon;
            if (Icons.TryGetValue(kind, out icon)) return icon;
            try
            {
                icon = kind == "excel" ? Ui.FromDrawingIcon(AppIcons.ForProgram("EXCEL.EXE", 16))
                    : kind == "word" ? Ui.FromDrawingIcon(AppIcons.ForProgram("WINWORD.EXE", 16))
                    : Ui.FromDrawingIcon(System.Drawing.Icon.ExtractAssociatedIcon(path)); // whatever program opens PDFs (or this picture type) here
            }
            catch (Exception) { icon = null; }
            Icons[kind] = icon;
            return icon;
        }

        private static void SetStatus(Row row, string text, SolidColorBrush brush)
        {
            row.Status.Text = text;
            row.Status.Foreground = brush;
            row.Status.ToolTip = text.Length > 45 ? text : null;
            row.Unreadable = false; // a read failure says so after this call
            row.Rank = brush == Ui.Red ? 0 : brush == Ui.Amber ? 1 : brush == Ui.Blue ? 2 : brush == Ui.Green ? 4 : 3;
        }

        // Not printed yet: "Chờ in" when ticked, otherwise say plainly that it will not print.
        private static void Waiting(Row row) { SetStatus(row, row.Selected ? "Chờ in" : NotPrinted, Ui.Muted); }

        // On (un)ticking, only a file still waiting or stopped changes label; printed and failed ones keep their result.
        private static void ShowSelection(Row row)
        {
            if (row.Rank == 3 || row.Status.Text == StoppedText) Waiting(row);
        }

        private const string StoppedText = "Đã dừng, chưa in";

        private static void ShowPages(Row row, int pages)
        {
            row.Pages = pages;
            row.PagesText.Text = pages >= 0 ? pages.ToString() : pages == CountFailed ? "—" : "…";
        }

        // 0 for Word and PDF, which have no sheets.
        private static void ShowSheets(Row row, int sheets)
        {
            row.Sheets = sheets;
            row.SheetsText.Text = sheets > 0 ? sheets.ToString() : sheets == NotCounted ? "…" : "—";
            row.SheetsText.ToolTip = sheets == 0 ? "Chỉ file Excel mới có sheet" : null;
        }

        private void UpdateSummary()
        {
            int selected = 0, pages = 0, paper = 0, unknown = 0, errors = 0, unreadable = 0, shown = 0, shownSelected = 0;
            int copies = _copies.Value;
            // The sheet box only means something with Excel files listed, and not while they are read or printed.
            _sheetsFrame.IsEnabled = !_printing && !_counting && _rows.Exists(r => FilePrinter.IsExcel(r.Path));
            _sheetsFrame.Opacity = _sheetsFrame.IsEnabled ? 1 : 0.45;
            _pagesFrame.IsEnabled = !_printing && !_counting && _rows.Count > 0; // the most pages is known only once read
            _pagesFrame.Opacity = _pagesFrame.IsEnabled ? 1 : 0.45;
            foreach (Row row in _rows)
            {
                if (Shown(row)) { shown++; if (row.Selected) shownSelected++; }
                if (row.Unreadable) unreadable++; // ticked or not: reading is not printing
                if (!row.Selected) continue;
                if (row.Rank == 0 && !row.Unreadable) errors++;
                selected++;
                if (row.Pages < 0) { if (row.Pages == NotCounted) unknown++; continue; } // failed files show in the retry button instead
                int printed = FilePrinter.Chosen(_onlyPages, row.Pages);
                pages += printed;
                paper += TwoSided ? (printed + 1) / 2 : printed; // each file is its own job, so it starts on a fresh sheet
            }
            _syncing = true;
            _selectAll.IsChecked = shown > 0 && shownSelected == shown;
            _syncing = false;

            _retryBtn.Visibility = !_printing && errors > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (errors > 0) Ui.SetButtonContent(_retryBtn, "In lại " + errors + " file lỗi", Glyph.Sync);
            _rereadBtn.Visibility = !_printing && !_counting && unreadable > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (unreadable > 0) Ui.SetButtonContent(_rereadBtn, "Đọc lại " + unreadable + " file lỗi", Glyph.Sync);
            int left = _resumable && !_printing ? ResumeRows().Count : 0;
            _resumeBtn.Visibility = left > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (left > 0) Ui.SetButtonContent(_resumeBtn, "Tiếp tục in (" + left + " file)", Glyph.Play);
            string printText = left > 0 ? "In lại từ đầu" : "In";
            if (!printText.Equals(_printBtn.Tag)) { Ui.SetButtonContent(_printBtn, printText, Glyph.Print); _printBtn.Tag = printText; }

            if (_rows.Count == 0)
            {
                _summary.Text = _folderSpinner.Visibility == Visibility.Visible ? "Đang đọc danh sách file…"
                    : _sources.Count == 0 ? "Chọn hoặc kéo thả file, thư mục Excel, Word, PDF cần in"
                    : "Không có file Excel (.xls, .xlsx, .xlsm, .xlsb), Word (.doc, .docx, .docm) hay PDF trong mục đã chọn";
                return;
            }
            _summary.Text = (shown < _rows.Count ? "Tìm thấy " + shown + "/" : "") + _rows.Count + " file · đã chọn " + selected + " · " + pages + " trang"
                + (copies > 1 ? " × " + copies + " bản" : "")
                + " · khoảng " + paper * copies + " tờ giấy"
                + (unknown == 0 ? "" : _counting ? " (đang đọc số trang…)" : " (" + unknown + " file chưa rõ số trang)");
        }

        // ---------- Background work (one STA thread at a time; Office needs STA) ----------

        private void RunWorker(Action<CancellationToken> body)
        {
            Thread previous = _worker;
            if (_cancel != null) _cancel.Cancel();
            var cancel = new CancellationTokenSource();
            _cancel = cancel;
            var thread = new Thread(() =>
            {
                if (previous != null) previous.Join(); // let the earlier run close its Office first
                if (!cancel.IsCancellationRequested) body(cancel.Token);
            }) { IsBackground = true, Name = "Batch print" };
            thread.SetApartmentState(ApartmentState.STA);
            _worker = thread;
            thread.Start();
        }

        private void StopWorker()
        {
            if (_cancel != null) _cancel.Cancel();
        }

        private void ResetCounts()
        {
            _resumable = false; // every status is back to waiting
            foreach (Row row in _rows) { ShowPages(row, NotCounted); Waiting(row); } // sheet counts stay: printer, paper or sheet choice do not change them
            StartCount();
        }

        // Reads the page count of every file not counted yet, showing it row by row and on the progress bar.
        private void StartCount()
        {
            PrinterInfo printer = SelectedPrinter;
            var rows = new List<Row>();
            foreach (Row row in _rows) if (row.Pages == NotCounted) rows.Add(row);
            if (_printing || printer == null || rows.Count == 0) { StopWorker(); _counting = false; UpdateSummary(); return; }
            PaperChoice paper = SelectedPaper;
            HashSet<int> onlySheets = _onlySheets;
            _counting = true;
            _progress.Maximum = rows.Count;
            _progress.Value = 0;
            _progressText.Text = "Đang đọc số trang 0/" + rows.Count + " file";
            _currentText.Foreground = Ui.Muted;
            UpdateSummary();
            RunWorker(cancel =>
            {
                int next = -1, done = 0;
                // Opening a workbook costs Excel about a second, so a few hidden instances read files side by side.
                int workers = Math.Max(1, Math.Min(rows.Count, Math.Min(3, Environment.ProcessorCount - 1))); // a 4th was no faster
                var threads = new List<Thread>();
                for (int w = 0; w < workers; w++)
                {
                    var thread = new Thread(() =>
                    {
                        try
                        {
                            using (var files = new FilePrinter(printer.Name, paper) { OnlySheets = onlySheets })
                            {
                                int i;
                                while (!cancel.IsCancellationRequested && (i = Interlocked.Increment(ref next)) < rows.Count)
                                {
                                    Row row = rows[i];
                                    Post(() =>
                                    {
                                        if (cancel.IsCancellationRequested) return; // stopped meanwhile (folder cleared, printer changed…)
                                        SetStatus(row, "Đang đọc số trang…", Ui.Blue);
                                        _currentText.Text = row.Relative;
                                        _list.ScrollIntoView(row.View);
                                    });
                                    int pages = CountFailed, sheets = CountFailed;
                                    string error = null;
                                    try { pages = files.CountPages(row.Path); sheets = files.Sheets; }
                                    catch (Exception ex) { error = ex.Message; }
                                    int doneNow = Interlocked.Increment(ref done);
                                    Post(() =>
                                    {
                                        if (cancel.IsCancellationRequested) return; // a stale result must not move the progress bar back
                                        ShowPages(row, pages);
                                        ShowSheets(row, sheets);
                                        if (error != null) { SetStatus(row, "Không đọc được file: " + error, Ui.Red); row.Unreadable = true; }
                                        else if (pages == 0) SetStatus(row, onlySheets != null && sheets > 0 ? "Không có sheet cần in" : "Không có nội dung để in", Ui.Amber);
                                        else Waiting(row);
                                        _progress.Value = doneNow;
                                        _progressText.Text = "Đang đọc số trang " + doneNow + "/" + rows.Count + " file";
                                        UpdateSummary();
                                    });
                                }
                            }
                        }
                        catch (Exception) { } // a worker that fails leaves its files at "…"; the others carry on
                    }) { IsBackground = true, Name = "Count pages" };
                    thread.SetApartmentState(ApartmentState.STA);
                    threads.Add(thread);
                    thread.Start();
                }
                foreach (Thread thread in threads) thread.Join();
                bool finished = done == rows.Count;
                Post(() =>
                {
                    if (_cancel != null && _cancel.Token != cancel) return; // a newer run owns the progress line
                    _counting = false;
                    if (!_printing)
                    {
                        _progressText.Text = finished ? "Đã đọc xong số trang " + rows.Count + " file" : "Tiến trình";
                        if (!finished) _progress.Value = 0;
                        _currentText.Text = "";
                    }
                    foreach (Row row in rows) if (row.Rank == 2) Waiting(row); // reading cut short
                    UpdateSummary();
                });
            });
        }

        // ---------- Printing ----------

        // The ticked files that the last full print did not get to (or that failed in it), in print order.
        private List<Row> ResumeRows()
        {
            var rows = new List<Row>();
            if (_lastRun != null) foreach (Row row in _lastRun) if (row.Selected && row.Rank != 4 && row.Pages != 0) rows.Add(row);
            return rows;
        }

        // only = null prints every ticked file from the top; verb starts the confirmation ("In", "Tiếp tục in"…).
        private void StartPrint(List<Row> only, string verb)
        {
            if (_printing) return;
            PrinterInfo printer = SelectedPrinter;
            if (printer == null) { Ui.Alert(_owner, "Máy chưa cài máy in nào.", "In hàng loạt", "warning"); return; }
            var targets = new List<Row>();
            int knownPages = 0;
            foreach (Row row in only ?? _rows) if (row.Selected) { targets.Add(row); if (row.Pages > 0) knownPages += FilePrinter.Chosen(_onlyPages, row.Pages); }
            if (targets.Count == 0) { Ui.Alert(_owner, "Hãy tích chọn ít nhất một file để in.", "In hàng loạt", "warning"); return; }

            var sides = (DuplexChoice)_sidesBox.SelectedIndex;
            string sidesText = (string)((ComboBoxItem)_sidesBox.SelectedItem).Content;
            PaperChoice paper = SelectedPaper;
            var options = new PrintOptions
            {
                Copies = _copies.Value,
                Collate = _copies.Value == 1 || _collateBox.SelectedIndex == 0,
                SheetPerPaper = TwoSided && _sheetPerPaper.IsChecked == true,
                Sides = sides
            };
            var trayItem = (ComboBoxItem)_trayBox.SelectedItem;
            var tray = trayItem == null ? null : trayItem.Tag as System.Drawing.Printing.PaperSource;
            string trayText = tray == null ? TrayDefault : tray.SourceName;
            if (tray != null) options.Tray = (short)tray.RawKind;
            string message = verb + " " + targets.Count + " file" + (knownPages > 0 ? " (" + knownPages + " trang)" : "")
                + (options.Copies > 1 ? ", mỗi file " + options.Copies + " bản" + (options.Collate ? " xếp bộ" : " không xếp bộ") : "")
                + "?\n\nMáy in: " + printer.Name + "\nKiểu in: " + sidesText + "\nKhổ giấy: " + paper.Name + "\nKhay giấy: " + trayText
                + (_onlySheets != null ? "\nChỉ in sheet Excel: " + _sheetsApplied : "")
                + (_onlyPages != null ? "\nChỉ in trang: " + _pagesApplied : "")
                + (options.SheetPerPaper ? "\nSheet mới luôn bắt đầu tờ mới" : "");
            if (!Ui.Confirm(_owner, message, "In hàng loạt", false, "In", "Hủy")) return;

            _printing = true;
            _counting = false;
            _resumable = false;
            _stopBtn.IsEnabled = true;
            UpdateOptions();
            if (only == null)
            {
                _lastRun = targets;
                foreach (Row row in _rows) if (!row.Selected && row.Rank != 0) Waiting(row); // unticked: "Không in", whatever an earlier run said
            }
            foreach (Row row in _rows) if (row.Rank == 2) Waiting(row); // a page count cut short by printing
            foreach (Row row in targets) Waiting(row);
            UpdateSummary();
            _progress.Maximum = targets.Count;
            _progress.Value = 0;
            _progressText.Text = "Đang in 0/" + targets.Count + " file";
            _currentText.Text = "Đang chuẩn bị máy in…";
            _currentText.Foreground = Ui.Muted;
            var known = new int[targets.Count]; // read here: Row fields belong to the UI thread
            for (int i = 0; i < targets.Count; i++) known[i] = targets[i].Pages;
            HashSet<int> onlySheets = _onlySheets, onlyPages = _onlyPages;
            RunWorker(cancel => PrintAll(printer.Name, paper, sidesText, trayText, options, onlySheets, onlyPages, targets, known, cancel));
        }

        private void PrintAll(string printer, PaperChoice paper, string sidesText, string trayText, PrintOptions options, HashSet<int> onlySheets, HashSet<int> onlyPages, List<Row> targets, int[] known, CancellationToken cancel)
        {
            int printed = 0, failed = 0, skipped = 0, sheets = 0, done = 0;
            bool aborted = false;
            string notice = null;
            DuplexOverride duplex = null;
            try
            {
                if (options.ChangesPrinter)
                {
                    try
                    {
                        duplex = DuplexOverride.Apply(printer, options.Sides, options.Tray);
                        if (!duplex.DuplexAccepted) notice = "Driver máy in không nhận chế độ «" + sidesText + "», máy in theo cài đặt của nó.";
                        else if (!duplex.TrayAccepted) notice = "Driver máy in không nhận khay «" + trayText + "» làm mặc định, Excel có thể lấy giấy theo cài đặt của máy in.";
                    }
                    catch (Exception ex)
                    {
                        // The user asked for a specific mode or tray: printing the wrong way would waste paper, so stop here.
                        string reason = "Chưa in: không đổi được kiểu in hoặc khay giấy của máy in (" + ex.Message + ")";
                        Post(() => { foreach (Row row in targets) SetStatus(row, reason, Ui.Red); });
                        failed = targets.Count;
                        return;
                    }
                }

                using (var files = new FilePrinter(printer, paper) { OnlySheets = onlySheets, OnlyPages = onlyPages })
                {
                    for (int i = 0; i < targets.Count; i++)
                    {
                        Row row = targets[i];
                        if (cancel.IsCancellationRequested || aborted)
                        {
                            Post(() => SetStatus(row, StoppedText, Ui.Amber));
                            skipped++;
                            continue;
                        }
                        if (known[i] == 0 || (known[i] > 0 && FilePrinter.Chosen(onlyPages, known[i]) == 0))
                        {
                            string reason = known[i] == 0 ? "Bỏ qua: không có nội dung để in" : NoChosenPage;
                            Post(() => SetStatus(row, reason, Ui.Amber));
                            skipped++;
                            continue;
                        }
                        int number = i + 1;
                        Post(() =>
                        {
                            SetStatus(row, "Đang mở file…", Ui.Blue);
                            _currentText.Text = "Đang in " + number + "/" + targets.Count + ": " + row.Relative;
                            _list.ScrollIntoView(row.View);
                        });
                        string text;
                        SolidColorBrush brush;
                        int pages = NotCounted;
                        try
                        {
                            pages = files.Print(row.Path, options, known[i], status => Post(() => SetStatus(row, status, Ui.Blue)), cancel);
                            if (pages == 0) { text = onlyPages != null ? NoChosenPage : "Bỏ qua: không có nội dung để in"; brush = Ui.Amber; skipped++; }
                            else
                            {
                                text = "✓ Đã in " + pages + " trang" + (options.Copies > 1 ? " × " + options.Copies + " bản" : "");
                                brush = Ui.Green;
                                printed++;
                                sheets += pages * options.Copies;
                            }
                        }
                        catch (OperationCanceledException) { text = "Đã dừng giữa chừng, file chỉ in được một phần"; brush = Ui.Amber; skipped++; }
                        catch (PrintNotSentException ex)
                        {
                            // Cancelling a "Save as" prompt means stop, not "ask again for every file".
                            text = "Chưa in: " + ex.Message;
                            brush = Ui.Red;
                            failed++;
                            aborted = true;
                            notice = "Đã dừng vì lệnh in bị hủy.";
                        }
                        catch (Exception ex) { text = "Không in được: " + ex.Message; brush = Ui.Red; failed++; }
                        done++;
                        int doneNow = done;
                        Post(() =>
                        {
                            if (pages >= 0) ShowPages(row, pages);
                            SetStatus(row, text, brush);
                            _progress.Value = doneNow;
                            _progressText.Text = "Đang in " + doneNow + "/" + targets.Count + " file";
                        });
                    }
                }
            }
            catch (Exception ex) { notice = (notice == null ? "" : notice + " ") + "Lỗi: " + ex.Message; }
            finally
            {
                if (duplex != null)
                {
                    try { duplex.Dispose(); }
                    catch (Exception ex) { notice = (notice == null ? "" : notice + " ") + "Chưa trả lại được cài đặt 1/2 mặt của máy in (" + ex.Message + "), V-TOOL sẽ thử lại lần mở sau."; }
                }
                string summary = "Đã in " + printed + "/" + targets.Count + " file · " + sheets + " trang"
                    + (failed > 0 ? " · " + failed + " lỗi" : "") + (skipped > 0 ? " · " + skipped + " chưa in" : "");
                string extra = notice;
                bool clean = failed == 0 && skipped == 0 && extra == null;
                bool stopped = aborted || cancel.IsCancellationRequested;
                Post(() => FinishPrint(summary, extra, clean, stopped));
            }
        }

        private void FinishPrint(string summary, string notice, bool clean, bool stopped)
        {
            _printing = false;
            _resumable = stopped; // offers "Tiếp tục in" for the files that run did not reach
            _stopBtn.IsEnabled = false;
            _progressText.Text = summary;
            _currentText.Text = notice ?? (clean ? "Xong. Lệnh in đã gửi hết sang máy in." : "Xem cột Tình trạng để biết file nào chưa in được.");
            _currentText.Foreground = notice != null ? Ui.Amber : Ui.Muted;
            UpdateOptions();
            UpdateSummary();
            if (Finished != null) Finished();
        }

        public void Dispose()
        {
            _queueTimer.Stop();
            StopWorker();
            Thread worker = _worker;
            // Give the current file time to finish, so Office closes and the printer setting is put back.
            if (worker != null) worker.Join(TimeSpan.FromSeconds(20));
        }
    }
}

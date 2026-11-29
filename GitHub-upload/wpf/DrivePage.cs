using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;

namespace VietDang.VTool.Wpf
{
    internal sealed class DrivePage : UserControl, IDisposable
    {
        private enum TransferStatus { Waiting, Active, Saved, Failed }

        private sealed class TransferJob
        {
            internal readonly DriveItem Item;
            internal readonly string Folder;
            internal TransferJob(DriveItem item, string folder) { Item = item; Folder = folder; }
        }

        private sealed class ItemView : INotifyPropertyChanged
        {
            internal readonly DriveItem Item;
            internal string Relative, SavedPath, TargetDirectory, Error;
            private bool _selected = true;
            private TransferStatus _status = TransferStatus.Waiting;
            private long _done, _total = -1;
            private double _speed;
            private ImageSource _fileIcon;

            internal ItemView(DriveItem item, string relative, ImageSource initialIcon)
            {
                Item = item;
                Relative = relative;
                _fileIcon = initialIcon;
            }

            public event PropertyChangedEventHandler PropertyChanged;
            private void Notify(string name) { if (PropertyChanged != null) PropertyChanged(this, new PropertyChangedEventArgs(name)); }

            public bool Selected { get { return _selected; } set { if (_selected != value) { _selected = value; Notify("Selected"); } } }
            public ImageSource FileIcon { get { return _fileIcon; } internal set { if (_fileIcon != value) { _fileIcon = value; Notify("FileIcon"); } } }
            internal TransferStatus Status { get { return _status; } set { _status = value; NotifyAll(); } }
            internal long Done { get { return _done; } set { _done = value; NotifyAll(); } }
            internal long Total { get { return _total; } set { _total = value; NotifyAll(); } }
            internal double Speed { get { return _speed; } set { _speed = value; NotifyAll(); } }

            internal void NotifyAll()
            {
                Notify("SizeText"); Notify("StatusText"); Notify("SpeedText");
                Notify("ProgressPercent"); Notify("ShowProgress"); Notify("StatusBrush");
                Notify("CanOpenFolder"); Notify("RowHighlight");
            }

            public string Name { get { return Item.SaveName; } }
            public string RelativePath { get { return Relative; } }
            public string SizeText { get { return _total >= 0 ? FormatBytes(_total) : _done > 0 ? FormatBytes(_done) : "—"; } }
            public double ProgressPercent { get { return _total > 0 ? Math.Min(100.0, 100.0 * _done / _total) : (_status == TransferStatus.Saved ? 100.0 : 0.0); } }
            public Visibility ShowProgress { get { return _status == TransferStatus.Active ? Visibility.Visible : Visibility.Collapsed; } }
            public Visibility CanOpenFolder { get { return SavedPath != null ? Visibility.Visible : Visibility.Collapsed; } }
            public Brush RowHighlight { get { return _status == TransferStatus.Active ? Ui.BlueSoft : Brushes.Transparent; } }

            public string StatusText
            {
                get
                {
                    if (_status == TransferStatus.Saved) return "● Đã tải";
                    if (_status == TransferStatus.Failed) return "● Lỗi tải";
                    if (_status == TransferStatus.Active) return _total > 0 ? "Đang tải " + (int)Math.Round(ProgressPercent) + "%" : "Đang tải…";
                    return "● Chờ tải";
                }
            }

            public string SpeedText
            {
                get { return _status == TransferStatus.Active && _speed > 0 ? FormatBytes((long)_speed) + "/s" : ""; }
            }

            public SolidColorBrush StatusBrush
            {
                get
                {
                    if (_status == TransferStatus.Saved) return Ui.Green;
                    if (_status == TransferStatus.Failed) return Ui.Red;
                    if (_status == TransferStatus.Active) return Ui.Blue;
                    return Ui.Muted;
                }
            }
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr ShellExecute(IntPtr hwnd, string lpOperation, string lpFile, string lpParameters, string lpDirectory, int nShowCmd);

        private static readonly Dictionary<string, ImageSource> DriveIconCache = new Dictionary<string, ImageSource>(StringComparer.OrdinalIgnoreCase);
        private static ImageSource _fallbackFolderIcon, _fallbackFileIcon;

        private readonly Window _owner;
        private readonly TextBox _linkBox = new TextBox { BorderThickness = new Thickness(0), Background = Brushes.Transparent, FontSize = 13.5, VerticalContentAlignment = VerticalAlignment.Center };
        private readonly TextBlock _linkPlaceholder = new TextBlock { Text = "Dán link tệp hoặc thư mục Google Drive…", Foreground = Ui.Faint, FontSize = 13.5, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
        private readonly Button _pasteBtn, _clearLinkBtn, _readBtn, _chooseBtn, _openBtn;
        private readonly TextBlock _destText = new TextBlock { Text = SavedFolder == "" ? "Chưa chọn thư mục lưu" : SavedFolder, Foreground = SavedFolder == "" ? Ui.Muted : Ui.Text, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };

        private readonly TextBox _filterBox = new TextBox { BorderThickness = new Thickness(0), Background = Brushes.Transparent, FontSize = 12.5, VerticalContentAlignment = VerticalAlignment.Center };
        private readonly TextBlock _filterPlaceholder = new TextBlock { Text = "Tìm thư mục hoặc tệp…", Foreground = Ui.Faint, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
        private readonly Button _clearFilterBtn;
        private readonly TreeView _tree = new TreeView { BorderThickness = new Thickness(0), Background = Ui.Surface, Padding = new Thickness(4) };
        private readonly TextBlock _treeCount = new TextBlock { FontSize = 11, Foreground = Ui.Muted };
        private readonly TextBlock _summary = new TextBlock { Text = "Chưa đọc link", FontSize = 11.5, Foreground = Ui.Muted, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        private readonly System.Windows.Shapes.Ellipse _summaryDot = new System.Windows.Shapes.Ellipse { Width = 6, Height = 6, Fill = Ui.Faint, Margin = new Thickness(0, 0, 7, 0), VerticalAlignment = VerticalAlignment.Center };

        private readonly Image _listHeaderIcon = new Image { Width = 16, Height = 16, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center, Stretch = Stretch.Uniform };
        private readonly TextBlock _listTitle = new TextBlock { Text = "Danh sách tệp", FontWeight = FontWeights.SemiBold, FontSize = 13.5, Foreground = Ui.Text, TextTrimming = TextTrimming.CharacterEllipsis };
        private readonly TextBlock _listSummary = new TextBlock { FontSize = 11, Foreground = Ui.Muted };
        private readonly Button _viewErrorsBtn, _retryBtn, _downloadFolderBtn;
        private readonly CheckBox _selectAllBox = new CheckBox { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, Cursor = Cursors.Hand };
        private readonly ListBox _fileList = new ListBox { BorderThickness = new Thickness(0), Background = Ui.Surface, HorizontalContentAlignment = HorizontalAlignment.Stretch };
        private readonly TextBlock _selectedSummary = new TextBlock { Text = "", FontSize = 11.5, Foreground = Ui.Muted, VerticalAlignment = VerticalAlignment.Center };

        private readonly TextBlock _overallText = new TextBlock { Text = "Tiến trình tổng", FontWeight = FontWeights.SemiBold, FontSize = 13, Foreground = Ui.Text };
        private readonly TextBlock _estimateText = new TextBlock { FontSize = 11.5, Foreground = Ui.Muted, HorizontalAlignment = HorizontalAlignment.Right };
        private readonly TranslateTransform _progressOffset = new TranslateTransform();
        private readonly Border _progressFill = new Border { Background = Ui.Blue, CornerRadius = new CornerRadius(4), HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
        private readonly Border _progressTrack;
        private readonly TextBlock _bytesText = new TextBlock { FontSize = 11.5, Foreground = Ui.Muted };
        private readonly TextBlock _currentText = new TextBlock { FontSize = 11.5, Foreground = Ui.Body, TextTrimming = TextTrimming.CharacterEllipsis };
        private readonly CheckBox _multiThread = new FluentToggle { Content = "Tải đa luồng", IsChecked = AppSetting.Get("DriveMultiThread", 1) == 1, Margin = new Thickness(0, 0, 10, 0) };
        private readonly Button _downloadBtn, _pauseBtn, _cancelBtn;

        private readonly Dictionary<DriveItem, ItemView> _views = new Dictionary<DriveItem, ItemView>();
        private readonly Dictionary<DriveItem, FrameworkElement> _visibleRows = new Dictionary<DriveItem, FrameworkElement>();
        private readonly List<DriveItem> _allFiles = new List<DriveItem>();
        private readonly List<DriveItem> _visibleFiles = new List<DriveItem>();
        private readonly List<ItemView> _activeDownloads = new List<ItemView>();

        private DriveItem _root;
        private string _folder = SavedFolder, _lastSavedFolder;
        private static string SavedFolder { get { string f = AppSetting.Get("DriveFolder", ""); return f != "" && System.IO.Directory.Exists(f) ? f : ""; } }
        private CancellationTokenSource _operation, _iconOperation;
        private DriveQueue _queue;
        private bool _inspecting, _downloading, _disposed, _syncingSelectAll, _marqueeActive;
        private int _totalBatch, _doneBatch, _failedBatch;
        private long _batchDoneBytes, _batchTotalBytes;
        private double _batchSpeed;

        internal event Action Finished;
        internal bool Busy { get { return _inspecting || _downloading; } }

        internal DrivePage(Window owner)
        {
            _owner = owner;
            EnsureFallbackIcons();
            RenderOptions.SetBitmapScalingMode(_listHeaderIcon, BitmapScalingMode.HighQuality);
            _listHeaderIcon.Source = GetCachedIcon("application/vnd.google-apps.folder", true);

            _pasteBtn = Ui.MakeButton("Dán", Glyph.Paste, "SecondaryButton", 34);
            _clearLinkBtn = Ui.MakeButton("", Glyph.Close, "SecondaryButton", 34); _clearLinkBtn.ToolTip = "Xóa link";
            _readBtn = Ui.MakeButton("Đọc link", Glyph.Sync, "PrimaryButton", 34, 100);
            _chooseBtn = Ui.MakeButton("Chọn thư mục", Glyph.Folder, "SecondaryButton", 30);
            _openBtn = Ui.MakeButton("Mở thư mục", Glyph.OpenNew, "SecondaryButton", 30);

            _clearFilterBtn = new Button { Style = (Style)Ui.Resources["GhostIconButton"], Content = Ui.Icon(Glyph.Close, 10, Ui.Muted), Width = 24, Height = 24, ToolTip = "Xóa từ khóa", Visibility = Visibility.Collapsed };

            _viewErrorsBtn = Ui.MakeButton("Xem tệp lỗi", Glyph.Info, "DangerButton", 28);
            _retryBtn = Ui.MakeButton("Tải lại lỗi", Glyph.Sync, "DangerButton", 28); _retryBtn.Visibility = Visibility.Collapsed;
            _downloadFolderBtn = Ui.MakeButton("Tải thư mục đang xem", Glyph.Download, "PrimaryButton", 28);

            _downloadBtn = Ui.MakeButton("Tải xuống", Glyph.Download, "SuccessButton", 36, 114);
            _pauseBtn = Ui.MakeButton("Tạm dừng", Glyph.Pause, "SecondaryButton", 36, 96);
            _cancelBtn = Ui.MakeButton("Hủy bỏ", Glyph.Stop, "DangerButton", 36, 86);

            _progressFill.RenderTransform = _progressOffset;
            _progressTrack = new Border
            {
                Height = 7,
                CornerRadius = new CornerRadius(4),
                Background = Ui.Divider,
                Margin = new Thickness(0, 6, 0, 5),
                ClipToBounds = true,
                Child = _progressFill
            };
            _progressTrack.SizeChanged += (s, e) =>
            {
                if (_marqueeActive) SetProgressMarquee(true);
                else UpdateOverallBar();
            };

            var root = new Grid { Margin = new Thickness(12, 12, 14, 12) };
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            // 1. Header
            var header = Ui.MakePageHeader(Glyph.Download, "Tải Google Drive",
                "Chỉ hỗ trợ link Google Drive đã bật quyền «Bất kỳ ai có đường liên kết».", null, Ui.MakeDriveLogo(22));
            Grid.SetRow(header, 0);
            root.Children.Add(header);

            // 2. Source card (link + destination folder)
            var sourceStack = new StackPanel();
            var linkRow = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            linkRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            linkRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            linkRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            linkRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var linkField = new Border
            {
                Background = Ui.Subtle,
                BorderBrush = Ui.Border,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Height = 36,
                Padding = new Thickness(10, 0, 10, 0)
            };
            var lfGrid = new Grid();
            lfGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(26) });
            lfGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var driveLogo = Ui.MakeDriveLogo(18);
            driveLogo.HorizontalAlignment = HorizontalAlignment.Left;
            Grid.SetColumn(driveLogo, 0);
            Grid.SetColumn(_linkPlaceholder, 1);
            Grid.SetColumn(_linkBox, 1);
            lfGrid.Children.Add(driveLogo);
            lfGrid.Children.Add(_linkPlaceholder);
            lfGrid.Children.Add(_linkBox);
            linkField.Child = lfGrid;
            _linkBox.GotKeyboardFocus += (s, e) => { linkField.BorderBrush = Ui.Blue; linkField.Background = Ui.Surface; };
            _linkBox.LostKeyboardFocus += (s, e) => { linkField.BorderBrush = Ui.Border; linkField.Background = Ui.Subtle; };

            _pasteBtn.Margin = new Thickness(6, 0, 0, 0);
            _clearLinkBtn.Margin = new Thickness(6, 0, 0, 0);
            _readBtn.Margin = new Thickness(6, 0, 0, 0);
            Grid.SetColumn(linkField, 0); Grid.SetColumn(_pasteBtn, 1); Grid.SetColumn(_clearLinkBtn, 2); Grid.SetColumn(_readBtn, 3);
            linkRow.Children.Add(linkField); linkRow.Children.Add(_pasteBtn); linkRow.Children.Add(_clearLinkBtn); linkRow.Children.Add(_readBtn);
            sourceStack.Children.Add(linkRow);

            var destRow = new Grid();
            destRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            destRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            destRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            destRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var destLabel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 10, 0) };
            var fIcon = Ui.Icon(Glyph.Folder, 13, Ui.Blue); fIcon.Margin = new Thickness(0, 0, 6, 0);
            destLabel.Children.Add(fIcon);
            destLabel.Children.Add(new TextBlock { Text = "Thư mục lưu", FontSize = 12, Foreground = Ui.Body, VerticalAlignment = VerticalAlignment.Center });
            var destBox = new Border { Background = Ui.Subtle, BorderBrush = Ui.Divider, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(7), Height = 30, Padding = new Thickness(10, 0, 10, 0), Child = _destText };
            _chooseBtn.Margin = new Thickness(8, 0, 0, 0);
            _openBtn.Margin = new Thickness(6, 0, 0, 0);
            Grid.SetColumn(destLabel, 0); Grid.SetColumn(destBox, 1); Grid.SetColumn(_chooseBtn, 2); Grid.SetColumn(_openBtn, 3);
            destRow.Children.Add(destLabel); destRow.Children.Add(destBox); destRow.Children.Add(_chooseBtn); destRow.Children.Add(_openBtn);
            sourceStack.Children.Add(destRow);

            var sourceCard = Ui.MakeCard(sourceStack, new Thickness(12, 10, 12, 10), new Thickness(0, 0, 0, 10));
            Grid.SetRow(sourceCard, 1);
            root.Children.Add(sourceCard);

            // 3. Workspace: Resizable Left Folder Tree + GridSplitter + Right File List
            var workspace = new Grid { Margin = new Thickness(0, 0, 0, 10) };
            workspace.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(33, GridUnitType.Star), MinWidth = 200 });
            workspace.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
            workspace.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(67, GridUnitType.Star), MinWidth = 340 });

            // Left: Tree Card
            var treeGrid = new Grid();
            treeGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(46) });
            treeGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            treeGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            treeGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(28) });

            var treeHeader = new Border { Background = Ui.Subtle, BorderBrush = Ui.Divider, BorderThickness = new Thickness(0, 0, 0, 1), CornerRadius = new CornerRadius(9, 9, 0, 0), Padding = new Thickness(10, 0, 8, 0) };
            var thDock = new DockPanel { VerticalAlignment = VerticalAlignment.Center };
            var treeBtns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var expBtn = Ui.MakeButton("", Glyph.ChevronDown, "SecondaryButton", 26); expBtn.ToolTip = "Mở rộng cây thư mục"; expBtn.Margin = new Thickness(0, 0, 4, 0);
            var colBtn = Ui.MakeButton("", Glyph.ChevronUp, "SecondaryButton", 26); colBtn.ToolTip = "Thu gọn cây thư mục";
            treeBtns.Children.Add(expBtn); treeBtns.Children.Add(colBtn);
            DockPanel.SetDock(treeBtns, Dock.Right);
            thDock.Children.Add(treeBtns);

            var thLeft = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var tlIc = Ui.Icon(Glyph.List, 13, Ui.Blue); tlIc.Margin = new Thickness(0, 0, 8, 0);
            var thTitles = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            thTitles.Children.Add(new TextBlock { Text = "Cây thư mục Drive", FontWeight = FontWeights.SemiBold, FontSize = 13, Foreground = Ui.Text });
            thTitles.Children.Add(_treeCount);
            thLeft.Children.Add(tlIc); thLeft.Children.Add(thTitles);
            thDock.Children.Add(thLeft);
            treeHeader.Child = thDock;
            Grid.SetRow(treeHeader, 0);
            treeGrid.Children.Add(treeHeader);

            var searchBox = new Border { Background = Ui.Subtle, BorderBrush = Ui.Border, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Height = 34, Margin = new Thickness(8, 8, 8, 6), Padding = new Thickness(8, 0, 4, 0) };
            var sbGrid = new Grid();
            sbGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(22) });
            sbGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            sbGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var sIcon = Ui.Icon(Glyph.Search, 12, Ui.Muted);
            Grid.SetColumn(sIcon, 0); Grid.SetColumn(_filterPlaceholder, 1); Grid.SetColumn(_filterBox, 1); Grid.SetColumn(_clearFilterBtn, 2);
            sbGrid.Children.Add(sIcon); sbGrid.Children.Add(_filterPlaceholder); sbGrid.Children.Add(_filterBox); sbGrid.Children.Add(_clearFilterBtn);
            searchBox.Child = sbGrid;
            _filterBox.GotKeyboardFocus += (s, e) => { searchBox.BorderBrush = Ui.Blue; searchBox.Background = Ui.Surface; };
            _filterBox.LostKeyboardFocus += (s, e) => { searchBox.BorderBrush = Ui.Border; searchBox.Background = Ui.Subtle; };
            Grid.SetRow(searchBox, 1);
            treeGrid.Children.Add(searchBox);

            Grid.SetRow(_tree, 2);
            treeGrid.Children.Add(_tree);

            var treeFooter = new Border { Background = Ui.Subtle, BorderBrush = Ui.Divider, BorderThickness = new Thickness(0, 1, 0, 0), CornerRadius = new CornerRadius(0, 0, 9, 9), Padding = new Thickness(10, 0, 10, 0) };
            var tfStack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            tfStack.Children.Add(_summaryDot); tfStack.Children.Add(_summary);
            treeFooter.Child = tfStack;
            Grid.SetRow(treeFooter, 3);
            treeGrid.Children.Add(treeFooter);

            var treeCard = Ui.MakeCard(treeGrid, new Thickness(0));
            Grid.SetColumn(treeCard, 0);
            workspace.Children.Add(treeCard);

            // Middle: Resizable horizontal GridSplitter
            var splitter = BuildWorkspaceSplitter();
            Grid.SetColumn(splitter, 1);
            workspace.Children.Add(splitter);

            // Right: File List Card
            var listGrid = new Grid();
            listGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(46) });
            listGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(32) });
            listGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            listGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(28) });

            var listHeader = new Border { Background = Ui.Subtle, BorderBrush = Ui.Divider, BorderThickness = new Thickness(0, 0, 0, 1), CornerRadius = new CornerRadius(9, 9, 0, 0), Padding = new Thickness(10, 0, 8, 0) };
            var lhDock = new DockPanel { VerticalAlignment = VerticalAlignment.Center };
            var listBtns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            _viewErrorsBtn.Margin = new Thickness(0, 0, 5, 0);
            _retryBtn.Margin = new Thickness(0, 0, 5, 0);
            listBtns.Children.Add(_viewErrorsBtn); listBtns.Children.Add(_retryBtn); listBtns.Children.Add(_downloadFolderBtn);
            DockPanel.SetDock(listBtns, Dock.Right);
            lhDock.Children.Add(listBtns);

            var lhLeft = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var lhTitles = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            lhTitles.Children.Add(_listTitle); lhTitles.Children.Add(_listSummary);
            lhLeft.Children.Add(_listHeaderIcon); lhLeft.Children.Add(lhTitles);
            lhDock.Children.Add(lhLeft);
            listHeader.Child = lhDock;
            Grid.SetRow(listHeader, 0);
            listGrid.Children.Add(listHeader);

            var fileHeader = BuildFileTableHeader();
            Grid.SetRow(fileHeader, 1);
            listGrid.Children.Add(fileHeader);

            ScrollViewer.SetHorizontalScrollBarVisibility(_fileList, ScrollBarVisibility.Disabled);
            _fileList.ItemContainerStyle = MakeFileRowStyle();
            Grid.SetRow(_fileList, 2);
            listGrid.Children.Add(_fileList);

            var listFooter = new Border { Background = Ui.Subtle, BorderBrush = Ui.Divider, BorderThickness = new Thickness(0, 1, 0, 0), CornerRadius = new CornerRadius(0, 0, 9, 9), Padding = new Thickness(10, 0, 10, 0), Child = _selectedSummary };
            Grid.SetRow(listFooter, 3);
            listGrid.Children.Add(listFooter);

            var listCard = Ui.MakeCard(listGrid, new Thickness(0));
            Grid.SetColumn(listCard, 2);
            workspace.Children.Add(listCard);

            Grid.SetRow(workspace, 2);
            root.Children.Add(workspace);

            // 4. Bottom Transfer Bar
            var transferGrid = new Grid();
            transferGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            transferGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(16) });
            transferGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var meter = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var mTop = new DockPanel();
            DockPanel.SetDock(_estimateText, Dock.Right);
            mTop.Children.Add(_estimateText);
            mTop.Children.Add(_overallText);
            meter.Children.Add(mTop);
            meter.Children.Add(_progressTrack);
            meter.Children.Add(_bytesText);
            meter.Children.Add(_currentText);
            Grid.SetColumn(meter, 0);
            transferGrid.Children.Add(meter);

            var tActions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            _multiThread.ToolTip = "Bật để tải tối đa 3 tệp cùng lúc. Tắt để tải lần lượt từng tệp.";
            _multiThread.Click += (s, e) => AppSetting.Set("DriveMultiThread", _multiThread.IsChecked == true ? 1 : 0);
            _downloadBtn.Margin = new Thickness(0, 0, 6, 0);
            _pauseBtn.Margin = new Thickness(0, 0, 6, 0);
            tActions.Children.Add(_multiThread);
            tActions.Children.Add(_downloadBtn);
            tActions.Children.Add(_pauseBtn);
            tActions.Children.Add(_cancelBtn);
            Grid.SetColumn(tActions, 2);
            transferGrid.Children.Add(tActions);

            var transferCard = Ui.MakeCard(transferGrid, new Thickness(14, 10, 14, 10));
            Grid.SetRow(transferCard, 3);
            root.Children.Add(transferCard);

            Content = root;

            // Events
            _linkBox.TextChanged += (s, e) =>
            {
                _linkPlaceholder.Visibility = _linkBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
                ResetTree();
                SetNotice("Sẵn sàng đọc link", Ui.Muted);
                UpdateActions();
            };
            _linkBox.KeyDown += (s, e) => { if (e.Key == Key.Enter) { e.Handled = true; InspectAsync(); } };
            _pasteBtn.Click += (s, e) =>
            {
                try { if (Clipboard.ContainsText()) _linkBox.Text = Clipboard.GetText().Trim(); }
                catch (ExternalException) { SetNotice("Chưa đọc được bộ nhớ tạm.", Ui.Red); }
            };
            _clearLinkBtn.Click += (s, e) => { _linkBox.Clear(); _linkBox.Focus(); };
            _readBtn.Click += (s, e) => InspectAsync();
            _chooseBtn.Click += (s, e) => PickFolder();
            _openBtn.Click += (s, e) => OpenFolder(_lastSavedFolder ?? _folder);

            expBtn.Click += (s, e) => SetExpandedAll(_tree.Items, true);
            colBtn.Click += (s, e) => SetExpandedAll(_tree.Items, false);
            _filterBox.TextChanged += (s, e) =>
            {
                _filterPlaceholder.Visibility = _filterBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
                _clearFilterBtn.Visibility = _filterBox.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
                RebuildTree();
            };
            _clearFilterBtn.Click += (s, e) => { _filterBox.Clear(); _filterBox.Focus(); };
            _tree.SelectedItemChanged += (s, e) => RefreshRows();
            IsVisibleChanged += (s, e) =>
            {
                if (IsVisible && _activeDownloads.Count > 0) FollowDownload(_activeDownloads[_activeDownloads.Count - 1].Item);
            };

            _selectAllBox.Checked += (s, e) => SetVisibleSelection(true);
            _selectAllBox.Unchecked += (s, e) => SetVisibleSelection(false);
            _viewErrorsBtn.Click += (s, e) => ShowAllErrors();
            _retryBtn.Click += (s, e) => RetryFailedAsync();
            _downloadFolderBtn.Click += (s, e) => StartDownloadSelectedFolder();
            _downloadBtn.Click += (s, e) =>
            {
                if (_queue != null && _queue.Paused)
                {
                    _queue.Resume();
                    SetNotice("Đang tải " + _totalBatch + " tệp…", Ui.Blue);
                    UpdateOverallStats();
                    UpdateActions();
                    return;
                }
                if (string.IsNullOrEmpty(_folder) && !PickFolder()) return;
                StartDownloadAsync(_root, false);
            };
            _pauseBtn.Click += (s, e) =>
            {
                if (_queue != null && !_queue.Paused)
                {
                    _queue.Pause();
                    SetNotice(_activeDownloads.Count > 0 ? "Tạm dừng sau tệp đang tải…" : "Đã tạm dừng tải.", Ui.Amber);
                    UpdateActions();
                }
            };
            _cancelBtn.Click += (s, e) =>
            {
                if (_operation != null)
                {
                    _operation.Cancel();
                    SetNotice("Đang hủy…", Ui.Amber);
                    UpdateActions();
                }
            };

            UpdateActions();
        }

        private static GridSplitter BuildWorkspaceSplitter()
        {
            var splitter = new GridSplitter
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Stretch,
                ResizeDirection = GridResizeDirection.Columns,
                ResizeBehavior = GridResizeBehavior.PreviousAndNext,
                Background = Brushes.Transparent,
                Cursor = Cursors.SizeWE,
                Focusable = false,
                ToolTip = "Kéo để thay đổi kích thước hai khung"
            };
            var tpl = new ControlTemplate(typeof(GridSplitter));
            var hit = new FrameworkElementFactory(typeof(Border));
            hit.SetValue(Border.BackgroundProperty, Brushes.Transparent);
            var pill = new FrameworkElementFactory(typeof(Border));
            pill.Name = "Grip";
            pill.SetValue(WidthProperty, 3.0);
            pill.SetValue(HeightProperty, 38.0);
            pill.SetValue(Border.CornerRadiusProperty, new CornerRadius(1.5));
            pill.SetResourceReference(Border.BackgroundProperty, "Ui.Strong");
            pill.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
            pill.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
            hit.AppendChild(pill);
            tpl.VisualTree = hit;

            var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            hover.Setters.Add(new Setter(Border.BackgroundProperty, Ui.Dyn("Blue"), "Grip"));
            hover.Setters.Add(new Setter(HeightProperty, 54.0, "Grip"));
            tpl.Triggers.Add(hover);

            splitter.Template = tpl;
            return splitter;
        }

        private static void EnsureFallbackIcons()
        {
            if (_fallbackFolderIcon != null) return;
            var folderGroup = new DrawingGroup();
            folderGroup.Children.Add(new GeometryDrawing(
                new SolidColorBrush(Color.FromRgb(95, 99, 104)), null,
                Geometry.Parse("M 2,4 C 2,2.9 2.9,2 4,2 L 10,2 L 12,4 L 20,4 C 21.1,4 22,4.9 22,6 L 22,18 C 22,19.1 21.1,20 20,20 L 4,20 C 2.9,20 2,19.1 2,18 Z")));
            var folderImg = new DrawingImage(folderGroup);
            folderImg.Freeze();
            _fallbackFolderIcon = folderImg;

            var fileGroup = new DrawingGroup();
            fileGroup.Children.Add(new GeometryDrawing(
                new SolidColorBrush(Color.FromRgb(95, 99, 104)), null,
                Geometry.Parse("M 6,2 C 4.9,2 4,2.9 4,4 L 4,20 C 4,21.1 4.9,22 6,22 L 18,22 C 19.1,22 20,21.1 20,20 L 20,8 L 14,2 Z M 13,3.5 L 18.5,9 L 13,9 Z")));
            var fileImg = new DrawingImage(fileGroup);
            fileImg.Freeze();
            _fallbackFileIcon = fileImg;
        }

        private static ImageSource GetCachedIcon(string mime, bool isFolder)
        {
            ImageSource cached;
            if (!string.IsNullOrEmpty(mime) && DriveIconCache.TryGetValue(mime, out cached)) return cached;
            return isFolder ? _fallbackFolderIcon : _fallbackFileIcon;
        }

        private static Grid MakeFileColumns()
        {
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(34) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(84) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(128) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(66) });
            return g;
        }

        private Border BuildFileTableHeader()
        {
            var g = MakeFileColumns();
            Grid.SetColumn(_selectAllBox, 0);
            g.Children.Add(_selectAllBox);

            string[] titles = { "TÊN TỆP", "DUNG LƯỢNG", "TIẾN ĐỘ & TỐC ĐỘ", "THAO TÁC" };
            HorizontalAlignment[] aligns = { HorizontalAlignment.Left, HorizontalAlignment.Right, HorizontalAlignment.Left, HorizontalAlignment.Center };
            for (int i = 0; i < titles.Length; i++)
            {
                var tb = new TextBlock { Text = titles[i], FontSize = 10.5, FontWeight = FontWeights.SemiBold, Foreground = Ui.Muted, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = aligns[i], Margin = new Thickness(6, 0, 6, 0) };
                Grid.SetColumn(tb, i + 1);
                g.Children.Add(tb);
            }
            return new Border { Background = Ui.Subtle, BorderBrush = Ui.Divider, BorderThickness = new Thickness(0, 0, 0, 1), Child = g };
        }

        private static Style MakeFileRowStyle()
        {
            var style = new Style(typeof(ListBoxItem));
            style.Setters.Add(new Setter(PaddingProperty, new Thickness(0)));
            style.Setters.Add(new Setter(HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));
            var tpl = new ControlTemplate(typeof(ListBoxItem));
            var bd = new FrameworkElementFactory(typeof(Border));
            bd.Name = "Bd";
            bd.SetResourceReference(Border.BackgroundProperty, "Ui.Surface");
            bd.SetResourceReference(Border.BorderBrushProperty, "Ui.Divider");
            bd.SetValue(Border.BorderThicknessProperty, new Thickness(0, 0, 0, 1));
            bd.AppendChild(new FrameworkElementFactory(typeof(ContentPresenter)));
            tpl.VisualTree = bd;
            var hov = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true };
            hov.Setters.Add(new Setter(Border.BackgroundProperty, Ui.Dyn("Subtle"), "Bd"));
            var sel = new Trigger { Property = ListBoxItem.IsSelectedProperty, Value = true };
            sel.Setters.Add(new Setter(Border.BackgroundProperty, Ui.Dyn("BlueTint"), "Bd"));
            tpl.Triggers.Add(hov);
            tpl.Triggers.Add(sel);
            style.Setters.Add(new Setter(TemplateProperty, tpl));
            return style;
        }

        private Grid BuildFileRow(ItemView view)
        {
            var g = MakeFileColumns();
            g.Height = 46;
            g.DataContext = view;
            g.SetBinding(Panel.BackgroundProperty, new System.Windows.Data.Binding("RowHighlight") { Mode = System.Windows.Data.BindingMode.OneWay });

            var chk = new CheckBox { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, Cursor = Cursors.Hand };
            chk.SetBinding(CheckBox.IsCheckedProperty, new System.Windows.Data.Binding("Selected") { Mode = System.Windows.Data.BindingMode.TwoWay });
            chk.Click += (s, e) => { UpdateSelectionSummary(); UpdateActions(); };
            chk.IsEnabled = !Busy;
            Grid.SetColumn(chk, 0);
            g.Children.Add(chk);

            var nameCell = new Grid { Margin = new Thickness(4, 0, 6, 0) };
            nameCell.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(26) });
            nameCell.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var fileIcon = new Image { Width = 18, Height = 18, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left, Stretch = Stretch.Uniform };
            RenderOptions.SetBitmapScalingMode(fileIcon, BitmapScalingMode.HighQuality);
            fileIcon.SetBinding(Image.SourceProperty, new System.Windows.Data.Binding("FileIcon") { Mode = System.Windows.Data.BindingMode.OneWay });
            Grid.SetColumn(fileIcon, 0);
            nameCell.Children.Add(fileIcon);

            var nameStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            nameStack.Children.Add(new TextBlock { Text = view.Name, FontWeight = FontWeights.SemiBold, FontSize = 12, Foreground = Ui.Text, TextTrimming = TextTrimming.CharacterEllipsis });
            nameStack.Children.Add(new TextBlock { Text = view.RelativePath, FontSize = 10.5, Foreground = Ui.Muted, TextTrimming = TextTrimming.CharacterEllipsis });
            Grid.SetColumn(nameStack, 1);
            nameCell.Children.Add(nameStack);
            nameCell.ToolTip = view.SavedPath ?? view.RelativePath;
            Grid.SetColumn(nameCell, 1);
            g.Children.Add(nameCell);

            var sizeTb = new TextBlock { FontFamily = Ui.Mono, FontSize = 11, Foreground = Ui.Body, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(4, 0, 8, 0) };
            sizeTb.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding("SizeText") { Mode = System.Windows.Data.BindingMode.OneWay });
            Grid.SetColumn(sizeTb, 2);
            g.Children.Add(sizeTb);

            var progStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 6, 0) };
            var stTb = new TextBlock { FontSize = 11, FontWeight = FontWeights.SemiBold };
            stTb.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding("StatusText") { Mode = System.Windows.Data.BindingMode.OneWay });
            stTb.SetBinding(TextBlock.ForegroundProperty, new System.Windows.Data.Binding("StatusBrush") { Mode = System.Windows.Data.BindingMode.OneWay });
            var spTb = new TextBlock { FontSize = 10.5, Foreground = Ui.Muted };
            spTb.SetBinding(TextBlock.TextProperty, new System.Windows.Data.Binding("SpeedText") { Mode = System.Windows.Data.BindingMode.OneWay });
            var bar = new ProgressBar { Height = 4, Minimum = 0, Maximum = 100, Foreground = Ui.Blue, Background = Ui.Divider, BorderThickness = new Thickness(0), Margin = new Thickness(0, 3, 0, 0) };
            bar.SetBinding(ProgressBar.ValueProperty, new System.Windows.Data.Binding("ProgressPercent") { Mode = System.Windows.Data.BindingMode.OneWay });
            bar.SetBinding(VisibilityProperty, new System.Windows.Data.Binding("ShowProgress") { Mode = System.Windows.Data.BindingMode.OneWay });
            progStack.Children.Add(stTb); progStack.Children.Add(spTb); progStack.Children.Add(bar);
            Grid.SetColumn(progStack, 3);
            g.Children.Add(progStack);

            var ops = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            var openBtn = new Button { Style = (Style)Ui.Resources["GhostIconButton"], Content = Ui.Icon(Glyph.Folder, 12, Ui.Blue), ToolTip = "Mở thư mục chứa tệp" };
            openBtn.SetBinding(VisibilityProperty, new System.Windows.Data.Binding("CanOpenFolder") { Mode = System.Windows.Data.BindingMode.OneWay });
            openBtn.Click += (s, e) => { if (view.SavedPath != null) OpenFolder(Path.GetDirectoryName(view.SavedPath)); };
            var infoBtn = new Button { Style = (Style)Ui.Resources["GhostIconButton"], Content = Ui.Icon(Glyph.Info, 12, Ui.Muted), ToolTip = "Xem chi tiết tệp" };
            infoBtn.Click += (s, e) => ShowItemDetails(view);
            ops.Children.Add(openBtn); ops.Children.Add(infoBtn);
            Grid.SetColumn(ops, 4);
            g.Children.Add(ops);

            return g;
        }

        private void SetNotice(string text, SolidColorBrush color)
        {
            _summary.Text = text;
            _summary.Foreground = color;
            _summaryDot.Fill = color == Ui.Muted ? Ui.Faint : color;
        }

        private void SetProgressMarquee(bool active)
        {
            _marqueeActive = active;
            if (active)
            {
                double trackW = _progressTrack.ActualWidth > 20 ? _progressTrack.ActualWidth : 360;
                double barW = Math.Max(52, trackW * 0.28);
                _progressFill.Width = barW;
                var anim = new DoubleAnimation(-barW, trackW, TimeSpan.FromMilliseconds(1050))
                {
                    RepeatBehavior = RepeatBehavior.Forever
                };
                _progressOffset.BeginAnimation(TranslateTransform.XProperty, anim);
            }
            else
            {
                _progressOffset.BeginAnimation(TranslateTransform.XProperty, null);
                _progressOffset.X = 0;
                UpdateOverallBar();
            }
        }

        private void ResetTree()
        {
            CancelIconLoad();
            _root = null;
            _lastSavedFolder = null;
            _views.Clear();
            _visibleRows.Clear();
            _allFiles.Clear();
            _visibleFiles.Clear();
            _tree.Items.Clear();
            _fileList.Items.Clear();
            _treeCount.Text = "";
            _listHeaderIcon.Source = GetCachedIcon("application/vnd.google-apps.folder", true);
            _listTitle.Text = "Danh sách tệp";
            _listSummary.Text = "";
            _selectedSummary.Text = "";
            _overallText.Text = "Tiến trình tổng";
            _estimateText.Text = "";
            _bytesText.Text = "";
            _currentText.Text = "";
            _batchDoneBytes = _batchTotalBytes = 0;
            _totalBatch = _doneBatch = _failedBatch = 0;
            SetProgressMarquee(false);
        }

        private void CancelIconLoad()
        {
            if (_iconOperation != null)
            {
                try { _iconOperation.Cancel(); _iconOperation.Dispose(); } catch { }
                _iconOperation = null;
            }
        }

        private async void InspectAsync()
        {
            if (Busy) return;
            string link = _linkBox.Text.Trim();
            if (link.Length == 0) { SetNotice("Hãy dán đường liên kết Google Drive trước.", Ui.Red); return; }

            ResetTree();
            _inspecting = true;
            _operation = new CancellationTokenSource();
            SetNotice("Đang đọc link Google Drive…", Ui.Blue);
            _overallText.Text = "Đang đọc link Google Drive…";
            _currentText.Text = "Đang kết nối tới Google Drive…";
            SetProgressMarquee(true);
            UpdateActions();

            try
            {
                DriveItem item = await Task.Run(() => new DriveDownload(_operation.Token).Inspect(link,
                    status => Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (_inspecting && !_disposed)
                        {
                            SetNotice(status, Ui.Blue);
                            _currentText.Text = status;
                        }
                    }))));
                if (_disposed) return;
                _root = item;
                IndexItem(_root, "");
                RebuildTree();
                int folders = CountFolders(_root);
                _treeCount.Text = folders + " thư mục, " + _allFiles.Count + " tệp";
                SetNotice("Đã đọc xong (" + _allFiles.Count + " tệp)", Ui.Green);
                _currentText.Text = item.Problem ?? "Sẵn sàng tải.";
                LoadDriveIconsAsync();
            }
            catch (OperationCanceledException)
            {
                SetNotice("Đã hủy đọc link.", Ui.Muted);
                _currentText.Text = "Đã hủy đọc link.";
            }
            catch (Exception ex)
            {
                SetNotice(ex.Message, Ui.Red);
                _currentText.Text = "Lỗi: " + ex.Message;
            }
            finally
            {
                _inspecting = false;
                if (_operation != null) { _operation.Dispose(); _operation = null; }
                SetProgressMarquee(false);
                _overallText.Text = "Tiến trình tổng";
                UpdateOverallBar(0);
                UpdateActions();
                if (Finished != null) Finished();
            }
        }

        private async void LoadDriveIconsAsync()
        {
            CancelIconLoad();
            var cts = new CancellationTokenSource();
            _iconOperation = cts;

            var byMime = new Dictionary<string, List<ItemView>>(StringComparer.OrdinalIgnoreCase);
            foreach (var pair in _views)
            {
                string mime = pair.Key.IconType;
                List<ItemView> list;
                if (!byMime.TryGetValue(mime, out list))
                {
                    list = new List<ItemView>();
                    byMime[mime] = list;
                }
                list.Add(pair.Value);
            }
            if (!byMime.ContainsKey("application/vnd.google-apps.folder"))
                byMime["application/vnd.google-apps.folder"] = new List<ItemView>();

            var toFetch = new List<string>();
            foreach (string mime in byMime.Keys)
            {
                if (!DriveIconCache.ContainsKey(mime)) toFetch.Add(mime);
            }
            if (toFetch.Count == 0)
            {
                UpdateListHeaderIcon();
                return;
            }

            var gate = new SemaphoreSlim(4, 4);
            var tasks = new List<Task>(toFetch.Count);
            foreach (string mime in toFetch)
            {
                string capturedMime = mime;
                tasks.Add(Task.Run(async () =>
                {
                    await gate.WaitAsync(cts.Token).ConfigureAwait(false);
                    try
                    {
                        if (cts.IsCancellationRequested || _disposed) return;
                        byte[] data = new DriveDownload(cts.Token).GetIcon(capturedMime);
                        if (data == null || cts.IsCancellationRequested || _disposed) return;
                        BitmapImage bmp = DecodeFrozenPng(data);
                        if (bmp == null) return;
                        await Dispatcher.InvokeAsync(() =>
                        {
                            if (cts.IsCancellationRequested || _disposed) return;
                            DriveIconCache[capturedMime] = bmp;
                            List<ItemView> views;
                            if (byMime.TryGetValue(capturedMime, out views))
                            {
                                foreach (ItemView v in views) v.FileIcon = bmp;
                            }
                            UpdateListHeaderIcon();
                        });
                    }
                    catch { }
                    finally { gate.Release(); }
                }));
            }
            try { await Task.WhenAll(tasks); }
            catch { }
            finally
            {
                gate.Dispose();
                if (_iconOperation == cts) _iconOperation = null;
                cts.Dispose();
            }
        }

        private static BitmapImage DecodeFrozenPng(byte[] data)
        {
            try
            {
                using (var ms = new MemoryStream(data))
                {
                    var bmp = new BitmapImage();
                    bmp.BeginInit();
                    bmp.CacheOption = BitmapCacheOption.OnLoad;
                    bmp.StreamSource = ms;
                    bmp.EndInit();
                    bmp.Freeze();
                    return bmp;
                }
            }
            catch { return null; }
        }

        private void IndexItem(DriveItem item, string parentPath)
        {
            string rel = string.IsNullOrEmpty(parentPath) ? item.SaveName : parentPath + "/" + item.SaveName;
            var view = new ItemView(item, rel, GetCachedIcon(item.IconType, item.IsFolder));
            if (item.Problem != null) { view.Error = item.Problem; view.Status = TransferStatus.Failed; }
            _views[item] = view;
            if (!item.IsFolder) _allFiles.Add(item);
            foreach (DriveItem child in item.Children) IndexItem(child, rel);
        }

        private static int CountFolders(DriveItem item)
        {
            if (!item.IsFolder) return 0;
            int n = 1;
            foreach (DriveItem c in item.Children) n += CountFolders(c);
            return n;
        }

        private void RebuildTree()
        {
            _tree.Items.Clear();
            if (_root == null) { RefreshRows(); return; }
            string query = _filterBox.Text.Trim();
            TreeViewItem rootNode = BuildTreeNode(_root, query);
            if (rootNode != null)
            {
                rootNode.IsExpanded = true;
                rootNode.IsSelected = true;
                _tree.Items.Add(rootNode);
            }
            RefreshRows();
        }

        private TreeViewItem BuildTreeNode(DriveItem item, string query)
        {
            var matchingChildren = new List<TreeViewItem>();
            foreach (DriveItem child in item.Children)
            {
                TreeViewItem cn = BuildTreeNode(child, query);
                if (cn != null) matchingChildren.Add(cn);
            }
            bool selfMatch = query.Length == 0 || item.SaveName.IndexOf(query, StringComparison.CurrentCultureIgnoreCase) >= 0;
            if (!selfMatch && matchingChildren.Count == 0) return null;

            ItemView view = _views[item];
            var header = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 2, 2, 2), DataContext = view };
            var ic = new Image { Width = 16, Height = 16, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center, Stretch = Stretch.Uniform };
            RenderOptions.SetBitmapScalingMode(ic, BitmapScalingMode.HighQuality);
            ic.SetBinding(Image.SourceProperty, new System.Windows.Data.Binding("FileIcon") { Mode = System.Windows.Data.BindingMode.OneWay });
            header.Children.Add(ic);

            var tb = new TextBlock { FontSize = 12, Foreground = Ui.Body, VerticalAlignment = VerticalAlignment.Center };
            if (query.Length > 0)
            {
                int idx = item.SaveName.IndexOf(query, StringComparison.CurrentCultureIgnoreCase);
                if (idx >= 0)
                {
                    if (idx > 0) tb.Inlines.Add(new Run(item.SaveName.Substring(0, idx)));
                    tb.Inlines.Add(new Run(item.SaveName.Substring(idx, query.Length)) { Background = Ui.BlueTint, FontWeight = FontWeights.SemiBold, Foreground = Ui.Navy });
                    if (idx + query.Length < item.SaveName.Length) tb.Inlines.Add(new Run(item.SaveName.Substring(idx + query.Length)));
                }
                else tb.Text = item.SaveName;
            }
            else tb.Text = item.SaveName;
            header.Children.Add(tb);

            var node = new TreeViewItem { Header = header, Tag = item, IsExpanded = query.Length > 0 };
            foreach (var c in matchingChildren) node.Items.Add(c);
            return node;
        }

        private static void SetExpandedAll(ItemCollection items, bool expanded)
        {
            foreach (object obj in items)
            {
                var tvi = obj as TreeViewItem;
                if (tvi == null) continue;
                tvi.IsExpanded = expanded;
                SetExpandedAll(tvi.Items, expanded);
            }
        }

        private DriveItem SelectedTreeItem()
        {
            var tvi = _tree.SelectedItem as TreeViewItem;
            return tvi != null ? tvi.Tag as DriveItem : _root;
        }

        private bool CanDownloadSelectedItem(DriveItem item)
        {
            return item != null && item.Id != null && (!item.IsFolder || item != _root);
        }

        private void CollectFiles(DriveItem node, List<DriveItem> target)
        {
            if (node == null) return;
            if (!node.IsFolder) { target.Add(node); return; }
            foreach (DriveItem c in node.Children) CollectFiles(c, target);
        }

        private void UpdateListHeaderIcon()
        {
            DriveItem scope = SelectedTreeItem();
            if (scope != null && _views.ContainsKey(scope))
                _listHeaderIcon.Source = _views[scope].FileIcon;
            else
                _listHeaderIcon.Source = GetCachedIcon("application/vnd.google-apps.folder", true);
        }

        private void RefreshRows()
        {
            _visibleFiles.Clear();
            _visibleRows.Clear();
            _fileList.Items.Clear();
            DriveItem scope = SelectedTreeItem();
            UpdateListHeaderIcon();
            if (scope == null) { UpdateSelectionSummary(); UpdateActions(); return; }

            CollectFiles(scope, _visibleFiles);
            _listTitle.Text = scope.IsFolder ? "Danh sách tệp trong " + scope.SaveName : scope.SaveName;
            _listSummary.Text = _visibleFiles.Count + " tệp";
            foreach (DriveItem f in _visibleFiles)
            {
                Grid row = BuildFileRow(_views[f]);
                _visibleRows[f] = row;
                _fileList.Items.Add(row);
            }
            UpdateSelectionSummary();
            UpdateActions();
        }

        private void FollowDownload(DriveItem item)
        {
            if (item == null || !IsVisible) return;
            FrameworkElement row;
            if (_visibleRows.TryGetValue(item, out row))
            {
                _fileList.ScrollIntoView(row);
            }
        }

        private void SetVisibleSelection(bool selected)
        {
            if (_syncingSelectAll || Busy) return;
            foreach (DriveItem f in _visibleFiles) _views[f].Selected = selected;
            UpdateSelectionSummary();
            UpdateActions();
        }

        private void UpdateSelectionSummary()
        {
            int sel = 0;
            foreach (DriveItem f in _visibleFiles) if (_views[f].Selected) sel++;
            _selectedSummary.Text = _visibleFiles.Count == 0 ? "" : "Đã chọn " + sel + "/" + _visibleFiles.Count + " tệp hiển thị";
            _syncingSelectAll = true;
            _selectAllBox.IsChecked = _visibleFiles.Count > 0 && sel == _visibleFiles.Count;
            _syncingSelectAll = false;
        }

        private bool PickFolder()
        {
            IntPtr hwnd = new WindowInteropHelper(_owner).Handle;
            try
            {
                string chosen = FolderPicker.Pick(hwnd, _folder);
                if (string.IsNullOrEmpty(chosen)) return false;
                _folder = chosen;
                AppSetting.Set("DriveFolder", chosen);
                _lastSavedFolder = null;
                _destText.Text = _folder;
                _destText.Foreground = Ui.Text;
                UpdateActions();
                return true;
            }
            catch (Exception ex) { Ui.Alert(_owner, "Không mở được hộp chọn thư mục:\n" + ex.Message, "Tải Drive", "error"); return false; }
        }

        private void OpenFolder(string path)
        {
            if (string.IsNullOrEmpty(path)) return;
            Task.Run(() =>
            {
                try
                {
                    if (!Directory.Exists(path)) return;
                    IntPtr res = ShellExecute(IntPtr.Zero, "open", path, null, null, 5);
                    if (res.ToInt64() <= 32)
                        Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
                }
                catch { }
            });
        }

        private void StartDownloadSelectedFolder()
        {
            DriveItem scope = SelectedTreeItem();
            if (!CanDownloadSelectedItem(scope)) return;
            if (string.IsNullOrEmpty(_folder) && !PickFolder()) return;
            StartDownloadAsync(scope, true);
        }

        private async void RetryFailedAsync()
        {
            if (Busy || _root == null) return;
            var jobs = new List<TransferJob>();
            foreach (DriveItem f in _allFiles)
            {
                ItemView v = _views[f];
                if (v.Status == TransferStatus.Failed && f.Problem == null)
                    jobs.Add(new TransferJob(f, !string.IsNullOrEmpty(v.TargetDirectory) ? v.TargetDirectory : _folder));
            }
            if (jobs.Count == 0) return;
            if (string.IsNullOrEmpty(_folder) && !PickFolder()) return;
            await RunBatchAsync(jobs, null, false);
        }

        private async void StartDownloadAsync(DriveItem scope, bool entireSelection)
        {
            if (Busy || scope == null) return;
            var planned = new HashSet<DriveItem>();
            bool allFilesSelected = true;
            foreach (DriveItem f in _allFiles) if (!_views[f].Selected) { allFilesSelected = false; break; }
            Plan(scope, entireSelection, allFilesSelected, planned);

            int fileCount = 0;
            foreach (DriveItem d in planned) if (!d.IsFolder && d.Problem == null) fileCount++;
            if (fileCount == 0 && !scope.IsFolder) { SetNotice("Chưa chọn tệp nào để tải.", Ui.Amber); return; }
            if (planned.Count == 0) { SetNotice("Chưa chọn tệp nào để tải.", Ui.Amber); return; }

            await RunBatchAsync(null, scope, entireSelection, planned);
        }

        private bool Plan(DriveItem item, bool entireSelection, bool includeEmpty, HashSet<DriveItem> planned)
        {
            bool keep = entireSelection || (item.IsFolder ? includeEmpty : _views[item].Selected);
            foreach (DriveItem child in item.Children) keep |= Plan(child, entireSelection, includeEmpty, planned);
            if (keep) planned.Add(item);
            return keep;
        }

        private void PrepareTree(DriveItem item, string folder, HashSet<DriveItem> planned, List<TransferJob> jobs, CancellationToken cancel, bool top)
        {
            cancel.ThrowIfCancellationRequested();
            if (!planned.Contains(item)) return;
            if (!item.IsFolder)
            {
                if (item.Problem == null)
                {
                    if (top) Dispatcher.BeginInvoke(new Action(() => { _lastSavedFolder = folder; UpdateActions(); }));
                    jobs.Add(new TransferJob(item, folder));
                }
                return;
            }
            if (item.Problem != null && item.Children.Count == 0) return;
            string path = DriveDownload.FreePath(folder, item.Name, true);
            Directory.CreateDirectory(path);
            if (top) Dispatcher.BeginInvoke(new Action(() => { _lastSavedFolder = path; UpdateActions(); }));
            foreach (DriveItem child in item.Children)
                PrepareTree(child, path, planned, jobs, cancel, false);
        }

        private async Task RunBatchAsync(List<TransferJob> prebuiltJobs, DriveItem scope, bool entireSelection, HashSet<DriveItem> planned = null)
        {
            _downloading = true;
            _operation = new CancellationTokenSource();
            int slots = _multiThread.IsChecked == true ? DriveQueue.Slots : 1;
            _queue = new DriveQueue(slots);
            _doneBatch = 0; _failedBatch = 0;
            _batchDoneBytes = 0; _batchTotalBytes = 0; _batchSpeed = 0;
            _activeDownloads.Clear();

            string destRoot = _folder;
            _lastSavedFolder = null;
            SetNotice("Đang chuẩn bị tải…", Ui.Blue);
            _currentText.Text = "Đang chuẩn bị thư mục lưu…";
            UpdateActions();

            var downloader = new DriveDownload(_operation.Token);
            try
            {
                List<TransferJob> jobs = prebuiltJobs;
                if (jobs == null)
                {
                    jobs = new List<TransferJob>();
                    await Task.Run(() => PrepareTree(scope, destRoot, planned, jobs, _operation.Token, true));
                }

                _totalBatch = jobs.Count;
                foreach (TransferJob job in jobs)
                {
                    ItemView v = _views[job.Item];
                    v.TargetDirectory = job.Folder;
                    v.SavedPath = null;
                    v.Status = TransferStatus.Waiting;
                    v.Done = 0;
                    v.Total = -1;
                    v.Speed = 0;
                    v.Error = null;
                }

                if (jobs.Count == 0)
                {
                    SetNotice("Đã tạo thư mục trống.", Ui.Green);
                    _currentText.Text = "Hoàn tất.";
                    return;
                }

                SetNotice("Đang tải " + jobs.Count + " tệp…", Ui.Blue);
                UpdateOverallStats();
                UpdateActions();

                await _queue.Run(jobs, job => DownloadOneAsync(downloader, job),
                    () => Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (_queue != null && _queue.Paused)
                        {
                            SetNotice("Đã tạm dừng tải.", Ui.Amber);
                            _currentText.Text = "Bấm Tiếp tục để tải các tệp kế tiếp.";
                            _estimateText.Text = "";
                            UpdateActions();
                        }
                    })),
                    _operation.Token);
                SetNotice(_failedBatch == 0 ? "Đã tải xong " + _doneBatch + "/" + _totalBatch + " tệp." : "Xong " + _doneBatch + "/" + _totalBatch + " tệp (" + _failedBatch + " lỗi).",
                    _failedBatch == 0 ? Ui.Green : Ui.Amber);
                _currentText.Text = _failedBatch == 0 ? "Đã tải xong." : "Có " + _failedBatch + " tệp gặp lỗi.";
            }
            catch (OperationCanceledException)
            {
                SetNotice("Đã hủy tải xuống.", Ui.Muted);
                _currentText.Text = "Đã hủy. Các tệp đã tải xong vẫn được giữ.";
            }
            catch (Exception ex)
            {
                SetNotice("Lỗi tải: " + ex.Message, Ui.Red);
                _currentText.Text = "Lỗi: " + ex.Message;
            }
            finally
            {
                _downloading = false;
                _queue = null;
                if (_operation != null) { _operation.Dispose(); _operation = null; }
                _activeDownloads.Clear();
                UpdateOverallStats();
                UpdateActions();
                if (Finished != null) Finished();
            }
        }

        private async Task DownloadOneAsync(DriveDownload downloader, TransferJob job)
        {
            DriveItem item = job.Item;
            ItemView view = _views[item];
            view.Status = TransferStatus.Active;
            _activeDownloads.Add(view);
            if (_queue != null && !_queue.Paused) SetNotice("Đang tải " + _totalBatch + " tệp…", Ui.Blue);
            FollowDownload(item);
            UpdateOverallStats();

            Directory.CreateDirectory(job.Folder);

            try
            {
                string saved = await Task.Run(() => downloader.Save(item, job.Folder, (done, total, speed) =>
                {
                    Dispatcher.BeginInvoke(new Action(() =>
                    {
                        view.Done = done;
                        view.Total = total;
                        view.Speed = speed;
                        UpdateOverallStats();
                    }));
                }));
                view.SavedPath = saved;
                view.Status = TransferStatus.Saved;
                _doneBatch++;
            }
            catch (OperationCanceledException) { view.Status = TransferStatus.Waiting; throw; }
            catch (Exception ex) { view.Error = ex.Message; view.Status = TransferStatus.Failed; _failedBatch++; }
            finally { _activeDownloads.Remove(view); UpdateOverallStats(); }
        }

        private void UpdateOverallStats()
        {
            if (_marqueeActive) return;
            double pct = _totalBatch == 0 ? 0 : 100.0 * (_doneBatch + _failedBatch) / _totalBatch;
            double activeSpeed = 0;
            long activeDone = 0, activeTotal = 0;
            foreach (ItemView v in _activeDownloads)
            {
                activeSpeed += v.Speed;
                activeDone += v.Done;
                if (v.Total > 0) activeTotal += v.Total;
            }
            if (_totalBatch > 0 && _activeDownloads.Count > 0)
            {
                double partial = 0;
                foreach (ItemView v in _activeDownloads) partial += v.ProgressPercent / 100.0;
                pct = Math.Min(100.0, 100.0 * (_doneBatch + _failedBatch + partial) / _totalBatch);
            }
            _batchDoneBytes = activeDone;
            _batchTotalBytes = activeTotal;
            _batchSpeed = activeSpeed;

            _overallText.Text = _totalBatch > 0 ? "Tiến trình tổng: " + (int)Math.Round(pct) + "% (" + _doneBatch + "/" + _totalBatch + " tệp)" : "Tiến trình tổng";
            _bytesText.Text = activeSpeed > 0 ? "Tốc độ: " + FormatBytes((long)activeSpeed) + "/s" + (activeTotal > 0 ? " · " + FormatBytes(activeDone) + " / " + FormatBytes(activeTotal) : "") : "";
            if (_activeDownloads.Count > 0)
                _currentText.Text = "Đang tải · " + _activeDownloads[0].Name + (_activeDownloads.Count > 1 ? " (+" + (_activeDownloads.Count - 1) + " tệp)" : "");
            else if (_downloading && _queue != null && _queue.Paused)
                _currentText.Text = "Bấm Tiếp tục để tải các tệp kế tiếp.";
            _estimateText.Text = activeSpeed > 100 && activeTotal > activeDone
                ? "Còn khoảng " + Math.Max(1, (int)((activeTotal - activeDone) / activeSpeed)) + " giây" : "";
            UpdateOverallBar(pct);
        }

        private void UpdateOverallBar(double pct = -1)
        {
            if (_marqueeActive) return;
            if (pct < 0) pct = _totalBatch == 0 ? 0 : 100.0 * (_doneBatch + _failedBatch) / _totalBatch;
            double w = _progressTrack.ActualWidth;
            _progressFill.Width = Math.Max(0, w * Math.Min(100.0, pct) / 100.0);
        }

        private void UpdateActions()
        {
            bool hasLink = _linkBox.Text.Trim().Length > 0;
            bool hasFiles = _allFiles.Count > 0;
            int selectedCount = 0, failedCount = 0;
            foreach (DriveItem f in _allFiles)
            {
                ItemView v = _views[f];
                if (v.Selected && f.Problem == null) selectedCount++;
                if (v.Status == TransferStatus.Failed) failedCount++;
            }
            bool paused = _queue != null && _queue.Paused;
            DriveItem selected = SelectedTreeItem();
            bool selectedFile = selected != null && !selected.IsFolder;

            _readBtn.IsEnabled = !Busy && hasLink;
            _pasteBtn.IsEnabled = !Busy;
            _clearLinkBtn.IsEnabled = !Busy && hasLink;
            _chooseBtn.IsEnabled = !Busy;
            _openBtn.IsEnabled = !string.IsNullOrEmpty(_lastSavedFolder ?? _folder);

            Ui.SetButtonContent(_downloadFolderBtn, selectedFile ? "Tải file đang xem" : "Tải thư mục đang xem", Glyph.Download);
            _downloadFolderBtn.IsEnabled = !Busy && CanDownloadSelectedItem(selected);
            _downloadFolderBtn.ToolTip = selectedFile
                ? "Chỉ tải tệp đang chọn trực tiếp vào thư mục lưu."
                : selected == _root && selected != null
                    ? "Đang ở thư mục gốc — dùng nút Tải xuống ở bên dưới."
                    : "Tải toàn bộ tệp trong thư mục con đang chọn trực tiếp vào thư mục lưu.";

            _viewErrorsBtn.IsEnabled = failedCount > 0;
            _retryBtn.Visibility = !Busy && failedCount > 0 ? Visibility.Visible : Visibility.Collapsed;
            _multiThread.IsEnabled = !Busy;
            _downloadBtn.IsEnabled = paused || (!Busy && _root != null && (selectedCount > 0 || (_root.IsFolder && !hasFiles)));
            Ui.SetButtonContent(_downloadBtn, paused ? "Tiếp tục" : "Tải xuống", paused ? Glyph.Play : Glyph.Download);
            _pauseBtn.IsEnabled = _downloading && !paused;
            _cancelBtn.IsEnabled = Busy;
        }

        private void ShowItemDetails(ItemView view)
        {
            string info = "Tên tệp: " + view.Name + "\nĐường dẫn: " + view.Relative + "\nTrạng thái: " + view.StatusText;
            if (view.SavedPath != null) info += "\nĐã lưu tại: " + view.SavedPath;
            if (view.Error != null) info += "\n\nChi tiết lỗi:\n" + view.Error;
            Ui.Alert(_owner, info, "Chi tiết tệp Drive", view.Error != null ? "warning" : "info");
        }

        private void ShowAllErrors()
        {
            var items = new List<ItemView>();
            foreach (DriveItem f in _allFiles)
            {
                ItemView v = _views[f];
                if (v.Error != null) items.Add(v);
            }
            if (items.Count == 0) return;

            var dlg = new Window
            {
                Title = "Danh sách tệp lỗi (" + items.Count + ")",
                Width = 560,
                Height = 460,
                ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false,
                Background = Ui.WindowBg,
                FontFamily = Ui.Sans,
                FontSize = 12.5,
                UseLayoutRounding = true
            };
            Ui.ApplyWindowIcon(dlg, true);
            if (_owner != null && _owner.IsVisible)
            {
                dlg.Owner = _owner;
                dlg.WindowStartupLocation = WindowStartupLocation.CenterOwner;
            }
            else dlg.WindowStartupLocation = WindowStartupLocation.CenterScreen;

            var root = new Grid { Margin = new Thickness(16, 14, 16, 14) };
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var header = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 0, 10) };
            var warnIc = Ui.Icon("\uE7BA", 18, Ui.Amber);
            warnIc.Margin = new Thickness(0, 0, 8, 0);
            header.Children.Add(warnIc);
            header.Children.Add(new TextBlock
            {
                Text = "Có " + items.Count + " tệp không tải được",
                FontSize = 13.5,
                FontWeight = FontWeights.SemiBold,
                Foreground = Ui.Text,
                VerticalAlignment = VerticalAlignment.Center
            });
            Grid.SetRow(header, 0);
            root.Children.Add(header);

            var listPanel = new StackPanel { Margin = new Thickness(12, 8, 12, 8) };
            for (int i = 0; i < items.Count; i++)
            {
                ItemView v = items[i];
                var entry = new StackPanel { Margin = new Thickness(0, i == 0 ? 0 : 10, 0, 0) };
                var titleRow = new TextBlock { FontSize = 12.5, TextWrapping = TextWrapping.Wrap, Foreground = Ui.Text };
                titleRow.Inlines.Add(new Run((i + 1) + ". ") { FontWeight = FontWeights.Bold, Foreground = Ui.Red });
                titleRow.Inlines.Add(new Run(v.Relative) { FontWeight = FontWeights.SemiBold });
                entry.Children.Add(titleRow);

                var detail = new TextBlock
                {
                    Text = v.Error,
                    FontSize = 12,
                    Foreground = Ui.Body,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(18, 4, 0, 0)
                };
                entry.Children.Add(detail);

                if (i < items.Count - 1)
                {
                    entry.Children.Add(new Border
                    {
                        Height = 1,
                        Background = Ui.Divider,
                        Margin = new Thickness(0, 10, 0, 0)
                    });
                }
                listPanel.Children.Add(entry);
            }

            var scroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = listPanel
            };
            var card = new Border
            {
                Background = Ui.Surface,
                BorderBrush = Ui.Border,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(9),
                Child = scroll
            };
            Grid.SetRow(card, 1);
            root.Children.Add(card);

            var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
            var okBtn = Ui.MakeButton("Đóng", null, "PrimaryButton", 34, 86);
            okBtn.IsDefault = true;
            okBtn.IsCancel = true;
            footer.Children.Add(okBtn);
            Grid.SetRow(footer, 2);
            root.Children.Add(footer);

            dlg.Content = root;
            dlg.ShowDialog();
        }

        private static string FormatBytes(long bytes)
        {
            string[] units = { "B", "KB", "MB", "GB", "TB" };
            double v = bytes;
            int u = 0;
            while (v >= 1024 && u < units.Length - 1) { v /= 1024; u++; }
            return v.ToString(u == 0 ? "0" : "0.#", CultureInfo.InvariantCulture) + " " + units[u];
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            CancelIconLoad();
            if (_operation != null) { try { _operation.Cancel(); _operation.Dispose(); } catch { } _operation = null; }
        }
    }
}

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace VietDang.VTool.Wpf
{
    // Turns Word, Excel and picture files into PDF: each beside its original, or all joined into one file in list order.
    // Picking and dropping files works as on the batch print page, whose helpers it uses.
    internal sealed class PdfPage : UserControl, IDisposable
    {
        private const int SortName = 1, SortStatus = 2; // = header column; 0 = the list's own order
        private const string Title = "Chuyển PDF", StoppedText = "Đã dừng, chưa chuyển", NotChosen = "Không chuyển (đã bỏ chọn)";
        private const string RowFormat = "VTool.PdfRow"; // a row dragged to a new place

        private sealed class Row
        {
            internal readonly string Path, Relative;
            internal readonly bool Office;
            internal readonly CheckBox Check = new CheckBox { IsChecked = true, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, Cursor = Cursors.Hand };
            internal readonly TextBlock NameText = new TextBlock { FontWeight = FontWeights.SemiBold, FontSize = 12, Foreground = Ui.Text, TextTrimming = TextTrimming.CharacterEllipsis };
            internal readonly TextBlock FolderText = new TextBlock { FontSize = 10.5, Foreground = Ui.Muted, TextTrimming = TextTrimming.CharacterEllipsis };
            internal readonly TextBlock Status = new TextBlock { FontSize = 11.5, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 4, 10, 4) };
            internal Grid View;
            internal string Output;    // the PDF made beside it, opened on double-click
            internal string Converted; // merging: an Office file's PDF in the temp folder, joined at the end of a run
            internal int Rank = 3;     // 0 error, 1 stopped, 2 busy, 3 waiting, 4 done
            internal Row(string path, string relative)
            {
                Path = path;
                Relative = relative;
                Office = FilePrinter.IsSupported(path) && !FilePrinter.IsPdf(path);
            }
            internal bool Selected { get { return Check.IsChecked == true; } }
        }

        private readonly Window _owner;
        private readonly TextBox _folderText = new TextBox { FontSize = 12, VerticalAlignment = VerticalAlignment.Center, IsReadOnly = true, BorderThickness = new Thickness(0), Background = Brushes.Transparent, Padding = new Thickness(0) };
        private readonly Button _chooseFilesBtn, _chooseBtn, _clearBtn, _convertBtn, _resumeBtn, _retryBtn, _stopBtn;
        private readonly FrameworkElement _spinner = PrintPage.MakeSpinner(), _drop;
        // No Content: only the switch itself flips it, the label beside it does not.
        private readonly FluentToggle _merge = new FluentToggle { VerticalAlignment = VerticalAlignment.Center };
        private readonly TextBlock _mergeNote = new TextBlock { FontSize = 11.5, Foreground = Ui.Muted, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(18, 0, 0, 0), TextWrapping = TextWrapping.Wrap };
        private readonly TextBox _searchBox;
        private readonly CheckBox _selectAll = new CheckBox { IsChecked = true, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, Cursor = Cursors.Hand, ToolTip = "Chọn / bỏ chọn tất cả" };
        private readonly ColumnDefinition _nameColumn = new ColumnDefinition { Width = new GridLength(Math.Max(160, AppSetting.Get("PdfNameWidth", 420))) };
        private readonly TextBlock[] _headerTitles = new TextBlock[3];
        private readonly System.Windows.Shapes.Path[] _sortUp = new System.Windows.Shapes.Path[3], _sortDown = new System.Windows.Shapes.Path[3];
        private readonly ListBox _list = new ListBox { BorderThickness = new Thickness(0), Background = Ui.Surface, HorizontalContentAlignment = HorizontalAlignment.Stretch, AllowDrop = true };
        private readonly TextBlock _summary = new TextBlock { FontSize = 11.5, Foreground = Ui.Muted, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
        private readonly TextBlock _progressText = new TextBlock { Text = "Tiến trình", FontWeight = FontWeights.SemiBold, FontSize = 13, Foreground = Ui.Text };
        private readonly TextBlock _currentText = new TextBlock { FontSize = 11.5, Foreground = Ui.Muted, TextTrimming = TextTrimming.CharacterEllipsis };
        private readonly ProgressBar _progress = new ProgressBar { Height = 7, Minimum = 0, Maximum = 1, Foreground = Ui.Blue, Background = Ui.Divider, BorderThickness = new Thickness(0), Margin = new Thickness(0, 6, 0, 5) };

        private List<Row> _order = new List<Row>(); // the list's own order: by name at first, then as rows are dragged
        private readonly List<Row> _rows = new List<Row>(); // as shown (sorted), which is also the merge order
        private List<string> _sources = new List<string>();
        private List<Row> _lastRun; // the files of the last full run, for "Tiếp tục chuyển"
        private string _mergeTarget, _temp;
        private bool _busy, _resumable, _dragging, _sortDescending;
        private int _sortColumn, _dragTick, _load;
        private IDataObject _dragData;
        private List<string> _dragPaths;
        private Row _pressed, _moving; // the row a mouse press may start dragging; the row being dragged
        private double _movingHeight;
        private int _insertAt = -1; // where the dragged row would land among _others
        private readonly List<Row> _others = new List<Row>(); // the rows on screen besides the dragged one, in order
        private readonly Dictionary<FrameworkElement, double> _shift = new Dictionary<FrameworkElement, double>(); // row box -> where it slides to
        private Point _pressAt;
        private Thread _worker;
        private CancellationTokenSource _cancel;

        internal event Action Finished;
        internal bool Busy { get { return _busy; } }

        internal PdfPage(Window owner)
        {
            _owner = owner;
            _chooseFilesBtn = Ui.MakeButton("Chọn file", Glyph.OpenFile, "SecondaryButton", 32); _chooseFilesBtn.ToolTip = "Chọn một hoặc nhiều file (giữ Ctrl hoặc Shift để chọn nhiều)";
            _chooseBtn = Ui.MakeButton("Chọn thư mục", Glyph.Folder, "SecondaryButton", 32); _chooseBtn.ToolTip = "Chọn một hoặc nhiều thư mục: chuyển mọi file trong đó và các thư mục con";
            _clearBtn = new Button { Style = (Style)Ui.Resources["GhostIconButton"], Content = Ui.Icon(Glyph.Close, 10, Ui.Muted), Width = 24, Height = 24, ToolTip = "Bỏ chọn tất cả" };
            _convertBtn = Ui.MakeButton("", null, "SuccessButton", 36, 130);
            _resumeBtn = Ui.MakeButton("Tiếp tục chuyển", Glyph.Play, "PrimaryButton", 36);
            _retryBtn = Ui.MakeButton("Chuyển lại file lỗi", Glyph.Sync, "DangerButton", 36);
            _stopBtn = Ui.MakeButton("Dừng", Glyph.Stop, "DangerButton", 36, 90);
            _stopBtn.IsEnabled = false;
            _resumeBtn.Visibility = _retryBtn.Visibility = Visibility.Collapsed;

            var root = new Grid { Margin = new Thickness(12, 12, 14, 12), Background = Brushes.Transparent }; // transparent: empty spots take drops
            for (int i = 0; i < 5; i++) root.RowDefinitions.Add(new RowDefinition { Height = i == 3 ? new GridLength(1, GridUnitType.Star) : GridLength.Auto });
            AddRow(root, 0, Ui.MakePageHeader(null, "Chuyển sang PDF", "Chuyển hàng loạt Word, Excel và ảnh sang PDF, hoặc gộp tất cả thành 1 file", null, Ui.MakePdfLogo(32)));

            // Files
            var folderRow = new DockPanel();
            var folderLabel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(2, 0, 10, 0) };
            var folderIcon = Ui.Icon(Glyph.Folder, 13, Ui.Blue); folderIcon.Margin = new Thickness(0, 0, 6, 0);
            folderLabel.Children.Add(folderIcon);
            folderLabel.Children.Add(new TextBlock { Text = "File cần chuyển", FontSize = 12, Foreground = Ui.Body, VerticalAlignment = VerticalAlignment.Center });
            var folderField = new DockPanel();
            DockPanel.SetDock(_clearBtn, Dock.Right);
            DockPanel.SetDock(_spinner, Dock.Right);
            _spinner.Margin = new Thickness(6, 0, 6, 0);
            folderField.Children.Add(_clearBtn);
            folderField.Children.Add(_spinner);
            folderField.Children.Add(_folderText);
            var folderBox = new Border { Background = Ui.Subtle, BorderBrush = Ui.Divider, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(7), Height = 32, Padding = new Thickness(10, 0, 4, 0), Child = folderField };
            _chooseFilesBtn.Margin = new Thickness(8, 0, 0, 0);
            _chooseBtn.Margin = new Thickness(6, 0, 0, 0);
            DockPanel.SetDock(folderLabel, Dock.Left);
            DockPanel.SetDock(_chooseBtn, Dock.Right);
            DockPanel.SetDock(_chooseFilesBtn, Dock.Right);
            folderRow.Children.Add(folderLabel);
            folderRow.Children.Add(_chooseBtn);
            folderRow.Children.Add(_chooseFilesBtn);
            folderRow.Children.Add(folderBox);
            AddRow(root, 1, Ui.MakeCard(folderRow, new Thickness(12, 10, 12, 10), new Thickness(0, 0, 0, 10)));

            // Merge switch
            var options = new DockPanel { MinHeight = 32 };
            var mergeLabel = new TextBlock { Text = "Gộp thành 1 file PDF", FontSize = 12.5, Foreground = Ui.Body, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(9, 0, 0, 0) };
            DockPanel.SetDock(_merge, Dock.Left);
            DockPanel.SetDock(mergeLabel, Dock.Left);
            options.Children.Add(_merge);
            options.Children.Add(mergeLabel);
            options.Children.Add(_mergeNote);
            AddRow(root, 2, Ui.MakeCard(options, new Thickness(12, 8, 12, 8), new Thickness(0, 0, 0, 10)));

            // File list: search, header, rows, footer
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
            AddRow(root, 3, Ui.MakeCard(listGrid, new Thickness(0), new Thickness(0, 0, 0, 10)));

            // Progress + actions
            var bottom = new DockPanel();
            var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0) };
            _retryBtn.Margin = _resumeBtn.Margin = _convertBtn.Margin = new Thickness(0, 0, 6, 0);
            actions.Children.Add(_retryBtn);
            actions.Children.Add(_resumeBtn);
            actions.Children.Add(_convertBtn);
            actions.Children.Add(_stopBtn);
            DockPanel.SetDock(actions, Dock.Right);
            bottom.Children.Add(actions);
            var meter = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            meter.Children.Add(_progressText);
            _progress.Template = PrintPage.RoundedBar(_progress.Height / 2);
            meter.Children.Add(_progress);
            meter.Children.Add(_currentText);
            bottom.Children.Add(meter);
            AddRow(root, 4, Ui.MakeCard(bottom, new Thickness(14, 10, 14, 10)));
            Content = PrintPage.WithDropOverlay(root, "File: chuyển đúng các file thả vào · Thư mục: chuyển mọi file Word, Excel, ảnh, PDF trong đó và các thư mục con", out _drop);

            _merge.IsChecked = AppSetting.Get("PdfMerge", 0) == 1;
            ShowFolder();
            ShowMergeNote();
            ShowSortArrows();
            UpdateOptions();

            _chooseFilesBtn.Click += (s, e) => Choose(false);
            _chooseBtn.Click += (s, e) => Choose(true);
            _clearBtn.Click += (s, e) => { _sources = new List<string>(); LoadFolder(); };
            _merge.Click += (s, e) => MergeChanged();
            _searchBox.TextChanged += (s, e) => SortRows();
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
            _convertBtn.Click += (s, e) => StartRun(null);
            _resumeBtn.Click += (s, e) => StartRun(ResumeRows());
            _retryBtn.Click += (s, e) =>
            {
                var failed = new List<Row>();
                foreach (Row row in _rows) if (row.Rank == 0 && row.Selected) failed.Add(row);
                StartRun(failed);
            };
            _stopBtn.Click += (s, e) =>
            {
                if (_cancel != null) _cancel.Cancel();
                _stopBtn.IsEnabled = false;
                _currentText.Text = "Đang dừng: chờ file đang chuyển xong…";
            };

            // Dropping files and folders from Explorer onto the page
            AllowDrop = true;
            PreviewDragEnter += (s, e) => OnDrag(e, false);
            PreviewDragOver += (s, e) => OnDrag(e, false);
            PreviewDragLeave += (s, e) =>
            {
                if (e.Data.GetDataPresent(RowFormat)) return;
                int tick = _dragTick; // a leave between child elements is followed by a DragOver at once
                Dispatcher.BeginInvoke(new Action(() => { if (tick == _dragTick) EndDrag(e); }));
            };
            PreviewDrop += (s, e) => OnDrag(e, true);

            // Dragging a row to a new place in the list
            _list.PreviewMouseLeftButtonDown += (s, e) => { _pressed = _busy ? null : RowAt(e.OriginalSource, true); _pressAt = e.GetPosition(_list); };
            _list.PreviewMouseMove += (s, e) =>
            {
                if (_pressed == null || e.LeftButton != MouseButtonState.Pressed) return;
                Vector moved = e.GetPosition(_list) - _pressAt;
                if (Math.Abs(moved.X) < SystemParameters.MinimumHorizontalDragDistance && Math.Abs(moved.Y) < SystemParameters.MinimumVerticalDragDistance) return;
                _moving = _pressed;
                _pressed = null;
                var box = _list.ItemContainerGenerator.ContainerFromItem(_moving.View) as FrameworkElement;
                _movingHeight = box != null ? box.ActualHeight : 43;
                if (box != null) { box.Opacity = 0.6; Panel.SetZIndex(box, 1); } // slides over the rows making room
                try { DragDrop.DoDragDrop(_list, new DataObject(RowFormat, _moving), DragDropEffects.Move); }
                finally
                {
                    if (box != null) { box.Opacity = 1; Panel.SetZIndex(box, 0); }
                    Shuffle(-1); // let go outside the list: everything slides back (after a drop there is nothing left to move)
                    _moving = null;
                }
            };
            _list.GiveFeedback += (s, e) =>
            {
                if (_moving == null) return;
                e.UseDefaultCursors = false;
                Mouse.SetCursor(e.Effects == DragDropEffects.None ? Cursors.No : Cursors.Hand);
                e.Handled = true;
            };
            _list.DragOver += (s, e) =>
            {
                if (!e.Data.GetDataPresent(RowFormat) || _moving == null) return;
                e.Effects = DragDropEffects.Move;
                e.Handled = true;
                double y = e.GetPosition(_list).Y;
                Shuffle(y);
                ScrollViewer scroller = FindScroller(_list); // near the top or bottom edge: scroll on
                if (scroller != null && y < 28) scroller.LineUp();
                else if (scroller != null && y > _list.ActualHeight - 28) scroller.LineDown();
            };
            _list.DragLeave += (s, e) =>
            {
                Point p = e.GetPosition(_list); // also raised moving between the list's own children
                if (_moving != null && (p.X < 0 || p.Y < 0 || p.X >= _list.ActualWidth || p.Y >= _list.ActualHeight)) Shuffle(-1);
            };
            _list.Drop += (s, e) =>
            {
                if (_moving == null || !e.Data.GetDataPresent(RowFormat)) return;
                e.Handled = true;
                e.Effects = DragDropEffects.Move;
                Shuffle(e.GetPosition(_list).Y);
                Row row = _moving, before = _insertAt < _others.Count ? _others[_insertAt] : null;
                Row after = before == null && _others.Count > 0 ? _others[_others.Count - 1] : null;
                Settle();
                if (before != null) MoveRow(row, before, false);
                else if (after != null) MoveRow(row, after, true);
            };
        }

        private static void AddRow(Grid grid, int row, UIElement child)
        {
            Grid.SetRow(child, row);
            grid.Children.Add(child);
        }

        private static bool Convertible(string file)
        {
            return (FilePrinter.IsSupported(file) || PdfJoin.IsImage(file)) && !System.IO.Path.GetFileName(file).StartsWith("~$"); // ~$ = Office's lock file
        }

        private bool Merging { get { return _merge.IsChecked == true; } }

        // Not merging, a PDF has nothing to become.
        private bool Wanted(Row row) { return Merging || !FilePrinter.IsPdf(row.Path); }

        private void Post(Action action) { Dispatcher.BeginInvoke(action); }

        private void ShowMergeNote()
        {
            _mergeNote.Text = Merging
                ? "Mọi file được tích chọn thành 1 file PDF theo thứ tự trong danh sách (kéo dòng để đổi chỗ), bạn chọn nơi lưu khi bấm Chuyển. File PDF có sẵn cũng được gộp vào."
                : "Mỗi file thành 1 file PDF cùng tên, lưu cạnh file gốc (trùng tên thì thêm số, không ghi đè). File PDF có sẵn được bỏ qua.";
        }

        // Results of the other mode mean nothing in this one.
        private void MergeChanged()
        {
            AppSetting.Set("PdfMerge", Merging ? 1 : 0);
            ShowMergeNote();
            ResetRun();
            foreach (Row row in _rows) Waiting(row);
            UpdateSummary();
        }

        private void ResetRun()
        {
            _lastRun = null;
            _resumable = false;
            _mergeTarget = null;
            foreach (Row row in _order) { row.Output = null; row.Converted = null; }
        }

        private void UpdateOptions()
        {
            bool idle = !_busy;
            _chooseFilesBtn.IsEnabled = _chooseBtn.IsEnabled = _clearBtn.IsEnabled = _merge.IsEnabled = _selectAll.IsEnabled = idle;
            foreach (Row row in _order) row.Check.IsEnabled = idle;
            _convertBtn.IsEnabled = _resumeBtn.IsEnabled = idle && _rows.Count > 0;
            UpdateSummary();
        }

        private void UpdateSummary()
        {
            int selected = 0, errors = 0, shown = 0, shownSelected = 0, word = 0, excel = 0, images = 0, pdf = 0;
            foreach (Row row in _rows)
            {
                if (Shown(row)) { shown++; if (row.Selected) shownSelected++; }
                if (!row.Selected) continue;
                selected++;
                if (row.Rank == 0) errors++;
                if (FilePrinter.IsExcel(row.Path)) excel++;
                else if (FilePrinter.IsPdf(row.Path)) pdf++;
                else if (PdfJoin.IsImage(row.Path)) images++;
                else word++;
            }
            _selectAll.IsChecked = shown > 0 && shownSelected == shown;

            _retryBtn.Visibility = !_busy && errors > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (errors > 0) Ui.SetButtonContent(_retryBtn, "Chuyển lại " + errors + " file lỗi", Glyph.Sync);
            int left = _resumable && !_busy ? ResumeRows().Count : 0;
            _resumeBtn.Visibility = left > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (left > 0) Ui.SetButtonContent(_resumeBtn, "Tiếp tục chuyển (" + left + " file)", Glyph.Play);
            string text = left > 0 ? "Chuyển lại từ đầu" : "Chuyển PDF";
            if (!text.Equals(_convertBtn.Tag)) { Ui.SetButtonContent(_convertBtn, text, null, Ui.MakePdfLogo(16, true)); _convertBtn.Tag = text; }

            if (_rows.Count == 0)
            {
                _summary.Text = _spinner.Visibility == Visibility.Visible ? "Đang đọc danh sách file…"
                    : _sources.Count == 0 ? "Chọn hoặc kéo thả file, thư mục Word, Excel, ảnh cần chuyển sang PDF"
                    : "Không có file Word, Excel, ảnh (.jpg, .png, .bmp, .gif, .tif) hay PDF trong mục đã chọn";
                return;
            }
            var parts = new List<string>();
            if (word > 0) parts.Add(word + " Word");
            if (excel > 0) parts.Add(excel + " Excel");
            if (images > 0) parts.Add(images + " ảnh");
            if (pdf > 0) parts.Add(pdf + " PDF");
            _summary.Text = (shown < _rows.Count ? "Tìm thấy " + shown + "/" : "") + _rows.Count + " file · đã chọn " + selected
                + (parts.Count > 0 ? " (" + string.Join(", ", parts) + ")" : "") + " · kéo một dòng để đổi vị trí";
        }

        // ---------- Files ----------

        private void Choose(bool folders)
        {
            string start = _sources.Count == 0 ? "" : Directory.Exists(_sources[0]) ? _sources[0] : System.IO.Path.GetDirectoryName(_sources[0]);
            var types = new List<string>(FilePrinter.WordTypes);
            types.AddRange(FilePrinter.ExcelTypes);
            types.AddRange(PdfJoin.ImageTypes);
            types.Add(".pdf");
            string[] chosen;
            try
            {
                chosen = FolderPicker.PickMany(new WindowInteropHelper(_owner).Handle, start,
                    folders ? "Chọn thư mục chứa file cần chuyển" : "Chọn file cần chuyển", folders, "Word, Excel, ảnh, PDF", "*" + string.Join(";*", types));
            }
            catch (Exception ex) { Ui.Alert(_owner, "Không mở được hộp chọn:\n" + ex.Message, Title, "warning"); return; }
            if (chosen.Length == 0) return;
            _sources = new List<string>(chosen);
            LoadFolder();
        }

        private void ShowFolder()
        {
            _folderText.ToolTip = _sources.Count > 1 ? string.Join("\n", _sources) : null;
            _clearBtn.Visibility = _sources.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
            _folderText.Text = _sources.Count == 0 ? "Chưa chọn · bấm Chọn file, Chọn thư mục hoặc kéo thả file, thư mục vào đây"
                : _sources.Count > 1 ? "Đã chọn " + PrintPage.Describe(_sources) : _sources[0];
            _folderText.Foreground = _sources.Count == 0 ? Ui.Muted : Ui.Text;
        }

        private void LoadFolder()
        {
            if (_busy) return;
            ShowFolder();
            DeleteTemp();
            ResetRun();
            _order = new List<Row>();
            _sortColumn = 0;
            _sortDescending = false;
            _progress.Value = 0;
            _progressText.Text = "Tiến trình";
            _currentText.Text = "";
            int load = ++_load;
            List<string> sources = _sources;
            _spinner.Visibility = sources.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            SortRows();
            UpdateOptions();
            if (sources.Count == 0) return;

            ThreadPool.QueueUserWorkItem(_ => // a network folder with many subfolders can take a while
            {
                var files = new List<KeyValuePair<string, string>>(); // file -> name shown, as on the print page
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (string source in sources)
                {
                    if (Directory.Exists(source))
                    {
                        string top = source.TrimEnd('\\');
                        string shownFrom = (sources.Count == 1 ? top : System.IO.Path.GetDirectoryName(top) ?? top).TrimEnd('\\');
                        var inside = new List<string>();
                        PrintPage.Collect(source, inside, Convertible);
                        foreach (string file in inside)
                            if (seen.Add(file)) files.Add(new KeyValuePair<string, string>(file, file.Substring(shownFrom.Length + 1)));
                    }
                    else if (File.Exists(source) && Convertible(source) && seen.Add(source))
                        files.Add(new KeyValuePair<string, string>(source, System.IO.Path.GetFileName(source)));
                }
                files.Sort((a, b) => Printers.StrCmpLogicalW(a.Value, b.Value)); // Explorer's order to start with
                Post(() =>
                {
                    if (load != _load) return; // another choice was made meanwhile
                    _spinner.Visibility = Visibility.Collapsed;
                    foreach (KeyValuePair<string, string> file in files)
                    {
                        var row = new Row(file.Key, file.Value);
                        row.View = BuildRow(row);
                        Waiting(row);
                        _order.Add(row);
                    }
                    SortRows();
                    UpdateOptions();
                });
            });
        }

        // ---------- List: columns, sorting, searching, moving rows ----------

        // The name column of every row follows the header's, so dragging the header grip resizes them all.
        private Grid MakeColumns(bool header)
        {
            var g = new Grid();
            for (int column = 0; column < 2; column++) // the lines between columns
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
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            return g;
        }

        private Grid BuildTableHeader()
        {
            var g = MakeColumns(true);
            Grid.SetColumn(_selectAll, 0);
            g.Children.Add(_selectAll);
            string[] names = { null, "TÊN FILE", "TÌNH TRẠNG" };
            for (int column = SortName; column <= SortStatus; column++)
            {
                int sortBy = column;
                var title = new TextBlock { Text = names[column], FontSize = 10.5, FontWeight = FontWeights.SemiBold, Foreground = Ui.Muted, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
                _headerTitles[column] = title;
                _sortUp[column] = new System.Windows.Shapes.Path { Data = Geometry.Parse("M0,4 L3.5,0 L7,4 Z"), Margin = new Thickness(0, 0, 0, 2) };
                _sortDown[column] = new System.Windows.Shapes.Path { Data = Geometry.Parse("M0,0 L3.5,4 L7,0 Z") };
                var arrows = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) };
                arrows.Children.Add(_sortUp[column]);
                arrows.Children.Add(_sortDown[column]);
                var content = new DockPanel { Margin = new Thickness(8, 0, 9, 0) };
                DockPanel.SetDock(arrows, Dock.Right);
                content.Children.Add(arrows);
                content.Children.Add(title);
                var cell = new Button { Template = DayNightSwitch.PlainTemplate(), FocusVisualStyle = (Style)Ui.Resources["FocusRing"], Cursor = Cursors.Hand, ToolTip = "Bấm để sắp xếp tăng, giảm, rồi về thứ tự của danh sách", Content = new Border { Background = Brushes.Transparent, Child = content } };
                System.Windows.Automation.AutomationProperties.SetName(cell, title.Text);
                cell.Click += (s, e) =>
                {
                    if (_sortColumn != sortBy) { _sortColumn = sortBy; _sortDescending = false; }
                    else if (!_sortDescending) _sortDescending = true;
                    else { _sortColumn = 0; _sortDescending = false; } // third click: back to the list's own order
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
                double widest = Math.Max(200, _list.ActualWidth - 38 - 160); // leave room for the status column
                _nameColumn.Width = new GridLength(Math.Max(160, Math.Min(widest, _nameColumn.Width.Value + e.HorizontalChange)));
            };
            grip.DragCompleted += (s, e) => AppSetting.Set("PdfNameWidth", (int)_nameColumn.Width.Value);
            Grid.SetColumn(grip, SortName);
            g.Children.Add(grip);
            return g;
        }

        private Grid BuildRow(Row row)
        {
            var g = MakeColumns(false);
            g.MinHeight = 42;
            g.Background = Brushes.Transparent; // the whole row takes a double-click or a drag
            g.Tag = row;
            row.Check.Click += (s, e) => { ShowSelection(row); UpdateSummary(); };
            System.Windows.Automation.AutomationProperties.SetName(row.Check, System.IO.Path.GetFileName(row.Path));
            Grid.SetColumn(row.Check, 0);
            g.Children.Add(row.Check);

            var name = new DockPanel { Margin = new Thickness(4, 4, 6, 4), VerticalAlignment = VerticalAlignment.Center, ToolTip = row.Path + "\nNhấp đúp để mở · kéo để đổi vị trí" };
            ImageSource icon = PrintPage.FileIcon(row.Path);
            FrameworkElement iconView = icon != null ? (FrameworkElement)new Image { Source = icon, Width = 16, Height = 16 } : Ui.Icon(Glyph.OpenFile, 14, Ui.Blue);
            RenderOptions.SetBitmapScalingMode(iconView, BitmapScalingMode.HighQuality);
            iconView.Margin = new Thickness(0, 0, 9, 0);
            iconView.VerticalAlignment = VerticalAlignment.Center;
            DockPanel.SetDock(iconView, Dock.Left);
            name.Children.Add(iconView);
            var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            texts.Children.Add(row.NameText);
            texts.Children.Add(row.FolderText);
            if (System.IO.Path.GetDirectoryName(row.Relative).Length == 0) row.FolderText.Visibility = Visibility.Collapsed;
            name.Children.Add(texts);
            Grid.SetColumn(name, 1);
            g.Children.Add(name);
            Grid.SetColumn(row.Status, 2);
            g.Children.Add(row.Status);
            g.MouseLeftButtonDown += (s, e) =>
            {
                if (e.ClickCount != 2) return;
                try { Process.Start(row.Output != null && File.Exists(row.Output) ? row.Output : row.Path); }
                catch (Exception ex) { Ui.Alert(_owner, "Không mở được file:\n" + ex.Message, Title, "warning"); }
            };
            return g;
        }

        private void SortRows()
        {
            var position = new Dictionary<Row, int>();
            for (int i = 0; i < _order.Count; i++) position[_order[i]] = i;
            Comparison<Row> compare = (a, b) => position[a].CompareTo(position[b]);
            if (_sortColumn == SortName) compare = (a, b) => { int c = Printers.StrCmpLogicalW(a.Relative, b.Relative); return c != 0 ? c : position[a].CompareTo(position[b]); };
            else if (_sortColumn == SortStatus) compare = (a, b) => { int c = a.Rank.CompareTo(b.Rank); return c != 0 ? c : position[a].CompareTo(position[b]); };
            _rows.Clear();
            _rows.AddRange(_order);
            _rows.Sort((a, b) => _sortDescending ? compare(b, a) : compare(a, b));
            string query = _searchBox.Text.Trim();
            _list.Items.Clear();
            foreach (Row row in _rows)
            {
                Ui.ShowMatch(row.NameText, System.IO.Path.GetFileName(row.Path), query);
                Ui.ShowMatch(row.FolderText, System.IO.Path.GetDirectoryName(row.Relative), query);
                if (Shown(row)) _list.Items.Add(row.View);
            }
            ShowSortArrows();
            UpdateSummary();
        }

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

        // The order on screen becomes the list's own order, with the row moved before or after the target (null: to the end).
        private void MoveRow(Row row, Row target, bool after)
        {
            if (row == target) return;
            var order = new List<Row>(_rows);
            order.Remove(row);
            int at = target == null ? order.Count : order.IndexOf(target) + (after ? 1 : 0);
            order.Insert(at, row);
            _order = order;
            _sortColumn = 0;
            _sortDescending = false;
            SortRows();
            _list.ScrollIntoView(row.View);
        }

        // While a row is dragged, the rows on screen slide apart to open a gap where it would land, and the row slides into it.
        // y: the pointer in list coordinates; below 0, everything slides back. Leaves _insertAt (into _others) for the drop.
        private void Shuffle(double y)
        {
            if (y < 0)
            {
                foreach (FrameworkElement box in new List<FrameworkElement>(_shift.Keys)) Slide(box, 0);
                _insertAt = -1;
                return;
            }
            var boxes = new List<FrameworkElement>();
            var tops = new List<double>();
            FrameworkElement self = null;
            int selfAt = -1; // among the others: how many come before the dragged row
            _others.Clear();
            foreach (object item in _list.Items)
            {
                var box = _list.ItemContainerGenerator.ContainerFromItem(item) as FrameworkElement;
                if (box == null) continue; // off screen, not drawn
                var row = (Row)((FrameworkElement)item).Tag;
                if (row == _moving) { self = box; selfAt = boxes.Count; continue; }
                boxes.Add(box);
                tops.Add(box.TranslatePoint(new Point(0, 0), _list).Y - Offset(box)); // where it sits unshifted
                _others.Add(row);
            }
            int k = 0;
            while (k < boxes.Count && tops[k] + boxes[k].ActualHeight / 2 < y) k++;
            _insertAt = k;
            double h = _movingHeight, selfMove = 0;
            for (int j = 0; j < boxes.Count; j++)
            {
                double to = 0;
                if (selfAt < 0) to = j >= k ? h : 0; // the dragged row scrolled away: just open a gap
                else if (j < selfAt && j >= k) { to = h; selfMove -= boxes[j].ActualHeight; }
                else if (j >= selfAt && j < k) { to = -h; selfMove += boxes[j].ActualHeight; }
                Slide(boxes[j], to);
            }
            if (self != null) Slide(self, selfMove);
        }

        private static double Offset(FrameworkElement box)
        {
            var move = box.RenderTransform as TranslateTransform;
            return move == null ? 0 : move.Y;
        }

        private void Slide(FrameworkElement box, double to)
        {
            double now;
            if (_shift.TryGetValue(box, out now) && Math.Abs(now - to) < 0.5) return;
            _shift[box] = to;
            var move = box.RenderTransform as TranslateTransform;
            if (move == null || move.IsFrozen) { move = new TranslateTransform(); box.RenderTransform = move; }
            move.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(to, TimeSpan.FromMilliseconds(Ui.Motion ? 170 : 0)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        }

        // Rows put straight to rest before the list is rebuilt in its new order, which shows them where they slid to.
        private void Settle()
        {
            foreach (FrameworkElement box in _shift.Keys)
            {
                var move = box.RenderTransform as TranslateTransform;
                if (move == null) continue;
                move.BeginAnimation(TranslateTransform.YProperty, null);
                move.Y = 0;
            }
            _shift.Clear();
        }

        // The row an element belongs to; with skipControls, none when the press is on its tick box.
        private static Row RowAt(object source, bool skipControls)
        {
            for (var d = source as DependencyObject; d != null; d = d is Visual ? VisualTreeHelper.GetParent(d) : LogicalTreeHelper.GetParent(d))
            {
                if (skipControls && d is ButtonBase) return null;
                var element = d as FrameworkElement;
                if (element != null && element.Tag is Row) return (Row)element.Tag;
            }
            return null;
        }

        private static ScrollViewer FindScroller(DependencyObject d)
        {
            if (d is ScrollViewer) return (ScrollViewer)d;
            for (int i = 0; i < VisualTreeHelper.GetChildrenCount(d); i++)
            {
                ScrollViewer found = FindScroller(VisualTreeHelper.GetChild(d, i));
                if (found != null) return found;
            }
            return null;
        }

        // ---------- Row status ----------

        private static void SetStatus(Row row, string text, SolidColorBrush brush)
        {
            row.Status.Text = text;
            row.Status.Foreground = brush;
            row.Status.ToolTip = text.Length > 45 ? text : null;
            row.Rank = brush == Ui.Red ? 0 : brush == Ui.Amber ? 1 : brush == Ui.Blue ? 2 : brush == Ui.Green ? 4 : 3;
        }

        private void Waiting(Row row)
        {
            SetStatus(row, !row.Selected ? NotChosen : Merging ? "Chờ gộp" : FilePrinter.IsPdf(row.Path) ? "Bỏ qua: đã là PDF" : "Chờ chuyển", Ui.Muted);
        }

        // On (un)ticking, only a file still waiting or stopped changes label; done and failed ones keep their result.
        private void ShowSelection(Row row)
        {
            if (row.Rank == 3 || row.Status.Text == StoppedText) Waiting(row);
        }

        // The ticked files of the last full run that are not done (stopped, failed or not reached), in list order.
        private List<Row> ResumeRows()
        {
            var rows = new List<Row>();
            if (_lastRun != null) foreach (Row row in _rows) if (_lastRun.Contains(row) && row.Selected && row.Rank != 4 && Wanted(row)) rows.Add(row);
            return rows;
        }

        // ---------- Drag and drop from Explorer (as on the print page) ----------

        private List<string> DroppedPaths(DragEventArgs e)
        {
            if (e.Data == _dragData) return _dragPaths; // checking paths on every mouse move is slow on network drives
            _dragData = e.Data;
            var paths = e.Data.GetData(DataFormats.FileDrop) as string[];
            _dragPaths = paths == null ? null : new List<string>();
            if (paths != null)
                foreach (string path in paths)
                    if (Directory.Exists(path) || (File.Exists(path) && Convertible(path))) _dragPaths.Add(path);
            return _dragPaths;
        }

        private void OnDrag(DragEventArgs e, bool drop)
        {
            if (e.Data.GetDataPresent(RowFormat)) return; // a row moving inside the list: the list handles it
            e.Handled = true;
            _dragTick++;
            List<string> paths = DroppedPaths(e);
            bool ok = paths != null && paths.Count > 0 && !_busy;
            e.Effects = ok ? DragDropEffects.Copy : DragDropEffects.None;
            PrintPage.ShowDrop(_drop, ok && !drop);
            string caption = paths == null ? null
                : _busy ? "Đang chuyển, chưa đổi được file khác"
                : paths.Count == 0 ? "Không có file Word, Excel, ảnh hay PDF"
                : "Chuyển " + PrintPage.Describe(paths);
            if (drop)
            {
                _dragging = false;
                _dragData = null;
                PrintPage.ShellDrag.Drop(this, e);
                if (!ok) return;
                _sources = paths;
                LoadFolder();
                return;
            }
            PrintPage.ShellDrag.Show(this, e, !_dragging, caption, ok);
            _dragging = true;
        }

        private void EndDrag(DragEventArgs e)
        {
            PrintPage.ShowDrop(_drop, false);
            if (_dragging) PrintPage.ShellDrag.Leave(e);
            _dragging = false;
            _dragData = null;
        }

        // ---------- Converting (one STA thread; Office needs STA) ----------

        // only = null runs every ticked file from the top; otherwise just those (resume, retry).
        // Merging, the run ends by joining every ticked file that is ready, in list order.
        private void StartRun(List<Row> only)
        {
            if (_busy) return;
            bool merge = Merging;
            var targets = new List<Row>();
            foreach (Row row in only ?? _rows) if (row.Selected && Wanted(row)) targets.Add(row);
            if (targets.Count == 0)
            {
                Ui.Alert(_owner, merge ? "Hãy tích chọn ít nhất một file." : "Hãy tích chọn ít nhất một file Word, Excel hoặc ảnh (file PDF có sẵn chỉ dùng khi gộp).", Title, "warning");
                return;
            }
            string target = _mergeTarget; // resume and retry add to the same file
            if (merge && (only == null || target == null))
            {
                target = AskMergedName();
                if (target == null) return;
            }
            bool install = targets.Exists(r => r.Office) && System.Drawing.Printing.PrinterSettings.InstalledPrinters.Count == 0
                && Ui.Confirm(_owner, "Máy này chưa có máy in nào, kể cả máy in ảo. Word và Excel cần ít nhất một máy in để dàn trang khi xuất PDF."
                    + "\n\nBật máy in ảo «Microsoft Print to PDF» có sẵn trong Windows? (Windows sẽ hỏi quyền quản trị, không cần mạng)", Title, false, "Bật máy in ảo", "Bỏ qua");

            if (only == null)
            {
                ResetRun();
                _lastRun = targets;
                foreach (Row row in _rows) Waiting(row);
            }
            foreach (Row row in targets) { row.Output = null; row.Converted = null; Waiting(row); }
            _mergeTarget = merge ? target : null;

            // Merging: what each ticked file adds (null until this run makes it), in list order.
            var join = new List<KeyValuePair<Row, string>>();
            if (merge)
            {
                var pending = new HashSet<Row>(targets);
                foreach (Row row in _rows)
                {
                    if (!row.Selected) continue;
                    if (pending.Contains(row)) join.Add(new KeyValuePair<Row, string>(row, null));
                    else if (row.Rank == 4 && !row.Office) join.Add(new KeyValuePair<Row, string>(row, row.Path));
                    else if (row.Rank == 4 && row.Converted != null && File.Exists(row.Converted)) join.Add(new KeyValuePair<Row, string>(row, row.Converted));
                }
            }

            _busy = true;
            _resumable = false;
            _stopBtn.IsEnabled = true;
            UpdateOptions();
            _progress.Maximum = targets.Count;
            _progress.Value = 0;
            _progressText.Text = "Đang chuyển 0/" + targets.Count + " file";
            _currentText.Text = "";
            _currentText.Foreground = Ui.Muted;
            if (_temp == null) _temp = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "vtool-pdf-" + Guid.NewGuid().ToString("N"));
            string temp = _temp, merged = merge ? _mergeTarget : null;
            var cancel = new CancellationTokenSource();
            _cancel = cancel;
            _worker = new Thread(() => ConvertAll(targets, join, merged, temp, install, cancel.Token)) { IsBackground = true, Name = "Convert to PDF" };
            _worker.SetApartmentState(ApartmentState.STA);
            _worker.Start();
        }

        // Beside the chosen folder (not inside it, where the next run would pick it up), named after it.
        private string AskMergedName()
        {
            string first = _sources[0].TrimEnd('\\');
            bool folder = _sources.Count == 1 && Directory.Exists(first);
            string where = folder ? System.IO.Path.GetDirectoryName(first) ?? first : System.IO.Path.GetDirectoryName(_rows[0].Path);
            string name = folder && System.IO.Path.GetFileName(first).Length > 0 ? System.IO.Path.GetFileName(first) : "Gộp PDF";
            var dialog = new Microsoft.Win32.SaveFileDialog
            {
                Title = "Lưu file PDF gộp",
                Filter = "PDF (*.pdf)|*.pdf",
                DefaultExt = ".pdf",
                AddExtension = true,
                OverwritePrompt = true,
                InitialDirectory = where,
                FileName = name + ".pdf"
            };
            return dialog.ShowDialog(_owner) == true ? dialog.FileName : null;
        }

        // "a.docx" -> "a.pdf", or "a (2).pdf" when that name is taken, so no file is overwritten.
        private static string FreeName(string path)
        {
            string stem = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(path), System.IO.Path.GetFileNameWithoutExtension(path));
            string name = stem + ".pdf";
            for (int i = 2; File.Exists(name); i++) name = stem + " (" + i + ").pdf";
            return name;
        }

        // Windows' own virtual printer, which Office needs to lay out pages. Windows asks for admin rights (UAC).
        // Returns null when a printer is there afterwards, else what went wrong.
        private static string InstallPdfPrinter()
        {
            const string script = "$ErrorActionPreference='Stop'; try { Enable-WindowsOptionalFeature -Online -FeatureName Printing-PrintToPDFServices-Features -All -NoRestart | Out-Null; "
                + "if (-not (Get-Printer -Name 'Microsoft Print to PDF' -ErrorAction SilentlyContinue)) { Add-Printer -Name 'Microsoft Print to PDF' -DriverName 'Microsoft Print To PDF' -PortName 'PORTPROMPT:' } } catch { exit 1 }";
            try
            {
                var start = new ProcessStartInfo("powershell.exe", "-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command \"" + script + "\"")
                {
                    Verb = "runas",
                    UseShellExecute = true,
                    WindowStyle = ProcessWindowStyle.Hidden
                };
                using (Process process = Process.Start(start)) process.WaitForExit();
            }
            catch (Win32Exception) { return "Chưa bật máy in ảo (quyền quản trị bị từ chối)."; }
            return System.Drawing.Printing.PrinterSettings.InstalledPrinters.Count > 0 ? null : "Chưa bật được máy in ảo Microsoft Print to PDF.";
        }

        private void ConvertAll(List<Row> targets, List<KeyValuePair<Row, string>> join, string merged, string temp, bool install, CancellationToken cancel)
        {
            int made = 0, failed = 0, stopped = 0, done = 0, joined = 0;
            string notice = null;
            bool saved = false;
            FilePrinter office = null;
            var ready = new Dictionary<Row, string>(); // what this run made for each file to join
            try
            {
                Directory.CreateDirectory(temp);
                if (install)
                {
                    Post(() => _currentText.Text = "Đang bật máy in ảo Microsoft Print to PDF…");
                    notice = InstallPdfPrinter();
                }
                for (int i = 0; i < targets.Count; i++)
                {
                    Row row = targets[i];
                    string path = row.Path;
                    if (cancel.IsCancellationRequested) { Post(() => SetStatus(row, StoppedText, Ui.Amber)); stopped++; continue; }
                    int number = i + 1;
                    Post(() =>
                    {
                        SetStatus(row, "Đang chuyển…", Ui.Blue);
                        _currentText.Text = "Đang chuyển " + number + "/" + targets.Count + ": " + row.Relative;
                        _list.ScrollIntoView(row.View);
                    });
                    string text, output = null, converted = null;
                    SolidColorBrush brush = Ui.Green;
                    try
                    {
                        if (row.Office && office == null) office = new FilePrinter();
                        if (merged != null)
                        {
                            if (row.Office)
                            {
                                converted = System.IO.Path.Combine(temp, Guid.NewGuid().ToString("N") + ".pdf");
                                office.SavePdf(path, converted);
                                ready[row] = converted;
                                text = "Đã chuyển, chờ gộp";
                            }
                            else { ready[row] = path; text = "Sẵn sàng gộp"; } // checked when joined
                        }
                        else
                        {
                            output = FreeName(path);
                            if (row.Office) office.SavePdf(path, output);
                            else using (var one = new PdfJoin(output)) { one.AddImage(path); one.Finish(); }
                            text = "✓ " + System.IO.Path.GetFileName(output);
                        }
                        made++;
                    }
                    catch (Exception ex) { text = "Lỗi: " + ex.Message; brush = Ui.Red; failed++; output = converted = null; }
                    int doneNow = ++done;
                    Post(() =>
                    {
                        SetStatus(row, text, brush);
                        row.Output = output;
                        row.Converted = converted;
                        _progress.Value = doneNow;
                        _progressText.Text = "Đang chuyển " + doneNow + "/" + targets.Count + " file";
                    });
                }

                if (merged != null && stopped > 0) notice = "Đã dừng: chưa lưu file gộp. Bấm «Tiếp tục chuyển» để chuyển nốt rồi gộp.";
                else if (merged != null)
                {
                    var parts = new List<KeyValuePair<Row, string>>();
                    foreach (KeyValuePair<Row, string> part in join)
                    {
                        string file = part.Value;
                        if (file != null || ready.TryGetValue(part.Key, out file)) parts.Add(new KeyValuePair<Row, string>(part.Key, file));
                    }
                    Post(() => { _stopBtn.IsEnabled = false; _progress.Maximum = Math.Max(1, parts.Count); _progress.Value = 0; }); // joining only copies, it is quick
                    using (var pdf = new PdfJoin(merged))
                    {
                        for (int i = 0; i < parts.Count; i++)
                        {
                            Row row = parts[i].Key;
                            string file = parts[i].Value;
                            int number = i + 1;
                            Post(() =>
                            {
                                SetStatus(row, "Đang gộp…", Ui.Blue);
                                _progressText.Text = "Đang gộp " + number + "/" + parts.Count + " file";
                                _currentText.Text = row.Relative;
                                _list.ScrollIntoView(row.View);
                            });
                            string text;
                            SolidColorBrush brush = Ui.Green;
                            try
                            {
                                int pages = PdfJoin.IsImage(row.Path) ? pdf.AddImage(file) : pdf.AddPdf(file);
                                text = "✓ Đã gộp " + pages + " trang";
                                joined++;
                            }
                            catch (Exception ex) { text = "Lỗi: " + ex.Message; brush = Ui.Red; failed++; }
                            Post(() => { SetStatus(row, text, brush); _progress.Value = number; });
                        }
                        if (pdf.Pages == 0) notice = "Không có trang nào để gộp.";
                        else { pdf.Finish(); saved = true; }
                    }
                }
            }
            catch (Exception ex) { notice = "Lỗi: " + ex.Message; }
            finally
            {
                if (office != null) office.Dispose();
                string summary = merged != null && saved ? "Đã gộp " + joined + " file vào 1 PDF" : "Đã chuyển " + made + "/" + targets.Count + " file";
                summary += (failed > 0 ? " · " + failed + " lỗi" : "") + (stopped > 0 ? " · " + stopped + " chưa chuyển" : "");
                if (saved) notice = (notice != null ? notice + " " : "") + "Đã lưu: " + merged + (failed > 0 ? " (thiếu các file lỗi)" : "");
                string message = notice;
                bool wasStopped = stopped > 0;
                Post(() => Finish(summary, message, saved ? merged : null, wasStopped));
            }
        }

        private void Finish(string summary, string notice, string merged, bool stopped)
        {
            _busy = false;
            _resumable = stopped; // offers "Tiếp tục chuyển" for the files that run did not reach
            _stopBtn.IsEnabled = false;
            _progressText.Text = summary;
            _currentText.Text = notice ?? "Xong. Nhấp đúp vào một file để mở bản PDF.";
            _currentText.Foreground = notice != null && merged == null ? Ui.Amber : Ui.Muted;
            UpdateOptions();
            if (Finished != null) Finished();
            if (merged != null && Ui.Confirm(_owner, "Đã lưu file PDF gộp:\n" + merged + "\n\nMở file này?", Title, false, "Mở", "Đóng"))
            {
                try { Process.Start(merged); }
                catch (Exception ex) { Ui.Alert(_owner, "Không mở được file:\n" + ex.Message, Title, "warning"); }
            }
        }

        // Office files converted for merging live here until the list changes or V-TOOL closes.
        private void DeleteTemp()
        {
            if (_temp == null) return;
            try { Directory.Delete(_temp, true); } catch (Exception) { }
            _temp = null;
        }

        public void Dispose()
        {
            if (_cancel != null) _cancel.Cancel();
            Thread worker = _worker;
            if (worker != null) worker.Join(TimeSpan.FromSeconds(20)); // let the current file finish so Office closes
            DeleteTemp();
        }
    }
}

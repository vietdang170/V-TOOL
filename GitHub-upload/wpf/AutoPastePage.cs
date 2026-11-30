using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Media;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using VietDang.AutoClick;
using WF = System.Windows.Forms;

namespace VietDang.VTool.Wpf
{
    internal sealed class AutoPastePage : UserControl, IDisposable
    {
        #region Win32 API
        [DllImport("user32.dll", SetLastError = true)] private static extern bool AddClipboardFormatListener(IntPtr hwnd);
        [DllImport("user32.dll", SetLastError = true)] private static extern bool RemoveClipboardFormatListener(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern uint GetClipboardSequenceNumber();
        [DllImport("user32.dll")] private static extern IntPtr GetClipboardOwner();
        [DllImport("user32.dll", SetLastError = true)] private static extern bool OpenClipboard(IntPtr hwnd);
        [DllImport("user32.dll", SetLastError = true)] private static extern bool CloseClipboard();
        [DllImport("user32.dll", SetLastError = true)] private static extern bool EmptyClipboard();
        [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetClipboardData(uint format, IntPtr data);
        [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr GetClipboardData(uint format);
        [DllImport("user32.dll")] private static extern uint EnumClipboardFormats(uint format);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClipboardFormatName(uint format, StringBuilder name, int count);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterClipboardFormat(string name);
        private delegate void WinEventProc(IntPtr hook, uint eventType, IntPtr hwnd, int objectId, int childId, uint thread, uint time);
        [DllImport("user32.dll")] private static extern IntPtr SetWinEventHook(uint eventMin, uint eventMax, IntPtr module, WinEventProc callback, uint process, uint thread, uint flags);
        [DllImport("user32.dll")] private static extern bool UnhookWinEvent(IntPtr hook);
        [DllImport("kernel32.dll")] private static extern UIntPtr GlobalSize(IntPtr memory);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr GlobalAlloc(uint flags, UIntPtr bytes);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr GlobalLock(IntPtr memory);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GlobalUnlock(IntPtr memory);
        [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr GlobalFree(IntPtr memory);
        [DllImport("ole32.dll")] private static extern int OleGetClipboard(out System.Runtime.InteropServices.ComTypes.IDataObject data);
        [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll", SetLastError = true)] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);
        private delegate bool EnumWindowProc(IntPtr hwnd, IntPtr parameter);
        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowProc callback, IntPtr parameter);
        [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr parent, EnumWindowProc callback, IntPtr parameter);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd, StringBuilder name, int count);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hwnd, uint command);
        [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hwnd, int index);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int count);
        [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out int value, int size);
        [DllImport("oleacc.dll")] private static extern int AccessibleObjectFromWindow(IntPtr hwnd, uint objectId, ref Guid interfaceId, [MarshalAs(UnmanagedType.Interface)] out object result);

        private const int WM_CLIPBOARDUPDATE = 0x031D, WM_HOTKEY = 0x0312, HOTKEY_ID = 9001;
        private const uint EVENT_SYSTEM_FOREGROUND = 0x0003, WINEVENT_OUTOFCONTEXT = 0x0000, CF_UNICODETEXT = 13;
        private const long MaxFormatBytes = 32L * 1024 * 1024, MaxOriginalBytes = 96L * 1024 * 1024;
        private const string RegSubKey = @"Software\AutoPasteValue";
        #endregion

        private readonly Window _owner;
        private readonly MessageWindow _msgWindow;
        private readonly DispatcherTimer _clipboardTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
        private readonly DispatcherTimer _swapTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        private readonly HashSet<string> _excludedApps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        private bool _isEnabled = true, _playSound, _trimSpaces, _listening = true, _hotkeyFailed, _disposed;
        private WF.Keys _hotkey;
        private uint _myLastClipboardSeq, _pendingClipboardSeq, _deferredSeq;
        private int _clipboardAttempts, _swapAttempts;
        private bool _processingClipboard, _showingOriginal;
        private List<KeyValuePair<uint, byte[]>> _originalFormats, _plainFormats;
        private IntPtr _foregroundHook;
        private WinEventProc _foregroundProc;

        private readonly Border _statePill, _appsPill;
        private readonly TextBlock _lblStatus = new TextBlock { FontWeight = FontWeights.SemiBold, FontSize = 17 };
        private readonly TextBlock _lblInfo = new TextBlock { FontSize = 12, Foreground = Ui.Muted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 14) };
        private readonly Button _btnToggle;
        private readonly TextBox _hotkeyBox = new TextBox
        {
            IsReadOnly = true,
            BorderThickness = new Thickness(0),
            Background = System.Windows.Media.Brushes.Transparent,
            FontFamily = Ui.Mono,
            FontWeight = FontWeights.Bold,
            FontSize = 12.5,
            Foreground = Ui.Text,
            VerticalContentAlignment = VerticalAlignment.Center,
            Cursor = Cursors.Hand
        };
        private readonly TextBlock _lblHotkeyHint = new TextBlock { FontSize = 11.5, Foreground = Ui.Muted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 12) };
        private readonly CheckBox _chkTrim, _chkSound;
        private readonly ListBox _lstExcluded = new ListBox();
        private readonly TextBlock _lblNoApps = new TextBlock();

        internal event Action ShowRequested;
        internal event Action StateChanged;
        internal bool PasteEnabled { get { return _isEnabled; } }

        internal AutoPastePage(Window owner)
        {
            _owner = owner;
            LoadSettings();
            _msgWindow = new MessageWindow(OnNativeMessage);

            _statePill = Ui.MakePill("ĐANG BẬT", Ui.GreenSoft, Ui.GreenLine, Ui.Green, true);
            _appsPill = Ui.MakePill("0 ứng dụng", Ui.Divider, Ui.Border, Ui.Body, false, true);
            _btnToggle = Ui.MakeButton("Bật AutoPasteValue", Glyph.Play, "SuccessButton", 42);
            _btnToggle.FontSize = 13.5;
            _btnToggle.Effect = Ui.CardShadow;
            _chkTrim = new FluentToggle { Content = "Tự động xóa dấu cách thừa (TRIM)", IsChecked = _trimSpaces, Margin = new Thickness(0, 0, 0, 10) };
            _chkSound = new FluentToggle { Content = "Phát âm thanh khi bật / tắt", IsChecked = _playSound };

            var root = new Grid { Margin = new Thickness(12, 12, 14, 12) };
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            // 1. Header
            var header = Ui.MakePageHeader(Glyph.Paste, "Tự động dán giá trị",
                "AutoPasteValue · Chuyển nội dung copy thành giá trị thuần, giữ Tab và xuống dòng cho Excel và Google Sheets", _statePill);
            Grid.SetRow(header, 0);
            root.Children.Add(header);

            // 2. Status + Options row
            var mid = new Grid { Margin = new Thickness(0, 0, 0, 10) };
            mid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            mid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
            mid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var statusBody = new DockPanel { LastChildFill = true };
            DockPanel.SetDock(_btnToggle, Dock.Bottom);
            statusBody.Children.Add(_btnToggle);
            var statusTop = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            statusTop.Children.Add(_lblStatus);
            statusTop.Children.Add(_lblInfo);
            statusBody.Children.Add(statusTop);

            var statusCard = Ui.MakeTitledCard(Glyph.Flash, "Trạng thái hoạt động", statusBody, null, null, null, new Thickness(16, 14, 16, 14));
            Grid.SetColumn(statusCard, 0);
            mid.Children.Add(statusCard);

            _hotkeyBox.Text = Hotkeys.Describe(_hotkey);
            AutomationProperties.SetName(_hotkeyBox, "Phím tắt bật/tắt AutoPasteValue");

            var optStack = new StackPanel();
            optStack.Children.Add(new TextBlock { Text = "Phím tắt bật/tắt (bấm vào ô rồi nhấn tổ hợp phím)", FontSize = 11.5, Foreground = Ui.Muted, Margin = new Thickness(0, 0, 0, 5) });
            optStack.Children.Add(AutoClickPage.WrapKeyField(_hotkeyBox, Glyph.Keyboard, Ui.Blue));
            optStack.Children.Add(_lblHotkeyHint);
            optStack.Children.Add(_chkTrim);
            optStack.Children.Add(_chkSound);

            var optCard = Ui.MakeTitledCard(Glyph.Keyboard, "Phím tắt và tùy chọn", optStack, null, null, null, new Thickness(16, 12, 16, 14));
            Grid.SetColumn(optCard, 2);
            mid.Children.Add(optCard);

            Grid.SetRow(mid, 1);
            root.Children.Add(mid);

            // 3. Excluded apps card
            var exGrid = new Grid();
            exGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            exGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
            exGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(154) });
            exGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            exGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var listFrame = new Border
            {
                Background = Ui.Surface,
                BorderBrush = Ui.Strong,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(2)
            };
            var listHost = new Grid();
            _lstExcluded.BorderThickness = new Thickness(0);
            _lstExcluded.Background = Ui.Surface;
            _lstExcluded.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            _lstExcluded.ItemContainerStyle = MakeExcludedItemStyle();
            listHost.Children.Add(_lstExcluded);

            _lblNoApps.Text = "Chưa có ứng dụng nào trong danh sách.\nBấm “App đang mở” hoặc “Chọn file .exe” để thêm.";
            _lblNoApps.Foreground = Ui.Muted;
            _lblNoApps.FontSize = 12;
            _lblNoApps.TextAlignment = TextAlignment.Center;
            _lblNoApps.HorizontalAlignment = HorizontalAlignment.Center;
            _lblNoApps.VerticalAlignment = VerticalAlignment.Center;
            _lblNoApps.IsHitTestVisible = false;
            listHost.Children.Add(_lblNoApps);
            listFrame.Child = listHost;
            Grid.SetRow(listFrame, 0); Grid.SetColumn(listFrame, 0);
            exGrid.Children.Add(listFrame);

            var exBtns = new StackPanel();
            var runningBtn = Ui.MakeButton("App đang mở", Glyph.Add, "SecondaryButton", 34); runningBtn.Margin = new Thickness(0, 0, 0, 8);
            var browseBtn = Ui.MakeButton("Chọn file .exe…", Glyph.OpenFile, "SecondaryButton", 34); browseBtn.Margin = new Thickness(0, 0, 0, 8);
            var removeBtn = Ui.MakeButton("Xóa đã chọn", Glyph.Delete, "DangerButton", 34);
            exBtns.Children.Add(runningBtn);
            exBtns.Children.Add(browseBtn);
            exBtns.Children.Add(removeBtn);
            Grid.SetRow(exBtns, 0); Grid.SetColumn(exBtns, 2);
            exGrid.Children.Add(exBtns);

            var note = Ui.MakeInfoNote("Dán vào các ứng dụng trong danh sách sẽ giữ nguyên định dạng gốc (màu chữ, bảng, công thức…), dù copy từ đâu.");
            note.Margin = new Thickness(0, 10, 0, 0);
            Grid.SetRow(note, 1); Grid.SetColumnSpan(note, 3);
            exGrid.Children.Add(note);

            var exCard = Ui.MakeTitledCard(Glyph.List, "Ứng dụng loại trừ", exGrid, _appsPill,
                new TextBlock { Text = "Giữ nguyên định dạng gốc khi dán vào", FontSize = 11.5, Foreground = Ui.Muted, VerticalAlignment = VerticalAlignment.Center });
            Grid.SetRow(exCard, 2);
            root.Children.Add(exCard);

            Content = root;

            _btnToggle.Click += (s, e) => ToggleState();
            _hotkeyBox.PreviewKeyDown += (s, e) => CaptureHotkey(e);
            _chkTrim.Checked += (s, e) => { _trimSpaces = true; SaveSettings(); };
            _chkTrim.Unchecked += (s, e) => { _trimSpaces = false; SaveSettings(); };
            _chkSound.Checked += (s, e) => { _playSound = true; SaveSettings(); };
            _chkSound.Unchecked += (s, e) => { _playSound = false; SaveSettings(); };
            runningBtn.Click += (s, e) => ShowRunningAppsPicker();
            browseBtn.Click += (s, e) => BrowseAndAddExe();
            removeBtn.Click += (s, e) => RemoveSelectedExcludedApp();

            _clipboardTimer.Tick += (s, e) => ClipboardTimerTick();
            _swapTimer.Tick += (s, e) => { _swapTimer.Stop(); SyncClipboardWithForeground(); };
            IsVisibleChanged += (s, e) => { if (IsVisible && _hotkeyFailed) RegisterCurrentHotkey(); };

            RefreshExcludedListBox();
            UpdateStatusUI();
            UpdateHotkeyHint();
        }

        internal void StartBackgroundService()
        {
            _listening = AddClipboardFormatListener(_msgWindow.Handle);
            _foregroundProc = OnForegroundChanged;
            _foregroundHook = SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, IntPtr.Zero, _foregroundProc, 0, 0, WINEVENT_OUTOFCONTEXT);
            RegisterCurrentHotkey();
            UpdateStatusUI();
        }

        private static Style MakeExcludedItemStyle()
        {
            var style = new Style(typeof(ListBoxItem));
            style.Setters.Add(new Setter(PaddingProperty, new Thickness(10, 7, 10, 7)));
            style.Setters.Add(new Setter(CursorProperty, Cursors.Hand));
            var tpl = new ControlTemplate(typeof(ListBoxItem));
            var bd = new FrameworkElementFactory(typeof(Border));
            bd.Name = "Bd";
            bd.SetResourceReference(Border.BackgroundProperty, "Ui.Surface");
            bd.SetResourceReference(Border.BorderBrushProperty, "Ui.Divider");
            bd.SetValue(Border.BorderThicknessProperty, new Thickness(0, 0, 0, 1));
            bd.SetValue(Border.PaddingProperty, new Thickness(10, 7, 10, 7));
            var cp = new FrameworkElementFactory(typeof(ContentPresenter));
            bd.AppendChild(cp);
            tpl.VisualTree = bd;
            var sel = new Trigger { Property = ListBoxItem.IsSelectedProperty, Value = true };
            sel.Setters.Add(new Setter(Border.BackgroundProperty, Ui.Dyn("BlueSoft"), "Bd"));
            sel.Setters.Add(new Setter(Control.ForegroundProperty, Ui.Dyn("Navy")));
            tpl.Triggers.Add(sel);
            style.Setters.Add(new Setter(TemplateProperty, tpl));
            return style;
        }

        private void OnNativeMessage(int msg, IntPtr wParam)
        {
            if (msg == WM_CLIPBOARDUPDATE) Dispatcher.BeginInvoke(new Action(QueueClipboardChange));
            // While the key box has focus, pressing the current hotkey means "set it again", not "toggle".
            else if (msg == WM_HOTKEY && wParam.ToInt32() == HOTKEY_ID) Dispatcher.BeginInvoke(new Action(() => { if (!_hotkeyBox.IsKeyboardFocusWithin) ToggleState(); }));
            else if (msg == Program.PasteShowMessage && ShowRequested != null) Dispatcher.BeginInvoke(ShowRequested);
        }

        #region Clipboard Engine (Exact Parity)
        private void QueueClipboardChange()
        {
            uint seq = GetClipboardSequenceNumber();
            if (seq != 0 && seq != _myLastClipboardSeq)
            {
                ForgetOriginal();
                if (seq != _deferredSeq) _deferredSeq = 0;
            }
            if (!_isEnabled || _disposed || seq == 0 || seq == _myLastClipboardSeq) return;
            if (seq != _pendingClipboardSeq) { _pendingClipboardSeq = seq; _clipboardAttempts = 0; }
            if (_clipboardAttempts < 50) _clipboardTimer.Start();
        }

        private void ConvertDeferredCopy()
        {
            uint seq = _deferredSeq;
            _deferredSeq = 0;
            _pendingClipboardSeq = seq;
            _clipboardAttempts = 0;
            _clipboardTimer.Stop();
            _clipboardTimer.Start();
        }

        private void ClipboardTimerTick()
        {
            if (_processingClipboard) return;
            _clipboardTimer.Stop();
            if (!_isEnabled || _disposed) return;

            uint seq = _pendingClipboardSeq;
            bool complete = false;
            _processingClipboard = true;
            _clipboardAttempts++;
            try { complete = ProcessClipboardChange(seq); }
            catch (ExternalException) { }
            finally { _processingClipboard = false; }

            if (!_isEnabled || _disposed) return;
            uint latest = GetClipboardSequenceNumber();
            if (latest != seq && latest != _myLastClipboardSeq) QueueClipboardChange();
            else if (!complete && _clipboardAttempts < 50) _clipboardTimer.Start();
            else if (_deferredSeq != 0) SyncClipboardWithForeground();
        }

        private bool ProcessClipboardChange(uint seq)
        {
            if (GetClipboardSequenceNumber() != seq) return true;
            WF.Application.OleRequired();
            bool? allowed = CanConvertNow(seq);
            if (allowed != true) return allowed.HasValue;

            System.Runtime.InteropServices.ComTypes.IDataObject sourceData;
            int result = OleGetClipboard(out sourceData);
            if (result < 0 || sourceData == null) return false;
            try { return ProcessClipboardData(new WF.DataObject(sourceData), seq); }
            finally { if (Marshal.IsComObject(sourceData)) Marshal.ReleaseComObject(sourceData); }
        }

        private bool ProcessClipboardData(WF.IDataObject data, uint seq)
        {
            string[] formats = data.GetFormats(false);
            if (formats.Length == 0) return false;
            if (data.GetDataPresent("ExcludeClipboardContentFromMonitorProcessing", false) ||
                data.GetDataPresent("Clipboard Viewer Ignore", false)) return true;
            if (data.GetDataPresent(WF.DataFormats.FileDrop, false) ||
                data.GetDataPresent("FileGroupDescriptorW", false) ||
                data.GetDataPresent("FileGroupDescriptor", false) ||
                data.GetDataPresent("FileContents", false)) return true;
            if (IsDriveFileCopy(data)) return true;
            if (!data.GetDataPresent(WF.DataFormats.UnicodeText) && !data.GetDataPresent(WF.DataFormats.Text)) return true;

            bool rich = false, richText = false;
            foreach (string format in formats)
            {
                if (!IsPlainTextFormat(format)) rich = true;
                if (format.Equals(WF.DataFormats.Html, StringComparison.OrdinalIgnoreCase) ||
                    format.Equals(WF.DataFormats.Rtf, StringComparison.OrdinalIgnoreCase) ||
                    format.StartsWith("Biff", StringComparison.OrdinalIgnoreCase) ||
                    format.Equals("XML Spreadsheet", StringComparison.OrdinalIgnoreCase)) richText = true;
            }
            if (!rich) return TrimPlainText(data, seq);
            if (!richText && (data.GetDataPresent(WF.DataFormats.Bitmap, false) ||
                data.GetDataPresent(WF.DataFormats.Dib, false) || data.GetDataPresent("Format17", false))) return true;

            string text = data.GetData(WF.DataFormats.UnicodeText) as string ?? data.GetData(WF.DataFormats.Text) as string;
            if (text == null) return false;
            bool? allowed = CanConvertNow(seq);
            if (allowed != true) return allowed.HasValue;
            if (!_isEnabled || _disposed) return true;
            return TryWritePlainText(_trimSpaces ? TrimCells(text) : text, seq);
        }

        // Google Drive web copies files and folders as HTML carrying a "<!-- Drive options:{...}-->" comment, which its
        // Ctrl+V needs back to paste or duplicate them; leave such clipboards alone.
        private static bool IsDriveFileCopy(WF.IDataObject data)
        {
            string html = data.GetDataPresent(WF.DataFormats.Html, false) ? data.GetData(WF.DataFormats.Html, false) as string : null;
            return html != null && html.IndexOf("<!-- Drive options:", StringComparison.Ordinal) >= 0;
        }

        private bool TrimPlainText(WF.IDataObject data, uint seq)
        {
            if (!_trimSpaces) return true;
            string text = data.GetData(WF.DataFormats.UnicodeText) as string ?? data.GetData(WF.DataFormats.Text) as string;
            if (text == null) return true;
            string trimmed = TrimCells(text);
            if (trimmed == text) return true;
            bool? allowed = CanConvertNow(seq);
            if (allowed != true) return allowed.HasValue;
            if (!_isEnabled || _disposed) return true;
            return TryWritePlainText(trimmed, seq);
        }

        private static string TrimCells(string text)
        {
            var result = new StringBuilder(text.Length);
            int start = 0;
            for (int i = 0; i <= text.Length; i++)
            {
                if (i < text.Length && text[i] != '\t' && text[i] != '\r' && text[i] != '\n') continue;
                bool pending = false, written = false;
                for (int j = start; j < i; j++)
                {
                    char c = text[j];
                    if (c == ' ' || c == '\u00A0') { pending = written; continue; }
                    if (pending) { result.Append(' '); pending = false; }
                    result.Append(c);
                    written = true;
                }
                if (i < text.Length) result.Append(text[i]);
                start = i + 1;
            }
            return result.ToString();
        }

        private bool? CanConvertNow(uint seq)
        {
            if (ForegroundWantsPlain() != true) { _deferredSeq = seq; return false; }
            return CanNormalizeClipboardSource(seq);
        }

        private bool? CanNormalizeClipboardSource(uint seq)
        {
            IntPtr source = GetClipboardOwner();
            if (source == IntPtr.Zero) source = GetForegroundWindow();
            if (!GetProcessName(source).Equals("EXCEL.exe", StringComparison.OrdinalIgnoreCase)) return true;

            uint sourcePid;
            GetWindowThreadProcessId(source, out sourcePid);
            bool? allowed = null;
            bool found = false, cut = false;
            EnumWindows((window, unused) =>
            {
                uint pid; GetWindowThreadProcessId(window, out pid);
                if (pid != sourcePid) return true;
                EnumChildWindows(window, (child, ignored) =>
                {
                    var name = new StringBuilder(64);
                    GetClassName(child, name, name.Capacity);
                    if (name.ToString() != "EXCEL7") return true;
                    found = true;
                    object nativeWindow = null, excel = null, commandBars = null, painter = null;
                    try
                    {
                        Guid dispatch = new Guid("00020400-0000-0000-C000-000000000046");
                        if (AccessibleObjectFromWindow(child, 0xFFFFFFF0, ref dispatch, out nativeWindow) < 0 || nativeWindow == null) return false;
                        excel = nativeWindow.GetType().InvokeMember("Application", BindingFlags.GetProperty, null, nativeWindow, null);
                        int mode = Convert.ToInt32(excel.GetType().InvokeMember("CutCopyMode", BindingFlags.GetProperty, null, excel, null));
                        if (mode == 2) { cut = true; return false; } // xlCut
                        if (mode != 1) { allowed = false; return false; }
                        commandBars = excel.GetType().InvokeMember("CommandBars", BindingFlags.GetProperty, null, excel, null);
                        painter = commandBars.GetType().InvokeMember("FindControl", BindingFlags.InvokeMethod, null, commandBars, new object[] { 1, 108, Type.Missing, false });
                        if (painter != null)
                            allowed = Convert.ToInt32(painter.GetType().InvokeMember("State", BindingFlags.GetProperty, null, painter, null)) == 0;
                    }
                    catch { }
                    finally
                    {
                        if (painter != null && Marshal.IsComObject(painter)) Marshal.ReleaseComObject(painter);
                        if (commandBars != null && Marshal.IsComObject(commandBars)) Marshal.ReleaseComObject(commandBars);
                        if (excel != null && Marshal.IsComObject(excel)) Marshal.ReleaseComObject(excel);
                        if (nativeWindow != null && Marshal.IsComObject(nativeWindow)) Marshal.ReleaseComObject(nativeWindow);
                    }
                    return false;
                }, IntPtr.Zero);
                return !found;
            }, IntPtr.Zero);
            if (cut)
            {
                // Replacing the clipboard cancels Excel's cut, so a paste back into Excel must stay a move.
                // Convert (and trim) only once the user is in another app, where Excel's cut never moves anything.
                if (!GetProcessName(GetForegroundWindow()).Equals("EXCEL.exe", StringComparison.OrdinalIgnoreCase)) return true;
                _deferredSeq = seq;
                return false;
            }
            return allowed;
        }

        private bool TryWritePlainText(string text, uint expectedSeq)
        {
            var plain = new List<KeyValuePair<uint, byte[]>> { new KeyValuePair<uint, byte[]>(CF_UNICODETEXT, Encoding.Unicode.GetBytes(text + "\0")) };
            // The original formats only serve pastes into excluded apps; reading them makes Excel render each one (~0.3 s).
            var original = _excludedApps.Count > 0 ? new List<KeyValuePair<uint, byte[]>>() : null;
            bool written;
            if (!TryReplaceClipboard(plain, expectedSeq, original, out written)) return false;
            if (!written) return true;
            _originalFormats = original != null && original.Count > 0 ? original : null;
            _plainFormats = plain;
            _showingOriginal = false;
            _swapAttempts = 0;
            SyncClipboardWithForeground();
            return true;
        }

        private bool TryReplaceClipboard(List<KeyValuePair<uint, byte[]>> formats, uint expectedSeq, List<KeyValuePair<uint, byte[]>> original, out bool written)
        {
            written = false;
            if (!OpenClipboard(_msgWindow.Handle)) return false;
            try
            {
                if (GetClipboardSequenceNumber() != expectedSeq) return true;
                if (original != null) ReadOpenClipboard(original);
                if (!EmptyClipboard()) throw new Win32Exception(Marshal.GetLastWin32Error());
                int stored = 0, error = 0;
                foreach (var fmt in formats)
                {
                    IntPtr mem = ToGlobal(fmt.Value);
                    if (SetClipboardData(fmt.Key, mem) == IntPtr.Zero) { error = Marshal.GetLastWin32Error(); GlobalFree(mem); continue; }
                    stored++;
                }
                if (stored == 0) throw new Win32Exception(error);
                written = true;
            }
            finally { CloseClipboard(); }
            if (GetClipboardOwner() == _msgWindow.Handle) _myLastClipboardSeq = GetClipboardSequenceNumber();
            return true;
        }

        private static IntPtr ToGlobal(byte[] bytes)
        {
            IntPtr mem = GlobalAlloc(0x0002, new UIntPtr((ulong)Math.Max(1, bytes.Length)));
            if (mem == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
            IntPtr ptr = GlobalLock(mem);
            if (ptr == IntPtr.Zero) { int err = Marshal.GetLastWin32Error(); GlobalFree(mem); throw new Win32Exception(err); }
            try { Marshal.Copy(bytes, 0, ptr, bytes.Length); }
            finally { GlobalUnlock(mem); }
            return mem;
        }

        // OLE object formats, plus Excel's ShadowWorkbook: only Excel reads it, it gets plain text anyway, and rendering it takes ~200 ms.
        private static readonly string[] OleObjectFormats = { "Ole Private Data", "DataObject", "Object Descriptor", "Link Source Descriptor", "Embed Source", "Embedded Object", "Link Source", "ObjectLink", "OwnerLink", "Native", "ShadowWorkbook" };

        private static bool CanKeepFormat(uint format)
        {
            if (format == 1 || format == 2 || format == 3 || format == 7 || format == 8 || format == 9 || format == 14 || format == 17) return false;
            if (format >= 0x0080 && format <= 0x03FF) return false;
            if (format < 0xC000) return true;
            var name = new StringBuilder(128);
            if (GetClipboardFormatName(format, name, name.Capacity) == 0) return false;
            return Array.IndexOf(OleObjectFormats, name.ToString()) < 0;
        }

        private static void ReadOpenClipboard(List<KeyValuePair<uint, byte[]>> result)
        {
            var available = new List<uint>();
            uint next = 0;
            while ((next = EnumClipboardFormats(next)) != 0) available.Add(next);
            long total = 0;
            Stopwatch sw = Stopwatch.StartNew();
            foreach (uint fmt in available)
            {
                if (sw.ElapsedMilliseconds > 3000) break;
                if (!CanKeepFormat(fmt)) continue;
                IntPtr handle = GetClipboardData(fmt);
                if (handle == IntPtr.Zero) continue;
                long size = (long)GlobalSize(handle).ToUInt64();
                if (size <= 0 || size > MaxFormatBytes || total + size > MaxOriginalBytes) continue;
                IntPtr ptr = GlobalLock(handle);
                if (ptr == IntPtr.Zero) continue;
                try { byte[] b = new byte[size]; Marshal.Copy(ptr, b, 0, (int)size); result.Add(new KeyValuePair<uint, byte[]>(fmt, b)); total += size; }
                finally { GlobalUnlock(handle); }
            }
        }

        private void OnForegroundChanged(IntPtr hook, uint eventType, IntPtr hwnd, int objectId, int childId, uint thread, uint time)
        {
            if (_originalFormats == null && _deferredSeq == 0) return;
            _swapAttempts = 0;
            Dispatcher.BeginInvoke(new Action(SyncClipboardWithForeground));
        }

        private static readonly uint SelfPid = (uint)Process.GetCurrentProcess().Id;
        private static readonly string[] ShellProcesses = { "StartMenuExperienceHost.exe", "SearchHost.exe", "SearchApp.exe", "ShellExperienceHost.exe", "ShellHost.exe", "LockApp.exe" };
        private static readonly string[] ShellClasses = { "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "XamlExplorerHostIslandWindow", "MultitaskingViewFrame", "TaskSwitcherWnd", "ForegroundStaging", "Progman", "WorkerW", "NotifyIconOverflowWindow", "TopLevelWindowForOverflowXamlIsland" };

        private bool? ForegroundWantsPlain()
        {
            IntPtr w = GetForegroundWindow();
            if (w == IntPtr.Zero) return null;
            uint pid = WindowProcessId(w);
            if (pid == 0 || pid == SelfPid) return null;
            string exe = ProcessExe(pid);
            if (exe == null) return null;
            foreach (string s in ShellProcesses) if (string.Equals(exe, s, StringComparison.OrdinalIgnoreCase)) return null;
            if (string.Equals(exe, "explorer.exe", StringComparison.OrdinalIgnoreCase))
            {
                var cls = new StringBuilder(64);
                GetClassName(w, cls, cls.Capacity);
                if (Array.IndexOf(ShellClasses, cls.ToString()) >= 0) return null;
            }
            return !IsProcessExcluded(exe);
        }

        private void SyncClipboardWithForeground()
        {
            if (_disposed || _processingClipboard) return;
            if (_originalFormats == null && _deferredSeq == 0) return;
            bool? wantsPlain = _isEnabled ? ForegroundWantsPlain() : false;
            if (!wantsPlain.HasValue) return;
            uint seq = GetClipboardSequenceNumber();
            if (_deferredSeq != 0)
            {
                if (seq != _deferredSeq) _deferredSeq = 0;
                else if (wantsPlain.Value) { ConvertDeferredCopy(); return; }
            }
            if (_originalFormats == null) return;
            if (seq != _myLastClipboardSeq) { ForgetOriginal(); return; }
            bool wantOriginal = !wantsPlain.Value;
            if (wantOriginal == _showingOriginal) return;

            var formats = new List<KeyValuePair<uint, byte[]>>(wantOriginal ? _originalFormats : _plainFormats);
            formats.Add(new KeyValuePair<uint, byte[]>(RegisterClipboardFormat("CanIncludeInClipboardHistory"), new byte[4]));
            bool written = false, done;
            try { done = TryReplaceClipboard(formats, seq, null, out written); }
            catch (ExternalException) { done = false; }
            if (!done) { if (++_swapAttempts < 20) _swapTimer.Start(); return; }
            if (written) _showingOriginal = wantOriginal;
            else ForgetOriginal();
        }

        private void ForgetOriginal() { _originalFormats = null; _plainFormats = null; _showingOriginal = false; _swapTimer.Stop(); }

        private static bool IsPlainTextFormat(string f)
        {
            if (string.IsNullOrEmpty(f)) return true;
            return f.Equals("System.String", StringComparison.OrdinalIgnoreCase) || f.Equals(WF.DataFormats.UnicodeText, StringComparison.OrdinalIgnoreCase) ||
                   f.Equals(WF.DataFormats.Text, StringComparison.OrdinalIgnoreCase) || f.Equals(WF.DataFormats.OemText, StringComparison.OrdinalIgnoreCase) ||
                   f.Equals(WF.DataFormats.Locale, StringComparison.OrdinalIgnoreCase) || f.Equals(WF.DataFormats.StringFormat, StringComparison.OrdinalIgnoreCase);
        }
        #endregion

        internal void ToggleState()
        {
            _isEnabled = !_isEnabled;
            if (!_isEnabled) _clipboardTimer.Stop();
            _swapAttempts = 0;
            SyncClipboardWithForeground();
            if (_isEnabled) QueueClipboardChange();
            UpdateStatusUI();
            if (_playSound) { try { SystemSounds.Asterisk.Play(); } catch { } }
            SaveSettings();
            if (StateChanged != null) StateChanged();
        }

        private void UpdateStatusUI()
        {
            string word = !_listening ? "KHÔNG THEO DÕI ĐƯỢC CLIPBOARD" : _isEnabled ? "ĐANG BẬT" : "ĐANG TẮT";
            _lblStatus.Text = "●  " + word;
            _lblStatus.Foreground = !_listening ? Ui.Red : _isEnabled ? Ui.GreenBright : Ui.Muted;
            _lblInfo.Text = !_listening ? "Hãy thoát hẳn ứng dụng rồi mở lại."
                : _isEnabled ? "Nội dung copy được chuyển thành giá trị thuần (giữ Tab và xuống dòng) ngay khi bạn bấm Ctrl + C."
                : "Đang tạm dừng: nội dung copy giữ nguyên định dạng gốc.";

            _btnToggle.Style = (Style)Ui.Resources[_isEnabled ? "DangerSolidButton" : "SuccessButton"];
            Ui.SetButtonContent(_btnToggle, _isEnabled ? "Tắt AutoPasteValue" : "Bật AutoPasteValue", _isEnabled ? Glyph.Power : Glyph.Play);

            if (!_listening) Ui.UpdatePill(_statePill, "LỖI CLIPBOARD", Ui.RedSoft, Ui.RedLine, Ui.Red);
            else if (_isEnabled) Ui.UpdatePill(_statePill, "ĐANG BẬT", Ui.GreenSoft, Ui.GreenLine, Ui.Green);
            else Ui.UpdatePill(_statePill, "ĐANG TẮT", Ui.Divider, Ui.Border, Ui.Muted);
        }

        private void RegisterCurrentHotkey()
        {
            Hotkeys.UnregisterHotKey(_msgWindow.Handle, HOTKEY_ID);
            _hotkeyFailed = _hotkey != WF.Keys.None && !Hotkeys.Register(_msgWindow.Handle, HOTKEY_ID, _hotkey);
            UpdateHotkeyHint();
        }

        private void UpdateHotkeyHint()
        {
            _lblHotkeyHint.Foreground = _hotkeyFailed ? Ui.Red : Ui.Muted;
            _lblHotkeyHint.Text = _hotkeyFailed
                ? Hotkeys.Describe(_hotkey) + " đang được ứng dụng khác (hoặc AutoClick) sử dụng nên chưa hoạt động. Hãy chọn tổ hợp khác."
                : _hotkey == WF.Keys.None
                    ? "Chưa đặt phím tắt. Bấm vào ô trên rồi nhấn tổ hợp, ví dụ Ctrl + Shift + F9."
                    : "Bấm " + Hotkeys.Describe(_hotkey) + " ở bất kỳ đâu để bật/tắt nhanh. Backspace/Delete để bỏ phím tắt.";
        }

        private void CaptureHotkey(KeyEventArgs e)
        {
            Key key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (key == Key.Tab && Keyboard.Modifiers == ModifierKeys.None) return; // keep Tab for keyboard navigation
            e.Handled = true;
            if (key == Key.LeftCtrl || key == Key.RightCtrl || key == Key.LeftShift || key == Key.RightShift ||
                key == Key.LeftAlt || key == Key.RightAlt || key == Key.LWin || key == Key.RWin) return;

            WF.Keys keys = WF.Keys.None;
            if (key != Key.Back && key != Key.Delete)
            {
                keys = (WF.Keys)KeyInterop.VirtualKeyFromKey(key);
                if ((Keyboard.Modifiers & ModifierKeys.Control) != 0) keys |= WF.Keys.Control;
                if ((Keyboard.Modifiers & ModifierKeys.Alt) != 0) keys |= WF.Keys.Alt;
                if ((Keyboard.Modifiers & ModifierKeys.Shift) != 0) keys |= WF.Keys.Shift;
                if (!Hotkeys.IsValid(keys))
                {
                    _lblHotkeyHint.Foreground = Ui.Red;
                    _lblHotkeyHint.Text = "Không dùng được " + Hotkeys.Describe(keys) + ". Hãy dùng F1–F24 (có thể kèm Ctrl/Alt/Shift), hoặc Ctrl/Alt + chữ/số.";
                    return;
                }
            }

            WF.Keys previous = _hotkey;
            _hotkey = keys;
            RegisterCurrentHotkey();
            if (_hotkeyFailed && previous != keys)
            {
                string taken = Hotkeys.Describe(keys);
                _hotkey = previous;
                RegisterCurrentHotkey();
                if (!_hotkeyFailed)
                {
                    _lblHotkeyHint.Foreground = Ui.Red;
                    _lblHotkeyHint.Text = taken + " đang được ứng dụng khác (hoặc AutoClick) sử dụng. Vẫn giữ phím cũ: " + Hotkeys.Describe(_hotkey) + ".";
                }
            }
            _hotkeyBox.Text = Hotkeys.Describe(_hotkey);
            SaveSettings();
        }

        private void RefreshExcludedListBox()
        {
            _lstExcluded.Items.Clear();
            foreach (string app in _excludedApps)
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                var ic = Ui.Icon(Glyph.App, 13, Ui.Muted);
                ic.Margin = new Thickness(0, 0, 10, 0);
                row.Children.Add(ic);
                row.Children.Add(new TextBlock { Text = app, FontSize = 12.5, Foreground = Ui.Text, VerticalAlignment = VerticalAlignment.Center });
                row.Tag = app;
                _lstExcluded.Items.Add(row);
            }
            bool empty = _excludedApps.Count == 0;
            _lstExcluded.Visibility = empty ? Visibility.Collapsed : Visibility.Visible;
            _lblNoApps.Visibility = empty ? Visibility.Visible : Visibility.Collapsed;
            Ui.UpdatePill(_appsPill, _excludedApps.Count + " ứng dụng", Ui.Divider, Ui.Border, Ui.Body);
        }

        private bool IsProcessExcluded(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            string clean = name.Trim();
            return _excludedApps.Contains(clean) || (!clean.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && _excludedApps.Contains(clean + ".exe"));
        }

        private static string GetProcessName(IntPtr hwnd) { return hwnd == IntPtr.Zero ? "" : (ProcessExe(WindowProcessId(hwnd)) ?? ""); }

        private static uint WindowProcessId(IntPtr hwnd)
        {
            uint pid; GetWindowThreadProcessId(hwnd, out pid);
            if (pid == 0 || !string.Equals(ProcessExe(pid), "ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase)) return pid;
            uint host = pid;
            EnumChildWindows(hwnd, (child, ignored) => { uint cpid; GetWindowThreadProcessId(child, out cpid); if (cpid == host) return true; pid = cpid; return false; }, IntPtr.Zero);
            return pid;
        }

        private static string ProcessExe(uint pid)
        {
            if (pid == 0) return null;
            try { using (Process p = Process.GetProcessById((int)pid)) return p.ProcessName + ".exe"; }
            catch { return null; }
        }

        private void AddExcludedApp(string exe)
        {
            if (string.IsNullOrWhiteSpace(exe)) return;
            string clean = exe.Trim();
            if (_excludedApps.Add(clean)) { RefreshExcludedListBox(); SaveSettings(); }
        }

        private void RemoveSelectedExcludedApp()
        {
            var panel = _lstExcluded.SelectedItem as FrameworkElement;
            if (panel == null) return;
            string name = panel.Tag as string;
            if (name != null && _excludedApps.Remove(name)) { RefreshExcludedListBox(); SaveSettings(); }
        }

        private void BrowseAndAddExe()
        {
            var dlg = new OpenFileDialog
            {
                Filter = "Chương trình (*.exe)|*.exe|Tất cả tệp (*.*)|*.*",
                Title = "Chọn file thực thi của ứng dụng cần loại trừ"
            };
            if (dlg.ShowDialog(_owner) == true) AddExcludedApp(Path.GetFileName(dlg.FileName));
        }

        private List<KeyValuePair<string, string>> GetTaskbarApps()
        {
            var apps = new List<KeyValuePair<string, string>>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            EnumWindows((hwnd, p) =>
            {
                if (!IsWindowVisible(hwnd)) return true;
                int style = GetWindowLong(hwnd, -20);
                bool appWindow = (style & 0x00040000) != 0;
                if (!appWindow && ((style & 0x00000080) != 0 || (style & 0x08000000) != 0 || GetWindow(hwnd, 4) != IntPtr.Zero)) return true;
                int cloaked;
                if (DwmGetWindowAttribute(hwnd, 14, out cloaked, sizeof(int)) == 0 && cloaked != 0) return true;
                var title = new StringBuilder(256);
                if (GetWindowText(hwnd, title, title.Capacity) == 0) return true;
                uint pid = WindowProcessId(hwnd);
                string exe = ProcessExe(pid);
                if (exe == null || pid == SelfPid || _excludedApps.Contains(exe) || !seen.Add(exe)) return true;
                apps.Add(new KeyValuePair<string, string>(exe, title.ToString()));
                return true;
            }, IntPtr.Zero);
            apps.Sort((a, b) => string.Compare(a.Key, b.Key, StringComparison.OrdinalIgnoreCase));
            return apps;
        }

        private void ShowRunningAppsPicker()
        {
            var apps = GetTaskbarApps();
            var dlg = new Window
            {
                Title = "Chọn ứng dụng đang mở",
                Owner = _owner,
                Width = 470,
                Height = 450,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                ResizeMode = ResizeMode.NoResize,
                ShowInTaskbar = false,
                Background = Ui.WindowBg,
                FontFamily = Ui.Sans
            };
            Ui.ApplyWindowIcon(dlg, true);

            var grid = new Grid { Margin = new Thickness(14) };
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var caption = new TextBlock
            {
                Text = "Các ứng dụng đang có cửa sổ trên thanh tác vụ. Chọn ứng dụng để AutoPasteValue giữ nguyên định dạng khi dán vào đó.",
                FontSize = 11.5,
                Foreground = Ui.Muted,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 0, 0, 10)
            };
            Grid.SetRow(caption, 0);
            grid.Children.Add(caption);

            var frame = new Border { Background = Ui.Surface, BorderBrush = Ui.Strong, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(2) };
            var list = new ListBox { BorderThickness = new Thickness(0), Background = Ui.Surface, HorizontalContentAlignment = HorizontalAlignment.Stretch, ItemContainerStyle = MakeExcludedItemStyle() };
            foreach (var app in apps)
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Tag = app.Key };
                var ic = Ui.Icon(Glyph.App, 15, Ui.Blue); ic.Margin = new Thickness(0, 0, 10, 0);
                var info = new StackPanel();
                info.Children.Add(new TextBlock { Text = app.Key, FontWeight = FontWeights.SemiBold, FontSize = 12.5, Foreground = Ui.Text });
                info.Children.Add(new TextBlock { Text = app.Value, FontSize = 11, Foreground = Ui.Muted, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 360 });
                row.Children.Add(ic); row.Children.Add(info);
                list.Items.Add(row);
            }
            if (apps.Count == 0)
            {
                frame.Child = new TextBlock
                {
                    Text = "Không có ứng dụng nào khác đang mở trên thanh tác vụ\n(hoặc tất cả đã nằm trong danh sách loại trừ).",
                    Foreground = Ui.Muted,
                    TextAlignment = TextAlignment.Center,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
            }
            else frame.Child = list;
            Grid.SetRow(frame, 1);
            grid.Children.Add(frame);

            var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
            var cancel = Ui.MakeButton("Hủy", null, "SecondaryButton", 34, 80); cancel.IsCancel = true; cancel.Margin = new Thickness(0, 0, 8, 0);
            var add = Ui.MakeButton("Thêm vào danh sách", Glyph.Add, "PrimaryButton", 34); add.IsEnabled = false;
            Action commit = () =>
            {
                var fe = list.SelectedItem as FrameworkElement;
                if (fe == null) return;
                AddExcludedApp(fe.Tag as string);
                dlg.Close();
            };
            list.SelectionChanged += (s, e) => add.IsEnabled = list.SelectedIndex >= 0;
            list.MouseDoubleClick += (s, e) => commit();
            add.Click += (s, e) => commit();
            btns.Children.Add(cancel); btns.Children.Add(add);
            Grid.SetRow(btns, 2);
            grid.Children.Add(btns);

            dlg.Content = grid;
            dlg.ShowDialog();
        }

        private void LoadSettings()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(RegSubKey))
                {
                    if (key == null) return;
                    _isEnabled = Convert.ToInt32(key.GetValue("Enabled", 1)) == 1;
                    _playSound = Convert.ToInt32(key.GetValue("Sound", 0)) == 1;
                    _trimSpaces = Convert.ToInt32(key.GetValue("TrimSpaces", 0)) == 1;
                    object saved = key.GetValue("Hotkey");
                    if (saved != null) _hotkey = (WF.Keys)Convert.ToInt32(saved);
                    else
                    {
                        // Migrate the old fixed list. Win + Alt + V (index 1) has no WinForms modifier, so it becomes "none".
                        int index = Convert.ToInt32(key.GetValue("HotkeyIndex", 0));
                        _hotkey = index == 2 ? WF.Keys.Control | WF.Keys.Alt | WF.Keys.V
                            : index == 3 ? WF.Keys.Control | WF.Keys.Shift | WF.Keys.F9 : WF.Keys.None;
                    }
                    if (!Hotkeys.IsValid(_hotkey)) _hotkey = WF.Keys.None;
                    string excluded = key.GetValue("ExcludedApps", "") as string;
                    if (!string.IsNullOrEmpty(excluded))
                        foreach (string a in excluded.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
                            if (!string.IsNullOrWhiteSpace(a)) _excludedApps.Add(a.Trim());
                }
            }
            catch { }
        }

        private void SaveSettings()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.CreateSubKey(RegSubKey))
                {
                    if (key == null) return;
                    key.SetValue("Enabled", _isEnabled ? 1 : 0, RegistryValueKind.DWord);
                    key.SetValue("Sound", _playSound ? 1 : 0, RegistryValueKind.DWord);
                    key.SetValue("TrimSpaces", _trimSpaces ? 1 : 0, RegistryValueKind.DWord);
                    key.SetValue("Hotkey", (int)_hotkey, RegistryValueKind.DWord);
                    key.SetValue("ExcludedApps", string.Join(";", _excludedApps), RegistryValueKind.String);
                }
            }
            catch { }
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _clipboardTimer.Stop();
            _swapTimer.Stop();
            if (_foregroundHook != IntPtr.Zero) { UnhookWinEvent(_foregroundHook); _foregroundHook = IntPtr.Zero; }
            RemoveClipboardFormatListener(_msgWindow.Handle);
            Hotkeys.UnregisterHotKey(_msgWindow.Handle, HOTKEY_ID);
            _msgWindow.DestroyHandle();
        }

        private sealed class MessageWindow : WF.NativeWindow
        {
            private readonly Action<int, IntPtr> _onMessage;
            internal MessageWindow(Action<int, IntPtr> onMessage)
            {
                _onMessage = onMessage;
                CreateHandle(new WF.CreateParams());
            }
            protected override void WndProc(ref WF.Message m)
            {
                if (m.Msg == WM_CLIPBOARDUPDATE || m.Msg == WM_HOTKEY || m.Msg == Program.PasteShowMessage)
                    _onMessage(m.Msg, m.WParam);
                base.WndProc(ref m);
            }
        }
    }
}

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Interop;
using System.Windows.Threading;
using Microsoft.Win32;
using VietDang.AutoClick;
using D = System.Drawing;
using WF = System.Windows.Forms;

// "Chụp màn hình" tab: region screenshot with an annotation toolbar, and region recording to MP4 (optionally with
// microphone and system sound), each on a global hotkey.
namespace VietDang.VTool.Wpf
{
    internal sealed class CapturePage : UserControl, IDisposable
    {
        private const int CaptureId = 9201, RecordId = 9202;
        private readonly Window _owner;
        private readonly HookProc _hookProc;
        private IntPtr _hook;
        private int _swallowUp;   // the hotkey's key, whose release is also kept from other apps
        private readonly TextBox _captureBox = MakeKeyBox(), _recordBox = MakeKeyBox();
        private readonly TextBlock _hint = new TextBlock { FontSize = 11.5, Foreground = Ui.Muted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) };

        private readonly TextBlock _folderText = new TextBlock { FontSize = 12, Foreground = Ui.Text, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 0, 8) };
        private readonly Button _recordBtn;
        private readonly TextBlock _recordIcon, _recordTitle, _captureSub, _recordSub;
        private readonly DispatcherTimer _clock = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        private readonly RecordOptions _options = new RecordOptions();
        private WF.Keys _captureKey = WF.Keys.PrintScreen, _recordKey = WF.Keys.Control | WF.Keys.Alt | WF.Keys.R;
        private string _folder = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        private bool _rounded, _picking, _disposed, _loading = true;
        private int _cornerRadius = 16, _penSize = 4, _penColor = unchecked((int)0xFFE53935);
        private ScreenRecorder _recorder;
        private CaptureOverlay _overlay; // the region picker while it is open
        private RecordFrame _frame;
        private string _recordPath;

        internal CapturePage(Window owner)
        {
            _owner = owner;
            LoadSettings();
            _hookProc = OnKey;
            _hook = SetWindowsHookEx(13 /* WH_KEYBOARD_LL */, _hookProc, GetModuleHandle(null), 0);

            // Left card: two big tiles, then what each one can do (the text wraps with the window width).
            TextBlock captureIcon, captureTitle;
            Button captureBtn = MakeTile("PrimaryButton", "", "Chụp màn hình", out captureIcon, out captureTitle, out _captureSub);
            _recordBtn = MakeTile("SuccessButton", "", "Ghi hình MP4", out _recordIcon, out _recordTitle, out _recordSub);
            captureBtn.Click += (s, e) => StartCapture(true);
            _recordBtn.Click += (s, e) => ToggleRecording(true);
            var tiles = new Grid();
            tiles.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            tiles.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
            tiles.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(_recordBtn, 2);
            tiles.Children.Add(captureBtn);
            tiles.Children.Add(_recordBtn);

            var actions = new StackPanel();
            actions.Children.Add(tiles);
            actions.Children.Add(Section("Chụp ảnh", new[]
            {
                "Kéo chuột chọn vùng, nháy đúp để lấy cả màn hình; kéo ô vuông ở cạnh để chỉnh, chuột phải để chọn lại.",
                "Vẽ bút, đường thẳng, mũi tên, khung, bút dạ quang, chữ, làm mờ; tẩy và hoàn tác (Ctrl+Z).",
                "Chọn màu, độ dày 1–80 px và bo góc ảnh ngay trên thanh công cụ.",
                "Ctrl+C để copy; Ctrl+S để lưu; Esc để thoát."
            }));
            actions.Children.Add(Section("Ghi hình", new[]
            {
                "Ghi MP4 mượt 30 khung/giây bằng card đồ họa, chọn vùng hoặc cả màn hình.",
                "Bật/tắt con trỏ chuột, micro, âm thanh hệ thống và chọn thiết bị ngay trên thanh dưới vùng chọn.",
                "Đang ghi vẫn vẽ được lên video: bút, mũi tên, khung, chữ, đánh số, emoji, làm mờ. Esc hoặc chuột phải để thôi vẽ.",
                "Bấm Dừng hoặc phím tắt để kết thúc; file tự hiện trong thư mục lưu."
            }));
            var actionCard = Ui.MakeTitledCard("\uE722", "Chụp và ghi hình", actions, null, null, null, new Thickness(16, 14, 16, 14));

            // Right card: hotkeys and save folder.
            var keys = new StackPanel();
            keys.Children.Add(new TextBlock { Text = "Phím tắt chụp vùng", FontSize = 11.5, Foreground = Ui.Muted, Margin = new Thickness(0, 0, 0, 5) });
            keys.Children.Add(AutoClickPage.WrapKeyField(_captureBox, Glyph.Keyboard, Ui.Blue));
            keys.Children.Add(new TextBlock { Text = "Phím tắt bắt đầu / dừng ghi hình", FontSize = 11.5, Foreground = Ui.Muted, Margin = new Thickness(0, 12, 0, 5) });
            keys.Children.Add(AutoClickPage.WrapKeyField(_recordBox, Glyph.Keyboard, Ui.Blue));
            keys.Children.Add(_hint);
            keys.Children.Add(new TextBlock { Text = "Thư mục lưu ảnh và video", FontSize = 11.5, Foreground = Ui.Muted, Margin = new Thickness(0, 14, 0, 5) });
            keys.Children.Add(_folderText);
            var changeBtn = Ui.MakeButton("Đổi thư mục…", Glyph.Folder, "SecondaryButton", 34);
            changeBtn.HorizontalAlignment = HorizontalAlignment.Left;
            changeBtn.Click += (s, e) => PickFolder();
            keys.Children.Add(changeBtn);
            // The Vietnamese OCR engine lives in the app's data folder once downloaded; this gives the space back.
            var removeOcr = Ui.MakeButton("Xóa bộ đọc chữ tiếng Việt (" + TextRecognizer.DownloadSize + ")", Glyph.Delete, "DangerButton", 34);
            removeOcr.HorizontalAlignment = HorizontalAlignment.Left;
            removeOcr.Margin = new Thickness(0, 12, 0, 0);
            removeOcr.Click += (s, e) =>
            {
                try { TextRecognizer.DeleteTesseract(); removeOcr.Visibility = Visibility.Collapsed; }
                catch (Exception ex) { Ui.Alert(_owner, ex.Message, "Lấy chữ (OCR)", "error"); }
            };
            IsVisibleChanged += (s, e) => removeOcr.Visibility = TextRecognizer.TesseractReady ? Visibility.Visible : Visibility.Collapsed;
            keys.Children.Add(removeOcr);
            var keyCard = Ui.MakeTitledCard(Glyph.Keyboard, "Phím tắt và thư mục lưu", keys, null, null, null, new Thickness(16, 12, 16, 14));

            var mid = new Grid { Margin = new Thickness(0, 0, 0, 10) };
            mid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            mid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
            mid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(actionCard, 0);
            Grid.SetColumn(keyCard, 2);
            mid.Children.Add(actionCard);
            mid.Children.Add(keyCard);

            var root = new StackPanel { Margin = new Thickness(12, 12, 14, 12) };
            root.Children.Add(Ui.MakePageHeader("\uE722", "Chụp & ghi màn hình", "Chọn vùng bằng chuột, vẽ chú thích rồi copy hoặc lưu; ghi hình vùng chọn ra MP4 kèm âm thanh"));
            root.Children.Add(mid);
            Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = root };

            _folderText.Text = _folder;
            AutomationProperties.SetName(_captureBox, "Phím tắt chụp vùng màn hình");
            AutomationProperties.SetName(_recordBox, "Phím tắt ghi hình vùng màn hình");
            _captureBox.PreviewKeyDown += (s, e) => CaptureKey(e, true);
            _recordBox.PreviewKeyDown += (s, e) => CaptureKey(e, false);
            _clock.Tick += (s, e) => UpdateRecordingUi();
            ShowKeys();
            UpdateRecordingUi();
            _loading = false;
        }

        private static Button MakeTile(string style, string glyph, string text, out TextBlock icon, out TextBlock title, out TextBlock sub)
        {
            icon = new TextBlock { Text = glyph, FontFamily = Ui.IconFont, FontSize = 20, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) };
            title = new TextBlock { Text = text, FontSize = 14, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
            sub = new TextBlock { FontSize = 11.5, Opacity = 0.85, Margin = new Thickness(0, 1, 0, 0) };
            var text2 = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            text2.Children.Add(title);
            text2.Children.Add(sub);
            var panel = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            panel.Children.Add(icon);
            panel.Children.Add(text2);
            var button = new Button { Style = (Style)Ui.Resources[style], Height = 60, Content = panel };
            AutomationProperties.SetName(button, text);
            return button;
        }
        private static StackPanel Section(string heading, string[] lines)
        {
            var section = new StackPanel { Margin = new Thickness(0, 16, 0, 0) };
            section.Children.Add(new TextBlock { Text = heading, FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = Ui.Text, Margin = new Thickness(0, 0, 0, 6) });
            foreach (string line in lines)
            {
                var row = new Grid { Margin = new Thickness(0, 0, 0, 5) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(20) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.Children.Add(new TextBlock { Text = Glyph.Check, FontFamily = Ui.IconFont, FontSize = 11, Foreground = Ui.Green, Margin = new Thickness(0, 3, 0, 0) });
                var text = new TextBlock { Text = line, FontSize = 12, Foreground = Ui.Body, TextWrapping = TextWrapping.Wrap };
                Grid.SetColumn(text, 1);
                row.Children.Add(text);
                section.Children.Add(row);
            }
            return section;
        }

        // ---- hotkeys --------------------------------------------------------------------------------------
        // A low-level keyboard hook sees keys before Windows and other apps do, so the shortcut always wins: even
        // Print Screen while Windows has it opening the Snipping Tool, or a combination another app registered.
        private delegate IntPtr HookProc(int code, IntPtr message, IntPtr data);
        [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr module, int thread);
        [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hook);
        [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr message, IntPtr data);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string name);
        [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);

        private IntPtr OnKey(int code, IntPtr message, IntPtr data)
        {
            int msg = message.ToInt32(), vk = Marshal.ReadInt32(data), flags = Marshal.ReadInt32(data, 8);
            // Injected keys (AutoClick, remote tools) and typing into the shortcut boxes pass through untouched.
            if (code >= 0 && (flags & 0x10) == 0 && !_captureBox.IsKeyboardFocusWithin && !_recordBox.IsKeyboardFocusWithin)
            {
                bool down = msg == 0x100 || msg == 0x104, up = msg == 0x101 || msg == 0x105;
                if (up && vk == _swallowUp) { _swallowUp = 0; return (IntPtr)1; }
                // Opened by the shortcut, the picker often gets no keyboard focus until it is clicked (Windows keeps it with
                // the app in front), so Esc is taken here until a region is chosen. Held down, it must not reach that app either.
                if (down && vk == 0x1B && (_swallowUp == vk || (_overlay != null && _overlay.Choosing)))
                {
                    _swallowUp = vk;
                    Dispatcher.BeginInvoke(new Action(() => { if (_overlay != null && _overlay.Choosing) _overlay.Close(); }));
                    return (IntPtr)1;
                }
                if (down && !Pressed(0x5B) && !Pressed(0x5C))
                {
                    WF.Keys keys = (WF.Keys)vk;
                    if (Pressed(0x11)) keys |= WF.Keys.Control;
                    if (Pressed(0x12)) keys |= WF.Keys.Alt;
                    if (Pressed(0x10)) keys |= WF.Keys.Shift;
                    int id = keys == _captureKey && _captureKey != WF.Keys.None ? CaptureId : keys == _recordKey && _recordKey != WF.Keys.None ? RecordId : 0;
                    if (id != 0)
                    {
                        bool repeat = _swallowUp == vk; // holding the key down must not fire again and again
                        _swallowUp = vk;
                        if (!repeat) Dispatcher.BeginInvoke(new Action(() => { if (id == CaptureId) StartCapture(false); else ToggleRecording(false); }));
                        return (IntPtr)1;
                    }
                }
            }
            return CallNextHookEx(_hook, code, message, data);
        }

        private static bool Pressed(int vk) { return (GetAsyncKeyState(vk) & 0x8000) != 0; }

        private static TextBox MakeKeyBox()
        {
            return new TextBox
            {
                IsReadOnly = true, BorderThickness = new Thickness(0), Background = System.Windows.Media.Brushes.Transparent,
                FontFamily = Ui.Mono, FontWeight = FontWeights.Bold, FontSize = 12.5, Foreground = Ui.Text,
                VerticalContentAlignment = VerticalAlignment.Center, Cursor = Cursors.Hand
            };
        }

        // ---- screenshot -----------------------------------------------------------------------------------
        private void StartCapture(bool fromButton)
        {
            if (_picking || _recorder != null) return;
            _picking = true;
            bool hide = fromButton && _owner.IsVisible;
            if (hide) _owner.Hide();
            // Give the window's hide animation time to finish so it is not in the frozen screenshot.
            RunLater(hide ? 250 : 0, () =>
            {
                try
                {
                    using (var overlay = new CaptureOverlay(false) { SaveFolder = _folder, Rounded = _rounded, CornerRadius = _cornerRadius, PenColor = D.Color.FromArgb(_penColor), PenSize = _penSize })
                    {
                        _overlay = overlay;
                        overlay.ShowDialog();
                        // Esc while reading leaves the image to the still-running OCR thread (and then the GC).
                        if (overlay.OcrDone) ShowOcrResult(overlay);
                        _rounded = overlay.Rounded;
                        _cornerRadius = overlay.CornerRadius;
                        _penColor = overlay.PenColor.ToArgb();
                        _penSize = overlay.PenSize;
                        SaveSettings();
                    }
                }
                catch (Exception ex) { Ui.Alert(_owner, "Không chụp được màn hình:\n" + ex.Message, "Chụp màn hình", "error"); }
                finally
                {
                    _overlay = null;
                    _picking = false;
                    if (hide) _owner.Show();
                }
            });
        }

        // ---- recording ------------------------------------------------------------------------------------
        private void ToggleRecording(bool fromButton)
        {
            if (_recorder != null) { _recorder.Stop(); return; }
            if (_picking) return;
            _picking = true;
            bool hide = fromButton && _owner.IsVisible;
            if (hide) _owner.Hide();
            RunLater(hide ? 250 : 0, () =>
            {
                D.Rectangle area;
                using (var overlay = new CaptureOverlay(true) { Options = _options })
                {
                    _overlay = overlay;
                    try { area = overlay.ShowDialog() == WF.DialogResult.OK ? overlay.Selected : D.Rectangle.Empty; }
                    catch (Exception ex) { area = D.Rectangle.Empty; Ui.Alert(_owner, "Không mở được vùng chọn:\n" + ex.Message, "Ghi hình", "error"); }
                    _overlay = null;
                }
                _picking = false;
                SaveSettings(); // the bar on the region may have switched cursor / microphone / speaker
                if (area.IsEmpty) { if (hide) _owner.Show(); return; }
                try
                {
                    Directory.CreateDirectory(_folder);
                    _recordPath = Path.Combine(_folder, "Ghi hinh " + DateTime.Now.ToString("yyyy-MM-dd HHmmss") + ".mp4");
                    _recorder = new ScreenRecorder(area, _recordPath, new RecordOptions
                    {
                        Cursor = _options.Cursor, Mic = _options.Mic, Speaker = _options.Speaker, MicId = _options.MicId, SpeakerId = _options.SpeakerId
                    });
                    _recorder.Finished += () => Dispatcher.BeginInvoke(new Action(() => RecordingFinished(hide)));
                    _frame = new RecordFrame(_recorder.Area, () => { if (_recorder != null) _recorder.Stop(); }, TogglePause, D.Color.FromArgb(_penColor), _penSize);
                    _recorder.Start();
                    _clock.Start();
                    UpdateRecordingUi();
                }
                catch (Exception ex)
                {
                    _recorder = null;
                    if (_frame != null) { _frame.Close(); _frame = null; }
                    if (hide) _owner.Show();
                    Ui.Alert(_owner, "Không bắt đầu ghi hình được:\n" + ex.Message, "Ghi hình", "error");
                }
            });
        }

        // The overlay reads the text while showing progress; the result is copied and shown so it can be checked or edited.
        // Vietnamese needs Tesseract, downloaded once on request; until then Windows' OCR is used and the dialog offers it.
        private void ShowOcrResult(CaptureOverlay overlay)
        {
            if (overlay.OcrError != null)
            {
                overlay.OcrImage.Dispose();
                Ui.Alert(_owner, "Không lấy được chữ:\n" + overlay.OcrError.Message, "Lấy chữ (OCR)", "error");
                return;
            }
            if (overlay.OcrText.Length > 0) { try { Clipboard.SetText(overlay.OcrText); } catch (Exception) { } }
            ShowText(overlay.OcrText, overlay.OcrLanguage, overlay.OcrImage);
        }

        private void ShowText(string text, string language, D.Bitmap picture)
        {
            Window dialog = Ui.CreateDialogWindow(_owner, "Chữ trong ảnh", 560);
            dialog.Topmost = true;
            dialog.Closed += (s, e) => picture.Dispose();
            var stack = new StackPanel { Margin = new Thickness(18) };
            var status = new TextBlock { Foreground = Ui.Muted, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) };
            var box = new TextBox
            {
                Text = text, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 220, Padding = new Thickness(8),
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto, FontSize = 13.5
            };
            AutomationProperties.SetName(box, "Chữ nhận dạng được");
            Action<string> showStatus = t => status.Text = t.Length == 0 ? "Không tìm thấy chữ nào trong vùng chọn." : "Đã copy vào clipboard. Bạn có thể sửa ở dưới rồi copy lại.";
            showStatus(text);
            stack.Children.Add(status);
            stack.Children.Add(box);

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
            if (language != "vi")
            {
                // Windows' OCR has no Vietnamese model: offer the one-time Tesseract download right here.
                var hint = new TextBlock { Foreground = Ui.Amber, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0) };
                hint.Text = TextRecognizer.TesseractReady
                    ? "Không chạy được bộ đọc tiếng Việt (máy có thể thiếu Microsoft Visual C++ 2015–2022), nên đang dùng bộ của Windows: chữ có dấu có thể sai."
                    : "Bộ đọc chữ của Windows không có tiếng Việt nên chữ có dấu có thể sai. Tải bộ đọc tiếng Việt Tesseract (khoảng " + TextRecognizer.DownloadSize
                      + ", một lần, từ nuget.org và github.com) để đọc đúng dấu. Đọc hoàn toàn trên máy, ảnh không gửi đi đâu.";
                stack.Children.Add(hint);
                if (!TextRecognizer.TesseractReady)
                {
                    var get = Ui.MakeButton("Tải bộ đọc tiếng Việt", Glyph.Download, "SuccessButton", 34);
                    get.Margin = new Thickness(0, 0, 8, 0);
                    get.Click += (s, e) =>
                    {
                        get.IsEnabled = false;
                        Task.Factory.StartNew(() =>
                        {
                            TextRecognizer.DownloadTesseract(t => Dispatcher.BeginInvoke(new Action(() => hint.Text = t)));
                            string again;
                            string result = TextRecognizer.Read(picture, out again);
                            return result;
                        }).ContinueWith(task =>
                        {
                            if (task.IsFaulted)
                            {
                                get.IsEnabled = true;
                                hint.Text = "Chưa tải được bộ đọc tiếng Việt: " + task.Exception.GetBaseException().Message
                                    + " Chữ ở trên vẫn đọc bằng bộ của Windows. Hãy bấm thử lại sau; nếu vẫn lỗi, cập nhật V-TOOL lên bản mới.";
                                return;
                            }
                            box.Text = task.Result;
                            showStatus(task.Result);
                            if (task.Result.Length > 0) { try { Clipboard.SetText(task.Result); } catch (Exception) { } }
                            hint.Text = "Đã tải xong bộ đọc tiếng Việt và đọc lại ảnh. Từ giờ V-TOOL dùng bộ này.";
                            hint.Foreground = Ui.Green;
                            get.Visibility = Visibility.Collapsed;
                        }, TaskScheduler.FromCurrentSynchronizationContext());
                    };
                    buttons.Children.Add(get);
                }
            }
            var copy = Ui.MakeButton("Copy", Glyph.Copy, "PrimaryButton", 34, 96);
            var close = Ui.MakeButton("Đóng", null, "SecondaryButton", 34, 96);
            copy.Margin = new Thickness(0, 0, 8, 0);
            copy.Click += (s, e) => { try { Clipboard.SetText(box.Text); } catch (Exception) { } };
            close.IsCancel = true;
            close.Click += (s, e) => dialog.Close();
            buttons.Children.Add(copy);
            buttons.Children.Add(close);
            stack.Children.Add(buttons);
            dialog.Content = stack;
            dialog.Show();
            dialog.Activate();
        }

        private void TogglePause()
        {
            if (_recorder == null) return;
            if (_recorder.Paused) _recorder.Resume(); else _recorder.Pause();
            UpdateRecordingUi();
        }

        private void RecordingFinished(bool showWindow)
        {
            string error = _recorder.Error, warning = _recorder.Warning, saved = _recorder.SavedPath;
            bool tooShort = _recorder.Frames == 0;
            _recorder = null;
            _clock.Stop();
            if (_frame != null)
            {
                _penColor = _frame.Drawing.PenColor.ToArgb(); // colour and size picked while recording carry over
                _penSize = _frame.Drawing.PenSize;
                SaveSettings();
                _frame.Close();
                _frame = null;
            }
            UpdateRecordingUi();
            if (showWindow && !_disposed) _owner.Show();
            if (error != null)
            {
                string note = saved != null ? "\n\nPhần đã ghi được vẫn được lưu:\n" + saved
                    : tooShort ? "" : "\n\nWindows bản N cần cài Media Feature Pack để có bộ mã hóa MP4.";
                Ui.Alert(_owner, "Ghi hình lỗi:\n" + error + note, "Ghi hình", "error");
                if (saved != null) ShowInFolder(saved);
                return;
            }
            if (warning != null) Ui.Alert(_owner, "Đã lưu video nhưng:\n" + warning, "Ghi hình", "warning");
            ShowInFolder(saved);
        }

        private void UpdateRecordingUi()
        {
            bool recording = _recorder != null;
            string elapsed = recording ? _recorder.Elapsed.ToString(@"mm\:ss") : "";
            bool paused = recording && _recorder.Paused;
            _recordTitle.Text = recording ? (paused ? "Đang tạm dừng  " : "Dừng ghi hình  ") + elapsed : "Ghi hình MP4";
            _recordIcon.Text = recording ? Glyph.Stop : "\uE714";
            _recordBtn.Style = (Style)Ui.Resources[recording ? "DangerSolidButton" : "SuccessButton"];
            if (_frame != null) _frame.SetTime(elapsed, paused);
        }

        private void CaptureKey(KeyEventArgs e, bool capture)
        {
            Key key = e.Key == Key.System ? e.SystemKey : e.Key;
            if (key == Key.Tab && Keyboard.Modifiers == ModifierKeys.None) return;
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
                if (!Hotkeys.IsValid(keys) || keys == (capture ? _recordKey : _captureKey))
                {
                    _hint.Foreground = Ui.Red;
                    _hint.Text = "Không dùng được " + Hotkeys.Describe(keys) + ". Dùng 1 phím F1–F24, Print Screen, Pause, Insert, Home, End, Page Up/Down (có thể kèm Ctrl/Alt/Shift), hoặc Ctrl/Alt + chữ/số; hai phím phải khác nhau.";
                    return;
                }
            }
            if (capture) _captureKey = keys; else _recordKey = keys;
            ShowKeys();
            SaveSettings();
        }

        private void ShowKeys()
        {
            _captureBox.Text = Hotkeys.Describe(_captureKey);
            _recordBox.Text = Hotkeys.Describe(_recordKey);
            _captureSub.Text = _captureKey == WF.Keys.None ? "" : Hotkeys.Describe(_captureKey);
            _recordSub.Text = _recordKey == WF.Keys.None ? "" : Hotkeys.Describe(_recordKey);
            _hint.Foreground = Ui.Muted;
            _hint.Text = "Bấm vào ô rồi nhấn phím mới (Backspace/Delete để bỏ). Phím tắt luôn được ưu tiên cho V-TOOL, kể cả Print Screen.";
        }

        // ---- settings -------------------------------------------------------------------------------------
        private void PickFolder()
        {
            try
            {
                string chosen = FolderPicker.Pick(new WindowInteropHelper(_owner).Handle, _folder);
                if (string.IsNullOrEmpty(chosen)) return;
                _folder = chosen;
                _folderText.Text = _folder;
                SaveSettings();
            }
            catch (Exception ex) { Ui.Alert(_owner, "Không mở được hộp chọn thư mục:\n" + ex.Message, "Chụp màn hình", "error"); }
        }

        private void LoadSettings()
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(Program.SettingsKey))
                {
                    if (key == null) return;
                    object capture = key.GetValue("CaptureHotkey"), record = key.GetValue("RecordHotkey");
                    if (capture != null) _captureKey = (WF.Keys)Convert.ToInt32(capture);
                    if (record != null) _recordKey = (WF.Keys)Convert.ToInt32(record);
                    string folder = key.GetValue("CaptureFolder") as string;
                    if (!string.IsNullOrEmpty(folder) && Directory.Exists(folder)) _folder = folder;
                    _rounded = Convert.ToInt32(key.GetValue("CaptureRounded", 0)) == 1;
                    _cornerRadius = Math.Max(4, Math.Min(60, Convert.ToInt32(key.GetValue("CaptureRadius", 16))));
                    _penSize = Convert.ToInt32(key.GetValue("CapturePenSize", 4));
                    EmojiPicker.LoadRecent(key.GetValue("EmojiRecent", "") as string);
                    _penColor = Convert.ToInt32(key.GetValue("CapturePenColor", _penColor)) | unchecked((int)0xFF000000);
                    _options.Cursor = Convert.ToInt32(key.GetValue("RecordCursor", 1)) == 1;
                    _options.Mic = Convert.ToInt32(key.GetValue("RecordMic", 0)) == 1;
                    _options.Speaker = Convert.ToInt32(key.GetValue("RecordSpeaker", 0)) == 1;
                    _options.MicId = key.GetValue("RecordMicId", AudioSource.DefaultDevice) as string ?? AudioSource.DefaultDevice;
                    _options.SpeakerId = key.GetValue("RecordSpeakerId", AudioSource.DefaultDevice) as string ?? AudioSource.DefaultDevice;
                }
            }
            catch (Exception) { }
            if (_captureKey != WF.Keys.None && !Hotkeys.IsValid(_captureKey)) _captureKey = WF.Keys.None;
            if (_recordKey != WF.Keys.None && !Hotkeys.IsValid(_recordKey)) _recordKey = WF.Keys.None;
        }

        private void SaveSettings()
        {
            if (_loading) return;
            try
            {
                using (RegistryKey key = Registry.CurrentUser.CreateSubKey(Program.SettingsKey))
                {
                    key.SetValue("CaptureHotkey", (int)_captureKey, RegistryValueKind.DWord);
                    key.SetValue("RecordHotkey", (int)_recordKey, RegistryValueKind.DWord);
                    key.SetValue("CaptureFolder", _folder, RegistryValueKind.String);
                    key.SetValue("CaptureRounded", _rounded ? 1 : 0, RegistryValueKind.DWord);
                    key.SetValue("CaptureRadius", _cornerRadius, RegistryValueKind.DWord);
                    key.SetValue("CapturePenSize", _penSize, RegistryValueKind.DWord);
                    key.SetValue("EmojiRecent", EmojiPicker.RecentText, RegistryValueKind.String);
                    key.SetValue("CapturePenColor", _penColor, RegistryValueKind.DWord);
                    key.SetValue("RecordCursor", _options.Cursor ? 1 : 0, RegistryValueKind.DWord);
                    key.SetValue("RecordMic", _options.Mic ? 1 : 0, RegistryValueKind.DWord);
                    key.SetValue("RecordSpeaker", _options.Speaker ? 1 : 0, RegistryValueKind.DWord);
                    key.SetValue("RecordMicId", _options.MicId, RegistryValueKind.String);
                    key.SetValue("RecordSpeakerId", _options.SpeakerId, RegistryValueKind.String);
                }
            }
            catch (Exception) { }
        }

        // ---- helpers --------------------------------------------------------------------------------------
        private void RunLater(int milliseconds, Action action)
        {
            if (milliseconds <= 0) { Dispatcher.BeginInvoke(action); return; }
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(milliseconds) };
            timer.Tick += (s, e) => { timer.Stop(); action(); };
            timer.Start();
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr ILCreateFromPathW(string path);
        [DllImport("shell32.dll")] private static extern int SHOpenFolderAndSelectItems(IntPtr folder, int count, IntPtr[] items, int flags);
        [DllImport("shell32.dll")] private static extern void ILFree(IntPtr item);

        // Selects the file in Explorer. Unlike starting explorer.exe /select (a new process, ~1 s, always a new window),
        // the shell call reuses a window already showing that folder. A short STA thread keeps the UI responsive.
        // Windows 11's Media Player fails with 0x80070323 ("can't access local storage": its oplock on the file was
        // broken) when Explorer opens the new video for its thumbnail and details at the moment the player opens it.
        // Asking the shell for both first fills its caches, so Explorer has no reason to touch the file afterwards.
        [ComImport, Guid("bcc18b79-ba16-442f-80c4-8a59c30c463b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IShellItemImageFactory { [PreserveSig] int GetImage(D.Size size, int flags, out IntPtr bitmap); }
        [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern int SHCreateItemFromParsingName(string path, IntPtr context, ref Guid id, out IShellItemImageFactory item);
        [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr handle);

        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hwnd);
        [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hwnd, int command);
        [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hwnd);

        // An Explorer window already showing the folder (even minimised, even the Desktop folder, which the
        // shell's own "open and select" does not match) gets the file selected and comes to the front, so the
        // folder is never opened a second time.
        private static bool SelectInOpenWindow(string file)
        {
            const BindingFlags Get = BindingFlags.GetProperty, Call = BindingFlags.InvokeMethod;
            string folder = Path.GetDirectoryName(file).TrimEnd('\\');
            try
            {
                Type type = Type.GetTypeFromProgID("Shell.Application");
                object shell = Activator.CreateInstance(type);
                try
                {
                    object windows = type.InvokeMember("Windows", Call, null, shell, null);
                    int count = (int)windows.GetType().InvokeMember("Count", Get, null, windows, null);
                    for (int i = 0; i < count; i++)
                    {
                        try
                        {
                            object window = windows.GetType().InvokeMember("Item", Call, null, windows, new object[] { i });
                            if (window == null) continue;
                            object document = window.GetType().InvokeMember("Document", Get, null, window, null);
                            object shown = document.GetType().InvokeMember("Folder", Get, null, document, null);
                            object self = shown.GetType().InvokeMember("Self", Get, null, shown, null);
                            string path = ((string)self.GetType().InvokeMember("Path", Get, null, self, null) ?? "").TrimEnd('\\');
                            if (!string.Equals(path, folder, StringComparison.OrdinalIgnoreCase)) continue;
                            object item = shown.GetType().InvokeMember("ParseName", Call, null, shown, new object[] { Path.GetFileName(file) });
                            // SVSI_SELECT | SVSI_DESELECTOTHERS | SVSI_ENSUREVISIBLE | SVSI_FOCUSED
                            if (item != null) document.GetType().InvokeMember("SelectItem", Call, null, document, new object[] { item, 1 | 4 | 8 | 16 });
                            var hwnd = new IntPtr(Convert.ToInt64(window.GetType().InvokeMember("HWND", Get, null, window, null)));
                            if (IsIconic(hwnd)) ShowWindow(hwnd, 9); // SW_RESTORE
                            SetForegroundWindow(hwnd);
                            return true;
                        }
                        catch (Exception) { } // not a folder window (e.g. a closing one): try the next
                    }
                }
                finally { Marshal.ReleaseComObject(shell); }
            }
            catch (Exception) { }
            return false;
        }

        private static void WarmShell(string file)
        {
            try
            {
                Guid id = typeof(IShellItemImageFactory).GUID;
                IShellItemImageFactory item;
                if (SHCreateItemFromParsingName(file, IntPtr.Zero, ref id, out item) < 0) return;
                try
                {
                    foreach (int size in new[] { 256, 96 }) // large and details-view thumbnails
                    {
                        IntPtr bitmap;
                        if (item.GetImage(new D.Size(size, size), 0, out bitmap) >= 0) DeleteObject(bitmap);
                    }
                }
                finally { Marshal.ReleaseComObject(item); }
            }
            catch (Exception) { } // only a precaution: the folder still opens without it
        }
        private static void ShowInFolder(string file)
        {
            var thread = new Thread(() =>
            {
                WarmShell(file);
                if (SelectInOpenWindow(file)) return;
                IntPtr item = ILCreateFromPathW(file);
                if (item == IntPtr.Zero) return;
                try { SHOpenFolderAndSelectItems(item, 0, null, 0); }
                finally { ILFree(item); }
            }) { IsBackground = true };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _clock.Stop();
            // Let a running recording finish its MP4 so the file stays playable.
            if (_recorder != null) _recorder.StopAndWait(5000);
            if (_frame != null) { _frame.Close(); _frame = null; }
            if (_hook != IntPtr.Zero) { UnhookWindowsHookEx(_hook); _hook = IntPtr.Zero; }
        }
    }

    // A red frame just outside the recorded area plus a small bar (time, Pause, Stop). Both are left out of screen
    // captures where Windows supports it (Windows 10 2004+), so they never show up in the video.
    internal sealed class RecordFrame
    {
        [DllImport("user32.dll")] private static extern bool SetWindowDisplayAffinity(IntPtr hwnd, uint affinity);
        private readonly ToolForm _border;
        private readonly RecordBar _bar;
        internal readonly CaptureOverlay Drawing; // the pen, arrows, text… toolbar for drawing on the recording

        internal RecordFrame(D.Rectangle area, Action stop, Action pauseOrResume, D.Color pen, int penSize)
        {
            D.Rectangle outer = D.Rectangle.Inflate(area, 3, 3);
            _border = new ToolForm { BackColor = D.Color.FromArgb(229, 57, 53), Bounds = outer };
            var hole = new D.Region(new D.Rectangle(0, 0, outer.Width, outer.Height));
            hole.Exclude(new D.Rectangle(2, 2, outer.Width - 4, outer.Height - 4));
            _border.Region = hole;

            _bar = new RecordBar(stop, pauseOrResume);
            D.Rectangle screen = WF.Screen.FromRectangle(area).Bounds;
            int left = Math.Max(screen.Left, Math.Min(outer.Right - _bar.Width, screen.Right - _bar.Width));
            int top = outer.Bottom + 6 + _bar.Height <= screen.Bottom ? outer.Bottom + 6
                : outer.Top - 6 - _bar.Height >= screen.Top ? outer.Top - 6 - _bar.Height
                : area.Bottom - _bar.Height - 6;
            _bar.Location = new D.Point(left, top);

            foreach (WF.Form form in new WF.Form[] { _border, _bar })
            {
                form.Show();
                SetWindowDisplayAffinity(form.Handle, 0x11); // WDA_EXCLUDEFROMCAPTURE
            }
            Drawing = new CaptureOverlay(false, area) { PenColor = pen, PenSize = penSize };
            Drawing.Show();
        }

        internal void SetTime(string elapsed, bool paused)
        {
            _bar.Show(elapsed, paused);
            // Amber frame while paused, red while recording.
            _border.BackColor = paused ? D.Color.FromArgb(251, 140, 0) : D.Color.FromArgb(229, 57, 53);
        }

        internal void Close() { Drawing.Close(); _border.Close(); _bar.Close(); }

        private class ToolForm : WF.Form
        {
            internal ToolForm()
            {
                FormBorderStyle = WF.FormBorderStyle.None;
                StartPosition = WF.FormStartPosition.Manual;
                AutoScaleMode = WF.AutoScaleMode.None;
                ShowInTaskbar = false;
                TopMost = true;
            }
            protected override bool ShowWithoutActivation { get { return true; } }
            protected override WF.CreateParams CreateParams
            {
                get { WF.CreateParams p = base.CreateParams; p.ExStyle |= 0x80 | 0x08000000; return p; } // tool window, no activate
            }
        }

        // Painted, not built from WinForms labels and buttons: those drew blurry, pixel-edged text. GDI+ anti-aliased
        // text at the monitor's scale stays sharp, in the same style as the capture toolbar.
        private sealed class RecordBar : ToolForm
        {
            private readonly Action _stop, _pause;
            private readonly float _scale;
            private readonly D.Font _timeFont, _buttonFont;
            private string _time = "00:00";
            private bool _paused;
            private int _hover = -1, _pressed = -1;

            internal RecordBar(Action stop, Action pause)
            {
                _stop = stop;
                _pause = pause;
                using (D.Graphics g = D.Graphics.FromHwnd(IntPtr.Zero)) _scale = g.DpiX / 96f;
                _timeFont = new D.Font("Segoe UI Semibold", 13f * _scale, D.GraphicsUnit.Pixel);
                _buttonFont = new D.Font("Segoe UI Semibold", 12.5f * _scale, D.GraphicsUnit.Pixel);
                BackColor = D.Color.FromArgb(40, 40, 44);
                Size = new D.Size(S(264), S(40));
                SetStyle(WF.ControlStyles.AllPaintingInWmPaint | WF.ControlStyles.UserPaint | WF.ControlStyles.OptimizedDoubleBuffer, true);

                Text = "Đang ghi hình";
            }

            protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); WindowCorners.Round(this, S(10)); }

            private int S(float value) { return (int)Math.Round(value * _scale); }
            private D.Rectangle PauseRect { get { return new D.Rectangle(S(92), S(6), S(84), S(28)); } }
            private D.Rectangle StopRect { get { return new D.Rectangle(S(182), S(6), S(74), S(28)); } }

            internal void Show(string time, bool paused)
            {
                if (time == _time && paused == _paused) return;
                _time = time;
                _paused = paused;
                Invalidate();
            }

            protected override void OnMouseMove(WF.MouseEventArgs e)
            {
                base.OnMouseMove(e);
                int hover = PauseRect.Contains(e.Location) ? 0 : StopRect.Contains(e.Location) ? 1 : -1;
                if (hover != _hover) { _hover = hover; Invalidate(); }
                Cursor = hover >= 0 ? WF.Cursors.Hand : WF.Cursors.Default;
            }

            protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = -1; Invalidate(); }

            // A button acts only when pressed and released on it. The bar can appear right under the pointer that just
            // clicked "Ghi" on the region's toolbar; that click's release must not land as a press of Stop.
            protected override void OnMouseDown(WF.MouseEventArgs e)
            {
                base.OnMouseDown(e);
                _pressed = e.Button != WF.MouseButtons.Left ? -1 : PauseRect.Contains(e.Location) ? 0 : StopRect.Contains(e.Location) ? 1 : -1;
            }

            protected override void OnMouseUp(WF.MouseEventArgs e)
            {
                base.OnMouseUp(e);
                int pressed = _pressed;
                _pressed = -1;
                if (e.Button != WF.MouseButtons.Left) return;
                if (pressed == 0 && PauseRect.Contains(e.Location)) _pause();
                else if (pressed == 1 && StopRect.Contains(e.Location)) _stop();
            }

            protected override void OnPaint(WF.PaintEventArgs e)
            {
                D.Graphics g = e.Graphics;
                g.SmoothingMode = D.Drawing2D.SmoothingMode.AntiAlias;
                g.TextRenderingHint = D.Text.TextRenderingHint.AntiAliasGridFit;
                using (var centre = new D.StringFormat { Alignment = D.StringAlignment.Center, LineAlignment = D.StringAlignment.Center })
                using (var left = new D.StringFormat { LineAlignment = D.StringAlignment.Center })
                {
                    // Status: a red dot while recording, pause bars while paused, then the recorded time.
                    float cy = Height / 2f;
                    if (_paused)
                        using (var amber = new D.SolidBrush(D.Color.FromArgb(251, 140, 0)))
                        {
                            g.FillRectangle(amber, S(12), cy - S(6), S(3.5f), S(12));
                            g.FillRectangle(amber, S(18.5f), cy - S(6), S(3.5f), S(12));
                        }
                    else using (var red = new D.SolidBrush(D.Color.FromArgb(229, 57, 53))) g.FillEllipse(red, S(12), cy - S(5.5f), S(11), S(11));
                    g.DrawString(_time, _timeFont, D.Brushes.White, new D.RectangleF(S(30), 0, S(60), Height), left);

                    DrawButton(g, PauseRect, _paused ? "Tiếp tục" : "Tạm dừng", _paused ? D.Color.FromArgb(30, 136, 229) : D.Color.FromArgb(64, 64, 70), _hover == 0, centre);
                    DrawButton(g, StopRect, "Dừng", D.Color.FromArgb(229, 57, 53), _hover == 1, centre);
                }
            }

            private void DrawButton(D.Graphics g, D.Rectangle r, string text, D.Color colour, bool hover, D.StringFormat centre)
            {
                if (hover) colour = D.Color.FromArgb(Math.Min(255, colour.R + 22), Math.Min(255, colour.G + 22), Math.Min(255, colour.B + 22));
                using (D.Drawing2D.GraphicsPath path = Rounded(r, S(7)))
                using (var fill = new D.SolidBrush(colour)) g.FillPath(fill, path);
                g.DrawString(text, _buttonFont, D.Brushes.White, r, centre);
            }

            private static D.Drawing2D.GraphicsPath Rounded(D.RectangleF r, float radius)
            {
                var path = new D.Drawing2D.GraphicsPath();
                float d = radius * 2;
                path.AddArc(r.X, r.Y, d, d, 180, 90);
                path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
                path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
                path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
                path.CloseFigure();
                return path;
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing) { _timeFont.Dispose(); _buttonFont.Dispose(); }
                base.Dispose(disposing);
            }
        }
    }
}

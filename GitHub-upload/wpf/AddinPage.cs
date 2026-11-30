using System;
using System.Net;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace VietDang.VTool.Wpf
{
    internal sealed class AddinPage : UserControl
    {
        private readonly OfficeEnvironment _env;
        private readonly AddinRow _word, _excel;
        private bool _busy;

        internal AddinPage(OfficeEnvironment env)
        {
            _env = env;
            var stack = new StackPanel { Margin = new Thickness(12, 12, 14, 12) };
            stack.Children.Add(Ui.MakePageHeader(Glyph.Puzzle, "Add-in Office",
                "Cài đặt và gỡ bộ công cụ V-TOOL cho Microsoft Word và Excel", null, Ui.MakeOfficeLogo(22)));

            _word = new AddinRow(OfficeAddin.Word, Glyph.Word, "Cài vtool.dotm và các file đi kèm (từ điển…) vào Word.");
            _excel = new AddinRow(OfficeAddin.Excel, Glyph.Excel, "Cài vtool.xlam và các file đi kèm (dll, từ điển…) vào Excel.");

            stack.Children.Add(_word.Card);
            stack.Children.Add(_excel.Card);
            stack.Children.Add(Ui.MakeInfoNote("Hãy đóng Word, Excel trước khi cài hoặc gỡ. Sau khi cài, add-in tự cập nhật hằng ngày khi mở Word, Excel."));

            var scroll = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = stack
            };
            Content = scroll;

            foreach (AddinRow row in new[] { _word, _excel })
            {
                AddinRow target = row;
                row.InstallBtn.Click += (s, e) => Install(target);
                row.RemoveBtn.Click += (s, e) => Remove(target);
            }
            RefreshState();
        }

        internal void RefreshState()
        {
            foreach (AddinRow row in new[] { _word, _excel })
            {
                AddinState state;
                try { state = row.Addin.State(_env); }
                catch (Exception ex) { state = AddinState.Missing; row.SetStatus("Không đọc được trạng thái: " + ex.Message, Ui.Red); }
                row.ShowState(state, _busy);
            }
        }

        private void Install(AddinRow row)
        {
            if (_busy) return;
            if (row.Addin.IsRunning) { row.SetStatus(row.Addin.RunningMessage, Ui.Red); return; }
            _busy = true;
            RefreshState();
            row.SetStatus("Đang chuẩn bị…", Ui.Muted);
            var worker = new Thread(() =>
            {
                string error = null;
                try
                {
                    row.Addin.DownloadAndInstall(_env, step => Dispatcher.BeginInvoke(new Action(() => row.SetStatus(step, Ui.Blue))));
                }
                catch (WebException ex) { error = "Không tải được từ GitHub: " + ex.Message; }
                catch (Exception ex) { error = ex.Message; }
                Dispatcher.BeginInvoke(new Action(() =>
                {
                    _busy = false;
                    RefreshState();
                    if (error != null) row.SetStatus(error, Ui.Red);
                    else row.SetStatus("Đã cài xong. Mở " + row.Addin.App + " để dùng V-TOOL.", Ui.GreenBright);
                }));
            }) { IsBackground = true, Name = "Install " + row.Addin.App + " add-in" };
            worker.Start();
        }

        private void Remove(AddinRow row)
        {
            if (_busy) return;
            OfficeAddin addin = row.Addin;
            if (addin.IsRunning) { row.SetStatus(addin.RunningMessage, Ui.Red); return; }
            if (!Ui.Confirm(Window.GetWindow(this), "Gỡ V-TOOL khỏi " + addin.App + "?", "Gỡ cài đặt add-in", true)) return;
            if (addin.IsRunning) { row.SetStatus(addin.RunningMessage, Ui.Red); return; }
            try
            {
                addin.Uninstall(_env);
                row.SetStatus("Đã gỡ V-TOOL khỏi " + addin.App + ".", Ui.GreenBright);
            }
            catch (Exception ex) { row.SetStatus(ex.Message, Ui.Red); }
            RefreshState();
        }

        private sealed class AddinRow
        {
            internal readonly OfficeAddin Addin;
            internal readonly Border Card;
            internal readonly Button InstallBtn, RemoveBtn;
            private readonly Border _pill;
            private readonly TextBlock _status;

            internal AddinRow(OfficeAddin addin, string glyph, string detail)
            {
                Addin = addin;
                _pill = Ui.MakePill("Chưa cài đặt", Ui.Divider, Ui.Border, Ui.Muted, true);
                RemoveBtn = Ui.MakeButton("Gỡ cài đặt", Glyph.Delete, "DangerButton", 34);
                RemoveBtn.Margin = new Thickness(0, 0, 8, 0);
                InstallBtn = Ui.MakeButton("Cài đặt", Glyph.Download, "PrimaryButton", 34, 112);

                var dock = new DockPanel { VerticalAlignment = VerticalAlignment.Center };
                var btns = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(16, 0, 0, 0) };
                btns.Children.Add(RemoveBtn);
                btns.Children.Add(InstallBtn);
                DockPanel.SetDock(btns, Dock.Right);
                dock.Children.Add(btns);

                var textStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
                textStack.Children.Add(new TextBlock { Text = detail, FontSize = 12.5, Foreground = Ui.Body, TextTrimming = TextTrimming.CharacterEllipsis });
                _status = new TextBlock { FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = Ui.Muted, Margin = new Thickness(0, 5, 0, 0), Visibility = Visibility.Collapsed, TextTrimming = TextTrimming.CharacterEllipsis };
                textStack.Children.Add(_status);
                dock.Children.Add(textStack);

                ImageSource appIcon = Ui.FromDrawingIcon(AppIcons.ForProgram(addin.ProcessName + ".EXE", 20));
                Card = Ui.MakeTitledCard(glyph, "V-TOOL cho " + addin.App, dock, _pill, null, appIcon, new Thickness(14, 16, 14, 16), new Thickness(0, 0, 0, 10));
            }

            internal void ShowState(AddinState state, bool busy)
            {
                if (state == AddinState.Installed) Ui.UpdatePill(_pill, "Đã cài đặt", Ui.GreenSoft, Ui.GreenLine, Ui.Green);
                else if (state == AddinState.Disabled) Ui.UpdatePill(_pill, "Chưa bật trong " + Addin.App, Ui.AmberSoft, Ui.AmberLine, Ui.Amber);
                else Ui.UpdatePill(_pill, "Chưa cài đặt", Ui.Divider, Ui.Border, Ui.Muted);
                InstallBtn.IsEnabled = !busy && state != AddinState.Installed;
                RemoveBtn.IsEnabled = !busy && state != AddinState.Missing;
            }

            internal void SetStatus(string text, SolidColorBrush brush)
            {
                bool show = !string.IsNullOrEmpty(text);
                _status.Text = text ?? "";
                _status.Foreground = brush;
                _status.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            }
        }
    }
}
